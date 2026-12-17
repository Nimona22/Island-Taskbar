using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services
{
    /// <summary>
    /// Active-only system activity sampling loop (US-025 / D-021):
    /// immediate baseline sample -> 250 ms first delta -> 1000 ms steady cadence -> 0 idle wakeups when inactive.
    /// </summary>
    internal sealed class SystemActivityService : IDisposable
    {
        internal static readonly TimeSpan InitialDeltaInterval = TimeSpan.FromMilliseconds(250);
        internal static readonly TimeSpan SteadyInterval = TimeSpan.FromMilliseconds(1000);

        private readonly ISystemActivityService _source;
        private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
        private readonly object _stateGate = new();
        private readonly object _sourceGate = new();
        private CancellationTokenSource? _sessionCts;
        private long _sessionId;
        private bool _active;
        private bool _sessionOpen;
        private bool _disposed;
        private SystemActivitySnapshot _current = SystemActivitySnapshot.Unavailable;

        public SystemActivityService(
            ISystemActivityService source,
            Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
        {
            ArgumentNullException.ThrowIfNull(source);
            _source = source;
            _delayAsync = delayAsync ?? Task.Delay;
        }

        public SystemActivitySnapshot Current { get { lock (_stateGate) return _current; } }
        public bool IsActive { get { lock (_stateGate) return !_disposed && _active; } }
        public event EventHandler? Changed;

        public void SetActive(bool active)
        {
            if (active)
            {
                CancellationTokenSource cts;
                long sessionId;
                lock (_stateGate)
                {
                    if (_disposed || _active)
                        return;
                    _active = true;
                    sessionId = ++_sessionId;
                    cts = new CancellationTokenSource();
                    _sessionCts = cts;
                }

                _ = Task.Run(() => RunSessionLoopAsync(sessionId, cts));
                return;
            }

            StopActiveSession(resetSnapshot: true);
        }

        private async Task RunSessionLoopAsync(long sessionId, CancellationTokenSource cts)
        {
            CancellationToken token = cts.Token;
            SystemActivitySample previous;
            try
            {
                SystemActivitySnapshot? baselineSnapshot = null;
                lock (_sourceGate)
                {
                    lock (_stateGate)
                    {
                        if (_disposed || !_active || sessionId != _sessionId || token.IsCancellationRequested)
                            return;
                    }

                    _source.BeginSession();
                    _sessionOpen = true;
                    previous = _source.ReadSample();
                    baselineSnapshot = SystemActivityCalculator.BuildSnapshot(null, previous);
                    lock (_stateGate)
                    {
                        if (_disposed || !_active || sessionId != _sessionId)
                            return;
                        _current = baselineSnapshot;
                    }
                }

                Changed?.Invoke(this, EventArgs.Empty);

                TimeSpan nextDelay = InitialDeltaInterval;
                while (!token.IsCancellationRequested)
                {
                    await _delayAsync(nextDelay, token).ConfigureAwait(false);
                    nextDelay = SteadyInterval;

                    SystemActivitySnapshot? updatedSnapshot = null;
                    lock (_sourceGate)
                    {
                        lock (_stateGate)
                        {
                            if (_disposed || !_active || sessionId != _sessionId || token.IsCancellationRequested)
                                return;
                        }

                        if (!_sessionOpen)
                            return;

                        SystemActivitySample currentSample = _source.ReadSample();
                        updatedSnapshot = SystemActivityCalculator.BuildSnapshot(previous, currentSample);
                        previous = currentSample;

                        lock (_stateGate)
                        {
                            if (_disposed || !_active || sessionId != _sessionId)
                                return;
                            if (updatedSnapshot == _current)
                                updatedSnapshot = null;
                            else
                                _current = updatedSnapshot;
                        }
                    }

                    if (updatedSnapshot is not null)
                        Changed?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception failure)
            {
                Debug.WriteLine($"System activity sampling loop stopped: {failure.GetType().Name}.");
            }
        }

        private void StopActiveSession(bool resetSnapshot)
        {
            CancellationTokenSource? cts;
            bool notify = false;
            lock (_stateGate)
            {
                if (!_active && _sessionCts is null)
                    return;

                _active = false;
                _sessionId++;
                cts = _sessionCts;
                _sessionCts = null;
                if (resetSnapshot && _current != SystemActivitySnapshot.Unavailable)
                {
                    _current = SystemActivitySnapshot.Unavailable;
                    notify = true;
                }
            }

            if (cts is not null)
            {
                try { cts.Cancel(); }
                catch (ObjectDisposedException) { }
                cts.Dispose();
            }

            lock (_sourceGate)
            {
                if (_sessionOpen)
                {
                    _sessionOpen = false;
                    try { _source.EndSession(); }
                    catch (Exception failure)
                    {
                        Debug.WriteLine($"System activity EndSession failed: {failure.GetType().Name}.");
                    }
                }
            }

            if (notify && !Volatile.Read(ref _disposed))
                Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            lock (_stateGate)
            {
                if (_disposed)
                    return;
                _disposed = true;
                Changed = null;
            }

            StopActiveSession(resetSnapshot: false);
            lock (_sourceGate)
            {
                _source.Dispose();
            }
        }
    }
}
