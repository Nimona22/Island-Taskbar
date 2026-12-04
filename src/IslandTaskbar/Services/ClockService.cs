using System;
using System.Diagnostics;
using System.Threading;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services
{
    internal sealed class ClockService : IDisposable
    {
        private readonly object _gate = new();
        private readonly ISystemClock _source;
        private readonly TimeProvider _timeProvider;
        private ClockSnapshot _current;
        private ITimer? _timer;
        private long _generation;
        private bool _active;
        private bool _disposed;

        public ClockService(ISystemClock source, TimeProvider? timeProvider = null)
        {
            ArgumentNullException.ThrowIfNull(source);
            _source = source;
            _timeProvider = timeProvider ?? TimeProvider.System;
            _current = _source.Read(_timeProvider.GetUtcNow());
        }

        public ClockSnapshot Current { get { lock (_gate) return _current; } }
        public event EventHandler? Changed;

        public void SetActive(bool active)
        {
            bool changed;
            lock (_gate)
            {
                if (_disposed || _active == active) return;
                _active = active;
                if (!active)
                {
                    CancelTimer();
                    return;
                }
                changed = ReadAndSchedule(tolerateFormatterFailure: true);
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Refresh()
        {
            bool changed;
            lock (_gate)
            {
                if (_disposed) return;
                changed = ReadAndSchedule();
            }
            // Never call presentation handlers under the service lock: a dispatcher can execute inline.
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        private bool ReadAndSchedule(bool tolerateFormatterFailure = false)
        {
            try
            {
                // US-012: resample the actual instant after sleep or a manual clock correction.
                var next = _source.Read(_timeProvider.GetUtcNow());
                if (next == _current) return false;
                _current = next;
                return true;
            }
            catch (Exception error) when (tolerateFormatterFailure)
            {
                // US-012: opening must keep the last good display and an active retry;
                // explicit Refresh still reports formatter errors to its caller.
                Trace.TraceError($"Clock activation refresh failed: {error.GetType().Name}: {error.Message}");
                return false;
            }
            finally
            {
                CancelTimer();
                if (_active && !_disposed)
                {
                    // Formatting may take time; calculate the deadline from a fresh wall-clock read.
                    long interval = _current.ShowsSeconds ? TimeSpan.TicksPerSecond : TimeSpan.TicksPerMinute;
                    long remainder = _timeProvider.GetUtcNow().UtcTicks % interval;
                    var delay = TimeSpan.FromTicks(interval - remainder);
                    _timer = _timeProvider.CreateTimer(OnTick, _generation, delay, Timeout.InfiniteTimeSpan);
                }
            }
        }

        private void OnTick(object? state)
        {
            try
            {
                bool changed;
                lock (_gate)
                {
                    // Dispose does not withdraw callbacks already queued by a previous one-shot timer.
                    if (_disposed || !_active || state is not long generation || generation != _generation) return;
                    changed = ReadAndSchedule();
                }
                if (changed) Changed?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception error)
            {
                // A transient Windows formatter failure must not escape a ThreadPool callback.
                // ReadAndSchedule retains the last good snapshot and the next active deadline.
                Trace.TraceError($"Clock refresh failed: {error.GetType().Name}: {error.Message}");
            }
        }

        private void CancelTimer()
        {
            ++_generation;
            _timer?.Dispose();
            _timer = null;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _active = false;
                CancelTimer();
                Changed = null;
            }
        }
    }
}
