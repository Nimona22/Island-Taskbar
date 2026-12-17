using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>Uses documented Ctrl+Esc / Win+S keyboard behavior; never addresses shell internals.</summary>
    internal sealed class Win32ShellExperienceLauncher : IShellExperienceLauncher
    {
        private readonly Func<nint> _owner;
        private int _inFlight;

        internal Win32ShellExperienceLauncher(Func<nint> owner) => _owner = owner;

        public async Task<ShellExperienceResult> OpenAsync(ShellExperience experience, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (experience is not (ShellExperience.Start or ShellExperience.Search or ShellExperience.QuickSettings)) throw new ArgumentOutOfRangeException(nameof(experience));
            if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0) return new(ShellExperienceStatus.Busy);
            // Capture the HWND on the caller's UI context. The worker never reads a XAML object.
            try
            {
                nint owner = _owner();
                return await DispatchShortcutAsync(owner, 0, send => ShellShortcut.Send(experience, send), cancellationToken)
                    .ConfigureAwait(false);
            }
            finally { Volatile.Write(ref _inFlight, 0); }
        }

        internal static Task<ShellExperienceResult> DispatchShortcutAsync(
            nint owner,
            int extraVirtualKey,
            Func<Func<ShellKeyInput[], uint>, ShellExperienceResult> dispatch,
            CancellationToken cancellationToken)
        {
            return Task.Run(async () =>
            {
                var wait = Stopwatch.StartNew();
                while (HasHeldInput(extraVirtualKey))
                {
                    if (wait.ElapsedMilliseconds >= 750) return new ShellExperienceResult(ShellExperienceStatus.Busy);
                    await Task.Delay(20, cancellationToken).ConfigureAwait(false);
                }
                cancellationToken.ThrowIfCancellationRequested();
                // Never send a shortcut into another app after the user moved away while waiting.
                if (owner == 0 || PInvoke.GetForegroundWindow() != (HWND)owner) return new(ShellExperienceStatus.Denied);
                return dispatch(SendNative);
            }, cancellationToken);
        }

        private static bool HasHeldInput(int extraVirtualKey)
        {
            // SendInput does not reset keyboard state. Wait for mouse/Enter/Space activation release,
            // and never release a physical modifier belonging to the user.
            foreach (int key in new[] { 0x01, 0x02, 0x04, 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x0D, 0x20, 0x1B, 0x53 })
                if ((PInvoke.GetAsyncKeyState(key) & 0x8000) != 0) return true;
            return extraVirtualKey != 0 && (PInvoke.GetAsyncKeyState(extraVirtualKey) & 0x8000) != 0;
        }

        private static unsafe uint SendNative(ShellKeyInput[] keys)
        {
            // SendInput is subject to UIPI; acceptance does not prove shell visibility.
            var inputs = new INPUT[keys.Length];
            for (int index = 0; index < keys.Length; index++)
            {
                inputs[index].type = INPUT_TYPE.INPUT_KEYBOARD;
                inputs[index].Anonymous.ki.wVk = (VIRTUAL_KEY)keys[index].Key;
                inputs[index].Anonymous.ki.dwFlags = keys[index].IsKeyUp ? KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP : 0;
            }
            fixed (INPUT* pointer = inputs) return PInvoke.SendInput((uint)inputs.Length, pointer, sizeof(INPUT));
        }
    }
}