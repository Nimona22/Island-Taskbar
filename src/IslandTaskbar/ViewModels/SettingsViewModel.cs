using System;
using System.ComponentModel;
using System.Threading.Tasks;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels;

internal sealed class SettingsViewModel : INotifyPropertyChanged
{
    private readonly SettingsService _service;
    private bool _launchOnLogin;
    private bool _canChangeStartup;
    private bool _isBusy;
    private string _statusText = string.Empty;

    internal SettingsViewModel(SettingsService service) =>
        _service = service ?? throw new ArgumentNullException(nameof(service));

    public event PropertyChangedEventHandler? PropertyChanged;
    internal event EventHandler? ExitRequested;
    public bool LaunchOnLogin => _launchOnLogin;
    public bool CanChangeStartup => _canChangeStartup && !_isBusy;
    public bool IsBusy => _isBusy;
    public string StatusText => _statusText;
    public bool HasStatus => !string.IsNullOrEmpty(_statusText);

    internal async Task InitializeAsync()
    {
        if (_isBusy) return;
        SetBusy(true);
        try { Apply(await _service.InitializeAsync()); }
        finally { SetBusy(false); }
    }

    internal async Task SetLaunchOnLoginAsync(bool enabled)
    {
        if (_isBusy || !_canChangeStartup) return;
        SetBusy(true);
        try { Apply(await _service.SetLaunchOnLoginAsync(enabled)); }
        finally { SetBusy(false); }
    }

    internal void RequestExit() => ExitRequested?.Invoke(this, EventArgs.Empty);

    private void Apply(Models.StartupSettingsResult result)
    {
        _launchOnLogin = result.LaunchOnLogin;
        _canChangeStartup = result.CanChange;
        _statusText = result.Message ?? string.Empty;
        Notify(nameof(LaunchOnLogin));
        Notify(nameof(CanChangeStartup));
        Notify(nameof(StatusText));
        Notify(nameof(HasStatus));
    }

    private void SetBusy(bool value)
    {
        _isBusy = value;
        Notify(nameof(IsBusy));
        Notify(nameof(CanChangeStartup));
    }

    private void Notify(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
