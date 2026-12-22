using System.Collections.Concurrent;
using System.ComponentModel;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

internal static class SystemActivityChecks
{
    private const ulong OneGiB = 1024UL * 1024UL * 1024UL;

    internal static async Task RunAsync(Action<bool, string> check)
    {
        // 1. CPU delta edge cases
        check(SystemActivityCalculator.ComputeCpuPercent(100, 200, 50, 100, 200, 50) is null,
            "CPU calculator returns null when total delta is zero");
        check(SystemActivityCalculator.ComputeCpuPercent(200, 300, 100, 199, 350, 120) is null
            && SystemActivityCalculator.ComputeCpuPercent(200, 300, 100, 210, 299, 120) is null
            && SystemActivityCalculator.ComputeCpuPercent(200, 300, 100, 210, 350, 99) is null,
            "CPU calculator returns null on counter regression");
        check(SystemActivityCalculator.ComputeCpuPercent(1000, 1500, 500, 2000, 2500, 500) == 0.0,
            "CPU calculator reports 0% when all elapsed kernel ticks are idle");
        check(SystemActivityCalculator.ComputeCpuPercent(1000, 1500, 500, 1000, 2000, 1000) == 100.0,
            "CPU calculator reports 100% when zero idle ticks elapse");
        double? quarterCpu = SystemActivityCalculator.ComputeCpuPercent(1000, 2000, 500, 1750, 2850, 650);
        check(quarterCpu is double cpu25 && Math.Abs(cpu25 - 25.0) < 0.001,
            "CPU calculator computes exact busy percentage with inclusive kernel idle time");
        check(SystemActivityCalculator.ComputeCpuPercent(1000, 2000, 500, 2100, 3000, 550) == 0.0,
            "CPU calculator clamps multicore idle overshoot cleanly to 0%");

        // 2. Network throughput delta edge cases
        check(SystemActivityCalculator.ComputeTransferRates(100, 100, 500, 500, 0.0) == (null, null)
            && SystemActivityCalculator.ComputeTransferRates(100, 100, 500, 500, -1.0) == (null, null)
            && SystemActivityCalculator.ComputeTransferRates(100, 100, 500, 500, double.NaN) == (null, null),
            "Network calculator rejects non-positive or NaN elapsed intervals");

        var (rxReset, txValid) = SystemActivityCalculator.ComputeTransferRates(5000, 1000, 1200, 3000, 2.0);
        check(rxReset is null && txValid is double txRate && Math.Abs(txRate - 1000.0) < 0.001,
            "Network calculator returns null on RX counter wrap/reset without emitting negative spike");

        var (rxValid, txReset) = SystemActivityCalculator.ComputeTransferRates(1000, 8000, 5000, 100, 2.0);
        check(rxValid is double rxRate && Math.Abs(rxRate - 2000.0) < 0.001 && txReset is null,
            "Network calculator returns null on TX counter wrap/reset without emitting negative spike");

        // 3. Formatters (B/s, KB/s, MB/s, GB/s, RAM GB)
        check(SystemActivityCalculator.FormatThroughput(null) == "Unavailable"
            && SystemActivityCalculator.FormatThroughput(-5.0) == "Unavailable"
            && SystemActivityCalculator.FormatThroughput(double.NaN) == "Unavailable",
            "FormatThroughput renders Unavailable for missing or invalid rates");
        check(SystemActivityCalculator.FormatThroughput(0.0) == "0 B/s"
            && SystemActivityCalculator.FormatThroughput(512.0) == "512 B/s"
            && SystemActivityCalculator.FormatThroughput(240.0 * 1024.0) == "240 KB/s"
            && SystemActivityCalculator.FormatThroughput(1.2 * 1024.0 * 1024.0) == "1.2 MB/s"
            && SystemActivityCalculator.FormatThroughput(1.5 * 1024.0 * 1024.0 * 1024.0) == "1.5 GB/s",
            "FormatThroughput scales cleanly across B/s, KB/s, MB/s, and GB/s");
        ulong usedRam = (ulong)Math.Round(19.8 * OneGiB);
        ulong totalRam = 32UL * OneGiB;
        check(SystemActivityCalculator.FormatBytesGigabytes(totalRam) == "32.0 GB"
            && SystemActivityCalculator.FormatMemoryDetail(usedRam, totalRam) == "19.8 / 32.0 GB"
            && SystemActivityCalculator.FormatMemoryDetail(null, totalRam) == string.Empty
            && SystemActivityCalculator.FormatMemoryDetail(usedRam, 0UL) == string.Empty,
            "Memory formatters output clean used / total GB details");

        // 4. Deterministic SystemActivityService + SystemActivityViewModel lifecycle (zero wall-clock sleeps)
        DateTimeOffset t0 = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        var fakeSource = new FakeSystemActivitySource();
        fakeSource.Samples.Enqueue(new SystemActivitySample(
            TimestampUtc: t0,
            HasCpuTimes: true,
            IdleTicks: 10_000,
            KernelTicks: 15_000,
            UserTicks: 5_000,
            HasMemory: true,
            MemoryLoadPercent: 62,
            TotalPhysicalBytes: totalRam,
            UsedPhysicalBytes: usedRam,
            HasNetworkCounters: true,
            ReceivedBytes: 1_000_000,
            SentBytes: 500_000,
            ActiveInterfaceCount: 1,
            GpuUtilizationPercent: null));
        fakeSource.Samples.Enqueue(new SystemActivitySample(
            TimestampUtc: t0.AddMilliseconds(250),
            HasCpuTimes: true,
            IdleTicks: 10_860,
            KernelTicks: 15_900,
            UserTicks: 5_100, // totalDelta=1000, idleDelta=860 -> busy=140 -> 14%
            HasMemory: true,
            MemoryLoadPercent: 62,
            TotalPhysicalBytes: totalRam,
            UsedPhysicalBytes: usedRam,
            HasNetworkCounters: true,
            ReceivedBytes: 1_000_000 + (ulong)Math.Round(1.2 * 1024 * 1024 * 0.25), // 1.2 MB/s over 0.25s
            SentBytes: 500_000 + (ulong)Math.Round(240.0 * 1024 * 0.25),            // 240 KB/s over 0.25s
            ActiveInterfaceCount: 1,
            GpuUtilizationPercent: 8.2));
        fakeSource.Samples.Enqueue(new SystemActivitySample(
            TimestampUtc: t0.AddMilliseconds(1250),
            HasCpuTimes: true,
            IdleTicks: 19_000,
            KernelTicks: 24_500,
            UserTicks: 6_500,
            HasMemory: true,
            MemoryLoadPercent: 64,
            TotalPhysicalBytes: totalRam,
            UsedPhysicalBytes: (ulong)Math.Round(20.5 * OneGiB),
            HasNetworkCounters: false,
            ReceivedBytes: 0,
            SentBytes: 0,
            ActiveInterfaceCount: 0,
            GpuUtilizationPercent: null)); // Missing GPU & disconnected network

        var delayGate = new DeterministicDelayHarness();
        var propertyNotifications = new ConcurrentQueue<string?>();
        using (var service = new SystemActivityService(fakeSource, delayGate.WaitAsync))
        using (var vm = new SystemActivityViewModel(service, action => action()))
        {
            ((INotifyPropertyChanged)vm).PropertyChanged += (_, args) => propertyNotifications.Enqueue(args.PropertyName);

            check(fakeSource.BeginCount == 0 && fakeSource.ReadCount == 0 && !service.IsActive
                && vm.CpuText == "Unavailable" && vm.MemoryText == "Unavailable"
                && vm.DownloadText == "\u2193 Unavailable" && vm.UploadText == "\u2191 Unavailable"
                && vm.GpuText == "Unavailable",
                "inactive SystemActivityService holds zero sessions, takes zero samples, and shows Unavailable");

            // Activate Control Center: baseline sample #0 runs immediately, then awaits 250ms initial delta
            vm.SetActive(true);
            var firstWait = await delayGate.ExpectNextWaitAsync();
            check(firstWait.Delay == TimeSpan.FromMilliseconds(250)
                && fakeSource.BeginCount == 1 && fakeSource.ReadCount == 1 && fakeSource.EndCount == 0,
                "SetActive(true) opens session, takes baseline sample #0, and schedules 250ms fast first delta");
            check(vm.MemoryText == "62%" && vm.MemoryDetailText == "19.8 / 32.0 GB" && vm.HasMemoryDetail
                && vm.CpuText == "..." && vm.DownloadText == "\u2193 ..." && vm.UploadText == "\u2191 ..." && vm.GpuText == "...",
                "baseline sample #0 populates RAM immediately while delta metrics show '...' measuring state");

            // Complete 250ms delta -> sample #1 -> schedules 1000ms steady interval
            firstWait.Release();
            var secondWait = await delayGate.ExpectNextWaitAsync();
            check(secondWait.Delay == TimeSpan.FromMilliseconds(1000) && fakeSource.ReadCount == 2,
                "after 250ms initial delta, SystemActivityService transitions to 1000ms steady cadence");
            check(vm.CpuText == "14%" && vm.MemoryText == "62%"
                && vm.DownloadText == "\u2193 1.2 MB/s" && vm.UploadText == "\u2191 240 KB/s"
                && vm.GpuText == "8%"
                && vm.AccessibleSummary.Contains("CPU 14%") && vm.AccessibleSummary.Contains("19.8 / 32.0 GB")
                && vm.AccessibleSummary.Contains("GPU 8%"),
                "first delta sample projects real CPU, RAM, Download, Upload, and GPU values");

            // Complete 1000ms steady tick -> sample #2 with missing GPU & unavailable network
            secondWait.Release();
            var thirdWait = await delayGate.ExpectNextWaitAsync();
            check(fakeSource.ReadCount == 3
                && vm.GpuText == "Unavailable"
                && vm.DownloadText == "\u2193 Unavailable" && vm.UploadText == "\u2191 Unavailable",
                "missing GPU and unavailable network counters degrade honestly to Unavailable rather than 0%");

            // Collapse Control Center -> cancels timer & closes PDH session immediately
            vm.SetActive(false);
            check(!service.IsActive && fakeSource.EndCount == 1 && fakeSource.ReadCount == 3,
                "SetActive(false) cancels pending delay and calls EndSession deterministically with zero extra reads");

            // Re-activate -> starts fresh session #2
            fakeSource.Samples.Enqueue(new SystemActivitySample(
                TimestampUtc: t0.AddSeconds(5),
                HasCpuTimes: true,
                IdleTicks: 30_000,
                KernelTicks: 40_000,
                UserTicks: 10_000,
                HasMemory: true,
                MemoryLoadPercent: 50,
                TotalPhysicalBytes: totalRam,
                UsedPhysicalBytes: 16UL * OneGiB,
                HasNetworkCounters: true,
                ReceivedBytes: 2_000_000,
                SentBytes: 1_000_000,
                ActiveInterfaceCount: 2,
                GpuUtilizationPercent: null));
            vm.SetActive(true);
            var reopenWait = await delayGate.ExpectNextWaitAsync();
            check(reopenWait.Delay == TimeSpan.FromMilliseconds(250)
                && fakeSource.BeginCount == 2 && fakeSource.ReadCount == 4 && vm.MemoryText == "50%",
                "re-opening Control Center starts a fresh baseline session cleanly");
        }

        // 5. GPU max-engine aggregation & CPU utility preference / fallback
        check(SystemActivityCalculator.AggregateGpuUtilization(Array.Empty<(string, double)>()) is null
            && SystemActivityCalculator.AggregateGpuUtilization(new[]
            {
                ("pid_1_luid_0x0_0x1_phys_0_eng_0_engtype_3D", double.NaN),
                ("pid_2_luid_0x0_0x1_phys_0_eng_0_engtype_3D", -5.0),
                ("pid_3_luid_0x0_0x1_phys_0_eng_0_engtype_3D", double.PositiveInfinity)
            }) is null,
            "AggregateGpuUtilization returns null for empty or invalid GPU engine samples");

        double? maxEngineGpu = SystemActivityCalculator.AggregateGpuUtilization(new[]
        {
            ("pid_100_luid_0x00000000_0x0000ABCD_phys_0_eng_0_engtype_3D", 25.0),
            ("pid_200_luid_0x00000000_0x0000ABCD_phys_0_eng_0_engtype_3D", 15.0),
            ("pid_300_luid_0x00000000_0x0000ABCD_phys_0_eng_1_engtype_Copy", 15.0)
        });
        check(maxEngineGpu is double gpu40 && Math.Abs(gpu40 - 40.0) < 0.001,
            "AggregateGpuUtilization sums per engine bucket and takes max across engines (40% not 55%)");

        double? clampedGpu = SystemActivityCalculator.AggregateGpuUtilization(new[]
        {
            ("engtype_3D", 70.0),
            ("engtype_3D", 50.0)
        });
        check(clampedGpu == 100.0,
            "AggregateGpuUtilization clamps summed engine utilization to 100%");

        double? unparsedGpu = SystemActivityCalculator.AggregateGpuUtilization(new[]
        {
            ("custom-a", 12.0),
            ("custom-a", 8.0),
            ("custom-b", 19.0)
        });
        check(unparsedGpu is double gpu20 && Math.Abs(gpu20 - 20.0) < 0.001,
            "AggregateGpuUtilization falls back to full instance name when unparsed");

        var prevSample = new SystemActivitySample(
            t0, true, 1000, 2000, 500, true, 50, totalRam, 16UL * OneGiB, false, 0, 0, 0, null);
        var currWithUtility = new SystemActivitySample(
            t0.AddSeconds(1), true, 1750, 2850, 650, true, 50, totalRam, 16UL * OneGiB, false, 0, 0, 0, 12.0, CpuUtilityPercent: 48.5);
        var snapshotWithUtility = SystemActivityCalculator.BuildSnapshot(prevSample, currWithUtility);
        check(snapshotWithUtility.CpuPercent is double cpuUtil && Math.Abs(cpuUtil - 48.5) < 0.001,
            "BuildSnapshot prefers CpuUtilityPercent over GetSystemTimes delta when available");

        var currUtilityClamped = currWithUtility with { CpuUtilityPercent = 132.0 };
        check(SystemActivityCalculator.BuildSnapshot(prevSample, currUtilityClamped).CpuPercent == 100.0,
            "BuildSnapshot clamps CpuUtilityPercent above 100% to 100%");

        var currFallbackCpu = currWithUtility with { CpuUtilityPercent = null };
        var snapshotFallback = SystemActivityCalculator.BuildSnapshot(prevSample, currFallbackCpu);
        check(snapshotFallback.CpuPercent is double fallbackCpu && Math.Abs(fallbackCpu - 25.0) < 0.001,
            "BuildSnapshot falls back to GetSystemTimes delta when CpuUtilityPercent is null");

        var currInvalidUtility = currWithUtility with { CpuUtilityPercent = double.NaN };
        var snapshotInvalidFallback = SystemActivityCalculator.BuildSnapshot(prevSample, currInvalidUtility);
        check(snapshotInvalidFallback.CpuPercent is double invalidFallbackCpu && Math.Abs(invalidFallbackCpu - 25.0) < 0.001,
            "BuildSnapshot falls back to GetSystemTimes delta when CpuUtilityPercent is NaN");

        // Verify disposal closed active session #2 and disposed adapter
        check(fakeSource.EndCount == 2 && fakeSource.DisposedCount == 1,
            "disposing SystemActivityViewModel closes active session and disposes underlying adapter once");
    }

    private sealed class FakeSystemActivitySource : ISystemActivityService
    {
        public ConcurrentQueue<SystemActivitySample> Samples { get; } = new();
        public int BeginCount => Volatile.Read(ref _beginCount);
        public int EndCount => Volatile.Read(ref _endCount);
        public int ReadCount => Volatile.Read(ref _readCount);
        public int DisposedCount => Volatile.Read(ref _disposedCount);

        private int _beginCount;
        private int _endCount;
        private int _readCount;
        private int _disposedCount;
        private SystemActivitySample _lastSample;

        public void BeginSession() => Interlocked.Increment(ref _beginCount);
        public void EndSession() => Interlocked.Increment(ref _endCount);

        public SystemActivitySample ReadSample()
        {
            Interlocked.Increment(ref _readCount);
            if (Samples.TryDequeue(out SystemActivitySample next))
                _lastSample = next;
            return _lastSample;
        }

        public void Dispose() => Interlocked.Increment(ref _disposedCount);
    }

    private sealed class DeterministicDelayHarness
    {
        private readonly SemaphoreSlim _arrived = new(0);
        private readonly ConcurrentQueue<PendingWait> _queue = new();

        public Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (cancellationToken.CanBeCanceled)
            {
                cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            }
            _queue.Enqueue(new PendingWait(delay, tcs));
            _arrived.Release();
            return tcs.Task;
        }

        public async Task<PendingWait> ExpectNextWaitAsync()
        {
            if (!await _arrived.WaitAsync(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("Timed out waiting for SystemActivityService to schedule next sample.");
            if (!_queue.TryDequeue(out PendingWait? wait))
                throw new InvalidOperationException("Expected queued delay request.");
            return wait;
        }
    }

    private sealed record PendingWait(TimeSpan Delay, TaskCompletionSource Completion)
    {
        public void Release() => Completion.TrySetResult();
    }
}
