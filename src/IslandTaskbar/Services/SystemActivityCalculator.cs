using System;
using System.Collections.Generic;
using System.Globalization;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services
{
    /// <summary>Pure deterministic telemetry delta calculations and human-readable formatters (US-025 / D-021).</summary>
    internal static class SystemActivityCalculator
    {
        private const double OneKiB = 1024.0;
        private const double OneMiB = OneKiB * 1024.0;
        private const double OneGiB = OneMiB * 1024.0;

        internal static double? ComputeCpuPercent(
            ulong prevIdle,
            ulong prevKernel,
            ulong prevUser,
            ulong currIdle,
            ulong currKernel,
            ulong currUser)
        {
            if (currIdle < prevIdle || currKernel < prevKernel || currUser < prevUser)
                return null;

            ulong idleDelta = currIdle - prevIdle;
            ulong kernelDelta = currKernel - prevKernel;
            ulong userDelta = currUser - prevUser;
            ulong totalDelta = kernelDelta + userDelta;
            if (totalDelta == 0)
                return null;

            double busyDelta = idleDelta >= totalDelta ? 0.0 : (double)(totalDelta - idleDelta);
            return Math.Clamp(busyDelta * 100.0 / totalDelta, 0.0, 100.0);
        }

        internal static double? AggregateGpuUtilization(IEnumerable<(string InstanceName, double Value)> samples)
        {
            ArgumentNullException.ThrowIfNull(samples);
            var buckets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach ((string instanceName, double value) in samples)
            {
                if (double.IsNaN(value) || double.IsInfinity(value) || value < 0.0)
                    continue;

                string bucket = ParseGpuEngineBucket(instanceName);
                if (buckets.TryGetValue(bucket, out double current))
                    buckets[bucket] = current + value;
                else
                    buckets[bucket] = value;
            }

            if (buckets.Count == 0)
                return null;

            double maxUtilization = 0.0;
            foreach (double bucketSum in buckets.Values)
            {
                if (bucketSum > maxUtilization)
                    maxUtilization = bucketSum;
            }
            return Math.Clamp(maxUtilization, 0.0, 100.0);
        }

        private static string ParseGpuEngineBucket(string? instanceName)
        {
            if (string.IsNullOrWhiteSpace(instanceName))
                return string.Empty;

            int luidIndex = instanceName.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
            if (luidIndex >= 0)
                return instanceName.Substring(luidIndex);

            int engTypeIndex = instanceName.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
            if (engTypeIndex >= 0)
                return instanceName.Substring(engTypeIndex);

            return instanceName.Trim();
        }

        internal static (double? DownloadBytesPerSecond, double? UploadBytesPerSecond) ComputeTransferRates(
            ulong prevRx,
            ulong prevTx,
            ulong currRx,
            ulong currTx,
            double elapsedSeconds)
        {
            if (double.IsNaN(elapsedSeconds) || double.IsInfinity(elapsedSeconds) || elapsedSeconds <= 0.0)
                return (null, null);

            double? download = currRx >= prevRx ? (currRx - prevRx) / elapsedSeconds : null;
            double? upload = currTx >= prevTx ? (currTx - prevTx) / elapsedSeconds : null;
            return (download, upload);
        }

        internal static SystemActivitySnapshot BuildSnapshot(SystemActivitySample? previous, SystemActivitySample current)
        {
            double? memoryPercent = null;
            ulong? memoryUsed = null;
            ulong? memoryTotal = null;
            if (current.HasMemory && current.TotalPhysicalBytes > 0)
            {
                ulong clampedUsed = Math.Min(current.UsedPhysicalBytes, current.TotalPhysicalBytes);
                memoryUsed = clampedUsed;
                memoryTotal = current.TotalPhysicalBytes;
                memoryPercent = Math.Clamp(clampedUsed * 100.0 / current.TotalPhysicalBytes, 0.0, 100.0);
            }

            if (previous is not SystemActivitySample prev)
            {
                return new SystemActivitySnapshot(
                    CpuPercent: null,
                    MemoryPercent: memoryPercent,
                    MemoryUsedBytes: memoryUsed,
                    MemoryTotalBytes: memoryTotal,
                    DownloadBytesPerSecond: null,
                    UploadBytesPerSecond: null,
                    NetworkCountersAvailable: current.HasNetworkCounters && current.ActiveInterfaceCount > 0,
                    ActiveInterfaceCount: current.ActiveInterfaceCount,
                    GpuPercent: null,
                    IsMeasuringDelta: true);
            }

            double elapsedSeconds = (current.TimestampUtc - prev.TimestampUtc).TotalSeconds;
            double? cpuUtility = current.CpuUtilityPercent is double rawCpu && !double.IsNaN(rawCpu) && !double.IsInfinity(rawCpu) && rawCpu >= 0.0
                ? Math.Clamp(rawCpu, 0.0, 100.0)
                : null;
            double? cpuPercent = cpuUtility ?? (prev.HasCpuTimes && current.HasCpuTimes
                ? ComputeCpuPercent(prev.IdleTicks, prev.KernelTicks, prev.UserTicks, current.IdleTicks, current.KernelTicks, current.UserTicks)
                : null);

            bool networkAvailable = current.HasNetworkCounters && current.ActiveInterfaceCount > 0;
            (double? downloadRate, double? uploadRate) = prev.HasNetworkCounters && networkAvailable
                ? ComputeTransferRates(prev.ReceivedBytes, prev.SentBytes, current.ReceivedBytes, current.SentBytes, elapsedSeconds)
                : (null, null);

            double? gpuPercent = current.GpuUtilizationPercent is double rawGpu && !double.IsNaN(rawGpu) && !double.IsInfinity(rawGpu) && rawGpu >= 0.0
                ? Math.Clamp(rawGpu, 0.0, 100.0)
                : null;

            return new SystemActivitySnapshot(
                CpuPercent: cpuPercent,
                MemoryPercent: memoryPercent,
                MemoryUsedBytes: memoryUsed,
                MemoryTotalBytes: memoryTotal,
                DownloadBytesPerSecond: downloadRate,
                UploadBytesPerSecond: uploadRate,
                NetworkCountersAvailable: networkAvailable,
                ActiveInterfaceCount: current.ActiveInterfaceCount,
                GpuPercent: gpuPercent,
                IsMeasuringDelta: false);
        }

        internal static string FormatPercent(double? percent, bool isMeasuring = false)
        {
            if (percent is double value && !double.IsNaN(value) && !double.IsInfinity(value))
            {
                double clamped = Math.Clamp(value, 0.0, 100.0);
                return Math.Round(clamped).ToString("0", CultureInfo.InvariantCulture) + "%";
            }

            return isMeasuring ? "..." : "Unavailable";
        }

        internal static string FormatThroughput(double? bytesPerSecond)
        {
            if (bytesPerSecond is not double value || double.IsNaN(value) || double.IsInfinity(value) || value < 0.0)
                return "Unavailable";

            if (value < OneKiB)
                return Math.Round(value).ToString("0", CultureInfo.InvariantCulture) + " B/s";

            if (value < OneMiB)
                return FormatScaledUnit(value / OneKiB, "KB/s");

            if (value < OneGiB)
                return FormatScaledUnit(value / OneMiB, "MB/s");

            return FormatScaledUnit(value / OneGiB, "GB/s");
        }

        internal static string FormatBytesGigabytes(ulong bytes) =>
            (bytes / OneGiB).ToString("0.0", CultureInfo.InvariantCulture) + " GB";

        internal static string FormatMemoryDetail(ulong? usedBytes, ulong? totalBytes)
        {
            if (usedBytes is not ulong used || totalBytes is not ulong total || total == 0)
                return string.Empty;

            string usedGb = (Math.Min(used, total) / OneGiB).ToString("0.0", CultureInfo.InvariantCulture);
            string totalGb = (total / OneGiB).ToString("0.0", CultureInfo.InvariantCulture);
            return usedGb + " / " + totalGb + " GB";
        }

        private static string FormatScaledUnit(double scaled, string unit)
        {
            string number = scaled >= 100.0
                ? Math.Round(scaled).ToString("0", CultureInfo.InvariantCulture)
                : scaled.ToString("0.0", CultureInfo.InvariantCulture);
            return number + " " + unit;
        }
    }
}
