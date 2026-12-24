using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Com;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Threading;
using Windows.Win32.System.Variant;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.Shell.PropertiesSystem;
using Windows.Win32.UI.WindowsAndMessaging;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>Owns event-driven application-window discovery, native icons and user-requested activation.</summary>
    internal sealed class Win32WindowSystem : IWindowSystem
    {
        private const uint WmClose = 0x0010;
        private static readonly HashSet<string> CriticalProcessNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Idle", "System", "smss", "csrss", "wininit", "winlogon",
            "services", "lsass", "svchost", "dwm", "explorer", "fontdrvhost"
        };
        private static readonly object OwnersGate = new();
        private static readonly PROPERTYKEY AppIdKey = new()
        { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
        private static readonly Dictionary<nint, Win32WindowSystem> HookOwners = new();
        private readonly object _gate = new();
        private readonly uint _ownProcessId = (uint)Environment.ProcessId;
        private readonly List<HWINEVENTHOOK> _hooks = new();
        private readonly Dictionary<nint, RunningWindowId> _identities = new();
        private readonly Dictionary<RunningWindowId, WindowIcon?> _icons = new();
        private readonly Dictionary<string, WindowIcon?> _packagedIcons = new(StringComparer.Ordinal);
        private readonly WindowIconLoader _executableIcons;
        private long _nextInstance;
        private nint _lastForeground;
        private int _hookThread;
        private bool _disposed;

        private sealed class ChildProcessSearch
        {
            internal readonly uint HostProcessId;
            internal readonly uint OwnProcessId;
            internal uint ChildProcessId;
            internal ChildProcessSearch(uint hostProcessId, uint ownProcessId)
            {
                HostProcessId = hostProcessId;
                OwnProcessId = ownProcessId;
            }
        }

        private sealed class Enumeration
        {
            internal readonly List<HWND> Handles = new();
            internal readonly CancellationToken Token;
            internal Exception? Failure;
            internal Enumeration(CancellationToken token) => Token = token;
        }

        public event EventHandler? WindowsChanged;

        public Win32WindowSystem()
        {
            _executableIcons = new WindowIconLoader(ReadExecutableIcon);
            _executableIcons.Changed += OnExecutableIconLoaded;
        }

        private void OnExecutableIconLoaded(object? sender, EventArgs e)
        {
            lock (_gate)
            {
                if (_disposed) return;
                foreach (var id in _icons.Where(pair => pair.Value is null).Select(pair => pair.Key).ToArray())
                    _icons.Remove(id);
            }
            WindowsChanged?.Invoke(this, EventArgs.Empty);
        }

        public unsafe void Initialize()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_hooks.Count != 0) throw new InvalidOperationException("Window discovery is already initialized.");
            _hookThread = Environment.CurrentManagedThreadId;
            try
            {
                AddHook(PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND);
                AddHook(PInvoke.EVENT_SYSTEM_MINIMIZESTART, PInvoke.EVENT_SYSTEM_MINIMIZEEND);
                AddHook(PInvoke.EVENT_OBJECT_CREATE, PInvoke.EVENT_OBJECT_HIDE);
                AddHook(PInvoke.EVENT_OBJECT_NAMECHANGE, PInvoke.EVENT_OBJECT_NAMECHANGE);
                AddHook(PInvoke.EVENT_OBJECT_CLOAKED, PInvoke.EVENT_OBJECT_UNCLOAKED);
            }
            catch { ReleaseHooks(); throw; }
        }

        private unsafe void AddHook(uint first, uint last)
        {
            // WinUI already pumps this thread. Out-of-context callbacks never enumerate or touch XAML.
            HWINEVENTHOOK hook = PInvoke.SetWinEventHook(first, last, default(HMODULE), &OnWinEvent,
                0, 0, PInvoke.WINEVENT_SKIPOWNPROCESS);
            if (hook == default) throw NativeFailure("SetWinEventHook");
            lock (OwnersGate) HookOwners.Add((nint)hook, this);
            _hooks.Add(hook);
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static void OnWinEvent(HWINEVENTHOOK hook, uint eventType, HWND hwnd,
            int objectId, int childId, uint threadId, uint time)
        {
            try
            {
                if (hwnd == default || (eventType >= PInvoke.EVENT_OBJECT_CREATE && (objectId != 0 || childId != 0))) return;
                Win32WindowSystem? owner;
                lock (OwnersGate) HookOwners.TryGetValue((nint)hook, out owner);
                owner?.OnWindowChanged(eventType, (nint)hwnd);
            }
            catch (Exception failure) { Debug.WriteLine($"WinEvent callback failed: {failure.GetType().Name} (0x{failure.HResult:X8})"); }
        }

        private void OnWindowChanged(uint eventType, nint hwnd)
        {
            lock (_gate)
            {
                if (_disposed) return;
                if (_identities.TryGetValue(hwnd, out var id))
                {
                    if (eventType == PInvoke.EVENT_OBJECT_DESTROY) _identities.Remove(hwnd);
                    if (eventType is PInvoke.EVENT_OBJECT_DESTROY or PInvoke.EVENT_OBJECT_SHOW)
                        _icons.Remove(id);
                }
            }
            WindowsChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task<IReadOnlyList<RunningWindow>> EnumerateAsync(CancellationToken cancellationToken)
            => Task.Run(() => ReadWindows(cancellationToken), cancellationToken);

        private unsafe IReadOnlyList<RunningWindow> ReadWindows(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            var context = new Enumeration(token);
            GCHandle state = GCHandle.Alloc(context);
            try
            {
                if (!PInvoke.EnumWindows(&OnEnumeratedWindow, (LPARAM)GCHandle.ToIntPtr(state)))
                {
                    token.ThrowIfCancellationRequested();
                    if (context.Failure is not null) throw context.Failure;
                    throw NativeFailure("EnumWindows");
                }
            }
            finally { state.Free(); }

            HWND foreground = PInvoke.GetForegroundWindow();
            uint foregroundProcess = 0;
            PInvoke.GetWindowThreadProcessId(foreground, &foregroundProcess);
            var windows = new List<RunningWindow>();
            foreach (HWND hwnd in context.Handles)
            {
                token.ThrowIfCancellationRequested();
                var candidate = ReadCandidate(hwnd);
                if (candidate is null || !WindowEligibility.IsEligible(candidate, _ownProcessId)) continue;
                RunningWindowId id = Identity(candidate);
                bool isFrameWindow = WindowIconPixels.IsApplicationFrameWindow(candidate.ClassName);
                uint? childProcessId = isFrameWindow ? FindHostedChildProcessId(hwnd, candidate.ProcessId) : null;
                uint effectiveProcessId = childProcessId ?? candidate.ProcessId;
                string processName = "Application";
                string? executable = ReadProcessImagePath(effectiveProcessId);
                try
                {
                    using var process = Process.GetProcessById((int)effectiveProcessId);
                    processName = process.ProcessName;
                    if (executable is null)
                    {
                        try { executable = process.MainModule?.FileName; }
                        catch (Win32Exception failure) { Debug.WriteLine($"Read process image {effectiveProcessId}: {failure.NativeErrorCode}"); }
                    }
                }
                catch (Exception failure) when (failure is ArgumentException or InvalidOperationException or Win32Exception)
                { Debug.WriteLine($"Read process {effectiveProcessId}: {failure.GetType().Name} (0x{failure.HResult:X8})"); }

                WindowIcon? icon;
                bool cached;
                lock (_gate) cached = _icons.TryGetValue(id, out icon);
                bool recheckFrame = isFrameWindow && icon is null;
                if (!cached || recheckFrame)
                {
                    string? aumid = ReadProcessAumid(effectiveProcessId);
                    if (isFrameWindow && string.IsNullOrWhiteSpace(aumid))
                        aumid = ReadWindowAppId(hwnd);
                    icon = WindowIconPixels.SelectWindowIcon(
                        isFrameWindow,
                        childProcessId is not null,
                        aumid,
                        executable,
                        GetOrReadPackagedAppIcon,
                        () => ReadIcon(hwnd),
                        exe => _executableIcons.Get(exe, aumid));
                }
                else if (icon is null && executable is not null && !WindowIconPixels.IsApplicationFrameHostExecutable(executable))
                {
                    // A shell result may complete before this pass stores its null fallback.
                    // Consult its cache on later snapshots without requerying the window icon.
                    string? aumid = WindowIconPixels.IsSharedHostExecutable(executable)
                        ? (ReadWindowAppId(hwnd) ?? ReadProcessAumid(effectiveProcessId))
                        : null;
                    icon = _executableIcons.Get(executable, aumid);
                }
                if ((!cached && !(isFrameWindow && childProcessId is null && icon is null)) || icon is not null)
                {
                    lock (_gate)
                        if (!_disposed && _identities.TryGetValue((nint)hwnd, out var current) && current == id) _icons[id] = icon;
                }
                if (!PInvoke.IsWindow(hwnd) || !IsTracked(id)) continue;
                windows.Add(new RunningWindow(id, candidate.Title, processName, executable,
                    candidate.IsMinimized, hwnd == foreground, icon));
            }
            lock (_gate)
            {
                if (_disposed) return Array.Empty<RunningWindow>();
                var live = windows.Select(window => window.Id.Handle).ToHashSet();
                foreach (nint removed in _identities.Keys.Where(handle => !live.Contains(handle)).ToArray())
                { _icons.Remove(_identities[removed]); _identities.Remove(removed); }
                nint active = windows.FirstOrDefault(window => window.IsActive)?.Id.Handle ?? 0;
                // Focusing our overlay retains the last eligible application indicator.
                if (active == 0 && foregroundProcess == _ownProcessId && live.Contains(_lastForeground))
                    active = _lastForeground;
                _lastForeground = active;
                return windows.Select(window => window with { IsActive = window.Id.Handle == active }).ToArray();
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static BOOL OnEnumeratedWindow(HWND hwnd, LPARAM state)
        {
            var context = (Enumeration)GCHandle.FromIntPtr(state.Value).Target!;
            if (context.Token.IsCancellationRequested) return false;
            try { context.Handles.Add(hwnd); return true; }
            catch (Exception failure) { context.Failure = failure; return false; }
        }

        private unsafe WindowCandidate? ReadCandidate(HWND hwnd)
        {
            if (!PInvoke.IsWindowVisible(hwnd)) return null;
            if (((WINDOW_STYLE)PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE) & WINDOW_STYLE.WS_CHILD) != 0) return null;
            uint processId = 0;
            uint threadId = PInvoke.GetWindowThreadProcessId(hwnd, &processId);
            if (threadId == 0 || processId == _ownProcessId) return null;
            var style = (WINDOW_EX_STYLE)PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            Span<char> className = stackalloc char[256];
            int classLength = PInvoke.GetClassName(hwnd, className);
            int capacity = Math.Clamp(PInvoke.GetWindowTextLength(hwnd) + 1, 1, 4096);
            var title = new char[capacity];
            int titleLength = PInvoke.GetWindowText(hwnd, title);
            uint cloak = 0;
            int cloakResult = PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloak, sizeof(uint)).Value;
            if (cloakResult < 0)
            { Debug.WriteLine($"Read window cloak state: 0x{cloakResult:X8}"); return null; }
            return new WindowCandidate((nint)hwnd, processId, threadId, new string(title, 0, titleLength),
                new string(className.Slice(0, classLength)), true,
                (style & WINDOW_EX_STYLE.WS_EX_TOOLWINDOW) != 0, cloak != 0,
                PInvoke.GetWindow(hwnd, GET_WINDOW_CMD.GW_OWNER) != default,
                (style & WINDOW_EX_STYLE.WS_EX_APPWINDOW) != 0,
                (style & WINDOW_EX_STYLE.WS_EX_NOACTIVATE) != 0, PInvoke.IsIconic(hwnd));
        }

        private RunningWindowId Identity(WindowCandidate window)
        {
            lock (_gate)
            {
                if (_identities.TryGetValue(window.Handle, out var previous))
                {
                    if (previous.ProcessId == window.ProcessId && previous.ThreadId == window.ThreadId) return previous;
                    _icons.Remove(previous);
                }
                var id = new RunningWindowId(window.Handle, window.ProcessId, window.ThreadId, ++_nextInstance);
                _identities[window.Handle] = id;
                return id;
            }
        }

        private bool IsTracked(RunningWindowId id)
        {
            lock (_gate) return !_disposed && _identities.TryGetValue(id.Handle, out var current) && current == id;
        }

        private bool CanActivate(RunningWindow window)
        {
            if (!IsTracked(window.Id)) return false;
            var candidate = ReadCandidate((HWND)window.Id.Handle);
            return candidate is not null && candidate.ProcessId == window.Id.ProcessId
                && candidate.ThreadId == window.Id.ThreadId && WindowEligibility.IsEligible(candidate, _ownProcessId);
        }

        private unsafe bool MatchesTrackedIdentity(RunningWindow window) => MatchesTrackedIdentity(window.Id);

        private unsafe bool MatchesTrackedIdentity(RunningWindowId id)
        {
            if (!IsTracked(id)) return false;
            HWND hwnd = (HWND)id.Handle;
            if (!PInvoke.IsWindow(hwnd)) return false;
            uint pid = 0;
            uint tid = PInvoke.GetWindowThreadProcessId(hwnd, &pid);
            return pid == id.ProcessId && tid == id.ThreadId;
        }

        public Task<bool> MinimizeWindowAsync(RunningWindowId id, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!MatchesTrackedIdentity(id)) return Task.FromResult(false);
            bool accepted = PInvoke.ShowWindowAsync((HWND)id.Handle, SHOW_WINDOW_CMD.SW_MINIMIZE);
            return Task.FromResult(accepted);
        }

        public Task<bool> CloseWindowAsync(RunningWindowId id, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!MatchesTrackedIdentity(id)) return Task.FromResult(false);
            bool accepted = PInvoke.PostMessage((HWND)id.Handle, WmClose, default, default);
            return Task.FromResult(accepted);
        }

        public Task<bool> EndTaskAsync(RunningWindowId id, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!MatchesTrackedIdentity(id)) return Task.FromResult(false);
            if (id.ProcessId == 0 || id.ProcessId == 4 || id.ProcessId == _ownProcessId)
                return Task.FromResult(false);
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!MatchesTrackedIdentity(id)) return false;
                try
                {
                    using var process = Process.GetProcessById((int)id.ProcessId);
                    if (CriticalProcessNames.Contains(process.ProcessName)) return false;
                    process.Kill();
                    return true;
                }
                catch (Exception failure) when (failure is ArgumentException or InvalidOperationException or Win32Exception)
                {
                    Debug.WriteLine($"End task failed ({id.ProcessId}): {failure.GetType().Name} (0x{failure.HResult:X8}).");
                    return false;
                }
            }, cancellationToken);
        }

        public async Task<WindowActivationResult> ActivateAsync(RunningWindow window, CancellationToken cancellationToken)
        {
            // Execute activation directly on the caller (UI) thread so Windows preserves click foreground rights
            // without a Task.Run hop, and short-circuit immediately when focus transfers right away.
            var result = BeginActivation(window, out bool alreadyFocused);
            if (result != WindowActivationResult.Success) return result;
            if (alreadyFocused) return WindowActivationResult.Success;

            HWND hwnd = (HWND)window.Id.Handle;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!MatchesTrackedIdentity(window)) return WindowActivationResult.Unavailable;
                if (PInvoke.GetForegroundWindow() == hwnd && !PInvoke.IsIconic(hwnd))
                    return WindowActivationResult.Success;
                // Only a bounded command-completion wait; discovery itself is event driven.
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }
            return WindowActivationResult.Denied;
        }

        private WindowActivationResult BeginActivation(RunningWindow window, out bool alreadyFocused)
        {
            alreadyFocused = false;
            if (!CanActivate(window)) return WindowActivationResult.Unavailable;
            HWND hwnd = (HWND)window.Id.Handle;
            bool wasIconic = PInvoke.IsIconic(hwnd);
            if (wasIconic && !PInvoke.ShowWindowAsync(hwnd, SHOW_WINDOW_CMD.SW_RESTORE))
            { Debug.WriteLine($"Restore window failed: {Marshal.GetLastWin32Error()}"); return WindowActivationResult.Failed; }
            bool accepted = PInvoke.SetForegroundWindow(hwnd);
            bool focusedNow = PInvoke.GetForegroundWindow() == hwnd && !PInvoke.IsIconic(hwnd);
            if (!accepted && !focusedNow)
                Debug.WriteLine("Foreground request not yet accepted; verifying asynchronous restoration.");
            if (!MatchesTrackedIdentity(window)) return WindowActivationResult.Unavailable;
            alreadyFocused = focusedNow;
            return WindowActivationResult.Success;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        private static unsafe BOOL OnEnumeratedChildWindow(HWND hwnd, LPARAM state)
        {
            var search = (ChildProcessSearch)GCHandle.FromIntPtr(state.Value).Target!;
            uint childProcessId = 0;
            uint threadId = PInvoke.GetWindowThreadProcessId(hwnd, &childProcessId);
            if (threadId != 0 && childProcessId != 0
                && childProcessId != search.HostProcessId && childProcessId != search.OwnProcessId)
            {
                search.ChildProcessId = childProcessId;
                return false;
            }
            return true;
        }

        private unsafe uint? FindHostedChildProcessId(HWND hwnd, uint hostProcessId)
        {
            var search = new ChildProcessSearch(hostProcessId, _ownProcessId);
            GCHandle state = GCHandle.Alloc(search);
            try
            {
                PInvoke.EnumChildWindows(hwnd, &OnEnumeratedChildWindow, (LPARAM)GCHandle.ToIntPtr(state));
                return search.ChildProcessId == 0 ? null : search.ChildProcessId;
            }
            finally { state.Free(); }
        }

        private static unsafe string? ReadProcessImagePath(uint processId)
        {
            if (processId == 0) return null;
            HANDLE handle = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (handle == default) return null;
            try
            {
                char[] buffer = new char[1024];
                uint length = (uint)buffer.Length;
                fixed (char* text = buffer)
                {
                    if (!PInvoke.QueryFullProcessImageName(handle, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, text, &length) || length == 0)
                        return null;
                }
                return new string(buffer, 0, (int)length);
            }
            finally
            {
                PInvoke.CloseHandle(handle);
            }
        }

        private static unsafe string? ReadProcessAumid(uint processId)
        {
            if (processId == 0) return null;
            HANDLE handle = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (handle == default) return null;
            try
            {
                char[] buffer = new char[256];
                uint length = (uint)buffer.Length;
                using var safeHandle = new Microsoft.Win32.SafeHandles.SafeFileHandle((nint)handle.Value, ownsHandle: false);
                WIN32_ERROR result = PInvoke.GetApplicationUserModelId(safeHandle, ref length, buffer);
                if (result != WIN32_ERROR.ERROR_SUCCESS || length <= 1) return null;
                int end = Array.IndexOf(buffer, '\0');
                return end > 0 ? new string(buffer, 0, end) : new string(buffer, 0, (int)length - 1);
            }
            finally
            {
                PInvoke.CloseHandle(handle);
            }
        }

        private static unsafe string? ReadWindowAppId(HWND hwnd)
        {
            if (hwnd == default) return null;
            Guid iid = typeof(IPropertyStore).GUID;
            IPropertyStore* store = null;
            int result = PInvoke.SHGetPropertyStoreForWindow(hwnd, &iid, (void**)&store).Value;
            if (result < 0 || store == null) return null;
            PROPERTYKEY key = AppIdKey;
            PROPVARIANT value = default;
            try
            {
                store->GetValue(&key, &value);
                string? appId = value.vt == VARENUM.VT_LPWSTR && value.pwszVal.Value != null
                    ? value.pwszVal.ToString()
                    : null;
                return string.IsNullOrWhiteSpace(appId) ? null : appId;
            }
            catch (COMException failure)
            {
                Debug.WriteLine($"Read window AUMID failed: 0x{failure.HResult:X8}");
                return null;
            }
            finally
            {
                PInvoke.PropVariantClear(ref value);
                store->Release();
            }
        }

        private WindowIcon? GetOrReadPackagedAppIcon(string aumid)
        {
            lock (_gate)
            {
                if (_disposed) return null;
                if (_packagedIcons.TryGetValue(aumid, out WindowIcon? cached)) return cached;
            }
            WindowIcon? icon = ReadPackagedAppIcon(aumid);
            lock (_gate)
            {
                if (!_disposed) _packagedIcons[aumid] = icon;
            }
            return icon;
        }

        internal static WindowIcon? ReadPackagedAppIcon(string aumid)
        {
            if (string.IsNullOrWhiteSpace(aumid)) return null;
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                return ReadPackagedAppIconOnSta(aumid);

            WindowIcon? result = null;
            Exception? failure = null;
            Thread sta = new(() =>
            {
                try { result = ReadPackagedAppIconOnSta(aumid); }
                catch (Exception error) { failure = error; }
            })
            {
                IsBackground = true,
                Name = "IslandTaskbar packaged icon loader"
            };
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            if (failure is not null)
                Debug.WriteLine($"STA packaged icon load failed: {failure.GetType().Name} (0x{failure.HResult:X8})");
            return result;
        }

        private static unsafe WindowIcon? ReadPackagedAppIconOnSta(string aumid)
        {
            int comResult = PInvoke.CoInitializeEx(null, COINIT.COINIT_APARTMENTTHREADED).Value;
            IShellItemImageFactory* factory = null;
            HBITMAP hBitmap = default;
            HDC dc = default;
            try
            {
                string parsingName = $"shell:AppsFolder\\{aumid}";
                Guid iid = typeof(IShellItemImageFactory).GUID;
                void* rawFactory = null;
                HRESULT hr;
                fixed (char* name = parsingName)
                {
                    hr = PInvoke.SHCreateItemFromParsingName(name, null, &iid, &rawFactory);
                }
                if (hr.Failed || rawFactory == null) return null;
                factory = (IShellItemImageFactory*)rawFactory;

                SIZE size = new() { cx = WindowIconPixels.HighResIconSize, cy = WindowIconPixels.HighResIconSize };
                factory->GetImage(size, SIIGBF.SIIGBF_ICONONLY | SIIGBF.SIIGBF_BIGGERSIZEOK, &hBitmap);
                if (hBitmap == default) return null;

                BITMAP bmp = default;
                if (PInvoke.GetObject((HGDIOBJ)hBitmap, sizeof(BITMAP), &bmp) == 0 || bmp.bmWidth <= 0 || bmp.bmHeight <= 0)
                    return null;

                dc = PInvoke.CreateCompatibleDC(default);
                if (dc == default) return null;

                int width = bmp.bmWidth;
                int height = bmp.bmHeight;
                byte[] pixels = new byte[checked(width * height * 4)];
                BITMAPINFO info = new()
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)sizeof(BITMAPINFOHEADER),
                        biWidth = width,
                        biHeight = -height,
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0 // BI_RGB
                    }
                };
                fixed (byte* buffer = pixels)
                {
                    int rows = PInvoke.GetDIBits(dc, hBitmap, 0, (uint)height, buffer, &info, DIB_USAGE.DIB_RGB_COLORS);
                    if (rows == 0) return null;
                }
                return WindowIconPixels.NormalizeToIcon(WindowIconPixels.HighResIconSize, width, height, pixels);
            }
            catch (Exception failure) when (failure is OverflowException or COMException or Win32Exception)
            {
                Debug.WriteLine($"Read packaged app icon failed: {failure.GetType().Name} (0x{failure.HResult:X8})");
                return null;
            }
            finally
            {
                if (dc != default && !PInvoke.DeleteDC(dc)) Debug.WriteLine("Delete packaged icon DC failed.");
                if (hBitmap != default && !PInvoke.DeleteObject((HGDIOBJ)hBitmap)) Debug.WriteLine("Delete packaged icon bitmap failed.");
                if (factory != null) factory->Release();
                if (comResult >= 0) PInvoke.CoUninitialize();
            }
        }

        private static unsafe WindowIcon? ReadIcon(HWND hwnd)
        {
            HICON owned = default;
            try
            {
                // Prefer the larger source for the taskbar's icon; fall back to small/window-class icons.
                foreach (nuint size in new nuint[] { 1, 2, 0 })
                {
                    nuint result = 0;
                    var sent = PInvoke.SendMessageTimeout(hwnd, 0x007F, (WPARAM)size, (LPARAM)(nint)PInvoke.GetDpiForWindow(hwnd),
                        SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG | SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_BLOCK, 100, &result);
                    if (sent.Value != 0 && result != 0) owned = PInvoke.CopyIcon((HICON)(nint)result);
                    if (owned != default) break;
                }
                if (owned == default)
                {
                    nuint borrowed = PInvoke.GetClassLongPtr(hwnd, GET_CLASS_LONG_INDEX.GCLP_HICONSM);
                    if (borrowed == 0) borrowed = PInvoke.GetClassLongPtr(hwnd, GET_CLASS_LONG_INDEX.GCLP_HICON);
                    if (borrowed != 0) owned = PInvoke.CopyIcon((HICON)(nint)borrowed);
                }
                return owned == default ? null : RasterizeIcon(owned);
            }
            finally
            {
                // WM_GETICON/class icons were borrowed; CopyIcon and SHGetFileInfo icons are owned.
                if (owned != default && !PInvoke.DestroyIcon(owned)) Debug.WriteLine("DestroyIcon failed.");
            }
        }

        private static unsafe WindowIcon? ReadExecutableIcon(string executable)
        {
            int comResult = PInvoke.CoInitializeEx(null, COINIT.COINIT_MULTITHREADED).Value;
            HICON owned = default;
            try
            {
                SHFILEINFOW info = default;
                if (PInvoke.SHGetFileInfo(executable, 0, ref info, SHGFI_FLAGS.SHGFI_ICON | SHGFI_FLAGS.SHGFI_LARGEICON) != 0)
                    owned = info.hIcon;
                return owned == default ? null : RasterizeIcon(owned);
            }
            finally
            {
                // A late shell result is rasterized and released before the loader can discard it.
                if (owned != default && !PInvoke.DestroyIcon(owned)) Debug.WriteLine("DestroyIcon failed.");
                if (comResult >= 0) PInvoke.CoUninitialize();
            }
        }

        private static unsafe WindowIcon? RasterizeIcon(HICON icon)
        {
            const int size = 32;
            HDC dc = PInvoke.CreateCompatibleDC(default);
            if (dc == default) { Debug.WriteLine("Create icon DC failed."); return null; }
            HBITMAP bitmap = default;
            HGDIOBJ previous = default;
            try
            {
                BITMAPINFO info = new() { bmiHeader = new BITMAPINFOHEADER
                { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = size, biHeight = -size, biPlanes = 1, biBitCount = 32 } };
                void* pixels = null;
                bitmap = PInvoke.CreateDIBSection(dc, &info, DIB_USAGE.DIB_RGB_COLORS, &pixels, default, 0);
                if (bitmap == default || pixels == null) { Debug.WriteLine("Create icon bitmap failed."); return null; }
                previous = PInvoke.SelectObject(dc, (HGDIOBJ)bitmap);
                if (previous == default || (nint)previous == -1) { Debug.WriteLine("Select icon bitmap failed."); return null; }
                Span<byte> surface = new(pixels, size * size * 4);
                surface.Clear();
                if (!PInvoke.DrawIconEx(dc, 0, 0, icon, size, size, 0, default, DI_FLAGS.DI_NORMAL)) return null;
                byte[] black = surface.ToArray();
                surface.Fill(255);
                if (!PInvoke.DrawIconEx(dc, 0, 0, icon, size, size, 0, default, DI_FLAGS.DI_NORMAL)) return null;
                // Two backgrounds recover alpha for modern icons and legacy masked icons, including black pixels.
                for (int index = 0; index < black.Length; index += 4)
                {
                    int transparency = Math.Max(surface[index] - black[index],
                        Math.Max(surface[index + 1] - black[index + 1], surface[index + 2] - black[index + 2]));
                    black[index + 3] = (byte)Math.Clamp(255 - transparency, 0, 255);
                }
                return new WindowIcon(size, size, black);
            }
            finally
            {
                if (previous != default && (nint)previous != -1) PInvoke.SelectObject(dc, previous);
                if (bitmap != default && !PInvoke.DeleteObject((HGDIOBJ)bitmap)) Debug.WriteLine("Delete icon bitmap failed.");
                if (!PInvoke.DeleteDC(dc)) Debug.WriteLine("Delete icon DC failed.");
            }
        }

        private void ReleaseHooks()
        {
            foreach (var hook in _hooks)
            {
                lock (OwnersGate) HookOwners.Remove((nint)hook);
                if (!PInvoke.UnhookWinEvent(hook)) Debug.WriteLine($"UnhookWinEvent failed: {Marshal.GetLastWin32Error()}");
            }
            _hooks.Clear();
        }

        public void Dispose()
        {
            if (_hooks.Count != 0 && Environment.CurrentManagedThreadId != _hookThread)
                throw new InvalidOperationException("Window hooks must be disposed on their installing UI thread.");
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _identities.Clear();
                _icons.Clear();
                _packagedIcons.Clear();
            }
            _executableIcons.Changed -= OnExecutableIconLoaded;
            _executableIcons.Dispose();
            ReleaseHooks();
        }

        private static Win32Exception NativeFailure(string operation)
            => new(Marshal.GetLastWin32Error(), $"{operation} failed.");
    }
}
