using System.Collections.Immutable;
using IslandTaskbar.Adapters.Implementations;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using IslandTaskbar.Persistence;
using IslandTaskbar.Services;

static class TaskbarPinImportChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "IslandTaskbar.PinImportTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            // 1. Missing directory safely returns empty list.
            string missingDir = Path.Combine(tempRoot, "does-not-exist");
            var missingReader = new Win32NativeTaskbarPinsReader(missingDir);
            check(missingReader.ReadPinnedShortcuts().Count == 0,
                "missing native taskbar pin directory returns an empty list safely");

            // 2. Top-level *.lnk only, sorted deterministically by name, skipping IslandTaskbar.lnk and renamed self shortcuts.
            string shortcutsDir = Path.Combine(tempRoot, "TaskBar");
            string nestedDir = Path.Combine(shortcutsDir, "Nested");
            Directory.CreateDirectory(nestedDir);
            string zulu = Path.Combine(shortcutsDir, "Zulu.lnk");
            string alpha = Path.Combine(shortcutsDir, "alpha.lnk");
            string selfNamed = Path.Combine(shortcutsDir, "IslandTaskbar.lnk");
            string selfRenamed = Path.Combine(shortcutsDir, "CustomSelf.lnk");
            string nonShortcut = Path.Combine(shortcutsDir, "Readme.txt");
            string nestedShortcut = Path.Combine(nestedDir, "Nested.lnk");
            foreach (string path in new[] { zulu, alpha, selfNamed, selfRenamed, nonShortcut, nestedShortcut })
                await File.WriteAllTextAsync(path, string.Empty);

            var reader = new Win32NativeTaskbarPinsReader(
                shortcutsDir,
                fullPath => string.Equals(Path.GetFileName(fullPath), "CustomSelf.lnk", StringComparison.OrdinalIgnoreCase));
            IReadOnlyList<LaunchReference> read = reader.ReadPinnedShortcuts();
            check(read.Count == 2
                && read[0] == new LaunchReference(LaunchReferenceKind.Shortcut, Path.GetFullPath(alpha))
                && read[1] == new LaunchReference(LaunchReferenceKind.Shortcut, Path.GetFullPath(zulu)),
                "reader returns sorted top-level .lnk shortcuts and skips IslandTaskbar.lnk, renamed self shortcuts, non-.lnk files, and subdirectories");

            // 3. ImportMissingPinsAsync imports valid non-duplicate shortcuts atomically when pins.json is Missing.
            string missingStoreRoot = Path.Combine(tempRoot, "store-missing");
            var missingStore = new PinsFileService(missingStoreRoot);
            var resolver = new FakeResolver(path =>
            {
                string name = Path.GetFileNameWithoutExtension(path);
                if (name.Equals("Invalid", StringComparison.OrdinalIgnoreCase))
                    return new ApplicationResolutionResult(ApplicationResolutionStatus.Unsupported, null, "Unsupported shortcut");
                if (name.Equals("DuplicateOfAlpha", StringComparison.OrdinalIgnoreCase))
                    return new ApplicationResolutionResult(
                        ApplicationResolutionStatus.Available,
                        new ApplicationDetails(
                            new LaunchReference(LaunchReferenceKind.Shortcut, Path.GetFullPath(alpha)),
                            "Alpha",
                            null,
                            null));
                return new ApplicationResolutionResult(
                    ApplicationResolutionStatus.Available,
                    new ApplicationDetails(
                        new LaunchReference(LaunchReferenceKind.Shortcut, Path.GetFullPath(path)),
                        name,
                        null,
                        null));
            });
            using var windowService = new WindowManagerService(new FakeWindowSystem());
            await using (var manager = new PinManagerService(missingStore, resolver, windowService, reader))
            {
                PinsLoadResult initial = await manager.InitializeAsync(CancellationToken.None);
                check(initial.Status == PinsLoadStatus.Missing && manager.LoadStatus == PinsLoadStatus.Missing,
                    "missing pins.json initializes with PinsLoadStatus.Missing");

                var candidates = new List<LaunchReference>
                {
                    new(LaunchReferenceKind.Shortcut, Path.GetFullPath(alpha)),
                    new(LaunchReferenceKind.Shortcut, Path.Combine(shortcutsDir, "Invalid.lnk")),
                    new(LaunchReferenceKind.Shortcut, Path.Combine(shortcutsDir, "DuplicateOfAlpha.lnk")),
                    new(LaunchReferenceKind.Shortcut, Path.GetFullPath(zulu))
                };
                PinMutationResult importResult = await manager.ImportMissingPinsAsync(candidates, CancellationToken.None);
                check(importResult.Status == PinMutationStatus.Saved
                    && manager.LoadStatus == PinsLoadStatus.Loaded
                    && manager.Current.Pins.Length == 2
                    && manager.Current.Pins[0].DisplayName == "alpha"
                    && manager.Current.Pins[1].DisplayName == "Zulu"
                    && manager.Current.Pins[0].Order == 0
                    && manager.Current.Pins[1].Order == 1
                    && manager.Current.RuntimeStates.Count == 2
                    && File.Exists(Path.Combine(missingStoreRoot, "pins.json")),
                    "ImportMissingPinsAsync imports valid non-duplicate shortcuts once when pins.json is Missing and populates RuntimeStates");

                // Calling ImportMissingPinsAsync again must refuse after Loaded.
                var extra = new[] { new LaunchReference(LaunchReferenceKind.Shortcut, Path.Combine(shortcutsDir, "Extra.lnk")) };
                PinMutationResult secondAttempt = await manager.ImportMissingPinsAsync(extra, CancellationToken.None);
                check(secondAttempt.Status == PinMutationStatus.Unchanged && manager.Current.Pins.Length == 2,
                    "ImportMissingPinsAsync refuses to import once pins.json has been saved (Loaded)");
            }

            // 4. ImportMissingPinsAsync MUST refuse when pins.json already exists even if empty [].
            string existingEmptyRoot = Path.Combine(tempRoot, "store-empty");
            Directory.CreateDirectory(existingEmptyRoot);
            string existingEmptyPath = Path.Combine(existingEmptyRoot, "pins.json");
            const string emptyJson = "{\"schemaVersion\":1,\"pins\":[]}";
            await File.WriteAllTextAsync(existingEmptyPath, emptyJson);
            var existingStore = new PinsFileService(existingEmptyRoot);
            await using (var manager = new PinManagerService(existingStore, resolver, windowService, reader))
            {
                PinsLoadResult loaded = await manager.InitializeAsync(CancellationToken.None);
                check(loaded.Status == PinsLoadStatus.Loaded && manager.Current.Pins.Length == 0,
                    "existing empty pins.json initializes with PinsLoadStatus.Loaded");

                PinMutationResult refused = await manager.ImportMissingPinsAsync(read, CancellationToken.None);
                check(refused.Status == PinMutationStatus.Unchanged
                    && manager.Current.Pins.Length == 0
                    && await File.ReadAllTextAsync(existingEmptyPath) == emptyJson,
                    "ImportMissingPinsAsync refuses to overwrite an existing empty pins.json");

                // 5. Manual ImportNativePinsAsync imports on demand even when pins.json already exists (Loaded).
                PinMutationResult manual = await manager.ImportNativePinsAsync(CancellationToken.None);
                check(manual.Status == PinMutationStatus.Saved
                    && manager.Current.Pins.Length == 2
                    && manual.Message == "Imported 2 Windows taskbar pins.",
                    "manual ImportNativePinsAsync imports valid pins on demand even when pins.json already exists");

                // Running manual import again skips all duplicates cleanly.
                PinMutationResult repeat = await manager.ImportNativePinsAsync(CancellationToken.None);
                check(repeat.Status == PinMutationStatus.Unchanged
                    && manager.Current.Pins.Length == 2
                    && repeat.Message == "No new Windows taskbar pins to import.",
                    "manual ImportNativePinsAsync skips already-pinned shortcuts idempotently");
            }

            // 6. Missing reader reports InvalidSource instead of silent no-op.
            await using (var noReaderManager = new PinManagerService(new PinsFileService(Path.Combine(tempRoot, "store-noreader")), resolver, windowService))
            {
                await noReaderManager.InitializeAsync(CancellationToken.None);
                PinMutationResult unavailable = await noReaderManager.ImportNativePinsAsync(CancellationToken.None);
                check(unavailable.Status == PinMutationStatus.InvalidSource && !string.IsNullOrEmpty(unavailable.Message),
                    "ImportNativePinsAsync without reader returns InvalidSource with a clear message");
            }
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch (IOException) { }
        }
    }

    private sealed class FakeResolver : IApplicationResolver
    {
        private readonly Func<string, ApplicationResolutionResult> _resolve;
        public FakeResolver(Func<string, ApplicationResolutionResult> resolve) => _resolve = resolve;
        public Task<ApplicationResolutionResult> ResolveAsync(LaunchReference source, CancellationToken cancellationToken) =>
            Task.FromResult(_resolve(source.Value));
        public Task<ApplicationWindowIdentityResult> IdentifyWindowAsync(RunningWindowId runningWindowId, CancellationToken cancellationToken) =>
            Task.FromResult(new ApplicationWindowIdentityResult(ApplicationResolutionStatus.Missing, null, null));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeWindowSystem : IWindowSystem
    {
        public event EventHandler? WindowsChanged { add { } remove { } }
        public void Initialize() { }
        public Task<IReadOnlyList<RunningWindow>> EnumerateAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RunningWindow>>(Array.Empty<RunningWindow>());
        public Task<WindowActivationResult> ActivateAsync(RunningWindow window, CancellationToken cancellationToken) =>
            Task.FromResult(WindowActivationResult.Unavailable);
        public Task<bool> MinimizeWindowAsync(RunningWindowId id, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<bool> CloseWindowAsync(RunningWindowId id, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<bool> EndTaskAsync(RunningWindowId id, CancellationToken cancellationToken) => Task.FromResult(false);
        public void Dispose() { }
    }
}
