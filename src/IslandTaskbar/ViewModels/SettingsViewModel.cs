using System;
using System.ComponentModel;
using System.Threading.Tasks;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels;

internal sealed class SettingsViewModel : INotifyPropertyChanged
{
    private readonly SettingsService _service;
    private bool _launchOnLogin;
    private bool _canChangeStartup;
    private bool _audioReactiveWaveform = true;
    private bool _canChangeWaveform;
    private bool _statusPopups = true;
    private bool _canChangeStatusPopups;
    private AccentTheme _accentTheme = AccentTheme.Default;
    private TaskbarWidthMode _taskbarWidth = TaskbarWidthMode.Compact;
    private int _autoDismissDelayMs = 1500;
    private bool _canChangeCustomization;
    private bool _isBusy;
    private string _statusText = string.Empty;

    internal SettingsViewModel(SettingsService service) =>
        _service = service ?? throw new ArgumentNullException(nameof(service));

    public event PropertyChangedEventHandler? PropertyChanged;
    internal event EventHandler? ExitRequested;
    public bool LaunchOnLogin => _launchOnLogin;
    public bool CanChangeStartup => _canChangeStartup && !_isBusy;
    public bool AudioReactiveWaveform => _audioReactiveWaveform;
    public bool CanChangeWaveform => _canChangeWaveform && !_isBusy;
    public bool StatusPopups => _statusPopups;
    public bool CanChangeStatusPopups => _canChangeStatusPopups && !_isBusy;
    public AccentTheme AccentTheme => _accentTheme;
    public TaskbarWidthMode TaskbarWidth => _taskbarWidth;
    public int AutoDismissDelayMs => _autoDismissDelayMs;
    public bool CanChangeCustomization => _canChangeCustomization && !_isBusy;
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

    internal async Task SetAudioReactiveWaveformAsync(bool enabled)
    {
        if (_isBusy || !_canChangeWaveform) return;
        SetBusy(true);
        try { Apply(await _service.SetAudioReactiveWaveformAsync(enabled)); }
        finally { SetBusy(false); }
    }

    internal async Task SetStatusPopupsAsync(bool enabled)
    {
        if (_isBusy || !_canChangeStatusPopups) return;
        SetBusy(true);
        try { Apply(await _service.SetStatusPopupsAsync(enabled)); }
        finally { SetBusy(false); }
    }

    internal async Task SetAccentThemeAsync(AccentTheme accentTheme)
    {
        if (_isBusy || !_canChangeCustomization) return;
        SetBusy(true);
        try { Apply(await _service.SetAccentThemeAsync(accentTheme)); }
        finally { SetBusy(false); }
    }

    internal async Task SetTaskbarWidthAsync(TaskbarWidthMode taskbarWidth)
    {
        if (_isBusy || !_canChangeCustomization) return;
        SetBusy(true);
        try { Apply(await _service.SetTaskbarWidthAsync(taskbarWidth)); }
        finally { SetBusy(false); }
    }

    internal async Task SetAutoDismissDelayMsAsync(int autoDismissDelayMs)
    {
        if (_isBusy || !_canChangeCustomization) return;
        SetBusy(true);
        try { Apply(await _service.SetAutoDismissDelayMsAsync(autoDismissDelayMs)); }
        finally { SetBusy(false); }
    }

    internal void RequestExit() => ExitRequested?.Invoke(this, EventArgs.Empty);

    private void Apply(Models.StartupSettingsResult result)
    {
        _launchOnLogin = result.LaunchOnLogin;
        _canChangeStartup = result.CanChange;
        _audioReactiveWaveform = result.AudioReactiveWaveform;
        _canChangeWaveform = result.CanChangeWaveform;
        _statusPopups = result.StatusPopups;
        _canChangeStatusPopups = result.CanChangeStatusPopups;
        _accentTheme = result.AccentTheme;
        _taskbarWidth = result.TaskbarWidth;
        _autoDismissDelayMs = result.AutoDismissDelayMs;
        _canChangeCustomization = result.CanChangeCustomization;
        _statusText = result.Message ?? string.Empty;
        Notify(nameof(LaunchOnLogin));
        Notify(nameof(CanChangeStartup));
        Notify(nameof(AudioReactiveWaveform));
        Notify(nameof(CanChangeWaveform));
        Notify(nameof(StatusPopups));
        Notify(nameof(CanChangeStatusPopups));
        Notify(nameof(AccentTheme));
        Notify(nameof(TaskbarWidth));
        Notify(nameof(AutoDismissDelayMs));
        Notify(nameof(CanChangeCustomization));
        Notify(nameof(StatusText));
        Notify(nameof(HasStatus));
    }

    private void SetBusy(bool value)
    {
        _isBusy = value;
        Notify(nameof(IsBusy));
        Notify(nameof(CanChangeStartup));
        Notify(nameof(CanChangeWaveform));
        Notify(nameof(CanChangeStatusPopups));
        Notify(nameof(CanChangeCustomization));
    }

    private void Notify(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
