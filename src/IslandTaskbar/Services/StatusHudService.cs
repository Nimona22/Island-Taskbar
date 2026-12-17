using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services
{
    /// <summary>
    /// Owns the single active temporary status surface, coalescing rapid updates in place and
    /// pausing dismissal while hovered (US-026). The delay gate is injectable for deterministic tests.
    /// </summary>
    internal sealed class StatusHudService : IDisposable
    {
        internal static readonly TimeSpan DefaultDuration = TimeSpan.FromMilliseconds(1800);
        private readonly object _gate = new();
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;
        private readonly TimeSpan _defaultDuration;
        private TemporaryStatusNotice? _current;
        private CancellationTokenSource? _timer;
        private int _timerGeneration;
        private bool _enabled;
        private bool _hovered;
        private bool _disposed;

        internal StatusHudService(Func<TimeSpan, CancellationToken, Task>? delay = null,
            bool enabled = true, TimeSpan? defaultDuration = null)
        {
            _delay = delay ?? ((duration, token) => Task.Delay(duration, token));
            _enabled = enabled;
            _defaultDuration = defaultDuration is { } configured && configured > TimeSpan.Zero
                ? configured
                : DefaultDuration;
        }

        internal TemporaryStatusNotice? Current { get { lock (_gate) return _current; } }
        internal bool IsEnabled { get { lock (_gate) return _enabled; } }
        internal bool IsHovered { get { lock (_gate) return _hovered; } }
        internal event EventHandler? Changed;

        internal void Show(TemporaryStatusNotice notice)
        {
            ArgumentNullException.ThrowIfNull(notice);
            lock (_gate)
            {
                if (_disposed || !_enabled) return;
                // Replace in place so rapid changes (for example volume steps) never flicker
                // through a hidden state or stack multiple timers.
                _current = notice;
                CancelTimerLocked();
                if (!_hovered) StartTimerLocked(notice);
            }
            RaiseChanged();
        }

        internal void SetHovered(bool hovered)
        {
            lock (_gate)
            {
                if (_disposed || _hovered == hovered) return;
                _hovered = hovered;
                if (hovered)
                {
                    CancelTimerLocked();
                }
                else if (_enabled && _current is not null)
                {
                    StartTimerLocked(_current);
                }
            }
        }

        internal void SetEnabled(bool enabled)
        {
            bool notify = false;
            lock (_gate)
            {
                if (_disposed || _enabled == enabled) return;
                _enabled = enabled;
                if (!enabled)
                {
                    CancelTimerLocked();
                    if (_current is not null)
                    {
                        _current = null;
                        notify = true;
                    }
                }
            }
            if (notify) RaiseChanged();
        }

        internal void Dismiss()
        {
            bool notify = false;
            lock (_gate)
            {
                if (_disposed) return;
                CancelTimerLocked();
                if (_current is not null)
                {
                    _current = null;
                    notify = true;
                }
            }
            if (notify) RaiseChanged();
        }

        private void StartTimerLocked(TemporaryStatusNotice notice)
        {
            CancelTimerLocked();
            TimeSpan duration = notice.Duration > TimeSpan.Zero ? notice.Duration : _defaultDuration;
            var cancellation = new CancellationTokenSource();
            _timer = cancellation;
            int generation = ++_timerGeneration;
            _ = RunTimerAsync(duration, generation, cancellation.Token);
        }

        private void CancelTimerLocked()
        {
            _timerGeneration++;
            if (_timer is null) return;
            try { _timer.Cancel(); }
            catch (ObjectDisposedException) { }
            _timer.Dispose();
            _timer = null;
        }

        private async Task RunTimerAsync(TimeSpan duration, int generation, CancellationToken token)
        {
            try
            {
                await _delay(duration, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"Status HUD delay failed: {failure.GetType().Name}.");
                return;
            }

            bool notify = false;
            lock (_gate)
            {
                if (_disposed || !_enabled || _hovered || generation != _timerGeneration || token.IsCancellationRequested)
                    return;
                if (_current is not null)
                {
                    _current = null;
                    notify = true;
                }
                _timerGeneration++;
            }
            if (notify) RaiseChanged();
        }

        private void RaiseChanged()
        {
            EventHandler? handler;
            lock (_gate) handler = Changed;
            handler?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _current = null;
                CancelTimerLocked();
                Changed = null;
            }
        }
    }
}
