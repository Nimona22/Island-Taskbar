using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.NetworkManagement.IpHelper;
using Windows.Win32.NetworkManagement.Ndis;
using Windows.Win32.System.Performance;
using Windows.Win32.System.SystemInformation;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>
    /// Native Win32 system activity adapter (US-025 / D-021):
    /// GetSystemTimes (CPU), GlobalMemoryStatusEx (RAM), GetIfTable2 (Network), and English PDH (GPU).
    /// Holds zero PDH handles while Control Center is inactive.
    /// </summary>
    internal sealed class Win32SystemActivityService : ISystemActivityService
    {
        private const string GpuEngineCounterPath = @"\GPU Engine(*)\Utilization Percentage";
        private const uint ErrorSuccess = 0;
        private const uint PdhMoreData = 0x800007D2;
        private const uint PdhCstatusValidData = 0;
        private const uint PdhCstatusNewData = 1;

        private readonly object _gate = new();
        private PDH_HQUERY _pdhQuery;
        private PDH_HCOUNTER _gpuCounter;
        private int _pdhCollectCount;
        private bool _sessionActive;
        private bool _disposed;

        public unsafe void BeginSession()
        {
            lock (_gate)
            {
                if (_disposed || _sessionActive)
                    return;

                _sessionActive = true;
                _pdhCollectCount = 0;
                ClosePdhLocked();

                PDH_HQUERY query = default;
                uint openStatus = PInvoke.PdhOpenQuery(default(PCWSTR), 0, &query);
                if (openStatus != ErrorSuccess || query == default)
                {
                    Debug.WriteLine($"PDH GPU query open unavailable: 0x{openStatus:X8}.");
                    return;
                }

                PDH_HCOUNTER counter = default;
                uint addStatus;
                fixed (char* counterPath = GpuEngineCounterPath)
                {
                    addStatus = PInvoke.PdhAddEnglishCounter(query, counterPath, 0, &counter);
                }

                if (addStatus != ErrorSuccess || counter == default)
                {
                    PInvoke.PdhCloseQuery(query);
                    Debug.WriteLine($"PDH GPU counter unavailable: 0x{addStatus:X8}.");
                    return;
                }

                _pdhQuery = query;
                _gpuCounter = counter;
            }
        }

        public void EndSession()
        {
            lock (_gate)
            {
                _sessionActive = false;
                _pdhCollectCount = 0;
                ClosePdhLocked();
            }
        }

        public SystemActivitySample ReadSample()
        {
            DateTimeOffset timestamp = DateTimeOffset.UtcNow;
            (bool hasCpu, ulong idle, ulong kernel, ulong user) = ReadCpuTimes();
            (bool hasMemory, uint memoryLoad, ulong totalBytes, ulong usedBytes) = ReadPhysicalMemory();
            (bool hasNetwork, ulong receivedBytes, ulong sentBytes, int activeInterfaces) = ReadNetworkCounters();
            double? gpuPercent;
            lock (_gate)
            {
                gpuPercent = !_disposed && _sessionActive ? ReadGpuPercentLocked() : null;
            }

            return new SystemActivitySample(
                TimestampUtc: timestamp,
                HasCpuTimes: hasCpu,
                IdleTicks: idle,
                KernelTicks: kernel,
                UserTicks: user,
                HasMemory: hasMemory,
                MemoryLoadPercent: memoryLoad,
                TotalPhysicalBytes: totalBytes,
                UsedPhysicalBytes: usedBytes,
                HasNetworkCounters: hasNetwork,
                ReceivedBytes: receivedBytes,
                SentBytes: sentBytes,
                ActiveInterfaceCount: activeInterfaces,
                GpuUtilizationPercent: gpuPercent);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
                _disposed = true;
                _sessionActive = false;
                _pdhCollectCount = 0;
                ClosePdhLocked();
            }
        }

        private static (bool HasCpu, ulong Idle, ulong Kernel, ulong User) ReadCpuTimes()
        {
            if (!PInvoke.GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user))
                return (false, 0, 0, 0);

            return (true, FileTimeToUInt64(idle), FileTimeToUInt64(kernel), FileTimeToUInt64(user));
        }

        private static ulong FileTimeToUInt64(FILETIME time) =>
            ((ulong)(uint)time.dwHighDateTime << 32) | (uint)time.dwLowDateTime;

        private static unsafe (bool HasMemory, uint LoadPercent, ulong TotalBytes, ulong UsedBytes) ReadPhysicalMemory()
        {
            var status = new MEMORYSTATUSEX
            {
                dwLength = (uint)sizeof(MEMORYSTATUSEX)
            };

            if (!PInvoke.GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
                return (false, 0, 0, 0);

            ulong used = status.ullTotalPhys >= status.ullAvailPhys
                ? status.ullTotalPhys - status.ullAvailPhys
                : 0;
            return (true, status.dwMemoryLoad, status.ullTotalPhys, used);
        }

        private static unsafe (bool HasNetwork, ulong ReceivedBytes, ulong SentBytes, int ActiveInterfaces) ReadNetworkCounters()
        {
            MIB_IF_TABLE2* table = null;
            try
            {
                WIN32_ERROR error = PInvoke.GetIfTable2(out table);
                if (error != WIN32_ERROR.NO_ERROR || table == null)
                    return (false, 0, 0, 0);

                ulong rxTotal = 0;
                ulong txTotal = 0;
                int activeCount = 0;
                var rows = (MIB_IF_ROW2*)&table->Table;
                uint count = table->NumEntries;
                for (uint index = 0; index < count; index++)
                {
                    ref readonly MIB_IF_ROW2 row = ref rows[index];
                    if (row.OperStatus != IF_OPER_STATUS.IfOperStatusUp)
                        continue;
                    if (row.Type == PInvoke.IF_TYPE_SOFTWARE_LOOPBACK || row.Type == PInvoke.IF_TYPE_TUNNEL)
                        continue;
                    if (row.InterfaceAndOperStatusFlags.FilterInterface)
                        continue;

                    unchecked
                    {
                        rxTotal += row.InOctets;
                        txTotal += row.OutOctets;
                    }
                    activeCount++;
                }

                if (activeCount == 0)
                    return (false, 0, 0, 0);

                return (true, rxTotal, txTotal, activeCount);
            }
            catch (Exception failure) when (failure is OutOfMemoryException is false)
            {
                Debug.WriteLine($"GetIfTable2 telemetry read failed: {failure.GetType().Name}.");
                return (false, 0, 0, 0);
            }
            finally
            {
                if (table != null)
                    PInvoke.FreeMibTable(table);
            }
        }

        private unsafe double? ReadGpuPercentLocked()
        {
            if (_pdhQuery == default || _gpuCounter == default)
                return null;

            uint collectStatus = PInvoke.PdhCollectQueryData(_pdhQuery);
            if (collectStatus != ErrorSuccess)
                return null;

            _pdhCollectCount++;
            if (_pdhCollectCount < 2)
                return null;

            uint bufferSize = 0;
            uint itemCount = 0;
            uint sizeStatus = PInvoke.PdhGetFormattedCounterArray(
                _gpuCounter,
                PDH_FMT.PDH_FMT_DOUBLE,
                &bufferSize,
                &itemCount,
                null);

            if ((sizeStatus != ErrorSuccess && sizeStatus != PdhMoreData) || bufferSize == 0 || itemCount == 0)
                return null;

            // Guard against pathological buffer sizes (> 8 MB).
            if (bufferSize > 8 * 1024 * 1024)
                return null;

            nint buffer = Marshal.AllocHGlobal((int)bufferSize);
            try
            {
                uint readStatus = PInvoke.PdhGetFormattedCounterArray(
                    _gpuCounter,
                    PDH_FMT.PDH_FMT_DOUBLE,
                    &bufferSize,
                    &itemCount,
                    (PDH_FMT_COUNTERVALUE_ITEM_W*)buffer);

                if (readStatus != ErrorSuccess || itemCount == 0)
                    return null;

                var items = (PDH_FMT_COUNTERVALUE_ITEM_W*)buffer;
                double sum = 0.0;
                int validItems = 0;
                for (uint index = 0; index < itemCount; index++)
                {
                    PDH_FMT_COUNTERVALUE value = items[index].FmtValue;
                    if (value.CStatus != PdhCstatusValidData && value.CStatus != PdhCstatusNewData)
                        continue;

                    double itemPercent = value.Anonymous.doubleValue;
                    if (double.IsNaN(itemPercent) || double.IsInfinity(itemPercent) || itemPercent < 0.0)
                        continue;

                    sum += itemPercent;
                    validItems++;
                }

                if (validItems == 0)
                    return null;

                return Math.Clamp(sum, 0.0, 100.0);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private void ClosePdhLocked()
        {
            if (_pdhQuery != default)
            {
                PInvoke.PdhCloseQuery(_pdhQuery);
                _pdhQuery = default;
            }
            _gpuCounter = default;
        }
    }
}
