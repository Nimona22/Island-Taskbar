using System.Text;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Models;
using IslandTaskbar.Persistence;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

internal static class StartupSettingsChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "IslandTaskbar.SettingsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            check(WindowsStartupRegistration.BuildCommand(@"C:\Program Files\IslandTaskbar\IslandTaskbar.exe") ==
                "\"C:\\Program Files\\IslandTaskbar\\IslandTaskbar.exe\" --native-taskbar",
                "startup command preserves executable paths with spaces and enters taskbar replacement mode");

            var files = new SettingsFileService(root);
            var missing = files.Load();
            check(missing.CanWrite && !missing.Settings.LaunchOnLogin && !missing.Settings.FirstRunCompleted && missing.Revision is null &&
                !File.Exists(Path.Combine(root, "settings.json")),
                "missing settings load safe defaults without creating a file");

            string revision = files.Save(true, missing.Revision);
            string json = await File.ReadAllTextAsync(Path.Combine(root, "settings.json"));
            var reloaded = files.Load();
            check(json.Contains("\"schemaVersion\":1", StringComparison.Ordinal) &&
                json.Contains("\"launchOnLogin\":true", StringComparison.Ordinal) &&
                reloaded.CanWrite && reloaded.Settings.LaunchOnLogin && reloaded.Revision == revision,
                "startup preference persists in a versioned settings file and reloads");

            string conflictRoot = Path.Combine(root, "conflict");
            var conflictStore = new SettingsFileService(conflictRoot);
            string oldRevision = conflictStore.Save(false, null);
            string externalDocument = "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":true}}";
            await File.WriteAllTextAsync(Path.Combine(conflictRoot, "settings.json"), externalDocument,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            bool conflictRejected = false;
            try { conflictStore.Save(false, oldRevision); }
            catch (IOException) { conflictRejected = true; }
            check(conflictRejected && await File.ReadAllTextAsync(Path.Combine(conflictRoot, "settings.json")) == externalDocument,
                "stale preference revisions cannot overwrite a newer settings file");

            string settingsPath = Path.Combine(root, "settings.json");
            string invalid = "{\"schemaVersion\":99,\"startup\":{\"launchOnLogin\":true}}";
            await File.WriteAllTextAsync(settingsPath, invalid, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            var unsupported = files.Load();
            bool rejectedSave = false;
            try { files.Save(false, unsupported.Revision); }
            catch (InvalidDataException) { rejectedSave = true; }
            check(!unsupported.CanWrite && rejectedSave &&
                await File.ReadAllTextAsync(settingsPath) == invalid,
                "unsupported settings stay read-only and are preserved");

            string serviceRoot = Path.Combine(root, "service");
            var startup = new FakeStartupRegistration();
            var state = new SettingsViewModel(new SettingsService(new SettingsFileService(serviceRoot), startup));
            await state.InitializeAsync();
            check(!state.LaunchOnLogin && state.CanChangeStartup, "settings start from the actual disabled startup registration");
            await state.SetLaunchOnLoginAsync(true);
            check(state.LaunchOnLogin && startup.Enabled && new SettingsFileService(serviceRoot).Load().Settings.LaunchOnLogin,
                "enabling startup registers sign-in launch and persists the matching preference");

            var restarted = new SettingsViewModel(new SettingsService(new SettingsFileService(serviceRoot), startup));
            await restarted.InitializeAsync();
            check(restarted.LaunchOnLogin && restarted.CanChangeStartup,
                "startup state survives a new settings-service lifetime");
            await restarted.SetLaunchOnLoginAsync(false);
            check(!restarted.LaunchOnLogin && !startup.Enabled && !new SettingsFileService(serviceRoot).Load().Settings.LaunchOnLogin,
                "disabling startup removes the owned registration and persists the preference");

            string failureRoot = Path.Combine(root, "registration-failure");
            var failingStartup = new FakeStartupRegistration { SetFailure = new IOException("Injected registration failure.") };
            var failedToggle = new SettingsViewModel(new SettingsService(new SettingsFileService(failureRoot), failingStartup));
            await failedToggle.InitializeAsync();
            await failedToggle.SetLaunchOnLoginAsync(true);
            check(!failedToggle.LaunchOnLogin && !failingStartup.Enabled &&
                !new SettingsFileService(failureRoot).Load().Settings.LaunchOnLogin &&
                failedToggle.HasStatus && failedToggle.StatusText.Contains("couldn't update", StringComparison.OrdinalIgnoreCase),
                "startup registration failure leaves the preference unchanged and reports the failure");

            string persistenceFailureRoot = Path.Combine(root, "persistence-failure");
            var persistence = new FailingSettingsStore(new SettingsFileService(persistenceFailureRoot));
            var rollbackStartup = new FakeStartupRegistration();
            var failedSave = new SettingsViewModel(new SettingsService(persistence, rollbackStartup));
            await failedSave.InitializeAsync();
            await failedSave.SetLaunchOnLoginAsync(true);
            check(!failedSave.LaunchOnLogin && !rollbackStartup.Enabled && persistence.SaveAttempts == 1 &&
                failedSave.HasStatus && failedSave.StatusText.Contains("reverted", StringComparison.OrdinalIgnoreCase),
                "settings persistence failure rolls back startup registration and reports the failure");

            var uncertainStartup = new FakeStartupRegistration { FailDisable = true };
            var uncertainPersistence = new FailingSettingsStore(new SettingsFileService(Path.Combine(root, "rollback-failure")));
            var uncertain = new SettingsViewModel(new SettingsService(uncertainPersistence, uncertainStartup));
            await uncertain.InitializeAsync();
            await uncertain.SetLaunchOnLoginAsync(true);
            check(uncertainStartup.Enabled && !uncertain.CanChangeStartup && uncertain.HasStatus &&
                uncertain.StatusText.Contains("couldn't be restored", StringComparison.OrdinalIgnoreCase),
                "failed rollback reports uncertain Windows startup state without claiming success");

            int exitRequests = 0;
            var exitState = new SettingsViewModel(new SettingsService(new SettingsFileService(Path.Combine(root, "exit")), new FakeStartupRegistration()));
            exitState.ExitRequested += (_, _) => exitRequests++;
            exitState.RequestExit();
            check(exitRequests == 1, "Settings exit action requests the window's existing safe-close path");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FakeStartupRegistration : IStartupRegistration
    {
        internal bool Enabled { get; private set; }
        internal Exception? SetFailure { get; init; }
        internal bool FailDisable { get; init; }
        public bool IsEnabled() => Enabled;
        public void SetEnabled(bool enabled)
        {
            if (SetFailure is not null) throw SetFailure;
            if (!enabled && FailDisable) throw new IOException("Injected startup rollback failure.");
            Enabled = enabled;
        }
    }

    private sealed class FailingSettingsStore(ISettingsFileStore inner) : ISettingsFileStore
    {
        internal int SaveAttempts { get; private set; }
        public SettingsLoadResult Load() => inner.Load();
        public string Save(bool launchOnLogin, string? expectedRevision, bool? firstRunCompleted = null)
        {
            SaveAttempts++;
            throw new IOException("Injected settings persistence failure.");
        }
    }
}
