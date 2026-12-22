using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services
{
    /// <summary>Coordinates on-demand US-019 system tray refreshes, coalescing, and activation behind ITrayService (D-018).</summary>
    internal sealed class TrayService : IDisposable
    {
        private readonly object _gate = new();
        private readonly ITrayService _adapter;
        private TraySnapshot _current = TraySnapshot.Empty;
        private Task<TraySnapshot>? _inFlightRefresh;
        private bool _disposed;

        public TrayService(ITrayService adapter)
        {
            ArgumentNullException.ThrowIfNull(adapter);
            _adapter = adapter;
        }

        public TraySnapshot Current { get { lock (_gate) return _current; } }
        public event EventHandler? Changed;

        public Task<TraySnapshot> RefreshAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task<TraySnapshot> refresh;
            lock (_gate)
            {
                if (_disposed) return Task.FromResult(_current);
                if (_inFlightRefresh is not null && !_inFlightRefresh.IsCompleted)
                    return _inFlightRefresh.WaitAsync(cancellationToken);
                refresh = RefreshCoreAsync(cancellationToken);
                _inFlightRefresh = refresh;
            }
            return refresh;
        }

        public async Task<bool> InvokeItemAsync(string itemId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(itemId)) return false;
            lock (_gate)
            {
                if (_disposed) return false;
            }
            try
            {
                return await _adapter.InvokeItemAsync(itemId, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception failure) when (IsExpectedFailure(failure))
            {
                Debug.WriteLine($"Tray item invoke failed: {failure.GetType().Name}.");
                return false;
            }
        }

        public async Task<bool> OpenWindowsOverflowAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed) return false;
            }
            try
            {
                return await _adapter.OpenWindowsOverflowAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception failure) when (IsExpectedFailure(failure))
            {
                Debug.WriteLine($"Tray overflow open failed: {failure.GetType().Name}.");
                return false;
            }
        }

        private async Task<TraySnapshot> RefreshCoreAsync(CancellationToken cancellationToken)
        {
            TraySnapshot next;
            try
            {
                next = Normalize(await _adapter.RefreshAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception failure) when (IsExpectedFailure(failure))
            {
                Debug.WriteLine($"Tray refresh failed: {failure.GetType().Name}.");
                next = TraySnapshot.Unavailable("System tray items could not be read.");
            }

            bool changed = false;
            lock (_gate)
            {
                if (!_disposed && !SnapshotsEqual(_current, next))
                {
                    _current = next;
                    changed = true;
                }
                _inFlightRefresh = null;
            }
            // Never invoke presentation handlers under the service lock: a dispatcher can execute inline.
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
            return next;
        }

        private static TraySnapshot Normalize(TraySnapshot? snapshot)
        {
            if (snapshot is null) return TraySnapshot.Unavailable("System tray items could not be read.");
            if (!snapshot.IsAvailable)
            {
                string reason = string.IsNullOrWhiteSpace(snapshot.UnavailableReason)
                    ? "System tray items are currently unavailable."
                    : snapshot.UnavailableReason.Trim();
                return TraySnapshot.Unavailable(reason);
            }

            if (snapshot.Items is null || snapshot.Items.Count == 0)
                return TraySnapshot.Empty;

            var normalized = new List<TrayItemSnapshot>(snapshot.Items.Count);
            foreach (TrayItemSnapshot item in snapshot.Items)
            {
                if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Tooltip)) continue;
                string tooltip = item.Tooltip.Trim();
                string display = string.IsNullOrWhiteSpace(item.DisplayName) ? tooltip : item.DisplayName.Trim();
                normalized.Add(item with { Tooltip = tooltip, DisplayName = display });
            }
            return new TraySnapshot(true, normalized, null);
        }

        private static bool SnapshotsEqual(TraySnapshot left, TraySnapshot right)
        {
            if (left.IsAvailable != right.IsAvailable ||
                !string.Equals(left.UnavailableReason, right.UnavailableReason, StringComparison.Ordinal) ||
                left.Items.Count != right.Items.Count)
                return false;

            for (int i = 0; i < left.Items.Count; i++)
            {
                TrayItemSnapshot a = left.Items[i];
                TrayItemSnapshot b = right.Items[i];
                if (!string.Equals(a.Id, b.Id, StringComparison.Ordinal) ||
                    !string.Equals(a.Tooltip, b.Tooltip, StringComparison.Ordinal) ||
                    !string.Equals(a.DisplayName, b.DisplayName, StringComparison.Ordinal) ||
                    a.IsOverflow != b.IsOverflow ||
                    a.FallbackGlyph != b.FallbackGlyph ||
                    !string.Equals(a.IconHash, b.IconHash, StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        private static bool IsExpectedFailure(Exception failure) => failure is COMException
            or UnauthorizedAccessException or InvalidOperationException or NotSupportedException
            or Win32Exception or ArgumentException or ObjectDisposedException;

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                Changed = null;
            }
            _adapter.Dispose();
        }
    }
}
