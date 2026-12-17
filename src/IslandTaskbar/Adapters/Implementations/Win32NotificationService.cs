using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Windows.System;
using Windows.Win32;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>Windows Calendar &amp; Notification Center handoff (Win+N), notification settings, and honest OD-014 capability probe (US-018).</summary>
    internal sealed class Win32NotificationService : INotificationService
    {
        private const int VirtualKeyN = 0x4E;
        private const uint ErrorSuccess = 0;
        private const uint ErrorInsufficientBuffer = 122;
        private const uint AppModelErrorNoPackage = 15700;

        private readonly Func<nint> _owner;
        private int _inFlight;

        internal Win32NotificationService(Func<nint> owner)
        {
            ArgumentNullException.ThrowIfNull(owner);
            _owner = owner;
            Capability = ProbeCapability();
        }

        public NotificationSnapshot Capability { get; }

        public async Task<ShellExperienceResult> OpenCalendarAndNotificationsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0) return new(ShellExperienceStatus.Busy);
            // Capture the HWND on the caller's UI context. The worker never reads a XAML object.
            try
            {
                nint owner = _owner();
                return await Win32ShellExperienceLauncher.DispatchShortcutAsync(
                    owner, VirtualKeyN, ShellShortcut.SendNotificationCenter, cancellationToken).ConfigureAwait(false);
            }
            finally { Volatile.Write(ref _inFlight, 0); }
        }

        public async Task<bool> OpenNotificationSettingsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await Launcher.LaunchUriAsync(new Uri("ms-settings:notifications"))
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception failure) when (failure is COMException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification settings launch failed: {failure.GetType().Name}.");
                return false;
            }
        }

        private static NotificationSnapshot ProbeCapability()
        {
            try
            {
                using var process = Process.GetCurrentProcess();
                uint length = 0;
                uint result = (uint)PInvoke.GetPackageFullName(process.SafeHandle, ref length, Span<char>.Empty);
                // APPMODEL_ERROR_NO_PACKAGE (15700): unpackaged process (OD-014); avoid UserNotificationListener 0x80070490.
                if (result == AppModelErrorNoPackage)
                    return NotificationSnapshot.RequiresPackageIdentity;
                if (result == ErrorSuccess || result == ErrorInsufficientBuffer)
                    return new NotificationSnapshot(true, NotificationAccessStatus.Available, null);
                return NotificationSnapshot.Unavailable;
            }
            catch (Exception failure) when (failure is InvalidOperationException or Win32Exception
                or UnauthorizedAccessException or COMException or NotSupportedException)
            {
                Debug.WriteLine($"Notification capability probe failed: {failure.GetType().Name}.");
                return NotificationSnapshot.Unavailable;
            }
        }
    }
}
