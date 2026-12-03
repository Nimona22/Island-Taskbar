using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace IslandTaskbar.Adapters.Implementations;

/// <summary>Reversible ShowWindowAsync integration. Never writes AppBar state or registry preferences.</summary>
internal sealed class Win32TaskbarVisibilityController : ITaskbarVisibilityController
{
    internal const string SurrogateTitlePrefix = "IslandTaskbar Taskbar Surrogate ";
    private readonly nint[]? _surrogates;
    private readonly uint _surrogateAppBarState;
    private readonly Func<nint[]>? _discoverSurrogates;

    public Win32TaskbarVisibilityController(nint[]? surrogates = null, uint surrogateAppBarState = 0,
        Func<nint[]>? discoverSurrogates = null)
    {
        _surrogates = surrogates;
        _surrogateAppBarState = surrogateAppBarState;
        _discoverSurrogates = discoverSurrogates;
    }

    public TaskbarVisibilityState Capture()
    {
        var handles = DiscoverWindows();
        if (handles.Length == 0) throw new TaskbarWindowsUnavailableException();
        var windows = handles.Distinct().Select(CaptureWindow).ToArray();
        bool surrogate = _surrogates is not null || _discoverSurrogates is not null;
        var state = new TaskbarVisibilityState(1, Guid.NewGuid(), surrogate,
            surrogate ? _surrogateAppBarState : ReadAppBarState(), windows);
        ValidateState(state);
        foreach (var item in windows) ValidateTarget(state.Surrogate, item);
        return state;
    }

    public unsafe void Protect(TaskbarVisibilityState state)
    {
        ValidateState(state);
        foreach (var item in state.Windows)
        {
            if (!Matches(state, item)) throw new InvalidOperationException("A captured taskbar window changed before acquisition.");
            HWND hwnd = (HWND)(nint)item.Handle;
            if (WindowProperty(hwnd, state.OwnershipProperty) != default)
                throw new InvalidOperationException("The transaction property already exists.");
            fixed (char* name = state.OwnershipProperty)
                if (!PInvoke.SetProp(hwnd, name, (HANDLE)(nint)1))
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not protect taskbar window identity.");
        }
    }

    public void SetVisible(TaskbarVisibilityState state, TaskbarWindowState window, bool visible)
    {
        if (!Matches(state, window) || !HasMarker(state, window))
            throw new InvalidOperationException("Taskbar window identity or transaction marker changed; no visibility write was made.");
        HWND hwnd = (HWND)(nint)window.Handle;
        if ((bool)PInvoke.IsWindowVisible(hwnd) == visible) return;
        // SPIKE-001 surrogate validation only; actual Explorer acceptance remains separately supervised.
        if (!PInvoke.ShowWindowAsync(hwnd, visible ? SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE : SHOW_WINDOW_CMD.SW_HIDE))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Windows refused the taskbar visibility request.");
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(2))
        {
            if (!Matches(state, window)) throw new InvalidOperationException("Taskbar window disappeared during the visibility transaction.");
            if ((bool)PInvoke.IsWindowVisible(hwnd) == visible) return;
            Thread.Sleep(10); // Bounded native asynchronous acknowledgement, never a UI-thread poll.
        }
        throw new TimeoutException("Windows did not confirm the requested taskbar visibility.");
    }

    public bool AreHidden(TaskbarVisibilityState state)
    {
        if (HasWindowSetChanged(state)) return false;
        return state.Windows.All(window => Matches(state, window) && HasMarker(state, window) &&
            !PInvoke.IsWindowVisible((HWND)(nint)window.Handle));
    }

    public bool HasWindowSetChanged(TaskbarVisibilityState state)
    {
        ValidateState(state);
        if (!DiscoverWindows().Select(handle => (long)handle).Order()
                .SequenceEqual(state.Windows.Select(item => item.Handle).Order())) return true;
        return state.Windows.Any(item => !Matches(state, item));
    }

    private nint[] DiscoverWindows() => _discoverSurrogates?.Invoke() ?? _surrogates ?? EnumerateNative();

    public TaskbarLifecycleResult ReleaseProtection(TaskbarVisibilityState state)
    {
        ValidateState(state);
        if (TaskbarRecoveryJournal.PreservesMarkers(state))
            return TaskbarLifecycleResult.Failure("A durable recovery record is still active; its identity markers were retained for exact independent restoration.");
        foreach (var item in state.Windows)
        {
            if (!Matches(state, item) || !HasMarker(state, item)) continue;
            WindowProperty((HWND)(nint)item.Handle, state.OwnershipProperty, true);
            if (HasMarker(state, item)) return TaskbarLifecycleResult.Failure("An unused acquisition marker could not be released.");
        }
        return TaskbarLifecycleResult.Success("Unused acquisition markers released without changing visibility.");
    }

    public TaskbarLifecycleResult Restore(TaskbarVisibilityState state, bool releaseOwnership)
        => RestoreCore(state, releaseOwnership, requireExactIdentities: false);

    internal TaskbarLifecycleResult RestoreExact(TaskbarVisibilityState state)
        => RestoreCore(state, releaseOwnership: true, requireExactIdentities: true);

    private TaskbarLifecycleResult RestoreCore(TaskbarVisibilityState state, bool releaseOwnership, bool requireExactIdentities)
    {
        ValidateState(state);
        var failures = new List<string>();
        int stale = 0;
        foreach (var item in state.Windows)
        {
            try
            {
                if (!Matches(state, item))
                {
                    stale++;
                    if (requireExactIdentities) failures.Add("An original window identity changed during manual restoration; recovery data was retained.");
                    continue;
                }
                HWND hwnd = (HWND)(nint)item.Handle;
                if (!HasMarker(state, item))
                {
                    if (requireExactIdentities || (bool)PInvoke.IsWindowVisible(hwnd) != item.WasVisible)
                        failures.Add("Ownership marker is missing on an unrestored window.");
                    continue;
                }
                SetVisible(state, item, item.WasVisible);
            }
            catch (Exception error) { failures.Add(error.Message); }
        }
        if (failures.Count == 0 && releaseOwnership)
        {
            try
            {
                bool exact = state.Windows.All(item => Matches(state, item) && HasMarker(state, item) &&
                    (bool)PInvoke.IsWindowVisible((HWND)(nint)item.Handle) == item.WasVisible);
                if (requireExactIdentities && !exact)
                    throw new InvalidOperationException("Original identities/markers changed before recovery could be committed. Record and remaining markers were retained.");
                // Preserve all markers until verified restoration has been committed durably.
                TaskbarRecoveryJournal.MarkRestoration(state, exact);
                var released = ReleaseProtection(state);
                if (!released.Succeeded) failures.Add(released.Message);
                else TaskbarRecoveryJournal.DeleteRestored(state);
            }
            catch (Exception error) { failures.Add(error.Message); }
        }
        return failures.Count == 0
            ? TaskbarLifecycleResult.Success($"Original visibility restored; {stale} destroyed/replaced handles safely skipped. Auto-hide preferences were not written.")
            : TaskbarLifecycleResult.Failure(string.Join(" ", failures));
    }

    internal void ValidateProtected(TaskbarVisibilityState state)
    {
        ValidateRecoveryTargets(state);
        // US-003: capture precedes exclusivity. Another owner may have restored since capture;
        // READY must never authorize hiding with that owner's obsolete hidden-state snapshot.
        if (state.Windows.Any(item => (bool)PInvoke.IsWindowVisible((HWND)(nint)item.Handle) != item.WasVisible))
            throw new InvalidOperationException("Taskbar visibility changed since capture; takeover requires a fresh original-state snapshot.");
    }

    internal void ValidateRecoveryTargets(TaskbarVisibilityState state)
    {
        ValidateState(state);
        if (state.Windows.Any(item => !Matches(state, item) || !HasMarker(state, item)))
            throw new InvalidOperationException("An original window identity or transaction marker is stale or missing. No replacement window may be modified.");
    }

    internal static void ReportStartupFailure(string message) => PInvoke.MessageBox(default,
        message + "\n\nNative taskbar takeover was refused or ended. Use the documented recovery-helper command if the taskbar is unavailable.",
        "IslandTaskbar taskbar recovery", MESSAGEBOX_STYLE.MB_OK | MESSAGEBOX_STYLE.MB_ICONERROR);


    private static bool HasMarker(TaskbarVisibilityState state, TaskbarWindowState window)
        => WindowProperty((HWND)(nint)window.Handle, state.OwnershipProperty) == (HANDLE)(nint)1;

    private static unsafe HANDLE WindowProperty(HWND hwnd, string property, bool remove = false)
    {
        // A property cookie is not an owned kernel handle: bypass SafeHandle-friendly overloads.
        fixed (char* name = property)
            return remove ? PInvoke.RemoveProp(hwnd, name) : PInvoke.GetProp(hwnd, name);
    }

    private unsafe bool Matches(TaskbarVisibilityState state, TaskbarWindowState expected)
    {
        HWND hwnd = (HWND)(nint)expected.Handle;
        if (!PInvoke.IsWindow(hwnd)) return false;
        var current = CaptureWindow((nint)expected.Handle);
        if (current.ProcessId != expected.ProcessId || current.ProcessStartedUtcTicks != expected.ProcessStartedUtcTicks ||
            current.ThreadId != expected.ThreadId || current.ClassName != expected.ClassName) return false;
        // Inability to read an existing identity is a recovery failure, not proof that a handle is stale.
        ValidateTarget(state.Surrogate, current);
        return true;
    }

    private static unsafe TaskbarWindowState CaptureWindow(nint handle)
    {
        HWND hwnd = (HWND)handle;
        if (!PInvoke.IsWindow(hwnd)) throw new InvalidOperationException("Captured taskbar HWND is no longer valid.");
        uint pid;
        uint thread = PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        if (thread == 0 || pid == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        using var process = Process.GetProcessById((int)pid);
        return new((long)handle, (int)pid, process.StartTime.ToUniversalTime().Ticks, thread,
            WindowClass(hwnd), PInvoke.IsWindowVisible(hwnd));
    }

    private static unsafe string WindowClass(HWND hwnd)
    {
        char* text = stackalloc char[256];
        int count = PInvoke.GetClassName(hwnd, text, 256);
        if (count == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return new string(text, 0, count);
    }

    private static unsafe void ValidateTarget(bool surrogate, TaskbarWindowState item)
    {
        using var process = Process.GetProcessById(item.ProcessId);
        using var own = Process.GetCurrentProcess();
        if (process.SessionId != own.SessionId)
            throw new InvalidOperationException("Taskbar target is not in the current interactive session.");
        if (surrogate)
        {
            char* title = stackalloc char[256];
            int length = PInvoke.GetWindowText((HWND)(nint)item.Handle, title, 256);
            if (process.ProcessName != "IslandTaskbar.TaskbarLifecycleTests" ||
                !item.ClassName.StartsWith("WindowsForms", StringComparison.Ordinal) ||
                !new string(title, 0, length).StartsWith(SurrogateTitlePrefix, StringComparison.Ordinal))
                throw new InvalidOperationException("Surrogate mode only accepts explicitly titled windows from the lifecycle test executable.");
        }
        else if (process.ProcessName != "explorer" || item.ClassName is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd"))
            throw new InvalidOperationException("Native mode only accepts Explorer-owned taskbar windows.");
    }

    internal static void ValidateState(TaskbarVisibilityState state)
    {
        if (state.SchemaVersion != 1 || state.TransactionId == Guid.Empty || state.Windows.Length is < 1 or > 32 ||
            state.Windows.Any(item => item.Handle == 0 || item.ProcessId <= 0 || item.ProcessStartedUtcTicks <= 0 ||
                item.ThreadId == 0 || string.IsNullOrWhiteSpace(item.ClassName)))
            throw new InvalidOperationException("Invalid taskbar restoration snapshot.");
    }

    private static unsafe nint[] EnumerateNative()
    {
        var result = new List<nint>();
        foreach (string windowClass in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            HWND previous = default;
            while ((previous = PInvoke.FindWindowEx(default, previous, windowClass, null)) != default)
                result.Add((nint)previous);
        }
        return result.ToArray();
    }

    private static unsafe uint ReadAppBarState()
    {
        APPBARDATA data = new() { cbSize = (uint)sizeof(APPBARDATA) };
        return checked((uint)PInvoke.SHAppBarMessage(PInvoke.ABM_GETSTATE, &data));
    }
}
