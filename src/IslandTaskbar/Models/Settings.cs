namespace IslandTaskbar.Models;

/// <summary>Persisted, implemented user preferences. Schema v1 includes login startup and optional first-run completion (D-006 / OD-012).</summary>
internal sealed record Settings(int SchemaVersion, bool LaunchOnLogin, bool FirstRunCompleted = false)
{
    internal static Settings Defaults => new(1, false);
}

internal sealed record SettingsLoadResult(Settings Settings, bool CanWrite, string? Message, string? Revision);

internal sealed record StartupSettingsResult(bool LaunchOnLogin, bool CanChange, string? Message);
