using System;
using System.Diagnostics;
using System.Threading;
using IslandTaskbar.Adapters.Interfaces;

namespace IslandTaskbar.Services
{
    /// <summary>US-021: coalesced, re-entrancy-safe coordination for Explorer restarts, session unlocks, and end-session.</summary>
    internal sealed class ShellLifecycleCoordinator : IDisposable
    {
        private readonly IShellLifecycleSource _source;
        private readonly Func<Action, bool> _enqueue;
        private readonly Action _onExplorerRestarted;
        private readonly Action _onSessionUnlocked;
        private readonly Action _onSessionEnding;
        private readonly PendingChannel _explorerChannel = new();
        private readonly PendingChannel _unlockChannel = new();
        private int _endingInvoked;
        private int _disposed;

        internal ShellLifecycleCoordinator(
            IShellLifecycleSource source,
            Func<Action, bool> enqueue,
            Action onExplorerRestarted,
            Action onSessionUnlocked,
            Action onSessionEnding)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(enqueue);
            ArgumentNullException.ThrowIfNull(onExplorerRestarted);
            ArgumentNullException.ThrowIfNull(onSessionUnlocked);
            ArgumentNullException.ThrowIfNull(onSessionEnding);

            _source = source;
            _enqueue = enqueue;
            _onExplorerRestarted = onExplorerRestarted;
            _onSessionUnlocked = onSessionUnlocked;
            _onSessionEnding = onSessionEnding;

            _source.ExplorerRestarted += OnExplorerRestarted;
            _source.SessionUnlocked += OnSessionUnlocked;
            _source.SessionEnding += OnSessionEnding;
        }

        private void OnExplorerRestarted(object? sender, EventArgs e)
            => ScheduleCoalesced(_explorerChannel, _onExplorerRestarted, "Explorer restart");

        private void OnSessionUnlocked(object? sender, EventArgs e)
            => ScheduleCoalesced(_unlockChannel, _onSessionUnlocked, "Session unlock");

        private void ScheduleCoalesced(PendingChannel channel, Action callback, string kind)
        {
            if (Volatile.Read(ref _disposed) != 0 || !channel.TryAcquire()) return;

            bool queued;
            try
            {
                queued = _enqueue(() =>
                {
                    channel.Release();
                    if (Volatile.Read(ref _disposed) != 0) return;
                    InvokeIsolated(callback, kind);
                });
            }
            catch (Exception error)
            {
                channel.Release();
                Debug.WriteLine($"{kind} dispatch failed: {error.GetType().Name} (0x{error.HResult:X8}).");
                return;
            }

            if (!queued)
            {
                channel.Release();
                Debug.WriteLine($"{kind} refresh rejected by the shutting-down dispatcher.");
            }
        }

        private void OnSessionEnding(object? sender, EventArgs e)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (Interlocked.Exchange(ref _endingInvoked, 1) != 0) return;
            InvokeIsolated(_onSessionEnding, "Session ending");
        }

        private static void InvokeIsolated(Action callback, string kind)
        {
            try
            {
                callback();
            }
            catch (Exception error)
            {
                Debug.WriteLine($"{kind} callback failed: {error}");
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _source.ExplorerRestarted -= OnExplorerRestarted;
            _source.SessionUnlocked -= OnSessionUnlocked;
            _source.SessionEnding -= OnSessionEnding;
            _source.Dispose();
        }

        private sealed class PendingChannel
        {
            private int _pending;
            internal bool TryAcquire() => Interlocked.CompareExchange(ref _pending, 1, 0) == 0;
            internal void Release() => Interlocked.Exchange(ref _pending, 0);
        }
    }
}
