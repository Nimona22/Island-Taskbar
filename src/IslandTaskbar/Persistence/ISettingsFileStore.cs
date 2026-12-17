using IslandTaskbar.Models;

namespace IslandTaskbar.Persistence;

internal interface ISettingsFileStore
{
    SettingsLoadResult Load();
    string Save(bool launchOnLogin, string? expectedRevision, bool? firstRunCompleted = null);
    string Save(bool launchOnLogin, string? expectedRevision, bool? firstRunCompleted, bool? audioReactiveWaveform)
        => Save(launchOnLogin, expectedRevision, firstRunCompleted);
}
