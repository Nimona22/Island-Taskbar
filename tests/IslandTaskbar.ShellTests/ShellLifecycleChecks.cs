using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Services;

static class ShellLifecycleChecks
{
    public static void Run(Action<bool, string> check)
    {
        // 1. Coalesced ExplorerRestarted and SessionUnlocked, plus idempotent synchronous SessionEnding.
        {
            var source = new FakeShellLifecycleSource();
            var queue = new Queue<Action>();
            int restarts = 0, unlocks = 0, endings = 0;

            using var coordinator = new ShellLifecycleCoordinator(
                source,
                action => { queue.Enqueue(action); return true; },
                () => restarts++,
                () => unlocks++,
                () => endings++);

            for (int i = 0; i < 50; i++) source.RaiseExplorerRestarted();
            check(queue.Count == 1 && restarts == 0,
                "50 ExplorerRestarted notifications coalesce into one queued dispatcher callback");
            queue.Dequeue()();
            check(restarts == 1, "queued ExplorerRestarted callback executes once");

            source.RaiseExplorerRestarted();
            check(queue.Count == 1, "subsequent ExplorerRestarted enqueues again after completion");
            queue.Dequeue()();
            check(restarts == 2, "subsequent ExplorerRestarted callback executes cleanly");

            for (int i = 0; i < 50; i++) source.RaiseSessionUnlocked();
            check(queue.Count == 1 && unlocks == 0,
                "50 SessionUnlocked notifications coalesce into one queued dispatcher callback");
            queue.Dequeue()();
            check(unlocks == 1, "queued SessionUnlocked callback executes once");

            source.RaiseSessionUnlocked();
            check(queue.Count == 1, "subsequent SessionUnlocked enqueues again after completion");
            queue.Dequeue()();
            check(unlocks == 2, "subsequent SessionUnlocked callback executes cleanly");

            source.RaiseSessionEnding();
            source.RaiseSessionEnding();
            source.RaiseSessionEnding();
            check(endings == 1 && queue.Count == 0,
                "SessionEnding executes synchronously and idempotently once without dispatcher delay");
        }

        // 2. Callback fault isolation across ExplorerRestarted, SessionUnlocked, and SessionEnding.
        {
            var source = new FakeShellLifecycleSource();
            var queue = new Queue<Action>();
            int restartAttempts = 0, unlockAttempts = 0, endingAttempts = 0;

            using var coordinator = new ShellLifecycleCoordinator(
                source,
                action => { queue.Enqueue(action); return true; },
                () => { restartAttempts++; if (restartAttempts == 1) throw new InvalidOperationException("Restart fault"); },
                () => { unlockAttempts++; if (unlockAttempts == 1) throw new InvalidOperationException("Unlock fault"); },
                () => { endingAttempts++; throw new InvalidOperationException("Ending fault"); });

            source.RaiseExplorerRestarted();
            queue.Dequeue()();
            source.RaiseExplorerRestarted();
            queue.Dequeue()();
            check(restartAttempts == 2,
                "throwing ExplorerRestarted callback is isolated and does not latch pending state");

            source.RaiseSessionUnlocked();
            queue.Dequeue()();
            source.RaiseSessionUnlocked();
            queue.Dequeue()();
            check(unlockAttempts == 2,
                "throwing SessionUnlocked callback is isolated and does not latch pending state");

            source.RaiseSessionEnding();
            source.RaiseSessionEnding();
            check(endingAttempts == 1,
                "throwing SessionEnding callback is isolated and remains idempotent");
        }

        // 3. Rejected-dispatcher safety (returning false or throwing never permanently latches pending state).
        {
            var source = new FakeShellLifecycleSource();
            var queue = new Queue<Action>();
            bool allowEnqueue = false;
            bool throwOnEnqueue = false;
            int restarts = 0, unlocks = 0;

            using var coordinator = new ShellLifecycleCoordinator(
                source,
                action =>
                {
                    if (throwOnEnqueue) throw new InvalidOperationException("Dispatcher fault");
                    if (!allowEnqueue) return false;
                    queue.Enqueue(action);
                    return true;
                },
                () => restarts++,
                () => unlocks++,
                () => { });

            source.RaiseExplorerRestarted();
            source.RaiseSessionUnlocked();
            throwOnEnqueue = true;
            source.RaiseExplorerRestarted();
            source.RaiseSessionUnlocked();
            check(queue.Count == 0 && restarts == 0 && unlocks == 0,
                "rejected or throwing dispatcher does not execute lifecycle callbacks");

            throwOnEnqueue = false;
            allowEnqueue = true;
            source.RaiseExplorerRestarted();
            source.RaiseSessionUnlocked();
            check(queue.Count == 2,
                "rejected or throwing dispatcher never permanently latches ExplorerRestarted or SessionUnlocked");
            while (queue.Count > 0) queue.Dequeue()();
            check(restarts == 1 && unlocks == 1,
                "later accepted dispatch executes recovered ExplorerRestarted and SessionUnlocked callbacks");
        }

        // 4. Disposal safety: suppresses queued callbacks, unsubscribes events, and disposes idempotently.
        {
            var source = new FakeShellLifecycleSource();
            var queue = new Queue<Action>();
            int restarts = 0, unlocks = 0, endings = 0;

            var coordinator = new ShellLifecycleCoordinator(
                source,
                action => { queue.Enqueue(action); return true; },
                () => restarts++,
                () => unlocks++,
                () => endings++);

            source.RaiseExplorerRestarted();
            source.RaiseSessionUnlocked();
            check(queue.Count == 2, "pre-disposal setup queues ExplorerRestarted and SessionUnlocked");

            coordinator.Dispose();
            coordinator.Dispose();
            while (queue.Count > 0) queue.Dequeue()();
            source.RaiseExplorerRestarted();
            source.RaiseSessionUnlocked();
            source.RaiseSessionEnding();

            check(source.Disposed && source.DisposeCalls == 1 && !source.HasSubscribers,
                "coordinator disposal unsubscribes all source events and disposes source once");
            check(restarts == 0 && unlocks == 0 && endings == 0 && queue.Count == 0,
                "disposed coordinator suppresses queued and subsequent shell lifecycle notifications");
        }
    }

    private sealed class FakeShellLifecycleSource : IShellLifecycleSource
    {
        public event EventHandler? ExplorerRestarted;
        public event EventHandler? SessionUnlocked;
        public event EventHandler? SessionEnding;

        internal bool Disposed { get; private set; }
        internal int DisposeCalls { get; private set; }
        internal bool HasSubscribers => ExplorerRestarted is not null || SessionUnlocked is not null || SessionEnding is not null;

        internal void RaiseExplorerRestarted() => ExplorerRestarted?.Invoke(this, EventArgs.Empty);
        internal void RaiseSessionUnlocked() => SessionUnlocked?.Invoke(this, EventArgs.Empty);
        internal void RaiseSessionEnding() => SessionEnding?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
            Disposed = true;
            DisposeCalls++;
        }
    }
}
