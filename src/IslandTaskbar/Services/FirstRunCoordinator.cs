using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text.Json;
using System.Threading.Tasks;
using IslandTaskbar.Persistence;

namespace IslandTaskbar.Services;

/// <summary>D-006 / OD-012: obtain informed consent before creating native-taskbar ownership.</summary>
internal sealed class FirstRunCoordinator
{
    private readonly ISettingsFileStore _store;
    private readonly Func<bool, string?, Task<bool>> _prompt;

    internal FirstRunCoordinator(ISettingsFileStore store, Func<bool, string?, Task<bool>> prompt)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _prompt = prompt ?? throw new ArgumentNullException(nameof(prompt));
    }

    internal async Task<bool> ConfirmStartupAsync(bool requiresNativeTaskbar)
    {
        if (!requiresNativeTaskbar) return true;
        var loaded = await Task.Run(_store.Load);
        if (loaded.CanWrite && loaded.Settings.FirstRunCompleted) return true;
        if (!await _prompt(loaded.CanWrite, loaded.Message)) return false;
        if (loaded.CanWrite)
        {
            try { await Task.Run(() => _store.Save(loaded.Settings.LaunchOnLogin, loaded.Revision, firstRunCompleted: true)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or JsonException or InvalidDataException)
            {
                // Consent applies to this launch even if storage/revision checks prevent remembering it.
                Debug.WriteLine($"First-run acknowledgement could not be saved; it will be requested again: {error.GetType().Name} (0x{error.HResult:X8}).");
            }
        }
        return true;
    }
}

