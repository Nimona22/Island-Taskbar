using System;

namespace IslandTaskbar.Models
{
    internal readonly record struct SystemActivitySample(
        DateTimeOffset TimestampUtc,
        bool HasCpuTimes,
        ulong IdleTicks,
        ulong KernelTicks,
        ulong UserTicks,
        bool HasMemory,
        uint MemoryLoadPercent,
        ulong TotalPhysicalBytes,
        ulong UsedPhysicalBytes,
        bool HasNetworkCounters,
        ulong ReceivedBytes,
        ulong SentBytes,
        int ActiveInterfaceCount,
        double? GpuUtilizationPercent,
        double? CpuUtilityPercent = null);

    internal sealed record SystemActivitySnapshot(
        double? CpuPercent,
        double? MemoryPercent,
        ulong? MemoryUsedBytes,
        ulong? MemoryTotalBytes,
        double? DownloadBytesPerSecond,
        double? UploadBytesPerSecond,
        bool NetworkCountersAvailable,
        int ActiveInterfaceCount,
        double? GpuPercent,
        bool IsMeasuringDelta)
    {
        internal static readonly SystemActivitySnapshot Unavailable = new(
            null,
            null,
            null,
            null,
            null,
            null,
            false,
            0,
            null,
            false);
    }
}
