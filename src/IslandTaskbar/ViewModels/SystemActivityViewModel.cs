using System;
using System.ComponentModel;
using System.Threading;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels
{
    /// <summary>Presentation-agnostic ViewModel for the Control Center System Activity card (US-025 / D-021).</summary>
    internal sealed class SystemActivityViewModel : INotifyPropertyChanged, IDisposable
    {
        private const string DownPrefix = "\u2193 ";
        private const string UpPrefix = "\u2191 ";

        private readonly SystemActivityService _service;
        private readonly Action<Action> _dispatcher;
        private readonly object _gate = new();
        private SystemActivitySnapshot _snapshot;
        private bool _disposed;

        public SystemActivityViewModel(SystemActivityService service, Action<Action> dispatcher)
        {
            ArgumentNullException.ThrowIfNull(service);
            ArgumentNullException.ThrowIfNull(dispatcher);
            _service = service;
            _dispatcher = dispatcher;
            _snapshot = service.Current;
            _service.Changed += OnServiceChanged;
            lock (_gate) _snapshot = service.Current;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string CpuText { get { lock (_gate) return ComputeCpuText(_snapshot); } }
        public string MemoryText { get { lock (_gate) return ComputeMemoryText(_snapshot); } }
        public string MemoryDetailText { get { lock (_gate) return ComputeMemoryDetailText(_snapshot); } }
        public bool HasMemoryDetail { get { lock (_gate) return !string.IsNullOrEmpty(ComputeMemoryDetailText(_snapshot)); } }
        public string DownloadText { get { lock (_gate) return ComputeDownloadText(_snapshot); } }
        public string UploadText { get { lock (_gate) return ComputeUploadText(_snapshot); } }
        public string NetworkText { get { lock (_gate) return ComputeNetworkText(_snapshot); } }
        public string GpuText { get { lock (_gate) return ComputeGpuText(_snapshot); } }
        public string AccessibleSummary { get { lock (_gate) return ComputeAccessibleSummary(_snapshot); } }

        public void SetActive(bool active)
        {
            if (Volatile.Read(ref _disposed))
                return;
            _service.SetActive(active);
        }

        private void OnServiceChanged(object? sender, EventArgs e)
        {
            if (!Volatile.Read(ref _disposed))
                _dispatcher(ApplyCurrent);
        }

        private void ApplyCurrent()
        {
            SystemActivitySnapshot previous;
            SystemActivitySnapshot current;
            lock (_gate)
            {
                if (_disposed)
                    return;
                previous = _snapshot;
                current = _service.Current;
                if (previous == current)
                    return;
                _snapshot = current;
            }

            if (ComputeCpuText(previous) != ComputeCpuText(current))
                Notify(nameof(CpuText));
            if (ComputeMemoryText(previous) != ComputeMemoryText(current))
                Notify(nameof(MemoryText));
            if (ComputeMemoryDetailText(previous) != ComputeMemoryDetailText(current))
            {
                Notify(nameof(MemoryDetailText));
                Notify(nameof(HasMemoryDetail));
            }
            if (ComputeDownloadText(previous) != ComputeDownloadText(current))
                Notify(nameof(DownloadText));
            if (ComputeUploadText(previous) != ComputeUploadText(current))
                Notify(nameof(UploadText));
            if (ComputeNetworkText(previous) != ComputeNetworkText(current))
                Notify(nameof(NetworkText));
            if (ComputeGpuText(previous) != ComputeGpuText(current))
                Notify(nameof(GpuText));
            if (ComputeAccessibleSummary(previous) != ComputeAccessibleSummary(current))
                Notify(nameof(AccessibleSummary));
        }

        private static string ComputeCpuText(SystemActivitySnapshot snapshot) =>
            SystemActivityCalculator.FormatPercent(snapshot.CpuPercent, snapshot.IsMeasuringDelta);

        private static string ComputeMemoryText(SystemActivitySnapshot snapshot) =>
            SystemActivityCalculator.FormatPercent(snapshot.MemoryPercent, isMeasuring: false);

        private static string ComputeMemoryDetailText(SystemActivitySnapshot snapshot) =>
            SystemActivityCalculator.FormatMemoryDetail(snapshot.MemoryUsedBytes, snapshot.MemoryTotalBytes);

        private static string ComputeDownloadText(SystemActivitySnapshot snapshot)
        {
            if (snapshot.IsMeasuringDelta && snapshot.NetworkCountersAvailable)
                return DownPrefix + "...";
            if (!snapshot.NetworkCountersAvailable || snapshot.DownloadBytesPerSecond is null)
                return DownPrefix + "Unavailable";
            return DownPrefix + SystemActivityCalculator.FormatThroughput(snapshot.DownloadBytesPerSecond);
        }

        private static string ComputeUploadText(SystemActivitySnapshot snapshot)
        {
            if (snapshot.IsMeasuringDelta && snapshot.NetworkCountersAvailable)
                return UpPrefix + "...";
            if (!snapshot.NetworkCountersAvailable || snapshot.UploadBytesPerSecond is null)
                return UpPrefix + "Unavailable";
            return UpPrefix + SystemActivityCalculator.FormatThroughput(snapshot.UploadBytesPerSecond);
        }

        private static string ComputeNetworkText(SystemActivitySnapshot snapshot) =>
            ComputeDownloadText(snapshot) + "  " + ComputeUploadText(snapshot);

        private static string ComputeGpuText(SystemActivitySnapshot snapshot) =>
            SystemActivityCalculator.FormatPercent(snapshot.GpuPercent, snapshot.IsMeasuringDelta);

        private static string ComputeAccessibleSummary(SystemActivitySnapshot snapshot)
        {
            string cpu = ComputeCpuText(snapshot);
            string memory = ComputeMemoryText(snapshot);
            string memoryDetail = ComputeMemoryDetailText(snapshot);
            string memoryPart = string.IsNullOrEmpty(memoryDetail)
                ? $"Memory {memory}"
                : $"Memory {memory} ({memoryDetail})";
            string download = snapshot.IsMeasuringDelta && snapshot.NetworkCountersAvailable
                ? "measuring"
                : (!snapshot.NetworkCountersAvailable || snapshot.DownloadBytesPerSecond is null
                    ? "Unavailable"
                    : SystemActivityCalculator.FormatThroughput(snapshot.DownloadBytesPerSecond));
            string upload = snapshot.IsMeasuringDelta && snapshot.NetworkCountersAvailable
                ? "measuring"
                : (!snapshot.NetworkCountersAvailable || snapshot.UploadBytesPerSecond is null
                    ? "Unavailable"
                    : SystemActivityCalculator.FormatThroughput(snapshot.UploadBytesPerSecond));
            string gpu = ComputeGpuText(snapshot);
            return $"System Activity: CPU {cpu}, {memoryPart}, Download {download}, Upload {upload}, GPU {gpu}";
        }

        private void Notify(string propertyName)
        {
            if (!Volatile.Read(ref _disposed))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
                _disposed = true;
                PropertyChanged = null;
            }

            _service.Changed -= OnServiceChanged;
            _service.Dispose();
        }
    }
}
