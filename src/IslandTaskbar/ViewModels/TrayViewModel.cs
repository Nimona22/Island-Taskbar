using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels
{
    /// <summary>Presentation-agnostic item state for one inline US-019 system tray tile.</summary>
    public sealed class TrayItemViewModel : INotifyPropertyChanged
    {
        private TrayItemSnapshot _snapshot;

        internal TrayItemViewModel(TrayItemSnapshot snapshot)
        {
            _snapshot = snapshot;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Id => _snapshot.Id;
        public string DisplayName => _snapshot.DisplayName;
        public string Tooltip => _snapshot.Tooltip;
        public bool IsOverflow => _snapshot.IsOverflow;
        public byte[]? IconPng => _snapshot.IconPng;
        public string? IconHash => _snapshot.IconHash;
        public string FallbackGlyph => _snapshot.FallbackGlyph;
        public bool HasIconPng => TrayItemSnapshot.IsValidPng(_snapshot.IconPng);
        public string AutomationId => "TrayItem_" + SanitizeAutomationId(_snapshot.Id);
        public string AccessibleName => BuildAccessibleName(_snapshot);

        internal void Update(TrayItemSnapshot next)
        {
            bool changed = !string.Equals(_snapshot.Tooltip, next.Tooltip, StringComparison.Ordinal) ||
                !string.Equals(_snapshot.DisplayName, next.DisplayName, StringComparison.Ordinal) ||
                _snapshot.IsOverflow != next.IsOverflow ||
                _snapshot.FallbackGlyph != next.FallbackGlyph ||
                !string.Equals(_snapshot.IconHash, next.IconHash, StringComparison.Ordinal);
            if (!changed) return;
            _snapshot = next;
            foreach (string property in new[]
            {
                nameof(DisplayName), nameof(Tooltip), nameof(IsOverflow),
                nameof(IconPng), nameof(IconHash), nameof(HasIconPng), nameof(FallbackGlyph), nameof(AccessibleName)
            })
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
            }
        }

        private static string BuildAccessibleName(TrayItemSnapshot snapshot)
        {
            string singleLine = snapshot.Tooltip.Replace("\r\n", ", ", StringComparison.Ordinal)
                .Replace("\n", ", ", StringComparison.Ordinal);
            return singleLine + ", system tray item";
        }

        private static string SanitizeAutomationId(string id)
        {
            var chars = id.Select(c => char.IsLetterOrDigit(c) ? c : '_').Take(48).ToArray();
            return chars.Length == 0 ? "Item" : new string(chars);
        }
    }

    /// <summary>UI state for the inline US-019 System tray strip and Windows overflow fallback (D-018).</summary>
    internal sealed class TrayViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly TrayService _service;
        private readonly Action<Action> _dispatcher;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly object _gate = new();
        private TraySnapshot _snapshot;
        private string _statusText = "";
        private int _interacting;
        private bool _disposed;

        public TrayViewModel(TrayService service, Action<Action> dispatcher)
        {
            ArgumentNullException.ThrowIfNull(service);
            ArgumentNullException.ThrowIfNull(dispatcher);
            _service = service;
            _dispatcher = dispatcher;
            _snapshot = service.Current;
            _service.Changed += OnServiceChanged;
            ReconcileItems(_snapshot.Items);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public ObservableCollection<TrayItemViewModel> Items { get; } = new();
        public bool HasItems => Items.Count > 0;
        public bool IsBusy => Volatile.Read(ref _interacting) != 0;
        public bool CanInteract => !Volatile.Read(ref _disposed) && !IsBusy;
        public string StatusText { get { lock (_gate) return _statusText; } }
        public bool HasStatus { get { lock (_gate) return !string.IsNullOrEmpty(_statusText); } }

        public void Refresh()
        {
            if (Volatile.Read(ref _disposed)) return;
            _ = RefreshSafeAsync();
        }

        public async Task RefreshAsync(CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _disposed)) return;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            try
            {
                await _service.RefreshAsync(linked.Token).ConfigureAwait(false);
                if (!Volatile.Read(ref _disposed)) _dispatcher(ApplyCurrent);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
            catch (Exception failure) when (IsExpectedFailure(failure))
            {
                Debug.WriteLine($"Tray refresh failed: {failure.GetType().Name}.");
            }
        }

        public async Task<bool> InvokeItemAsync(string itemId, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _disposed) || string.IsNullOrWhiteSpace(itemId)) return false;
            if (Interlocked.CompareExchange(ref _interacting, 1, 0) != 0) return false;
            NotifyInteractionChanged();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            try
            {
                bool invoked = await _service.InvokeItemAsync(itemId, linked.Token).ConfigureAwait(false);
                if (Volatile.Read(ref _disposed)) return false;
                if (invoked)
                {
                    SetStatus("");
                    await _service.RefreshAsync(linked.Token).ConfigureAwait(false);
                    if (!Volatile.Read(ref _disposed)) _dispatcher(ApplyCurrent);
                    return true;
                }
                SetStatus("Tray item could not be activated. Use More tray options for full Windows tray controls.");
                return false;
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception failure) when (IsExpectedFailure(failure))
            {
                Debug.WriteLine($"Tray item activation failed: {failure.GetType().Name}.");
                SetStatus("Tray item could not be activated. Use More tray options for full Windows tray controls.");
                return false;
            }
            finally
            {
                Interlocked.Exchange(ref _interacting, 0);
                if (!Volatile.Read(ref _disposed)) NotifyInteractionChanged();
            }
        }

        public async Task<bool> OpenWindowsOverflowAsync(CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _disposed)) return false;
            if (Interlocked.CompareExchange(ref _interacting, 1, 0) != 0) return false;
            NotifyInteractionChanged();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            try
            {
                bool opened = await _service.OpenWindowsOverflowAsync(linked.Token).ConfigureAwait(false);
                if (Volatile.Read(ref _disposed)) return false;
                SetStatus(opened ? "" : "Windows tray overflow is currently unavailable.");
                return opened;
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception failure) when (IsExpectedFailure(failure))
            {
                Debug.WriteLine($"Tray overflow open failed: {failure.GetType().Name}.");
                SetStatus("Windows tray overflow is currently unavailable.");
                return false;
            }
            finally
            {
                Interlocked.Exchange(ref _interacting, 0);
                if (!Volatile.Read(ref _disposed)) NotifyInteractionChanged();
            }
        }

        private async Task RefreshSafeAsync()
        {
            try { await RefreshAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception failure) when (IsExpectedFailure(failure))
            {
                Debug.WriteLine($"Background tray refresh failed: {failure.GetType().Name}.");
            }
        }

        private void OnServiceChanged(object? sender, EventArgs e)
        {
            if (!Volatile.Read(ref _disposed)) _dispatcher(ApplyCurrent);
        }

        private void ApplyCurrent()
        {
            TraySnapshot current;
            lock (_gate)
            {
                if (_disposed) return;
                current = _service.Current;
                _snapshot = current;
            }

            bool hadItems = Items.Count > 0;
            ReconcileItems(current.Items);
            bool hasItems = Items.Count > 0;
            if (hadItems != hasItems) Notify(nameof(HasItems));

            if (!current.IsAvailable && !string.IsNullOrWhiteSpace(current.UnavailableReason))
                SetStatusOnUi(current.UnavailableReason);
            else if (current.IsAvailable && !string.IsNullOrEmpty(StatusText) &&
                StatusText.Contains("unavailable", StringComparison.OrdinalIgnoreCase))
                SetStatusOnUi("");
        }

        private void ReconcileItems(IReadOnlyList<TrayItemSnapshot> latest)
        {
            var liveIds = latest.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            for (int i = Items.Count - 1; i >= 0; i--)
                if (!liveIds.Contains(Items[i].Id)) Items.RemoveAt(i);

            for (int i = 0; i < latest.Count; i++)
            {
                TrayItemSnapshot target = latest[i];
                int existingIndex = -1;
                for (int j = i; j < Items.Count; j++)
                {
                    if (string.Equals(Items[j].Id, target.Id, StringComparison.Ordinal))
                    {
                        existingIndex = j;
                        break;
                    }
                }
                if (existingIndex >= 0)
                {
                    if (existingIndex != i) Items.Move(existingIndex, i);
                    Items[i].Update(target);
                }
                else
                {
                    Items.Insert(i, new TrayItemViewModel(target));
                }
            }
        }

        private void SetStatus(string status)
        {
            if (!Volatile.Read(ref _disposed)) _dispatcher(() => SetStatusOnUi(status));
        }

        private void SetStatusOnUi(string status)
        {
            bool changed;
            lock (_gate)
            {
                if (_disposed || string.Equals(_statusText, status, StringComparison.Ordinal)) return;
                _statusText = status;
                changed = true;
            }
            if (changed)
            {
                Notify(nameof(StatusText));
                Notify(nameof(HasStatus));
            }
        }

        private void NotifyInteractionChanged()
        {
            if (!Volatile.Read(ref _disposed))
                _dispatcher(() =>
                {
                    Notify(nameof(IsBusy));
                    Notify(nameof(CanInteract));
                });
        }

        private void Notify(string propertyName)
        {
            if (!Volatile.Read(ref _disposed))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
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
                PropertyChanged = null;
            }
            _lifetime.Cancel();
            _service.Changed -= OnServiceChanged;
            _service.Dispose();
            _lifetime.Dispose();
        }
    }
}
