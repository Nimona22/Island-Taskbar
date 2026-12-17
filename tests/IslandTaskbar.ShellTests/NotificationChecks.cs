using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

internal static class NotificationChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        // 1. ShellShortcut Win+N chord payload and partial-send prefix cleanup.
        var payloads = new List<ShellKeyInput[]>();
        uint Send(ShellKeyInput[] inputs) { payloads.Add(inputs); return (uint)inputs.Length; }
        check(ShellShortcut.SendNotificationCenter(Send).Status == ShellExperienceStatus.Accepted &&
            payloads.Single().SequenceEqual(new ShellKeyInput[] { new(0x5B, false), new(0x4E, false), new(0x4E, true), new(0x5B, true) }),
            "Calendar & Notifications sends one balanced Win+N batch");

        foreach (uint inserted in new uint[] { 0, 1, 2, 3 })
        {
            payloads.Clear();
            var result = ShellShortcut.SendNotificationCenter(inputs =>
            {
                payloads.Add(inputs);
                return payloads.Count == 1 ? inserted : (uint)inputs.Length;
            });
            check(result.Status == (inserted == 0 ? ShellExperienceStatus.Denied : ShellExperienceStatus.OutcomeUnknown),
                $"Win+N {inserted}/4 native input reports denied/uncertain without claiming success");
            check(inserted == 0 ? payloads.Count == 1 : payloads.Count == 2 &&
                payloads[1].SequenceEqual(inserted == 2
                    ? new[] { new ShellKeyInput(0x4E, true), new ShellKeyInput(0x5B, true) }
                    : new[] { new ShellKeyInput(0x5B, true) }),
                $"Win+N {inserted}/4 input cleans only its inserted prefix and never retries the chord");
        }

        // 2. Honest OD-014 unpackaged capability reporting & service normalization.
        var adapter = new FakeNotificationService(NotificationSnapshot.RequiresPackageIdentity);
        var clock = new FakeClock();
        await using (var state = new NotificationViewModel(new NotificationService(adapter), clock))
        {
            check(!state.IsLiveAccessSupported &&
                state.AccessStatus == NotificationAccessStatus.RequiresPackageIdentity &&
                !string.IsNullOrWhiteSpace(state.LimitationReason) &&
                state.LimitationReason.Contains("OD-014", StringComparison.Ordinal),
                "unpackaged notification capability honestly reports RequiresPackageIdentity without fabricating counts");

            // 3. Single-flight gate and 800ms completion cooldown on Win+N handoff.
            adapter.PendingCalendar = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var opening = state.OpenCalendarAndNotificationsAsync();
            check(state.IsBusy && !state.CanOpen && !state.CanOpenSettings && state.HasStatus,
                "notification view model exposes busy state while Win+N handoff is pending");
            check(!await state.OpenCalendarAndNotificationsAsync() && adapter.CalendarCalls == 1,
                "overlapping Calendar & Notifications requests cannot dispatch twice");
            check(!await state.OpenSettingsAsync() && adapter.SettingsCalls == 0,
                "notification settings cannot dispatch while Win+N handoff is pending");

            adapter.PendingCalendar.SetResult(new(ShellExperienceStatus.Accepted));
            check(await opening && !state.IsBusy && state.CanOpen && !state.HasStatus,
                "accepted Win+N handoff clears busy state and status text");
            check(!await state.OpenCalendarAndNotificationsAsync() && adapter.CalendarCalls == 1,
                "rapid repeat within 800ms cooldown cannot toggle Calendar & Notifications shut");

            clock.Advance(799);
            check(!await state.OpenCalendarAndNotificationsAsync() && adapter.CalendarCalls == 1,
                "repeat at 799ms still respects 800ms cooldown");

            clock.Advance(1);
            adapter.PendingCalendar = null;

            // 4. Busy, Denied, OutcomeUnknown, and adapter failure status messages.
            adapter.CalendarResult = new(ShellExperienceStatus.Busy);
            check(!await state.OpenCalendarAndNotificationsAsync() && state.HasStatus &&
                state.StatusText.Contains("Release held keys", StringComparison.Ordinal),
                "busy Win+N handoff reports actionable held-key status");

            clock.Advance(1000);
            adapter.CalendarResult = new(ShellExperienceStatus.Denied);
            check(!await state.OpenCalendarAndNotificationsAsync() && state.HasStatus &&
                state.StatusText.Contains("Windows+N", StringComparison.Ordinal),
                "denied Win+N handoff reports actionable status with Windows+N fallback");

            clock.Advance(1000);
            adapter.CalendarResult = new(ShellExperienceStatus.OutcomeUnknown);
            int beforeUnknown = adapter.CalendarCalls;
            check(!await state.OpenCalendarAndNotificationsAsync() && adapter.CalendarCalls == beforeUnknown + 1 &&
                state.StatusText.Contains("Check", StringComparison.Ordinal),
                "uncertain Win+N input reports warning without automatic retry");

            clock.Advance(1000);
            adapter.CalendarFailure = new InvalidOperationException("adapter unavailable");
            check(!await state.OpenCalendarAndNotificationsAsync() && !state.IsBusy && state.HasStatus,
                "calendar adapter failure is actionable and releases busy gate");

            clock.Advance(1000);
            adapter.CalendarFailure = null;
            adapter.CalendarResult = new(ShellExperienceStatus.Accepted);
            check(await state.OpenCalendarAndNotificationsAsync() && !state.HasStatus,
                "calendar retry succeeds and clears stale failure status");

            // 5. Notification settings handoff: single-flight, success, false result, exception.
            adapter.PendingSettings = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var settingsOpen = state.OpenSettingsAsync();
            check(state.IsBusy && !state.CanOpenSettings && !state.CanOpen,
                "notification settings handoff exposes busy state while pending");
            check(!await state.OpenSettingsAsync() && adapter.SettingsCalls == 1,
                "overlapping notification settings requests cannot dispatch twice");
            adapter.PendingSettings.SetResult(true);
            check(await settingsOpen && !state.IsBusy && state.CanOpenSettings && !state.HasStatus,
                "accepted notification settings handoff clears busy state and status text");

            adapter.PendingSettings = null;
            adapter.SettingsResult = false;
            check(!await state.OpenSettingsAsync() && !state.IsBusy && state.HasStatus &&
                state.StatusText.Contains("Notification settings", StringComparison.Ordinal),
                "rejected notification settings handoff reports actionable failure and releases gate");

            adapter.SettingsFailure = new InvalidOperationException("launcher failed");
            check(!await state.OpenSettingsAsync() && !state.IsBusy && state.HasStatus,
                "notification settings exception is reported and releases gate");
            adapter.SettingsFailure = null;
            adapter.SettingsResult = true;
            check(await state.OpenSettingsAsync() && !state.HasStatus,
                "notification settings retry clears stale error status");
        }

        // 6. Service normalization for blank limitation reason & packaged Available state.
        var normalizedUnavailable = new NotificationService(
            new FakeNotificationService(new NotificationSnapshot(false, NotificationAccessStatus.Unavailable, "   "))).Capability;
        check(!normalizedUnavailable.IsLiveAccessSupported && !string.IsNullOrWhiteSpace(normalizedUnavailable.LimitationReason),
            "notification service supplies a default limitation reason when unavailable");

        var packaged = new NotificationService(
            new FakeNotificationService(new NotificationSnapshot(true, NotificationAccessStatus.Available, "   "))).Capability;
        check(packaged.IsLiveAccessSupported && packaged.AccessStatus == NotificationAccessStatus.Available && packaged.LimitationReason is null,
            "packaged notification capability trims blank limitation reason");

        // 7. CancelPending clears pending request without failure status.
        var cancelAdapter = new FakeNotificationService(NotificationSnapshot.RequiresPackageIdentity) { WaitForCancellation = true };
        await using (var canceled = new NotificationViewModel(new NotificationService(cancelAdapter), new FakeClock()))
        {
            var pending = canceled.OpenCalendarAndNotificationsAsync();
            canceled.CancelPending();
            check(!await pending && !canceled.IsBusy && !canceled.HasStatus,
                "Escape/dismiss cancels pending Win+N request without a failure announcement");
        }

        // 8. IAsyncDisposable cancels and drains pending work, is idempotent, and blocks subsequent calls.
        var closingAdapter = new FakeNotificationService(NotificationSnapshot.RequiresPackageIdentity) { WaitForCancellation = true };
        var closing = new NotificationViewModel(new NotificationService(closingAdapter), new FakeClock());
        var active = closing.OpenCalendarAndNotificationsAsync();
        await closing.DisposeAsync();
        await closing.DisposeAsync();
        check(!await active && !closing.IsBusy && !closing.CanOpen && !closing.CanOpenSettings,
            "shutdown cancels and drains a pending notification request idempotently");
        check(!await closing.OpenCalendarAndNotificationsAsync() && closingAdapter.CalendarCalls == 1 &&
            !await closing.OpenSettingsAsync() && closingAdapter.SettingsCalls == 0,
            "disposed notification view model cannot dispatch Win+N or settings");
    }

    private sealed class FakeClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _ticks;
        public void Advance(long milliseconds) => _ticks += milliseconds;
    }

    private sealed class FakeNotificationService : INotificationService
    {
        public FakeNotificationService(NotificationSnapshot capability) => Capability = capability;

        public NotificationSnapshot Capability { get; }
        public int CalendarCalls { get; private set; }
        public int SettingsCalls { get; private set; }
        public bool WaitForCancellation { get; set; }
        public ShellExperienceResult CalendarResult { get; set; } = new(ShellExperienceStatus.Accepted);
        public bool SettingsResult { get; set; } = true;
        public Exception? CalendarFailure { get; set; }
        public Exception? SettingsFailure { get; set; }
        public TaskCompletionSource<ShellExperienceResult>? PendingCalendar { get; set; }
        public TaskCompletionSource<bool>? PendingSettings { get; set; }

        public async Task<ShellExperienceResult> OpenCalendarAndNotificationsAsync(CancellationToken cancellationToken)
        {
            CalendarCalls++;
            if (WaitForCancellation) await Task.Delay(Timeout.Infinite, cancellationToken);
            if (CalendarFailure is not null) throw CalendarFailure;
            return PendingCalendar is null ? CalendarResult : await PendingCalendar.Task.WaitAsync(cancellationToken);
        }

        public async Task<bool> OpenNotificationSettingsAsync(CancellationToken cancellationToken)
        {
            SettingsCalls++;
            if (WaitForCancellation) await Task.Delay(Timeout.Infinite, cancellationToken);
            if (SettingsFailure is not null) throw SettingsFailure;
            return PendingSettings is null ? SettingsResult : await PendingSettings.Task.WaitAsync(cancellationToken);
        }
    }
}
