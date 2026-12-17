namespace IslandTaskbar.Models;

/// <summary>Persisted, implemented user preferences. Schema v1 includes login startup, optional first-run completion (D-006 / OD-012), optional visualization preferences (US-023), and optional temporary status notification preferences (US-026).</summary>
internal sealed record Settings(int SchemaVersion, bool LaunchOnLogin, bool FirstRunCompleted = false, bool AudioReactiveWaveform = true, bool StatusPopups = true)
{
    internal static Settings Defaults => new(1, false, false, true, true);
}

internal sealed record SettingsLoadResult(Settings Settings, bool CanWrite, string? Message, string? Revision);

internal sealed record StartupSettingsResult(bool LaunchOnLogin, bool CanChange, string? Message,
    bool AudioReactiveWaveform = true, bool CanChangeWaveform = true,
    bool StatusPopups = true, bool CanChangeStatusPopups = true);
