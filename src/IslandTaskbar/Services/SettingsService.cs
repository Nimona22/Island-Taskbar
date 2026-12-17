using System;
using System.IO;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Persistence;

namespace IslandTaskbar.Services;

/// <summary>Coordinates the saved US-013 preference with the current user's Windows startup entry.</summary>
internal sealed class SettingsService
{
    private readonly ISettingsFileStore _store;
    private readonly IStartupRegistration _startup;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;
    private bool _launchOnLogin;
    private bool _canChange;
    private bool _audioReactiveWaveform = true;
    private bool _canChangeWaveform;
    private bool _statusPopups = true;
    private bool _canChangeStatusPopups;
    private AccentTheme _accentTheme = AccentTheme.Default;
    private TaskbarWidthMode _taskbarWidth = TaskbarWidthMode.Compact;
    private int _autoDismissDelayMs = 1500;
    private bool _canChangeCustomization;
    private string? _revision;
    private string? _message;

    internal SettingsService(ISettingsFileStore store, IStartupRegistration startup)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _startup = startup ?? throw new ArgumentNullException(nameof(startup));
    }

    internal async Task<StartupSettingsResult> InitializeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_initialized) return Current;
            return await Task.Run(InitializeCore);
        }
        finally { _gate.Release(); }
    }

    internal async Task<StartupSettingsResult> SetLaunchOnLoginAsync(bool enabled)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_initialized) _ = await Task.Run(InitializeCore);
            return await Task.Run(() => SetCore(enabled));
        }
        finally { _gate.Release(); }
    }

    internal async Task<StartupSettingsResult> SetAudioReactiveWaveformAsync(bool enabled)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_initialized) _ = await Task.Run(InitializeCore);
            return await Task.Run(() => SetAudioReactiveWaveformCore(enabled));
        }
        finally { _gate.Release(); }
    }

    internal async Task<StartupSettingsResult> SetStatusPopupsAsync(bool enabled)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_initialized) _ = await Task.Run(InitializeCore);
            return await Task.Run(() => SetStatusPopupsCore(enabled));
        }
        finally { _gate.Release(); }
    }

    internal async Task<StartupSettingsResult> SetAccentThemeAsync(AccentTheme accentTheme)
    {
        if (!Enum.IsDefined(accentTheme)) throw new ArgumentOutOfRangeException(nameof(accentTheme));
        await _gate.WaitAsync();
        try
        {
            if (!_initialized) _ = await Task.Run(InitializeCore);
            return await Task.Run(() => SetCustomizationCore(new(_accentTheme: accentTheme)));
        }
        finally { _gate.Release(); }
    }

    internal async Task<StartupSettingsResult> SetTaskbarWidthAsync(TaskbarWidthMode taskbarWidth)
    {
        if (!Enum.IsDefined(taskbarWidth)) throw new ArgumentOutOfRangeException(nameof(taskbarWidth));
        await _gate.WaitAsync();
        try
        {
            if (!_initialized) _ = await Task.Run(InitializeCore);
            return await Task.Run(() => SetCustomizationCore(new(_taskbarWidth: taskbarWidth)));
        }
        finally { _gate.Release(); }
    }

    internal async Task<StartupSettingsResult> SetAutoDismissDelayMsAsync(int autoDismissDelayMs)
    {
        if (!CustomizationSettings.IsValidAutoDismissDelayMs(autoDismissDelayMs))
            throw new ArgumentOutOfRangeException(nameof(autoDismissDelayMs));
        await _gate.WaitAsync();
        try
        {
            if (!_initialized) _ = await Task.Run(InitializeCore);
            return await Task.Run(() => SetCustomizationCore(new(_autoDismissDelayMs: autoDismissDelayMs)));
        }
        finally { _gate.Release(); }
    }

    private StartupSettingsResult InitializeCore()
    {
        SettingsLoadResult loaded = _store.Load();
        _revision = loaded.Revision;
        _canChange = loaded.CanWrite;
        _canChangeWaveform = loaded.CanWrite;
        _canChangeStatusPopups = loaded.CanWrite;
        _canChangeCustomization = loaded.CanWrite;
        _audioReactiveWaveform = loaded.Settings.AudioReactiveWaveform;
        _statusPopups = loaded.Settings.StatusPopups;
        CustomizationSettings customization = loaded.Settings.EffectiveCustomization;
        _accentTheme = customization.AccentTheme;
        _taskbarWidth = customization.TaskbarWidth;
        _autoDismissDelayMs = customization.AutoDismissDelayMs;
        _message = loaded.Message;
        try
        {
            _launchOnLogin = _startup.IsEnabled();
            if (_canChange && loaded.Revision is not null && loaded.Settings.LaunchOnLogin != _launchOnLogin)
                _message = "Windows currently reports a different sign-in startup state; the current Windows setting is shown.";
        }
        catch (Exception error) when (IsOperationFailure(error))
        {
            _launchOnLogin = loaded.Settings.LaunchOnLogin;
            _canChange = false;
            _message = "Windows sign-in startup status could not be checked. Startup changes are disabled until it can be verified.";
        }
        _initialized = true;
        return Current;
    }

    private StartupSettingsResult SetCore(bool enabled)
    {
        if (!_canChange) return Current;
        bool previous = _launchOnLogin;
        if (enabled == previous) return Current;

        try
        {
            _startup.SetEnabled(enabled);
        }
        catch (Exception error) when (IsOperationFailure(error))
        {
            _message = "Windows couldn't update the sign-in startup setting. Check account permissions and try again.";
            return Current;
        }

        try
        {
            // D-006 / OD-012: omitted first-run value preserves the committed acknowledgement.
            _revision = _store.Save(enabled, _revision);
            _launchOnLogin = enabled;
            _message = "Startup preference saved.";
            return Current;
        }
        catch (Exception saveFailure) when (IsOperationFailure(saveFailure))
        {
            try
            {
                _startup.SetEnabled(previous);
                _message = "Startup preference couldn't be saved, so the Windows startup change was reverted. Check local app-data access and try again.";
            }
            catch (Exception rollbackFailure) when (IsOperationFailure(rollbackFailure))
            {
                try { _launchOnLogin = _startup.IsEnabled(); }
                catch (Exception readFailure) when (IsOperationFailure(readFailure)) { _canChange = false; }
                _canChange = false;
                _message = "Startup preference couldn't be saved and Windows couldn't be restored to its previous startup state. Review Windows sign-in startup settings before retrying.";
            }
            return Current;
        }
    }

    private StartupSettingsResult SetAudioReactiveWaveformCore(bool enabled)
    {
        if (!_canChangeWaveform) return Current;
        if (enabled == _audioReactiveWaveform) return Current;

        try
        {
            _revision = _store.Save(_launchOnLogin, _revision, firstRunCompleted: null, audioReactiveWaveform: enabled);
            _audioReactiveWaveform = enabled;
            _message = "Waveform preference saved.";
            return Current;
        }
        catch (Exception saveFailure) when (IsOperationFailure(saveFailure))
        {
            _message = "Waveform preference couldn't be saved. Check local app-data access and try again.";
            return Current;
        }
    }

    private StartupSettingsResult SetStatusPopupsCore(bool enabled)
    {
        if (!_canChangeStatusPopups) return Current;
        if (enabled == _statusPopups) return Current;

        try
        {
            _revision = _store.Save(_launchOnLogin, _revision, firstRunCompleted: null,
                audioReactiveWaveform: null, statusPopups: enabled);
            _statusPopups = enabled;
            _message = "Status notifications preference saved.";
            return Current;
        }
        catch (Exception saveFailure) when (IsOperationFailure(saveFailure))
        {
            _message = "Status notification preference couldn't be saved. Check local app-data access and try again.";
            return Current;
        }
    }

    private StartupSettingsResult SetCustomizationCore(CustomizationUpdate update)
    {
        if (!_canChangeCustomization) return Current;
        AccentTheme nextAccent = update._accentTheme ?? _accentTheme;
        TaskbarWidthMode nextWidth = update._taskbarWidth ?? _taskbarWidth;
        int nextDelay = update._autoDismissDelayMs ?? _autoDismissDelayMs;
        if (nextAccent == _accentTheme && nextWidth == _taskbarWidth && nextDelay == _autoDismissDelayMs)
            return Current;

        var nextCustomization = new CustomizationSettings(nextAccent, nextWidth, nextDelay);
        try
        {
            _revision = _store.Save(_launchOnLogin, _revision, firstRunCompleted: null,
                audioReactiveWaveform: null, statusPopups: null, customization: nextCustomization);
            _accentTheme = nextAccent;
            _taskbarWidth = nextWidth;
            _autoDismissDelayMs = nextDelay;
            _message = "Interface customization saved.";
            return Current;
        }
        catch (Exception saveFailure) when (IsOperationFailure(saveFailure))
        {
            _message = "Interface customization couldn't be saved. Check local app-data access and try again.";
            return Current;
        }
    }

    private StartupSettingsResult Current => new(_launchOnLogin, _canChange, _message,
        _audioReactiveWaveform, _canChangeWaveform, _statusPopups, _canChangeStatusPopups,
        _accentTheme, _taskbarWidth, _autoDismissDelayMs, _canChangeCustomization);

    private readonly record struct CustomizationUpdate(
        AccentTheme? _accentTheme = null,
        TaskbarWidthMode? _taskbarWidth = null,
        int? _autoDismissDelayMs = null);

    private static bool IsOperationFailure(Exception error) => error is IOException or UnauthorizedAccessException
        or SecurityException or InvalidDataException;
}
