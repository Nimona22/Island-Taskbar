using System.Diagnostics;
using System.Globalization;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

internal static class ClockChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var time = new ManualClock(new(2026, 12, 4, 23, 59, 40, 250, TimeSpan.Zero));
        var source = new Formatter();
        var service = new ClockService(source, time);
        var queue = new Queue<Action>();
        var state = new ClockViewModel(service, queue.Enqueue);
        var properties = new List<string?>();
        state.PropertyChanged += (_, e) => properties.Add(e.PropertyName);
        check(state.TimeText == "23:59" && state.DateText == "2026-12-04" &&
            state.AccessibleName == "2026-12-04 23:59", "clock has an initial formatted accessible snapshot");
        check(time.PendingCount == 0, "inactive clock schedules no hidden timer");

        state.SetActive(true);
        check(time.PendingCount == 1 && time.NextDue == TimeSpan.FromMilliseconds(19750),
            "activation schedules one one-shot timer at the next minute boundary");
        int reads = source.Reads;
        state.SetActive(true);
        check(source.Reads == reads && time.PendingCount == 1, "repeated activation does not duplicate reads or timers");
        time.Advance(TimeSpan.FromMilliseconds(19749));
        check(source.Reads == reads && queue.Count == 0, "clock avoids polling before the minute boundary");
        time.Advance(TimeSpan.FromMilliseconds(1));
        check(state.TimeText == "23:59" && queue.Count == 1 && properties.Count == 0,
            "timer queues presentation updates through the supplied dispatcher");
        Drain(queue);
        check(state.TimeText == "00:00" && state.DateText == "2026-12-05" &&
            state.AccessibleName == "2026-12-05 00:00", "minute update crosses midnight without reopening");
        check(properties.SequenceEqual(new[] { "TimeText", "DateText", "AccessibleName" }),
            "midnight notifies all changed bound properties");
        check(time.PendingCount == 1 && time.NextDue == TimeSpan.FromMinutes(1),
            "minute callback rearms a single nonperiodic timer");

        properties.Clear();
        time.Advance(TimeSpan.FromMinutes(1));
        Drain(queue);
        check(state.TimeText == "00:01" && properties.SequenceEqual(new[] { "TimeText", "AccessibleName" }),
            "ordinary minute change does not announce an unchanged date");
        properties.Clear();
        state.Refresh();
        check(queue.Count == 0 && properties.Count == 0, "identical snapshots do not cause notification churn");

        var staleTimer = time.CapturePending();
        time.UtcNow = new(2026, 12, 7, 10, 15, 12, TimeSpan.Zero);
        state.Refresh();
        Drain(queue);
        check(state.TimeText == "10:15" && state.DateText == "2026-12-07" &&
            source.LastUtc == time.UtcNow, "forward jump reads actual wall UTC rather than accumulating minutes");
        check(time.NextDue == TimeSpan.FromSeconds(48) && time.PendingCount == 1,
            "external forward jump refresh realigns the next minute deadline");
        reads = source.Reads;
        staleTimer();
        check(source.Reads == reads && time.NextDue == TimeSpan.FromSeconds(48),
            "already queued obsolete timer cannot refresh or change a newer deadline");

        // A wall-clock correction does not move the monotonic timer deadline.
        time.UtcNow = new(2026, 12, 3, 6, 7, 17, TimeSpan.Zero);
        time.Advance(TimeSpan.FromSeconds(48));
        Drain(queue);
        check(state.TimeText == "06:08" && state.DateText == "2026-12-03" &&
            time.NextDue == TimeSpan.FromSeconds(55), "timer samples a backward jump and realigns without a change signal");

        time.UtcNow = new(2026, 12, 4, 23, 45, 31, TimeSpan.Zero);
        source.Offset = TimeSpan.FromHours(2);
        source.TwelveHour = true;
        source.DatePattern = "dd/MM/yyyy";
        state.Refresh();
        Drain(queue);
        check(state.TimeText == "01:45 AM" && state.DateText == "05/12/2026" &&
            time.NextDue == TimeSpan.FromSeconds(29), "external refresh adopts changed locale clock format and time zone output");

        staleTimer = time.CapturePending();
        state.SetActive(false);
        reads = source.Reads;
        time.Advance(TimeSpan.FromDays(3));
        staleTimer();
        check(source.Reads == reads && time.PendingCount == 0, "hidden clock does no timer work including queued stale ticks");
        state.Refresh();
        Drain(queue);
        check(state.DateText == "08/12/2026" && time.PendingCount == 0,
            "explicit refresh remains available while hidden without starting a timer");
        time.UtcNow = new(2026, 12, 10, 12, 34, 22, TimeSpan.Zero);
        state.SetActive(true);
        Drain(queue);
        check(state.TimeText == "02:34 PM" && state.DateText == "10/12/2026" &&
            time.NextDue == TimeSpan.FromSeconds(38), "reopen immediately catches up after a resume-sized gap");

        time.UtcNow = time.UtcNow.AddMinutes(1);
        state.Refresh();
        time.UtcNow = time.UtcNow.AddMinutes(1);
        state.Refresh();
        queue.Dequeue()();
        check(state.TimeText == "02:36 PM", "even the oldest queued notification reads the newest service snapshot");
        Drain(queue);
        check(state.TimeText == "02:36 PM", "remaining queued notifications cannot regress presentation state");

        time.UtcNow = time.UtcNow.AddMinutes(1);
        state.Refresh();
        staleTimer = time.CapturePending();
        string last = state.TimeText;
        properties.Clear();
        state.Dispose();
        state.Dispose();
        reads = source.Reads;
        Drain(queue);
        staleTimer();
        time.Advance(TimeSpan.FromDays(1));
        state.Refresh();
        state.SetActive(true);
        service.Refresh();
        service.SetActive(true);
        service.Dispose();
        check(properties.Count == 0 && state.TimeText == last && source.Reads == reads && time.PendingCount == 0,
            "idempotent view model disposal stops timers and rejects late queued callbacks");

        CheckFailures(check);
        CheckDisposalRace(check);
        CheckReentrantDisposal(check);
        CheckSecondsCadence(check);
        CheckActivationFailure(check);
    }

    private static void CheckFailures(Action<bool, string> check)
    {
        var time = new ManualClock(new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
        var source = new Formatter();
        using var service = new ClockService(source, time);
        service.SetActive(true);
        var before = service.Current;
        source.Failure = new InvalidOperationException("formatter unavailable");
        time.Advance(TimeSpan.FromMinutes(1));
        check(service.Current == before && time.PendingCount == 1,
            "timer formatter failure preserves the last snapshot and keeps a retry deadline");
        bool reported = false;
        try { service.Refresh(); } catch (InvalidOperationException) { reported = true; }
        check(reported, "explicit refresh reports adapter failure to its caller");
        source.Failure = null;
        time.Advance(TimeSpan.FromMinutes(1));
        check(service.Current.TimeText == "12:02", "clock recovers on a subsequent minute after formatter failure");
    }

    private static void CheckSecondsCadence(Action<bool, string> check)
    {
        var time = new ManualClock(new(2026, 12, 4, 12, 34, 12, 250, TimeSpan.Zero));
        var source = new Formatter { ShowsSeconds = true };
        using var service = new ClockService(source, time);
        service.SetActive(true);
        check(service.Current.ShowsSeconds && time.PendingCount == 1 && time.NextDue == TimeSpan.FromMilliseconds(750),
            "seconds format aligns one one-shot deadline to the next second boundary");
        int reads = source.Reads;
        time.Advance(TimeSpan.FromMilliseconds(749));
        check(source.Reads == reads && service.Current.TimeText == "12:34:12",
            "seconds cadence does not read before its boundary");
        time.Advance(TimeSpan.FromMilliseconds(1));
        check(service.Current.TimeText == "12:34:13" && time.PendingCount == 1 && time.NextDue == TimeSpan.FromSeconds(1),
            "second tick samples current time and rearms exactly one one-shot timer");
        source.Failure = new InvalidOperationException("seconds formatter temporarily unavailable");
        var before = service.Current;
        time.Advance(TimeSpan.FromSeconds(1));
        check(service.Current == before && time.PendingCount == 1 && time.NextDue == TimeSpan.FromSeconds(1),
            "active seconds formatter failure retains the snapshot and second retry deadline");
        source.Failure = null;
        time.Advance(TimeSpan.FromSeconds(1));
        check(service.Current.TimeText == "12:34:15", "seconds cadence recovers on the next tick after formatter failure");
        var obsolete = time.CapturePending();
        source.ShowsSeconds = false;
        service.Refresh();
        check(!service.Current.ShowsSeconds && service.Current.TimeText == "12:34" &&
            time.PendingCount == 1 && time.NextDue == TimeSpan.FromSeconds(45),
            "refresh switches seconds to minute format and realigns without reopening");
        reads = source.Reads;
        obsolete();
        check(source.Reads == reads && time.NextDue == TimeSpan.FromSeconds(45),
            "obsolete second callback cannot disturb the replacement minute deadline");
        source.ShowsSeconds = true;
        service.Refresh();
        check(time.PendingCount == 1 && time.NextDue == TimeSpan.FromSeconds(1),
            "refresh switches minute to seconds cadence without reopening");
        service.SetActive(false);
        reads = source.Reads;
        time.Advance(TimeSpan.FromMinutes(1));
        check(source.Reads == reads && time.PendingCount == 0, "hidden seconds clock stops every timer");
        service.SetActive(true);
        check(service.Current.TimeText == "12:35:15" && time.PendingCount == 1 && time.NextDue == TimeSpan.FromSeconds(1),
            "seconds clock activation on an exact boundary schedules the following second");
    }

    private static void CheckActivationFailure(Action<bool, string> check)
    {
        var time = new ManualClock(new(2026, 12, 4, 12, 0, 10, 250, TimeSpan.Zero));
        var source = new Formatter();
        using var service = new ClockService(source, time);
        var before = service.Current;
        int notifications = 0;
        service.Changed += (_, _) => notifications++;
        source.Failure = new InvalidOperationException("activation formatter temporarily unavailable");
        Exception? escaped = null;
        using var log = new StringWriter(CultureInfo.InvariantCulture);
        using var listener = new TextWriterTraceListener(log);
        Trace.Listeners.Add(listener);
        try { service.SetActive(true); } catch (Exception error) { escaped = error; }
        finally { Trace.Listeners.Remove(listener); }
        check(escaped is null && service.Current == before && notifications == 0,
            "opening formatter failure cannot escape activation or replace the last good snapshot");
        check(log.ToString().Contains("activation formatter temporarily unavailable", StringComparison.Ordinal),
            "opening formatter failure is logged without fabricating a replacement snapshot");
        check(time.PendingCount == 1 && time.NextDue == TimeSpan.FromMilliseconds(49750),
            "failed activation retains exactly one next-minute retry deadline");
        source.Failure = null;
        time.Advance(TimeSpan.FromMilliseconds(49750));
        check(service.Current.TimeText == "12:01" && notifications == 1 && time.NextDue == TimeSpan.FromMinutes(1),
            "next tick recovers a failed opening without reopening the UI");
        service.SetActive(false);
        before = service.Current;
        source.Failure = new InvalidOperationException("reopening formatter unavailable");
        escaped = null;
        try { service.SetActive(true); } catch (Exception error) { escaped = error; }
        check(escaped is null && service.Current == before && time.PendingCount == 1,
            "reopening formatter failure also preserves a live retry without escaping");
        service.SetActive(false);
        check(time.PendingCount == 0, "hiding after failed activation cancels the retry timer");
    }

    private static void CheckDisposalRace(Action<bool, string> check)
    {
        var time = new ManualClock(new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var disposingStarted = new ManualResetEventSlim();
        var source = new Formatter();
        var service = new ClockService(source, time);
        service.SetActive(true);
        var tick = time.CapturePending();
        source.BeforeRead = () => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException(); };
        var callback = Task.Run(tick);
        if (!entered.Wait(TimeSpan.FromSeconds(5))) throw new Exception("clock race did not enter formatter");
        var disposing = Task.Run(() => { disposingStarted.Set(); service.Dispose(); });
        if (!disposingStarted.Wait(TimeSpan.FromSeconds(5)))
        {
            release.Set();
            throw new Exception("clock disposal did not start while formatter was blocked");
        }
        release.Set();
        if (!Task.WaitAll(new[] { callback, disposing }, TimeSpan.FromSeconds(5)))
            throw new Exception("clock disposal race did not finish");
        int reads = source.Reads;
        tick();
        service.Refresh();
        check(source.Reads == reads && time.PendingCount == 0,
            "disposal racing an in-flight timer cannot leave a live timer or mutate disposed state");
    }

    private static void CheckReentrantDisposal(Action<bool, string> check)
    {
        var time = new ManualClock(new(2026, 12, 4, 23, 59, 0, TimeSpan.Zero));
        var service = new ClockService(new Formatter(), time);
        var state = new ClockViewModel(service, action => action());
        int notifications = 0;
        state.PropertyChanged += (_, _) => { notifications++; state.Dispose(); };
        state.SetActive(true);
        time.Advance(TimeSpan.FromMinutes(1));
        check(notifications == 1 && time.PendingCount == 0,
            "disposal inside a property notification suppresses remaining notifications without deadlock");
    }

    private static void Drain(Queue<Action> queue)
    {
        while (queue.TryDequeue(out var callback)) callback();
    }

    private sealed class Formatter : ISystemClock
    {
        internal int Reads { get; private set; }
        internal DateTimeOffset LastUtc { get; private set; }
        internal TimeSpan Offset { get; set; }
        internal bool TwelveHour { get; set; }
        internal bool ShowsSeconds { get; set; }
        internal string DatePattern { get; set; } = "yyyy-MM-dd";
        internal Exception? Failure { get; set; }
        internal Action? BeforeRead { get; set; }
        public ClockSnapshot Read(DateTimeOffset utcNow)
        {
            Reads++;
            LastUtc = utcNow;
            BeforeRead?.Invoke();
            if (Failure is not null) throw Failure;
            var local = utcNow.ToOffset(Offset);
            string pattern = TwelveHour ? (ShowsSeconds ? "hh:mm:ss tt" : "hh:mm tt") : (ShowsSeconds ? "HH:mm:ss" : "HH:mm");
            string time = local.ToString(pattern, CultureInfo.InvariantCulture);
            string date = local.ToString(DatePattern, CultureInfo.InvariantCulture);
            return new(time, date, $"{date} {time}", ShowsSeconds);
        }
    }

    private sealed class ManualClock(DateTimeOffset initial) : TimeProvider
    {
        private readonly List<ManualTimer> _timers = new();
        private long _elapsed;
        internal DateTimeOffset UtcNow { get; set; } = initial;
        public override DateTimeOffset GetUtcNow() => UtcNow;
        public override long GetTimestamp() => _elapsed;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        internal int PendingCount => _timers.Count(timer => !timer.Disposed && timer.Due.HasValue);
        internal TimeSpan? NextDue => _timers.Where(timer => !timer.Disposed && timer.Due.HasValue)
            .Select(timer => (TimeSpan?)TimeSpan.FromTicks(timer.Due!.Value - _elapsed)).Min();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (period != Timeout.InfiniteTimeSpan) throw new Exception("clock scheduled a periodic timer");
            var timer = new ManualTimer(this, callback, state);
            _timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }
        internal Action CapturePending()
        {
            var timer = _timers.Single(timer => !timer.Disposed && timer.Due.HasValue);
            return () => timer.Callback(timer.State);
        }
        internal void Advance(TimeSpan elapsed)
        {
            long target = _elapsed + elapsed.Ticks;
            while (true)
            {
                var next = _timers.Where(timer => !timer.Disposed && timer.Due.HasValue && timer.Due.Value <= target)
                    .OrderBy(timer => timer.Due).FirstOrDefault();
                if (next is null) break;
                Move(next.Due!.Value);
                next.Due = null;
                next.Callback(next.State);
            }
            Move(target);
        }
        private void Move(long ticks)
        {
            UtcNow += TimeSpan.FromTicks(ticks - _elapsed);
            _elapsed = ticks;
        }
        private sealed class ManualTimer(ManualClock owner, TimerCallback callback, object? state) : ITimer
        {
            internal TimerCallback Callback { get; } = callback;
            internal object? State { get; } = state;
            internal long? Due { get; set; }
            internal bool Disposed { get; private set; }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (Disposed) return false;
                if (period != Timeout.InfiniteTimeSpan) throw new Exception("clock scheduled a periodic timer");
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : owner._elapsed + dueTime.Ticks;
                return true;
            }
            public void Dispose() { Disposed = true; Due = null; }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
