using System.Collections.Concurrent;
using IslandTaskbar.Adapters.Implementations;

internal static class AudioEndpointOwnershipChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var queue = new Queue<Action>();
        var owned = new List<Endpoint>();
        var published = new List<Endpoint?>();
        AudioEndpointOwner<Endpoint>? owner = null;
        int bindings = 0;
        owner = new AudioEndpointOwner<Endpoint>(() =>
        {
            var candidate = new Endpoint();
            owned.Add(candidate);
            if (++bindings == 1) { owner!.Request(); owner.Request(); }
            return candidate;
        }, queue.Enqueue, published.Add);
        owner.Request();
        owner.Request();
        check(queue.Count == 1, "overlapping pending refresh requests coalesce into one worker");
        queue.Dequeue()();
        check(bindings == 2 && owned[0].Releases == 1 && owned[1].Releases == 0 &&
            published.Count == 1 && ReferenceEquals(published[0], owned[1]),
            "newer request during binding discards the older candidate without publication and binds once more");
        check(!owner.TryUse(owned[0], () => throw new Exception("retired callback ran")),
            "retired endpoint callback cannot update current state");
        bool notified = false;
        check(owner.TryUse(owned[1], () => notified = true) && notified, "current endpoint callback is accepted");

        // Subsequent refresh retires the previously published endpoint cleanly
        owner.Request();
        check(queue.Count == 1, "subsequent refresh schedules one worker");
        queue.Dequeue()();
        Endpoint? seenCurrent = null;
        owner.UseCurrent(ep => seenCurrent = ep);
        check(bindings == 3 && owned[1].Releases == 1 && owned[2].Releases == 0 &&
            ReferenceEquals(seenCurrent, owned[2]) &&
            !owner.TryUse(owned[1], () => throw new Exception("previously published retired callback ran")),
            "subsequent refresh retires and releases prior published endpoint and blocks its late callbacks");

        owner.Dispose(); owner.Dispose();
        check(owned.All(item => item.Releases == 1), "all owned candidates released exactly once");

        // Cross-thread barrier: older refresh completes after a newer refresh request arrives
        using var firstEntered = new ManualResetEventSlim();
        using var firstResume = new ManualResetEventSlim();
        var barrierOwned = new List<Endpoint>();
        var barrierPublished = new List<Endpoint?>();
        int barrierBinds = 0;
        using var concurrent = new AudioEndpointOwner<Endpoint>(() =>
        {
            var candidate = new Endpoint();
            barrierOwned.Add(candidate);
            if (Interlocked.Increment(ref barrierBinds) == 1)
            {
                firstEntered.Set();
                if (!firstResume.Wait(TimeSpan.FromSeconds(10))) throw new Exception("barrier timeout");
            }
            return candidate;
        }, queue.Enqueue, barrierPublished.Add);
        concurrent.Request();
        var concurrentWorker = Task.Run(queue.Dequeue());
        try
        {
            check(firstEntered.Wait(TimeSpan.FromSeconds(10)), "older refresh enters controlled binding barrier");
            concurrent.Request();
        }
        finally { firstResume.Set(); }
        concurrentWorker.GetAwaiter().GetResult();
        check(barrierBinds == 2 && barrierOwned[0].Releases == 1 && barrierOwned[1].Releases == 0 &&
            barrierPublished.Count == 1 && ReferenceEquals(barrierPublished[0], barrierOwned[1]) &&
            !concurrent.TryUse(barrierOwned[0], () => { }),
            "older refresh completing after a concurrent newer request releases superseded candidate and publishes newer endpoint");
        concurrent.Dispose();
        check(barrierOwned.All(item => item.Releases == 1), "concurrent barrier candidates released exactly once");

        // Disposal withdraws a pending refresh
        int pendingBinds = 0;
        using var pending = new AudioEndpointOwner<Endpoint>(() => { pendingBinds++; return new(); }, queue.Enqueue, _ => { });
        pending.Request(); pending.Dispose(); queue.Dequeue()();
        check(pendingBinds == 0, "disposal withdraws a pending refresh");

        // Disposal during an active refresh
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var activeCandidate = new Endpoint();
        int activePublications = 0;
        using var active = new AudioEndpointOwner<Endpoint>(() =>
        {
            entered.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new Exception("barrier timeout");
            return activeCandidate;
        }, queue.Enqueue, _ => activePublications++);
        active.Request();
        var worker = Task.Run(queue.Dequeue());
        try
        {
            check(entered.Wait(TimeSpan.FromSeconds(10)), "active refresh reaches controlled binding barrier");
            active.Request(); active.Dispose();
        }
        finally { resume.Set(); }
        worker.GetAwaiter().GetResult();
        check(activeCandidate.Releases == 1 && activePublications == 0 && !active.TryUse(activeCandidate, () => { }),
            "disposal during active binding releases candidate without publication or late callbacks");

        // Synchronous initial bind and cross-thread post-publish lock freedom + disposal without deadlock
        var syncOwned = new List<Endpoint>();
        bool afterPublishSawCurrentCrossThread = false;
        AudioEndpointOwner<Endpoint>? syncOwner = null;
        syncOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            var candidate = new Endpoint();
            syncOwned.Add(candidate);
            if (syncOwned.Count == 1) syncOwner!.Request();
            return candidate;
        }, queue.Enqueue, _ => { }, () =>
        {
            var crossThreadLockProbe = Task.Run(() =>
            {
                bool sawCurrent = false;
                syncOwner!.UseCurrent(ep => sawCurrent = ReferenceEquals(ep, syncOwned[1]));
                return sawCurrent;
            });
            if (!crossThreadLockProbe.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new Exception("afterPublish cross-thread lock acquisition timed out");
            }
            afterPublishSawCurrentCrossThread = crossThreadLockProbe.GetAwaiter().GetResult();
            syncOwner!.Dispose();
        });
        syncOwner.RequestSynchronously();
        check(syncOwned.Count == 2 && syncOwned[0].Releases == 1 && syncOwned[1].Releases == 1 &&
            afterPublishSawCurrentCrossThread && queue.Count == 0,
            "synchronous request drains superseded candidate inline and runs afterPublish outside the owner lock");

        // Unexpected bind exception without a newer request does not retry and releases worker gate
        int faultAttempts = 0;
        var faultNoRetryQueue = new Queue<Action>();
        var recoveredEndpoint = new Endpoint();
        using var faultOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            if (++faultAttempts == 1) throw new InvalidOperationException("simulated bind fault");
            return recoveredEndpoint;
        }, faultNoRetryQueue.Enqueue, _ => { });
        faultOwner.Request();
        check(faultNoRetryQueue.Count == 1, "single faulting request schedules one worker");
        bool caught = false;
        try { faultNoRetryQueue.Dequeue()(); } catch (InvalidOperationException) { caught = true; }
        check(caught && faultAttempts == 1 && faultNoRetryQueue.Count == 0,
            "faulting bind without a newer request schedules no recovery worker and does not retry failed generation");
        faultOwner.Request();
        check(faultNoRetryQueue.Count == 1, "subsequent request after faulting bind schedules one fresh worker");
        faultNoRetryQueue.Dequeue()();
        Endpoint? recoveredCurrent = null;
        faultOwner.UseCurrent(ep => recoveredCurrent = ep);
        check(faultAttempts == 2 && ReferenceEquals(recoveredCurrent, recoveredEndpoint) && recoveredEndpoint.Releases == 0,
            "bind exception releases worker gate so subsequent refresh succeeds");
        faultOwner.Dispose();
        check(recoveredEndpoint.Releases == 1, "recovered endpoint released once on disposal");

        // 1. Newer request arriving while _bind() is blocked, followed by that bind throwing
        using var throwEntered = new ManualResetEventSlim();
        using var throwResume = new ManualResetEventSlim();
        var faultQueue = new ConcurrentQueue<Action>();
        var initialBeforeFault = new Endpoint();
        var coalescedAfterFault = new Endpoint();
        var coalescedPublished = new List<Endpoint?>();
        int coalescedFaultBinds = 0;
        using var coalescedFaultOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            int attempt = Interlocked.Increment(ref coalescedFaultBinds);
            if (attempt == 1) return initialBeforeFault;
            if (attempt == 2)
            {
                throwEntered.Set();
                if (!throwResume.Wait(TimeSpan.FromSeconds(10))) throw new Exception("barrier timeout");
                throw new InvalidOperationException("bind fault with pending coalesced request");
            }
            return coalescedAfterFault;
        }, faultQueue.Enqueue, coalescedPublished.Add);

        coalescedFaultOwner.Request();
        check(faultQueue.TryDequeue(out var initialBindWork), "initial bind work scheduled");
        initialBindWork!();
        check(ReferenceEquals(coalescedPublished.Single(), initialBeforeFault) && initialBeforeFault.Releases == 0,
            "initial endpoint published before faulting refresh");

        coalescedFaultOwner.Request();
        check(faultQueue.TryDequeue(out var faultingWork), "faulting refresh scheduled");
        var faultingTask = Task.Run(faultingWork!);
        try
        {
            check(throwEntered.Wait(TimeSpan.FromSeconds(10)), "faulting bind reaches barrier while holding active worker");
            coalescedFaultOwner.Request();
            check(faultQueue.IsEmpty, "newer request during blocked faulting bind coalesces onto active worker");
        }
        finally { throwResume.Set(); }

        bool faultPropagated = false;
        try { faultingTask.GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { faultPropagated = true; }

        bool rescheduled = faultQueue.TryDequeue(out var rescheduledWork);
        check(faultPropagated && initialBeforeFault.Releases == 1 &&
            rescheduled && faultQueue.IsEmpty,
            "throwing bind retires prior endpoint once and reschedules pending newer generation");
        rescheduledWork!();
        Endpoint? currentAfterFault = null;
        coalescedFaultOwner.UseCurrent(ep => currentAfterFault = ep);
        bool acceptedRecoveredCallback = false;
        check(coalescedFaultBinds == 3 &&
            ReferenceEquals(currentAfterFault, coalescedAfterFault) &&
            coalescedPublished.Count == 2 && ReferenceEquals(coalescedPublished[1], coalescedAfterFault) &&
            !coalescedFaultOwner.TryUse(initialBeforeFault, () => { }) &&
            coalescedFaultOwner.TryUse(coalescedAfterFault, () => acceptedRecoveredCallback = true) &&
            acceptedRecoveredCallback && coalescedAfterFault.Releases == 0,
            "rescheduled worker processes newer generation after bind exception");
        coalescedFaultOwner.Dispose();
        check(initialBeforeFault.Releases == 1 && coalescedAfterFault.Releases == 1,
            "endpoints across faulting coalesced refresh released exactly once");

        // 2. Scheduler throws: owner recovers and a subsequent request succeeds
        bool failSchedule = true;
        var recoveryQueue = new Queue<Action>();
        var postScheduleFaultEndpoint = new Endpoint();
        var schedulePublished = new List<Endpoint?>();
        using var scheduleFaultOwner = new AudioEndpointOwner<Endpoint>(
            () => postScheduleFaultEndpoint,
            work =>
            {
                if (failSchedule) throw new InvalidOperationException("scheduler rejected work");
                recoveryQueue.Enqueue(work);
            },
            schedulePublished.Add);

        bool scheduleThrew = false;
        try { scheduleFaultOwner.Request(); }
        catch (InvalidOperationException) { scheduleThrew = true; }
        check(scheduleThrew && recoveryQueue.Count == 0, "scheduler exception propagates without enqueuing work");

        failSchedule = false;
        scheduleFaultOwner.Request();
        check(recoveryQueue.Count == 1, "owner recovers after scheduler exception and schedules subsequent request");
        recoveryQueue.Dequeue()();
        bool acceptedAfterScheduleFault = false;
        check(schedulePublished.Count == 1 && ReferenceEquals(schedulePublished[0], postScheduleFaultEndpoint) &&
            scheduleFaultOwner.TryUse(postScheduleFaultEndpoint, () => acceptedAfterScheduleFault = true) &&
            acceptedAfterScheduleFault && postScheduleFaultEndpoint.Releases == 0,
            "subsequent request binds and publishes cleanly after scheduler failure");
        scheduleFaultOwner.Dispose();
        check(postScheduleFaultEndpoint.Releases == 1, "endpoint after scheduler recovery released once on disposal");

        // 3. Null bind result retires/releases previous endpoint, publishes unavailable state, and rejects retired callbacks
        Endpoint? nextNullable = new Endpoint();
        var priorAvailable = nextNullable;
        var nullablePublished = new List<Endpoint?>();
        int nullableAfterPublish = 0;
        using var nullableOwner = new AudioEndpointOwner<Endpoint>(
            () => nextNullable,
            queue.Enqueue,
            nullablePublished.Add,
            () => nullableAfterPublish++);

        nullableOwner.Request();
        queue.Dequeue()();
        check(nullablePublished.Count == 1 && ReferenceEquals(nullablePublished[0], priorAvailable) &&
            nullableAfterPublish == 1 && priorAvailable.Releases == 0,
            "available endpoint published before unavailable transition");

        nextNullable = null;
        nullableOwner.Request();
        queue.Dequeue()();
        bool useCurrentCalledWhenNull = false;
        nullableOwner.UseCurrent(_ => useCurrentCalledWhenNull = true);
        check(priorAvailable.Releases == 1 &&
            nullablePublished.Count == 2 && nullablePublished[1] is null &&
            nullableAfterPublish == 2 &&
            !useCurrentCalledWhenNull &&
            !nullableOwner.TryUse(priorAvailable, () => throw new Exception("retired callback ran after null bind")),
            "null bind retires and releases prior endpoint, publishes unavailable state, and rejects retired callbacks");
        nullableOwner.Dispose();
        check(priorAvailable.Releases == 1, "disposal after null bind does not double-release retired endpoint");

        // 4. RequestSynchronously() collides with an already-running asynchronous Drain
        using var asyncDrainEntered = new ManualResetEventSlim();
        using var asyncDrainResume = new ManualResetEventSlim();
        var collideQueue = new ConcurrentQueue<Action>();
        var collideOwned = new List<Endpoint>();
        var collidePublished = new List<Endpoint?>();
        int collideBindCount = 0;
        int activeConcurrentBinds = 0;
        int maxObservedConcurrency = 0;
        using var collideOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            int now = Interlocked.Increment(ref activeConcurrentBinds);
            int prevMax;
            while (now > (prevMax = Volatile.Read(ref maxObservedConcurrency)))
            {
                Interlocked.CompareExchange(ref maxObservedConcurrency, now, prevMax);
            }
            try
            {
                var candidate = new Endpoint();
                lock (collideOwned) collideOwned.Add(candidate);
                if (Interlocked.Increment(ref collideBindCount) == 1)
                {
                    asyncDrainEntered.Set();
                    if (!asyncDrainResume.Wait(TimeSpan.FromSeconds(10))) throw new Exception("barrier timeout");
                }
                return candidate;
            }
            finally
            {
                Interlocked.Decrement(ref activeConcurrentBinds);
            }
        }, collideQueue.Enqueue, collidePublished.Add);

        collideOwner.Request();
        check(collideQueue.TryDequeue(out var asyncDrainWork), "async Drain scheduled before synchronous collision");
        var asyncDrainTask = Task.Run(asyncDrainWork!);
        try
        {
            check(asyncDrainEntered.Wait(TimeSpan.FromSeconds(10)), "async Drain reaches active bind barrier");
            collideOwner.RequestSynchronously();
            check(collideQueue.IsEmpty && Volatile.Read(ref maxObservedConcurrency) == 1,
                "RequestSynchronously coalesces onto active async Drain without overlapping bind or extra worker");
        }
        finally { asyncDrainResume.Set(); }

        asyncDrainTask.GetAwaiter().GetResult();
        Endpoint? finalCollidedCurrent = null;
        collideOwner.UseCurrent(ep => finalCollidedCurrent = ep);
        bool collidedCurrentAccepted = false;
        check(collideBindCount == 2 && maxObservedConcurrency == 1 &&
            collideOwned.Count == 2 && collideOwned[0].Releases == 1 && collideOwned[1].Releases == 0 &&
            collidePublished.Count == 1 && ReferenceEquals(collidePublished[0], collideOwned[1]) &&
            ReferenceEquals(finalCollidedCurrent, collideOwned[1]) &&
            !collideOwner.TryUse(collideOwned[0], () => { }) &&
            collideOwner.TryUse(collideOwned[1], () => collidedCurrentAccepted = true) &&
            collidedCurrentAccepted,
            "active async Drain discards superseded candidate and publishes newer RequestSynchronously generation");
        collideOwner.Dispose();
        check(collideOwned.All(ep => ep.Releases == 1),
            "all candidates from RequestSynchronously collision released exactly once");

        // 5. Inline scheduler executes Drain, newer request starts a new worker, then original scheduler throws
        using var inlineDrainCompleted = new ManualResetEventSlim();
        using var inlineThrowResume = new ManualResetEventSlim();
        var inlineNextQueue = new ConcurrentQueue<Action>();
        var inlineEndpoints = new List<Endpoint>();
        var inlinePublished = new List<Endpoint?>();
        int inlineScheduleCalls = 0;
        using var inlineThrowOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            var candidate = new Endpoint();
            lock (inlineEndpoints) inlineEndpoints.Add(candidate);
            return candidate;
        }, work =>
        {
            if (Interlocked.Increment(ref inlineScheduleCalls) == 1)
            {
                work();
                inlineDrainCompleted.Set();
                if (!inlineThrowResume.Wait(TimeSpan.FromSeconds(10))) throw new Exception("barrier timeout");
                throw new InvalidOperationException("inline scheduler threw after Drain completed");
            }
            inlineNextQueue.Enqueue(work);
        }, inlinePublished.Add);

        var inlineRequestTask = Task.Run(() => inlineThrowOwner.Request());
        Action? secondWorkerAfterInline = null;
        try
        {
            check(inlineDrainCompleted.Wait(TimeSpan.FromSeconds(10)), "inline scheduler completes first Drain before throwing");
            inlineThrowOwner.Request();
            check(inlineNextQueue.TryDequeue(out secondWorkerAfterInline) && inlineNextQueue.IsEmpty,
                "newer request after inline Drain completion allocates and queues a new worker");
        }
        finally { inlineThrowResume.Set(); }

        bool inlineSchedulerThrew = false;
        try { inlineRequestTask.GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { inlineSchedulerThrew = true; }
        check(inlineSchedulerThrew, "inline scheduler exception propagates to original caller");

        secondWorkerAfterInline!();
        Endpoint? inlineFinalCurrent = null;
        inlineThrowOwner.UseCurrent(ep => inlineFinalCurrent = ep);
        bool inlineSecondCallbackAccepted = false;
        check(inlineEndpoints.Count == 2 &&
            inlineEndpoints[0].Releases == 1 && inlineEndpoints[1].Releases == 0 &&
            inlinePublished.Count == 2 &&
            ReferenceEquals(inlinePublished[0], inlineEndpoints[0]) &&
            ReferenceEquals(inlinePublished[1], inlineEndpoints[1]) &&
            ReferenceEquals(inlineFinalCurrent, inlineEndpoints[1]) &&
            !inlineThrowOwner.TryUse(inlineEndpoints[0], () => { }) &&
            inlineThrowOwner.TryUse(inlineEndpoints[1], () => inlineSecondCallbackAccepted = true) &&
            inlineSecondCallbackAccepted,
            "throwing inline scheduler cannot invalidate newer worker scheduled after inline Drain completed");
        inlineThrowOwner.Dispose();
        check(inlineEndpoints.All(ep => ep.Releases == 1),
            "all inline-scheduler-throw endpoints released exactly once");

        // 5b. Scheduler throws after async worker has already claimed execution: running worker stays valid
        using var claimedBindEntered = new ManualResetEventSlim();
        using var claimedBindResume = new ManualResetEventSlim();
        var claimedFirst = new Endpoint();
        var claimedSecond = new Endpoint();
        var claimedPublished = new List<Endpoint?>();
        int claimedScheduleCalls = 0;
        int claimedBinds = 0;
        int claimedActive = 0;
        int claimedMaxConcurrency = 0;
        Task? claimedWorkerTask = null;
        using var claimedOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            int now = Interlocked.Increment(ref claimedActive);
            int prevMax;
            while (now > (prevMax = Volatile.Read(ref claimedMaxConcurrency)))
            {
                Interlocked.CompareExchange(ref claimedMaxConcurrency, now, prevMax);
            }
            try
            {
                if (Interlocked.Increment(ref claimedBinds) == 1)
                {
                    claimedBindEntered.Set();
                    if (!claimedBindResume.Wait(TimeSpan.FromSeconds(10))) throw new Exception("barrier timeout");
                    return claimedFirst;
                }
                return claimedSecond;
            }
            finally
            {
                Interlocked.Decrement(ref claimedActive);
            }
        }, work =>
        {
            if (Interlocked.Increment(ref claimedScheduleCalls) == 1)
            {
                claimedWorkerTask = Task.Run(work);
                if (!claimedBindEntered.Wait(TimeSpan.FromSeconds(10))) throw new Exception("barrier timeout");
                throw new InvalidOperationException("scheduler threw after worker claimed execution");
            }
            _ = Task.Run(work);
        }, claimedPublished.Add);

        bool postClaimScheduleThrew = false;
        try
        {
            try { claimedOwner.Request(); }
            catch (InvalidOperationException) { postClaimScheduleThrew = true; }

            // Issue a second Request() while the claimed worker is still blocked in _bind:
            // without the _claimedWorker != token guard, this would re-invoke the scheduler and overlap binds.
            claimedOwner.Request();
            check(postClaimScheduleThrew && Volatile.Read(ref claimedScheduleCalls) == 1 &&
                Volatile.Read(ref claimedMaxConcurrency) == 1,
                "second Request while post-claim worker is blocked coalesces without re-invoking scheduler");
        }
        finally { claimedBindResume.Set(); }

        claimedWorkerTask!.GetAwaiter().GetResult();
        Endpoint? claimedCurrent = null;
        claimedOwner.UseCurrent(ep => claimedCurrent = ep);
        bool claimedSecondAccepted = false;
        check(claimedBinds == 2 && claimedMaxConcurrency == 1 && claimedScheduleCalls == 1 &&
            claimedFirst.Releases == 1 && claimedSecond.Releases == 0 &&
            claimedPublished.Count == 1 && ReferenceEquals(claimedPublished[0], claimedSecond) &&
            ReferenceEquals(claimedCurrent, claimedSecond) &&
            !claimedOwner.TryUse(claimedFirst, () => { }) &&
            claimedOwner.TryUse(claimedSecond, () => claimedSecondAccepted = true) &&
            claimedSecondAccepted,
            "scheduler exception after worker claimed execution keeps worker serialized, discards superseded candidate, and publishes second generation");
        claimedOwner.Dispose();
        check(claimedFirst.Releases == 1 && claimedSecond.Releases == 1,
            "post-claim endpoints released exactly once on disposal");

        // 6. Scheduler enqueues Drain and throws before delegate enters; later request schedules a second worker
        using var validWorkerEntered = new ManualResetEventSlim();
        using var validWorkerResume = new ManualResetEventSlim();
        var orphanQueue = new ConcurrentQueue<Action>();
        var orphanEndpoints = new List<Endpoint>();
        var orphanPublished = new List<Endpoint?>();
        bool throwAfterEnqueue = true;
        int orphanBindCalls = 0;
        int orphanActiveBinds = 0;
        int orphanMaxConcurrency = 0;
        using var orphanOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            int now = Interlocked.Increment(ref orphanActiveBinds);
            int prevMax;
            while (now > (prevMax = Volatile.Read(ref orphanMaxConcurrency)))
            {
                Interlocked.CompareExchange(ref orphanMaxConcurrency, now, prevMax);
            }
            try
            {
                var candidate = new Endpoint();
                lock (orphanEndpoints) orphanEndpoints.Add(candidate);
                if (Interlocked.Increment(ref orphanBindCalls) == 1)
                {
                    validWorkerEntered.Set();
                    if (!validWorkerResume.Wait(TimeSpan.FromSeconds(10))) throw new Exception("barrier timeout");
                }
                return candidate;
            }
            finally
            {
                Interlocked.Decrement(ref orphanActiveBinds);
            }
        }, work =>
        {
            orphanQueue.Enqueue(work);
            if (throwAfterEnqueue) throw new InvalidOperationException("scheduler enqueued then threw");
        }, orphanPublished.Add);

        bool enqueueThenThrew = false;
        try { orphanOwner.Request(); }
        catch (InvalidOperationException) { enqueueThenThrew = true; }
        check(enqueueThenThrew && orphanQueue.Count == 1, "throwing scheduler still left orphaned delegate queued");

        throwAfterEnqueue = false;
        orphanOwner.Request();
        check(orphanQueue.Count == 2, "later request schedules valid replacement worker");

        bool dequeuedOrphan = orphanQueue.TryDequeue(out var orphanedWork);
        bool dequeuedValid = orphanQueue.TryDequeue(out var validWork);
        check(dequeuedOrphan && dequeuedValid,
            "dequeued both orphaned and valid delegates");

        var validTask = Task.Run(validWork!);
        try
        {
            check(validWorkerEntered.Wait(TimeSpan.FromSeconds(10)), "valid worker enters active bind barrier");
            // Running orphaned delegate while valid worker is active (and duplicate valid delegate) must be a no-op
            orphanedWork!();
            validWork!();
        }
        finally { validWorkerResume.Set(); }
        validTask.GetAwaiter().GetResult();

        Endpoint? orphanFinalCurrent = null;
        orphanOwner.UseCurrent(ep => orphanFinalCurrent = ep);
        check(orphanBindCalls == 1 && orphanMaxConcurrency == 1 &&
            orphanEndpoints.Count == 1 && orphanEndpoints[0].Releases == 0 &&
            orphanPublished.Count == 1 && ReferenceEquals(orphanPublished[0], orphanEndpoints[0]) &&
            ReferenceEquals(orphanFinalCurrent, orphanEndpoints[0]),
            "orphaned and duplicate delegates exit without overlapping bind or stale publication");
        orphanOwner.Dispose();
        check(orphanEndpoints[0].Releases == 1, "valid worker endpoint after orphaned enqueue released once");

        // 6b. Orphaned delegate executed BEFORE valid delegate must not cancel or clobber valid worker
        var preOrderQueue = new Queue<Action>();
        bool preOrderThrow = true;
        int preOrderBinds = 0;
        var preOrderEndpoint = new Endpoint();
        var preOrderPublished = new List<Endpoint?>();
        using var preOrderOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            preOrderBinds++;
            return preOrderEndpoint;
        }, work =>
        {
            preOrderQueue.Enqueue(work);
            if (preOrderThrow) throw new InvalidOperationException("enqueued then threw");
        }, preOrderPublished.Add);

        try { preOrderOwner.Request(); } catch (InvalidOperationException) { }
        preOrderThrow = false;
        preOrderOwner.Request();
        var preOrphan = preOrderQueue.Dequeue();
        var preValid = preOrderQueue.Dequeue();
        preOrphan();
        check(preOrderBinds == 0 && preOrderPublished.Count == 0,
            "orphaned delegate running before valid delegate exits without binding");
        preValid();
        check(preOrderBinds == 1 && preOrderPublished.Count == 1 && ReferenceEquals(preOrderPublished[0], preOrderEndpoint) &&
            preOrderEndpoint.Releases == 0,
            "valid delegate still executes and publishes after orphaned delegate ran first");
        preOrderOwner.Dispose();
        check(preOrderEndpoint.Releases == 1, "pre-order valid endpoint released once on disposal");

        // 7. Disposal during faulting bind with a pending newer request schedules no recovery bind
        using var disposeFaultEntered = new ManualResetEventSlim();
        using var disposeFaultResume = new ManualResetEventSlim();
        var disposeFaultQueue = new ConcurrentQueue<Action>();
        var beforeDisposeFault = new Endpoint();
        var disposeFaultPublished = new List<Endpoint?>();
        int disposeFaultBinds = 0;
        using var disposeFaultOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            int attempt = Interlocked.Increment(ref disposeFaultBinds);
            if (attempt == 1) return beforeDisposeFault;
            disposeFaultEntered.Set();
            if (!disposeFaultResume.Wait(TimeSpan.FromSeconds(10))) throw new Exception("barrier timeout");
            throw new InvalidOperationException("faulting bind during disposal with pending request");
        }, disposeFaultQueue.Enqueue, disposeFaultPublished.Add);

        disposeFaultOwner.Request();
        check(disposeFaultQueue.TryDequeue(out var firstDisposeFaultWork), "initial bind queued before dispose-fault test");
        firstDisposeFaultWork!();
        check(disposeFaultPublished.Count == 1 && ReferenceEquals(disposeFaultPublished[0], beforeDisposeFault) &&
            beforeDisposeFault.Releases == 0,
            "initial endpoint published before dispose-during-fault test");

        disposeFaultOwner.Request();
        check(disposeFaultQueue.TryDequeue(out var secondDisposeFaultWork), "second bind queued for dispose-fault test");
        var disposeFaultTask = Task.Run(secondDisposeFaultWork!);
        try
        {
            check(disposeFaultEntered.Wait(TimeSpan.FromSeconds(10)), "faulting bind reaches barrier before disposal");
            disposeFaultOwner.Request();
            check(disposeFaultQueue.IsEmpty, "newer request coalesces onto active worker before disposal");
            disposeFaultOwner.Dispose();
        }
        finally { disposeFaultResume.Set(); }

        bool disposeFaultThrew = false;
        try { disposeFaultTask.GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { disposeFaultThrew = true; }

        bool usedAfterDisposeFault = false;
        disposeFaultOwner.UseCurrent(_ => usedAfterDisposeFault = true);
        disposeFaultOwner.Dispose();
        check(disposeFaultThrew && disposeFaultBinds == 2 && disposeFaultQueue.IsEmpty &&
            disposeFaultPublished.Count == 1 && beforeDisposeFault.Releases == 1 &&
            !usedAfterDisposeFault && !disposeFaultOwner.TryUse(beforeDisposeFault, () => { }),
            "disposal during faulting bind with pending request schedules no recovery bind and releases owned endpoint once");

        // 8. Handoff scheduler failure: bind throws with pending newer request and finally-handoff scheduler also throws
        using var handoffFaultEntered = new ManualResetEventSlim();
        using var handoffFaultResume = new ManualResetEventSlim();
        var handoffQueue = new ConcurrentQueue<Action>();
        var handoffInitial = new Endpoint();
        var handoffRecovered = new Endpoint();
        var handoffPublished = new List<Endpoint?>();
        int handoffScheduleCalls = 0;
        int handoffBinds = 0;
        using var handoffOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            int attempt = Interlocked.Increment(ref handoffBinds);
            if (attempt == 1) return handoffInitial;
            if (attempt == 2)
            {
                handoffFaultEntered.Set();
                if (!handoffFaultResume.Wait(TimeSpan.FromSeconds(10))) throw new Exception("barrier timeout");
                throw new InvalidOperationException("bind fault before handoff schedule failure");
            }
            return handoffRecovered;
        }, work =>
        {
            int call = Interlocked.Increment(ref handoffScheduleCalls);
            if (call == 3) throw new InvalidOperationException("handoff scheduler rejected replacement worker");
            handoffQueue.Enqueue(work);
        }, handoffPublished.Add);

        handoffOwner.Request();
        check(handoffQueue.TryDequeue(out var handoffFirstWork), "initial bind queued before handoff scheduler fault");
        handoffFirstWork!();
        check(handoffPublished.Count == 1 && ReferenceEquals(handoffPublished[0], handoffInitial) &&
            handoffInitial.Releases == 0,
            "initial endpoint published before handoff scheduler fault");

        handoffOwner.Request();
        check(handoffQueue.TryDequeue(out var handoffSecondWork), "faulting bind queued before handoff scheduler fault");
        var handoffFaultTask = Task.Run(handoffSecondWork!);
        try
        {
            check(handoffFaultEntered.Wait(TimeSpan.FromSeconds(10)), "faulting bind reaches barrier before handoff schedule failure");
            handoffOwner.Request();
            check(handoffQueue.IsEmpty && Volatile.Read(ref handoffScheduleCalls) == 2,
                "newer request coalesces onto active faulting bind before handoff");
        }
        finally { handoffFaultResume.Set(); }

        string? handoffExceptionMessage = null;
        try { handoffFaultTask.GetAwaiter().GetResult(); }
        catch (InvalidOperationException ex) { handoffExceptionMessage = ex.Message; }
        check(handoffExceptionMessage == "handoff scheduler rejected replacement worker" &&
            Volatile.Read(ref handoffScheduleCalls) == 3 &&
            handoffQueue.IsEmpty && handoffInitial.Releases == 1,
            "handoff scheduler exception propagates and clears active worker gate without leaking retired endpoint");

        handoffOwner.Request();
        bool handoffRecoveryQueued = handoffQueue.TryDequeue(out var handoffRecoveryWork);
        check(Volatile.Read(ref handoffScheduleCalls) == 4 &&
            handoffRecoveryQueued && handoffQueue.IsEmpty,
            "owner recovers after finally-handoff scheduler failure and schedules later request");
        handoffRecoveryWork!();
        Endpoint? handoffCurrent = null;
        handoffOwner.UseCurrent(ep => handoffCurrent = ep);
        bool handoffRecoveredAccepted = false;
        check(handoffBinds == 3 &&
            handoffPublished.Count == 2 && ReferenceEquals(handoffPublished[1], handoffRecovered) &&
            ReferenceEquals(handoffCurrent, handoffRecovered) &&
            !handoffOwner.TryUse(handoffInitial, () => { }) &&
            handoffOwner.TryUse(handoffRecovered, () => handoffRecoveredAccepted = true) &&
            handoffRecoveredAccepted && handoffRecovered.Releases == 0,
            "later request after handoff scheduler failure binds and publishes cleanly");
        handoffOwner.Dispose();
        check(handoffInitial.Releases == 1 && handoffRecovered.Releases == 1,
            "handoff scheduler failure endpoints released exactly once on disposal");

        // 9a. Inline scheduler + faulting bind without pending request
        int inlineNoPendingBinds = 0;
        int inlineNoPendingSchedules = 0;
        var inlineNoPendingRecovered = new Endpoint();
        var inlineNoPendingPublished = new List<Endpoint?>();
        using var inlineNoPendingOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            if (++inlineNoPendingBinds == 1) throw new InvalidOperationException("inline faulting bind without pending request");
            return inlineNoPendingRecovered;
        }, work =>
        {
            inlineNoPendingSchedules++;
            work();
        }, inlineNoPendingPublished.Add);

        bool inlineNoPendingThrew = false;
        try { inlineNoPendingOwner.Request(); }
        catch (InvalidOperationException) { inlineNoPendingThrew = true; }
        check(inlineNoPendingThrew && inlineNoPendingBinds == 1 && inlineNoPendingSchedules == 1 &&
            inlineNoPendingPublished.Count == 0,
            "inline scheduler faulting bind without pending request propagates once without retrying");

        inlineNoPendingOwner.Request();
        Endpoint? inlineNoPendingCurrent = null;
        inlineNoPendingOwner.UseCurrent(ep => inlineNoPendingCurrent = ep);
        bool inlineNoPendingAccepted = false;
        check(inlineNoPendingBinds == 2 && inlineNoPendingSchedules == 2 &&
            inlineNoPendingPublished.Count == 1 && ReferenceEquals(inlineNoPendingPublished[0], inlineNoPendingRecovered) &&
            ReferenceEquals(inlineNoPendingCurrent, inlineNoPendingRecovered) &&
            inlineNoPendingOwner.TryUse(inlineNoPendingRecovered, () => inlineNoPendingAccepted = true) &&
            inlineNoPendingAccepted && inlineNoPendingRecovered.Releases == 0,
            "subsequent inline request succeeds after inline faulting bind without pending request");
        inlineNoPendingOwner.Dispose();
        check(inlineNoPendingRecovered.Releases == 1,
            "inline faulting bind without pending request releases recovered endpoint once");

        // 9b. Inline scheduler + faulting bind with newer request arriving during failing bind
        using var inlinePendingEntered = new ManualResetEventSlim();
        using var inlinePendingResume = new ManualResetEventSlim();
        int inlinePendingBinds = 0;
        int inlinePendingSchedules = 0;
        var inlinePendingRecovered = new Endpoint();
        var inlinePendingFollowUp = new Endpoint();
        var inlinePendingPublished = new List<Endpoint?>();
        using var inlinePendingOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            int attempt = Interlocked.Increment(ref inlinePendingBinds);
            if (attempt == 1)
            {
                inlinePendingEntered.Set();
                if (!inlinePendingResume.Wait(TimeSpan.FromSeconds(10))) throw new Exception("barrier timeout");
                throw new InvalidOperationException("inline faulting bind with pending request");
            }
            return attempt == 2 ? inlinePendingRecovered : inlinePendingFollowUp;
        }, work =>
        {
            Interlocked.Increment(ref inlinePendingSchedules);
            work();
        }, inlinePendingPublished.Add);

        var inlinePendingTask = Task.Run(() => inlinePendingOwner.Request());
        try
        {
            check(inlinePendingEntered.Wait(TimeSpan.FromSeconds(10)), "inline faulting bind reaches controlled barrier");
            inlinePendingOwner.Request();
            check(Volatile.Read(ref inlinePendingSchedules) == 1,
                "newer request during blocked inline faulting bind coalesces without extra schedule");
        }
        finally { inlinePendingResume.Set(); }

        bool inlinePendingThrew = false;
        try { inlinePendingTask.GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { inlinePendingThrew = true; }
        Endpoint? inlinePendingCurrent = null;
        inlinePendingOwner.UseCurrent(ep => inlinePendingCurrent = ep);
        bool inlinePendingAccepted = false;
        check(inlinePendingThrew && inlinePendingBinds == 2 && inlinePendingSchedules == 2 &&
            inlinePendingPublished.Count == 1 && ReferenceEquals(inlinePendingPublished[0], inlinePendingRecovered) &&
            ReferenceEquals(inlinePendingCurrent, inlinePendingRecovered) &&
            inlinePendingOwner.TryUse(inlinePendingRecovered, () => inlinePendingAccepted = true) &&
            inlinePendingAccepted && inlinePendingRecovered.Releases == 0,
            "inline faulting bind hands off pending newer request inline and preserves published state after unwinding");

        inlinePendingOwner.Request();
        Endpoint? inlinePendingAfterCurrent = null;
        inlinePendingOwner.UseCurrent(ep => inlinePendingAfterCurrent = ep);
        check(inlinePendingBinds == 3 && inlinePendingSchedules == 3 &&
            inlinePendingRecovered.Releases == 1 && inlinePendingFollowUp.Releases == 0 &&
            ReferenceEquals(inlinePendingAfterCurrent, inlinePendingFollowUp),
            "subsequent request after inline faulting handoff binds cleanly without stuck worker gate");
        inlinePendingOwner.Dispose();
        check(inlinePendingRecovered.Releases == 1 && inlinePendingFollowUp.Releases == 1,
            "inline faulting handoff endpoints released exactly once on disposal");

        // 10. Idle orphan: orphaned delegate invoked after enqueue-then-throw and before any newer request
        var idleOrphanQueue = new Queue<Action>();
        bool idleOrphanThrow = true;
        int idleOrphanBinds = 0;
        var idleOrphanEndpoint = new Endpoint();
        var idleOrphanPublished = new List<Endpoint?>();
        using var idleOrphanOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            idleOrphanBinds++;
            return idleOrphanEndpoint;
        }, work =>
        {
            idleOrphanQueue.Enqueue(work);
            if (idleOrphanThrow) throw new InvalidOperationException("enqueued idle orphan then threw");
        }, idleOrphanPublished.Add);

        bool idleOrphanThrew = false;
        try { idleOrphanOwner.Request(); }
        catch (InvalidOperationException) { idleOrphanThrew = true; }
        check(idleOrphanThrew && idleOrphanQueue.Count == 1, "idle orphan scenario enqueues orphaned delegate then throws");

        // Run orphaned delegate while owner is idle (_activeWorker == 0), before any newer Request().
        idleOrphanQueue.Dequeue()();
        check(idleOrphanBinds == 0 && idleOrphanPublished.Count == 0,
            "orphaned delegate invoked while owner is idle performs zero binds");

        idleOrphanThrow = false;
        idleOrphanOwner.Request();
        check(idleOrphanQueue.Count == 1, "subsequent request after idle orphan schedules one valid worker");
        idleOrphanQueue.Dequeue()();
        check(idleOrphanBinds == 1 && idleOrphanPublished.Count == 1 &&
            ReferenceEquals(idleOrphanPublished[0], idleOrphanEndpoint) && idleOrphanEndpoint.Releases == 0,
            "subsequent valid worker binds and publishes cleanly after idle orphan exited");
        idleOrphanOwner.Dispose();
        check(idleOrphanEndpoint.Releases == 1, "idle orphan recovery endpoint released once on disposal");

        // 11. Post-completion duplicate: invoking a duplicate delegate after its valid worker completed
        var postDupQueue = new Queue<Action>();
        int postDupBinds = 0;
        var postDupEndpoint = new Endpoint();
        var postDupPublished = new List<Endpoint?>();
        using var postDupOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            postDupBinds++;
            return postDupEndpoint;
        }, postDupQueue.Enqueue, postDupPublished.Add);

        postDupOwner.Request();
        var postDupWork = postDupQueue.Dequeue();
        postDupWork();
        check(postDupBinds == 1 && postDupPublished.Count == 1 &&
            ReferenceEquals(postDupPublished[0], postDupEndpoint) && postDupEndpoint.Releases == 0,
            "valid worker completes and publishes before post-completion duplicate invocation");

        postDupWork();
        Endpoint? postDupCurrent = null;
        postDupOwner.UseCurrent(ep => postDupCurrent = ep);
        bool postDupAccepted = false;
        check(postDupBinds == 1 && postDupPublished.Count == 1 &&
            ReferenceEquals(postDupCurrent, postDupEndpoint) &&
            postDupOwner.TryUse(postDupEndpoint, () => postDupAccepted = true) &&
            postDupAccepted && postDupEndpoint.Releases == 0,
            "post-completion duplicate delegate performs zero additional binds and preserves current endpoint");
        postDupOwner.Dispose();
        check(postDupEndpoint.Releases == 1, "post-completion duplicate endpoint released once on disposal");

        // 12. Synchronous request vs pending (unclaimed) async worker
        var pendingSyncQueue = new Queue<Action>();
        var pendingSyncEndpoints = new List<Endpoint>();
        var pendingSyncPublished = new List<Endpoint?>();
        int pendingSyncBinds = 0;
        int pendingSyncActive = 0;
        int pendingSyncMaxConcurrency = 0;
        int requestedGenerationMarker = 1;
        int boundGenerationMarker = 0;
        using var pendingSyncOwner = new AudioEndpointOwner<Endpoint>(() =>
        {
            int now = Interlocked.Increment(ref pendingSyncActive);
            int prevMax;
            while (now > (prevMax = Volatile.Read(ref pendingSyncMaxConcurrency)))
            {
                Interlocked.CompareExchange(ref pendingSyncMaxConcurrency, now, prevMax);
            }
            try
            {
                Interlocked.Increment(ref pendingSyncBinds);
                boundGenerationMarker = Volatile.Read(ref requestedGenerationMarker);
                var candidate = new Endpoint();
                pendingSyncEndpoints.Add(candidate);
                return candidate;
            }
            finally
            {
                Interlocked.Decrement(ref pendingSyncActive);
            }
        }, pendingSyncQueue.Enqueue, pendingSyncPublished.Add);

        pendingSyncOwner.Request();
        check(pendingSyncQueue.Count == 1 && pendingSyncBinds == 0,
            "async worker is queued without executing before RequestSynchronously");

        Volatile.Write(ref requestedGenerationMarker, 2);
        pendingSyncOwner.RequestSynchronously();
        check(pendingSyncBinds == 0 && pendingSyncQueue.Count == 1 && pendingSyncPublished.Count == 0,
            "RequestSynchronously coalesces onto pending unclaimed async worker without inline bind or extra worker");

        pendingSyncQueue.Dequeue()();
        Endpoint? pendingSyncCurrent = null;
        pendingSyncOwner.UseCurrent(ep => pendingSyncCurrent = ep);
        bool pendingSyncAccepted = false;
        check(pendingSyncBinds == 1 && pendingSyncMaxConcurrency == 1 && boundGenerationMarker == 2 &&
            pendingSyncEndpoints.Count == 1 && pendingSyncEndpoints[0].Releases == 0 &&
            pendingSyncPublished.Count == 1 && ReferenceEquals(pendingSyncPublished[0], pendingSyncEndpoints[0]) &&
            ReferenceEquals(pendingSyncCurrent, pendingSyncEndpoints[0]) &&
            pendingSyncOwner.TryUse(pendingSyncEndpoints[0], () => pendingSyncAccepted = true) &&
            pendingSyncAccepted,
            "queued async worker binds newest RequestSynchronously generation with zero overlap");
        pendingSyncOwner.Dispose();
        check(pendingSyncEndpoints[0].Releases == 1,
            "pending-worker synchronous collision endpoint released once on disposal");
    }

    private sealed class Endpoint : IDisposable
    {
        internal int Releases;
        public void Dispose()
        {
            if (++Releases != 1) throw new Exception("double release");
        }
    }
}
