using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels
{
    /// <summary>UI-context-owned Calendar &amp; Notification Center commands and honest capability state (US-018).</summary>
    internal sealed class NotificationViewModel : INotifyPropertyChanged, IAsyncDisposable
    {
        private readonly NotificationService _service;
        private readonly TimeProvider _clock;
        private readonly CancellationTokenSource _lifetime = new();
        private Task<bool>? _active;
        private Task? _disposal;
        private CancellationTokenSource? _requestCancellation;
        private long? _lastCompletion;
        private bool _disposed;
        private string _status = "";

        internal NotificationViewModel(NotificationService service, TimeProvider? clock = null)
        {
            ArgumentNullException.ThrowIfNull(service);
            _service = service;
            _clock = clock ?? TimeProvider.System;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public bool IsBusy { get; private set; }
        public bool CanOpen => !_disposed && !IsBusy;
        public bool CanOpenSettings => !_disposed && !IsBusy;
        public string StatusText => _status;
        public bool HasStatus => !string.IsNullOrEmpty(_status);
        public NotificationSnapshot Capability => _service.Capability;
        public bool IsLiveAccessSupported => _service.Capability.IsLiveAccessSupported;
        public NotificationAccessStatus AccessStatus => _service.Capability.AccessStatus;
        public string? LimitationReason => _service.Capability.LimitationReason;

        public Task<bool> OpenCalendarAndNotificationsAsync()
        {
            // A shared gate + 800ms cooldown prevents double-click/key-repeat from toggling Calendar & Notifications shut.
            if (!CanOpen || (_lastCompletion is { } last &&
                _clock.GetElapsedTime(last) < TimeSpan.FromMilliseconds(800))) return Task.FromResult(false);
            IsBusy = true;
            _status = "Opening Calendar & Notifications…";
            Notify();
            return _active = OpenCalendarCoreAsync();
        }

        public Task<bool> OpenSettingsAsync()
        {
            if (!CanOpenSettings) return Task.FromResult(false);
            IsBusy = true;
            _status = "Opening Notification settings…";
            Notify();
            return _active = OpenSettingsCoreAsync();
        }

        private async Task<bool> OpenCalendarCoreAsync()
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _requestCancellation = request;
            try
            {
                var result = await _service.OpenCalendarAndNotificationsAsync(request.Token);
                _status = result.Status switch
                {
                    ShellExperienceStatus.Accepted => "",
                    ShellExperienceStatus.Busy => "Release held keys and mouse buttons, then select the clock again.",
                    ShellExperienceStatus.OutcomeUnknown => "Windows may have received part of the shortcut. Check Calendar & Notifications before retrying, or press Windows+N.",
                    _ => "Windows could not open Calendar & Notifications. Select the island and retry, or press Windows+N."
                };
                return !_disposed && result.Status == ShellExperienceStatus.Accepted;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                _status = "";
                return false;
            }
            catch (Exception failure) when (failure is InvalidOperationException or Win32Exception
                or UnauthorizedAccessException or COMException)
            {
                Debug.WriteLine($"Calendar & Notifications activation failed: {failure.GetType().Name}");
                _status = "Windows could not open Calendar & Notifications. Retry, or press Windows+N.";
                return false;
            }
            finally
            {
                IsBusy = false;
                _requestCancellation = null;
                _lastCompletion = _clock.GetTimestamp();
                if (!_disposed) Notify();
            }
        }

        private async Task<bool> OpenSettingsCoreAsync()
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _requestCancellation = request;
            try
            {
                bool opened = await _service.OpenNotificationSettingsAsync(request.Token);
                _status = opened
                    ? ""
                    : "Windows could not open Notification settings. Retry, or open Settings > System > Notifications.";
                return !_disposed && opened;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                _status = "";
                return false;
            }
            catch (Exception failure) when (failure is InvalidOperationException or Win32Exception
                or UnauthorizedAccessException or COMException or NotSupportedException or ArgumentException)
            {
                Debug.WriteLine($"Notification settings open failed: {failure.GetType().Name}");
                _status = "Windows could not open Notification settings. Retry, or open Settings > System > Notifications.";
                return false;
            }
            finally
            {
                IsBusy = false;
                _requestCancellation = null;
                if (!_disposed) Notify();
            }
        }

        public void CancelPending() => _requestCancellation?.Cancel();

        private void Notify()
        {
            foreach (string property in new[] { nameof(IsBusy), nameof(CanOpen), nameof(CanOpenSettings), nameof(StatusText), nameof(HasStatus) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }

        public ValueTask DisposeAsync()
        {
            if (_disposal is not null) return new(_disposal);
            _disposed = true;
            _lifetime.Cancel();
            return new(_disposal = DrainAsync());
        }

        private async Task DrainAsync()
        {
            try { if (_active is not null) await _active; }
            finally { _lifetime.Dispose(); }
        }
    }
}
