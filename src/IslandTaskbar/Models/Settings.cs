namespace IslandTaskbar.Models;

internal enum AccentTheme
{
    Default,
    SystemAccent,
    OceanBlue
}

internal enum TaskbarWidthMode
{
    Compact,
    Wide
}

internal sealed record CustomizationSettings(
    AccentTheme AccentTheme = AccentTheme.Default,
    TaskbarWidthMode TaskbarWidth = TaskbarWidthMode.Compact,
    int AutoDismissDelayMs = 1500)
{
    internal static CustomizationSettings Defaults => new();
    internal static bool IsValidAutoDismissDelayMs(int delayMs) => delayMs is 1000 or 1500 or 3000;
}

/// <summary>Persisted, implemented user preferences. Schema v1 includes login startup, optional first-run completion (D-006 / OD-012), optional visualization preferences (US-023), optional temporary status notification preferences (US-026), and optional interface customization (US-027).</summary>
internal sealed record Settings(int SchemaVersion, bool LaunchOnLogin, bool FirstRunCompleted = false, bool AudioReactiveWaveform = true, bool StatusPopups = true, CustomizationSettings? Customization = null)
{
    internal CustomizationSettings EffectiveCustomization => Customization ?? CustomizationSettings.Defaults;
    internal static Settings Defaults => new(1, false, false, true, true, CustomizationSettings.Defaults);
}

internal sealed record SettingsLoadResult(Settings Settings, bool CanWrite, string? Message, string? Revision);

internal sealed record StartupSettingsResult(bool LaunchOnLogin, bool CanChange, string? Message,
    bool AudioReactiveWaveform = true, bool CanChangeWaveform = true,
    bool StatusPopups = true, bool CanChangeStatusPopups = true,
    AccentTheme AccentTheme = AccentTheme.Default,
    TaskbarWidthMode TaskbarWidth = TaskbarWidthMode.Compact,
    int AutoDismissDelayMs = 1500,
    bool CanChangeCustomization = true);
