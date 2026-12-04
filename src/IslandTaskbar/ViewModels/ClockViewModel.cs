using System;
using System.ComponentModel;
using System.Threading;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels
{
    internal sealed class ClockViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly ClockService _service;
        private readonly Action<Action> _dispatcher;
        private readonly object _gate = new();
        private ClockSnapshot _snapshot;
        private bool _disposed;

        public ClockViewModel(ClockService service, Action<Action> dispatcher)
        {
            ArgumentNullException.ThrowIfNull(service);
            ArgumentNullException.ThrowIfNull(dispatcher);
            _service = service;
            _dispatcher = dispatcher;
            _snapshot = service.Current;
            _service.Changed += OnChanged;
            // Close the read/subscribe gap if the supplied service is already active.
            lock (_gate) _snapshot = service.Current;
        }

        public string TimeText { get { lock (_gate) return _snapshot.TimeText; } }
        public string DateText { get { lock (_gate) return _snapshot.DateText; } }
        public string AccessibleName { get { lock (_gate) return _snapshot.AccessibleName; } }
        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetActive(bool active)
        {
            if (!Volatile.Read(ref _disposed)) _service.SetActive(active);
        }

        public void Refresh()
        {
            if (!Volatile.Read(ref _disposed)) _service.Refresh();
        }

        private void OnChanged(object? sender, EventArgs e)
        {
            if (!Volatile.Read(ref _disposed)) _dispatcher(ApplyCurrent);
        }

        private void ApplyCurrent()
        {
            lock (_gate)
            {
                if (_disposed) return;
                // Read inside the queued action so an older notification cannot overwrite newer state.
                var previous = _snapshot;
                _snapshot = _service.Current;
                if (previous.TimeText != _snapshot.TimeText) Notify(nameof(TimeText));
                if (previous.DateText != _snapshot.DateText) Notify(nameof(DateText));
                if (previous.AccessibleName != _snapshot.AccessibleName) Notify(nameof(AccessibleName));
            }
        }

        private void Notify(string propertyName)
        {
            // A subscriber can dispose this view model during the first notification of a batch.
            if (!_disposed) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            _service.Changed -= OnChanged;
            _service.Dispose();
        }
    }
}
