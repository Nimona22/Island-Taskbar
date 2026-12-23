using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Shutdown;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>
    /// Native power actions through CsWin32 declarations only. Restart and shutdown first enable
    /// SeShutdownPrivilege for this process; the caller is responsible for any confirmation UI.
    /// </summary>
    internal sealed class Win32PowerActionService : IPowerActionService
    {
        public Task<bool> ExecuteAsync(SystemPowerAction action, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Keep the potentially blocking suspend/shutdown call off the UI thread.
            return Task.Run(() => Execute(action), cancellationToken);
        }

        private static bool Execute(SystemPowerAction action) => action switch
        {
            SystemPowerAction.Lock => PInvoke.LockWorkStation(),
            SystemPowerAction.Sleep => PInvoke.SetSuspendState(false, false, false),
            SystemPowerAction.Restart => Shutdown(EXIT_WINDOWS_FLAGS.EWX_REBOOT),
            SystemPowerAction.Shutdown => Shutdown(EXIT_WINDOWS_FLAGS.EWX_SHUTDOWN | EXIT_WINDOWS_FLAGS.EWX_POWEROFF),
            _ => false
        };

        private static bool Shutdown(EXIT_WINDOWS_FLAGS flags) =>
            EnableShutdownPrivilege() && PInvoke.ExitWindowsEx(flags, 0);

        private static unsafe bool EnableShutdownPrivilege()
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var processHandle = new Microsoft.Win32.SafeHandles.SafeProcessHandle(process.Handle, ownsHandle: false);
            if (!PInvoke.OpenProcessToken(processHandle,
                TOKEN_ACCESS_MASK.TOKEN_ADJUST_PRIVILEGES | TOKEN_ACCESS_MASK.TOKEN_QUERY, out var token))
            {
                return false;
            }
            using (token)
            {
                if (!PInvoke.LookupPrivilegeValue(null, "SeShutdownPrivilege", out LUID luid)) return false;
                TOKEN_PRIVILEGES privileges = default;
                privileges.PrivilegeCount = 1;
                privileges.Privileges[0].Luid = luid;
                privileges.Privileges[0].Attributes = TOKEN_PRIVILEGES_ATTRIBUTES.SE_PRIVILEGE_ENABLED;
                if (!PInvoke.AdjustTokenPrivileges((HANDLE)token.DangerousGetHandle(), false, &privileges, 0, null, null)) return false;
                // AdjustTokenPrivileges reports success even when the privilege was not assigned.
                return Marshal.GetLastWin32Error() == 0;
            }
        }
    }
}
