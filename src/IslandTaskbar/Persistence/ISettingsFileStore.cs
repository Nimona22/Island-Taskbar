using IslandTaskbar.Models;

namespace IslandTaskbar.Persistence;

internal interface ISettingsFileStore
{
    SettingsLoadResult Load();
    string Save(bool launchOnLogin, string? expectedRevision, bool? firstRunCompleted = null);
}
