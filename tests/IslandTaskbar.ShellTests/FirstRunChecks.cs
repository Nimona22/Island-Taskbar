using IslandTaskbar.Models;
using IslandTaskbar.Persistence;
using IslandTaskbar.Services;

internal static class FirstRunChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "IslandTaskbar.FirstRunTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new SettingsFileService(root);
            string path = Path.Combine(root, "settings.json");
            check(!store.Load().Settings.FirstRunCompleted, "US-000 missing settings default to incomplete");
            int prompts = 0, acquisitions = 0;
            bool acknowledge = false;
            var gate = new FirstRunCoordinator(store, (writable, warning) => { prompts++; return Task.FromResult(acknowledge); });
            async Task<bool> Startup(bool native)
            {
                if (!await gate.ConfirmStartupAsync(native)) return false;
                if (native) acquisitions++;
                return true;
            }
            check(await Startup(false) && prompts == 0 && !File.Exists(path), "US-000 preview neither prompts nor writes");
            check(!await Startup(true) && prompts == 1 && acquisitions == 0 && !File.Exists(path), "US-000 Cancel prevents acquisition and persistence");
            await File.WriteAllTextAsync(path, "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":true}}");
            check(store.Load().CanWrite && store.Load().Settings.LaunchOnLogin && !store.Load().Settings.FirstRunCompleted,
                "US-000 legacy v1 preserves startup and defaults incomplete");
            acknowledge = true;
            check(await Startup(true) && acquisitions == 1 && prompts == 2 && store.Load().Settings.FirstRunCompleted && store.Load().Settings.LaunchOnLogin,
                "US-000 acknowledgement commits completion preserving startup before acquisition");
            check(await Startup(true) && acquisitions == 2 && prompts == 2, "US-000 second replacement launch skips prompt");
            store.Save(false, store.Load().Revision);
            check(store.Load().Settings.FirstRunCompleted && !store.Load().Settings.LaunchOnLogin,
                "US-000 saving startup preserves completion across reload");
            check(Directory.GetFiles(root, "*.tmp").Length == 0, "US-000 atomic saves leave no temporary files");
            string[] invalid = { "{", "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"unknown\":true}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"firstRun\":{\"completed\":true,\"other\":false}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"firstRun\":{\"completed\":true,\"completed\":false}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"firstRun\":{\"completed\":\"true\"}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"firstRun\":{}}",
                "{\"schemaVersion\":1,\"firstRun\":{\"completed\":true}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"firstRun\":null}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"firstRun\":{\"completed\":true},\"firstRun\":{\"completed\":true}}" };
            foreach (string json in invalid)
            {
                await File.WriteAllTextAsync(path, json);
                bool warned = false;
                var readOnly = new FirstRunCoordinator(store, (canWrite, warning) => { warned = !canWrite && warning is not null; return Task.FromResult(true); });
                check(!store.Load().CanWrite && await readOnly.ConfirmStartupAsync(true) && warned && await File.ReadAllTextAsync(path) == json,
                    "US-000 invalid/unknown data prompts read-only and stays byte-preserved: " + Array.IndexOf(invalid, json));
            }
            File.Delete(path);
            var conflicting = new FirstRunCoordinator(store, async (_, _) => { await File.WriteAllTextAsync(path, "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":true}}"); return true; });
            check(await conflicting.ConfirmStartupAsync(true) && !store.Load().Settings.FirstRunCompleted && store.Load().Settings.LaunchOnLogin,
                "US-000 revision conflict proceeds safely without overwriting external settings");
            await File.WriteAllTextAsync(path, "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":true}}");
            var corruptedDuringPrompt = new FirstRunCoordinator(store, async (_, _) =>
            {
                await File.WriteAllTextAsync(path, "{\"schemaVersion\":99}");
                return true;
            });
            check(await corruptedDuringPrompt.ConfirmStartupAsync(true) && await File.ReadAllTextAsync(path) == "{\"schemaVersion\":99}",
                "US-000 data becoming invalid during prompt is preserved without crashing startup");
            var failing = new FirstRunCoordinator(new FailingStore(), (_, _) => Task.FromResult(true));
            check(await failing.ConfirmStartupAsync(true), "US-000 expected save failure does not crash acknowledged startup");
        }
        finally { Directory.Delete(root, true); }
    }
    private sealed class FailingStore : ISettingsFileStore
    {
        public SettingsLoadResult Load() => new(Settings.Defaults, true, null, null);
        public string Save(bool launchOnLogin, string? expectedRevision, bool? firstRunCompleted = null) => throw new IOException("Injected storage failure");
    }
}
