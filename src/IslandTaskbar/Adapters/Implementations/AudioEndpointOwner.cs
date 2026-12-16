using System;

namespace IslandTaskbar.Adapters.Implementations;

/// <summary>Owns one endpoint and one serialized binding worker. Native calls run outside the state lock.</summary>
internal sealed class AudioEndpointOwner<T> : IDisposable where T : class, IDisposable
{
    private readonly object _gate = new();
    private readonly Func<T?> _bind;
    private readonly Action<Action> _schedule;
    private readonly Action<T?> _published;
    private readonly Action? _afterPublish;
    private T? _current;
    private long _requested;
    private long _workerToken;
    private long _activeWorker;
    private long _claimedWorker;
    private bool _disposed;

    internal AudioEndpointOwner(Func<T?> bind, Action<Action> schedule, Action<T?> published, Action? afterPublish = null)
    {
        _bind = bind;
        _schedule = schedule;
        _published = published;
        _afterPublish = afterPublish;
    }

    internal void Request() => RequestCore(runInlineIfIdle: false);

    internal void RequestSynchronously() => RequestCore(runInlineIfIdle: true);

    private void RequestCore(bool runInlineIfIdle)
    {
        long token;
        lock (_gate)
        {
            if (_disposed) return;
            ++_requested;
            if (_activeWorker != 0) return;
            token = ++_workerToken;
            _activeWorker = token;
            _claimedWorker = runInlineIfIdle ? token : 0;
        }
        if (runInlineIfIdle)
        {
            Drain(token, alreadyClaimed: true);
        }
        else
        {
            ScheduleDrain(token);
        }
    }

    private void ScheduleDrain(long token)
    {
        try
        {
            _schedule(() => Drain(token, alreadyClaimed: false));
        }
        catch
        {
            lock (_gate)
            {
                if (_activeWorker == token && _claimedWorker != token)
                {
                    _activeWorker = 0;
                }
            }
            throw;
        }
    }

    private void Drain(long token, bool alreadyClaimed)
    {
        if (!alreadyClaimed)
        {
            lock (_gate)
            {
                if (_activeWorker != token || _claimedWorker == token) return;
                if (_disposed)
                {
                    _activeWorker = 0;
                    return;
                }
                _claimedWorker = token;
            }
        }

        long generation = 0;
        bool completed = false;
        try
        {
            while (true)
            {
                T? retired;
                lock (_gate)
                {
                    if (_disposed)
                    {
                        if (_activeWorker == token)
                        {
                            _activeWorker = 0;
                            _claimedWorker = 0;
                        }
                        completed = true;
                        return;
                    }
                    generation = _requested;
                    retired = _current;
                    _current = null;
                }
                retired?.Dispose();
                T? candidate = _bind();
                bool published = false;
                lock (_gate)
                {
                    if (!_disposed && generation == _requested)
                    {
                        _current = candidate;
                        candidate = null;
                        published = true;
                        _published(_current);
                    }
                }
                candidate?.Dispose();
                if (published) _afterPublish?.Invoke();
                lock (_gate)
                {
                    if (_disposed || generation == _requested)
                    {
                        if (_activeWorker == token)
                        {
                            _activeWorker = 0;
                            _claimedWorker = 0;
                        }
                        completed = true;
                        return;
                    }
                }
            }
        }
        finally
        {
            if (!completed)
            {
                long nextToken = 0;
                lock (_gate)
                {
                    if (_activeWorker == token)
                    {
                        if (!_disposed && _requested != generation)
                        {
                            nextToken = ++_workerToken;
                            _activeWorker = nextToken;
                            _claimedWorker = 0;
                        }
                        else
                        {
                            _activeWorker = 0;
                            _claimedWorker = 0;
                        }
                    }
                }
                if (nextToken != 0)
                {
                    ScheduleDrain(nextToken);
                }
            }
        }
    }

    // The identity check and state mutation are atomic with retirement/disposal.
    internal bool TryUse(T endpoint, Action action)
    {
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(endpoint, _current)) return false;
            action();
            return true;
        }
    }

    internal void UseCurrent(Action<T> action)
    {
        lock (_gate) { if (!_disposed && _current is not null) action(_current); }
    }

    public void Dispose()
    {
        T? retired;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            retired = _current;
            _current = null;
        }
        retired?.Dispose();
    }
}
