using IslandTaskbar.Models;

namespace IslandTaskbar.Persistence;

internal interface ISettingsFileStore
{
    SettingsLoadResult Load();
    string Save(bool launchOnLogin, string? expectedRevision, bool? firstRunCompleted = null);
    string Save(bool launchOnLogin, string? expectedRevision, bool? firstRunCompleted, bool? audioReactiveWaveform)
        => Save(launchOnLogin, expectedRevision, firstRunCompleted);
    string Save(bool launchOnLogin, string? expectedRevision, bool? firstRunCompleted, bool? audioReactiveWaveform, bool? statusPopups = null)
        => Save(launchOnLogin, expectedRevision, firstRunCompleted, audioReactiveWaveform);
    string Save(bool launchOnLogin, string? expectedRevision, bool? firstRunCompleted, bool? audioReactiveWaveform, bool? statusPopups, CustomizationSettings? customization)
        => Save(launchOnLogin, expectedRevision, firstRunCompleted, audioReactiveWaveform, statusPopups);
}
