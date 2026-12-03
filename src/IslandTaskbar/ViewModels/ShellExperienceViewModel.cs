using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.ViewModels
{
    /// <summary>UI-context-owned shell commands, separate from pins, windows and media.</summary>
    internal sealed class ShellExperienceViewModel : INotifyPropertyChanged, IAsyncDisposable
    {
        private readonly IShellExperienceLauncher _launcher;
        private readonly TimeProvider _clock;
        private readonly CancellationTokenSource _lifetime = new();
        private Task<bool>? _active;
        private Task? _disposal;
        private CancellationTokenSource? _requestCancellation;
        private long? _lastCompletion;
        private bool _disposed;
        private string _status = "";

        internal ShellExperienceViewModel(IShellExperienceLauncher launcher, TimeProvider? clock = null)
        {
            _launcher = launcher;
            _clock = clock ?? TimeProvider.System;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public bool IsBusy { get; private set; }
        public bool CanOpen => !_disposed && !IsBusy;
        public string StatusText => _status;
        public bool HasStatus => !string.IsNullOrEmpty(_status);

        public Task<bool> OpenAsync(ShellExperience experience)
        {
            // A shared gate prevents double-click/key-repeat from toggling either shell surface closed.
            if (!CanOpen || (_lastCompletion is { } last &&
                _clock.GetElapsedTime(last) < TimeSpan.FromMilliseconds(800))) return Task.FromResult(false);
            IsBusy = true;
            _status = experience == ShellExperience.Start ? "Opening Windows Start…" : "Opening Windows Search…";
            Notify();
            return _active = OpenCoreAsync(experience);
        }

        private async Task<bool> OpenCoreAsync(ShellExperience experience)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _requestCancellation = request;
            string name = experience == ShellExperience.Start ? "Start" : "Search";
            string shortcut = experience == ShellExperience.Start ? "Ctrl+Esc" : "Windows+S";
            try
            {
                var result = await _launcher.OpenAsync(experience, request.Token);
                _status = result.Status switch
                {
                    ShellExperienceStatus.Accepted => "",
                    ShellExperienceStatus.Busy => "Release held keys and mouse buttons, then select " + name + " again.",
                    ShellExperienceStatus.OutcomeUnknown => "Windows may have received part of the shortcut. Check " + name + " before retrying, or press " + shortcut + ".",
                    _ => "Windows could not open " + name + ". Select the island and retry, or press " + shortcut + "."
                };
                return !_disposed && result.Status == ShellExperienceStatus.Accepted;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { _status = ""; return false; }
            catch (Exception failure) when (failure is InvalidOperationException or System.ComponentModel.Win32Exception
                or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                Debug.WriteLine($"Shell activation failed: {failure.GetType().Name}");
                _status = "Windows could not open " + name + ". Retry, or press " + shortcut + ".";
                return false;
            }
            finally
            {
                IsBusy = false;
                _requestCancellation = null;
                _lastCompletion = _clock.GetTimestamp();
                if (!_disposed) Notify();
            }
        }

        public void CancelPending() => _requestCancellation?.Cancel();

        private void Notify()
        {
            foreach (string property in new[] { nameof(IsBusy), nameof(CanOpen), nameof(StatusText), nameof(HasStatus) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }

        public ValueTask DisposeAsync()
        {
            if (_disposal is not null) return new(_disposal);
            _disposed = true;
            _lifetime.Cancel();
            return new(_disposal = DrainAsync());
        }

        private async Task DrainAsync()
        {
            try { if (_active is not null) await _active; }
            finally { _lifetime.Dispose(); }
        }
    }
}
