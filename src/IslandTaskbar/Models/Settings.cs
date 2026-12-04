namespace IslandTaskbar.Models;

/// <summary>Persisted, implemented user preferences. Schema v1 intentionally contains only login startup.</summary>
internal sealed record Settings(int SchemaVersion, bool LaunchOnLogin)
{
    internal static Settings Defaults => new(1, false);
}

internal sealed record SettingsLoadResult(Settings Settings, bool CanWrite, string? Message, string? Revision);

internal sealed record StartupSettingsResult(bool LaunchOnLogin, bool CanChange, string? Message);
