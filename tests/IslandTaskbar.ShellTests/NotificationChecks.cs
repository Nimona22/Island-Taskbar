using System;
using System.Collections.Generic;
using System.Collections.Immutable;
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
                state.ShowFallbackInfo && !state.ShowPermissionAction && !state.ShowEmptyState &&
                !state.HasItems && state.NotificationCount == 0 && !state.HasCountBadge &&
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
        check(adapter.Disposed, "disposing NotificationViewModel disposes its NotificationService and adapter");

        // 6. Service normalization for blank limitation reason & packaged Available state.
        using (var unavailableSvc = new NotificationService(
            new FakeNotificationService(new NotificationSnapshot(false, NotificationAccessStatus.Unavailable, "   "))))
        {
            var normalizedUnavailable = unavailableSvc.Capability;
            check(!normalizedUnavailable.IsLiveAccessSupported && !string.IsNullOrWhiteSpace(normalizedUnavailable.LimitationReason),
                "notification service supplies a default limitation reason when unavailable");
        }

        using (var deniedSvc = new NotificationService(
            new FakeNotificationService(new NotificationSnapshot(false, NotificationAccessStatus.AccessDenied, "   "))))
        {
            var normalizedDenied = deniedSvc.Capability;
            check(!normalizedDenied.IsLiveAccessSupported &&
                normalizedDenied.AccessStatus == NotificationAccessStatus.AccessDenied &&
                !string.IsNullOrWhiteSpace(normalizedDenied.LimitationReason),
                "notification service supplies a default limitation reason when AccessDenied");
        }

        using (var packagedSvc = new NotificationService(
            new FakeNotificationService(new NotificationSnapshot(true, NotificationAccessStatus.Available, "   "))))
        {
            var packaged = packagedSvc.Capability;
            check(packaged.IsLiveAccessSupported && packaged.AccessStatus == NotificationAccessStatus.Available && packaged.LimitationReason is null,
                "packaged notification capability trims blank limitation reason");
        }

        // 7. Live feed, FeedChanged dispatcher marshaling, dismiss, clear all, and AccessDenied grant flow.
        var queued = new Queue<Action>();
        var t0 = DateTimeOffset.UtcNow;
        var item1 = new UserNotificationItem(101, "Mail", "Hello", "First toast", t0, "9:10 AM");
        var item2 = new UserNotificationItem(202, "Chat", "Ping", "Second toast", t0.AddMinutes(-5), "9:05 AM");
        var liveAdapter = new FakeNotificationService(NotificationSnapshot.AccessDenied);
        await using (var live = new NotificationViewModel(new NotificationService(liveAdapter), new FakeClock(), queued.Enqueue))
        {
            check(live.AccessStatus == NotificationAccessStatus.AccessDenied &&
                live.ShowPermissionAction && !live.ShowFallbackInfo && live.CanRequestAccess && !live.CanClearAll,
                "AccessDenied state exposes Grant access action and hides fallback info");

            // Grant denied path
            liveAdapter.RequestAccessResult = false;
            var deniedReq = live.RequestAccessAsync();
            DrainQueue(queued);
            check(!await deniedReq && live.ShowPermissionAction && live.HasStatus && !live.IsBusy,
                "declined notification access request keeps AccessDenied and reports actionable status");

            // Grant allowed path + live feed refresh
            liveAdapter.RequestAccessResult = true;
            liveAdapter.Feed = new NotificationFeedSnapshot(
                true, NotificationAccessStatus.Available, null,
                ImmutableArray.Create(item1, item2));
            var grantReq = live.RequestAccessAsync();
            DrainQueue(queued);
            check(await grantReq && live.IsLiveAccessSupported && !live.ShowPermissionAction &&
                live.HasItems && live.NotificationCount == 2 && live.CountBadgeText == "2" && live.CanClearAll,
                "granted notification access loads live items and updates count badge");

            // FeedChanged event marshals through dispatcher delegate (not inline)
            liveAdapter.Feed = new NotificationFeedSnapshot(
                true, NotificationAccessStatus.Available, null,
                ImmutableArray.Create(item1));
            liveAdapter.RaiseFeedChanged();
            check(queued.Count == 1 && live.NotificationCount == 2,
                "FeedChanged event marshals refresh through dispatcher delegate without mutating inline");
            DrainQueue(queued);
            await Task.Delay(25);
            DrainQueue(queued);
            check(live.NotificationCount == 1 && live.Items[0].Id == 101 && live.CountBadgeText == "1",
                "marshaled FeedChanged refresh updates live notification items");

            // Add back second item, dismiss one, then clear all
            liveAdapter.Feed = new NotificationFeedSnapshot(
                true, NotificationAccessStatus.Available, null,
                ImmutableArray.Create(item1, item2));
            var refreshTask = live.RefreshFeedAsync();
            await refreshTask;
            DrainQueue(queued);
            check(live.NotificationCount == 2, "refresh restores two live notifications");

            var dismissTask = live.DismissNotificationAsync(101);
            await dismissTask;
            DrainQueue(queued);
            check(liveAdapter.DismissedIds.SequenceEqual(new uint[] { 101 }) &&
                live.NotificationCount == 1 && live.Items[0].Id == 202,
                "dismiss removes targeted notification and updates badge count");

            var clearTask = live.ClearAllNotificationsAsync();
            await clearTask;
            DrainQueue(queued);
            check(liveAdapter.ClearAllCalls == 1 &&
                !live.HasItems && live.NotificationCount == 0 && !live.HasCountBadge &&
                live.ShowEmptyState && !live.CanClearAll,
                "clear all empties live feed and transitions to honest empty state");
        }
        check(liveAdapter.Disposed, "disposing live NotificationViewModel unsubscribes and disposes adapter");

        // 8. CancelPending clears pending request without failure status.
        var cancelAdapter = new FakeNotificationService(NotificationSnapshot.RequiresPackageIdentity) { WaitForCancellation = true };
        await using (var canceled = new NotificationViewModel(new NotificationService(cancelAdapter), new FakeClock()))
        {
            var pending = canceled.OpenCalendarAndNotificationsAsync();
            canceled.CancelPending();
            check(!await pending && !canceled.IsBusy && !canceled.HasStatus,
                "Escape/dismiss cancels pending Win+N request without a failure announcement");
        }

        // 9. IAsyncDisposable cancels and drains pending work, is idempotent, and blocks subsequent calls.
        var closingAdapter = new FakeNotificationService(NotificationSnapshot.RequiresPackageIdentity) { WaitForCancellation = true };
        var closing = new NotificationViewModel(new NotificationService(closingAdapter), new FakeClock());
        var active = closing.OpenCalendarAndNotificationsAsync();
        await closing.DisposeAsync();
        await closing.DisposeAsync();
        check(!await active && !closing.IsBusy && !closing.CanOpen && !closing.CanOpenSettings && closingAdapter.Disposed,
            "shutdown cancels and drains a pending notification request idempotently");
        check(!await closing.OpenCalendarAndNotificationsAsync() && closingAdapter.CalendarCalls == 1 &&
            !await closing.OpenSettingsAsync() && closingAdapter.SettingsCalls == 0,
            "disposed notification view model cannot dispatch Win+N or settings");

        // 10. IslandViewModel.OpenNotifications & media override guard.
        var island = new IslandViewModel();
        island.OpenNotifications();
        check(island.Mode == IslandMode.Notifications, "OpenNotifications switches IslandMode to Notifications");
        island.UpdateMedia(null, false, false, false);
        check(island.Mode == IslandMode.Notifications, "media disappearance does not collapse Notifications mode");
        island.UpdateMedia("track-1", true, true, false);
        check(island.Mode == IslandMode.Notifications, "incoming media playback does not override Notifications mode");
        island.Collapse();
        check(island.Mode == IslandMode.Idle, "Collapse returns Notifications mode to Idle");
        island.UpdateMedia("track-1", true, true, false);
        check(island.Mode == IslandMode.Idle, "session tracked during Notifications does not reopen Music after collapse");
    }

    private static void DrainQueue(Queue<Action> queue)
    {
        int guard = 0;
        while (queue.Count > 0 && guard++ < 20)
        {
            queue.Dequeue().Invoke();
        }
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
        public FakeNotificationService(NotificationSnapshot capability)
        {
            Capability = capability;
            Feed = NotificationFeedSnapshot.FromCapability(capability);
        }

        public event EventHandler? FeedChanged;
        public NotificationSnapshot Capability { get; }
        public NotificationFeedSnapshot Feed { get; set; }
        public NotificationFeedSnapshot CurrentFeed => Feed;
        public int CalendarCalls { get; private set; }
        public int SettingsCalls { get; private set; }
        public int ClearAllCalls { get; private set; }
        public List<uint> DismissedIds { get; } = new();
        public bool RequestAccessResult { get; set; }
        public bool WaitForCancellation { get; set; }
        public bool Disposed { get; private set; }
        public ShellExperienceResult CalendarResult { get; set; } = new(ShellExperienceStatus.Accepted);
        public bool SettingsResult { get; set; } = true;
        public Exception? CalendarFailure { get; set; }
        public Exception? SettingsFailure { get; set; }
        public TaskCompletionSource<ShellExperienceResult>? PendingCalendar { get; set; }
        public TaskCompletionSource<bool>? PendingSettings { get; set; }

        public void RaiseFeedChanged() => FeedChanged?.Invoke(this, EventArgs.Empty);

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

        public Task<NotificationFeedSnapshot> RefreshFeedAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Feed);
        }

        public Task<bool> RequestAccessAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(RequestAccessResult);
        }

        public Task<bool> DismissNotificationAsync(uint notificationId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DismissedIds.Add(notificationId);
            if (Feed.IsLiveAccessSupported && !Feed.Items.IsDefaultOrEmpty)
            {
                Feed = Feed with { Items = Feed.Items.Where(i => i.Id != notificationId).ToImmutableArray() };
            }
            return Task.FromResult(true);
        }

        public Task<bool> ClearAllNotificationsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClearAllCalls++;
            if (Feed.IsLiveAccessSupported)
            {
                Feed = Feed with { Items = ImmutableArray<UserNotificationItem>.Empty };
            }
            return Task.FromResult(true);
        }

        public void Dispose() => Disposed = true;
    }
}
