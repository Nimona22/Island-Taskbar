using System.Text;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Controllers;
using IslandTaskbar.Models;
using IslandTaskbar.Persistence;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

internal static class CustomizationChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "IslandTaskbar.CustomizationTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // 1. Schema defaults on omission
            var files = new SettingsFileService(root);
            var missing = files.Load();
            check(missing.CanWrite
                && missing.Settings.EffectiveCustomization.AccentTheme == AccentTheme.Default
                && missing.Settings.EffectiveCustomization.TaskbarWidth == TaskbarWidthMode.Compact
                && missing.Settings.EffectiveCustomization.AutoDismissDelayMs == 1500,
                "missing settings file defaults customization to Default / Compact / 1500ms");

            string omittedRoot = Path.Combine(root, "omitted");
            Directory.CreateDirectory(omittedRoot);
            await File.WriteAllTextAsync(Path.Combine(omittedRoot, "settings.json"),
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":true}}",
                new UTF8Encoding(false));
            var omitted = new SettingsFileService(omittedRoot).Load();
            check(omitted.CanWrite
                && omitted.Settings.LaunchOnLogin
                && omitted.Settings.EffectiveCustomization.AccentTheme == AccentTheme.Default
                && omitted.Settings.EffectiveCustomization.TaskbarWidth == TaskbarWidthMode.Compact
                && omitted.Settings.EffectiveCustomization.AutoDismissDelayMs == 1500,
                "settings without customization section default to Default / Compact / 1500ms");

            // 2. Strict validation preserving original bytes
            string[] invalidPayloads =
            {
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"customization\":{\"accentTheme\":\"purple\",\"taskbarWidth\":\"compact\",\"autoDismissDelayMs\":1500}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"customization\":{\"accentTheme\":\"default\",\"taskbarWidth\":\"ultra\",\"autoDismissDelayMs\":1500}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"customization\":{\"accentTheme\":\"default\",\"taskbarWidth\":\"compact\",\"autoDismissDelayMs\":2000}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"customization\":{\"accentTheme\":123}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"customization\":{\"autoDismissDelayMs\":\"1500\"}}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"customization\":\"ocean\"}",
                "{\"schemaVersion\":1,\"startup\":{\"launchOnLogin\":false},\"customization\":{\"accentTheme\":\"ocean\",\"extra\":true}}"
            };
            for (int i = 0; i < invalidPayloads.Length; i++)
            {
                string badDir = Path.Combine(root, $"bad-{i}");
                Directory.CreateDirectory(badDir);
                string badPath = Path.Combine(badDir, "settings.json");
                await File.WriteAllTextAsync(badPath, invalidPayloads[i], new UTF8Encoding(false));
                var badStore = new SettingsFileService(badDir);
                var badLoad = badStore.Load();
                check(!badLoad.CanWrite && badLoad.Revision is null
                    && await File.ReadAllTextAsync(badPath) == invalidPayloads[i],
                    $"invalid customization payload #{i + 1} loads read-only and preserves user bytes");
            }

            // 3. Roundtrip persistence & preservation of existing preferences
            string serviceDir = Path.Combine(root, "service");
            var store = new SettingsFileService(serviceDir);
            string rev0 = store.Save(true, null, firstRunCompleted: true, audioReactiveWaveform: false, statusPopups: false);
            var startup = new FakeStartupRegistration { Enabled = true };
            var vm = new SettingsViewModel(new SettingsService(store, startup));
            await vm.InitializeAsync();
            check(vm.CanChangeCustomization && vm.AccentTheme == AccentTheme.Default
                && vm.TaskbarWidth == TaskbarWidthMode.Compact && vm.AutoDismissDelayMs == 1500,
                "SettingsViewModel initializes customization defaults");

            await vm.SetAccentThemeAsync(AccentTheme.OceanBlue);
            await vm.SetTaskbarWidthAsync(TaskbarWidthMode.Wide);
            await vm.SetAutoDismissDelayMsAsync(3000);
            check(vm.AccentTheme == AccentTheme.OceanBlue
                && vm.TaskbarWidth == TaskbarWidthMode.Wide
                && vm.AutoDismissDelayMs == 3000
                && vm.HasStatus,
                "SettingsViewModel mutates accent, width, and auto-dismiss delay");

            var reloaded = new SettingsFileService(serviceDir).Load();
            check(reloaded.CanWrite
                && reloaded.Settings.LaunchOnLogin
                && reloaded.Settings.FirstRunCompleted
                && !reloaded.Settings.AudioReactiveWaveform
                && !reloaded.Settings.StatusPopups
                && reloaded.Settings.EffectiveCustomization.AccentTheme == AccentTheme.OceanBlue
                && reloaded.Settings.EffectiveCustomization.TaskbarWidth == TaskbarWidthMode.Wide
                && reloaded.Settings.EffectiveCustomization.AutoDismissDelayMs == 3000,
                "customization mutations roundtrip across restart without clobbering startup/firstRun/waveform/statusPopups");

            // Mutating startup afterward preserves customization
            await vm.SetLaunchOnLoginAsync(false);
            var afterStartupChange = new SettingsFileService(serviceDir).Load();
            check(!afterStartupChange.Settings.LaunchOnLogin
                && afterStartupChange.Settings.EffectiveCustomization.AccentTheme == AccentTheme.OceanBlue
                && afterStartupChange.Settings.EffectiveCustomization.TaskbarWidth == TaskbarWidthMode.Wide
                && afterStartupChange.Settings.EffectiveCustomization.AutoDismissDelayMs == 3000,
                "startup mutation preserves saved customization settings");

            // 4. Host-width calculation (Compact stays 460, Wide requests 560 centered)
            var adapter = new FakeWindowAdapter { RasterizationScale = 1.0 };
            var display = new FakeDisplayService { Bounds = (0, 0, 1920, 1080) };
            using var controller = new IslandWindowController(adapter, display);
            controller.Initialize();
            check(adapter.Moves.Last() == (730, 0, 460, 200),
                "controller initializes centered at Compact 460 DIP host width");

            // First Wide layout frame triggers resize to 560, skips region due to stale MeasuredHostWidth=460
            int regionsBefore = adapter.RegionsSet;
            controller.UpdateSurfaceRegion(new IslandSurfaceLayoutEventArgs(
                20, 0, 520, 140, 24, 1.0, 0, null, 140, measuredHostWidth: 460, requestedHostWidth: 560));
            check(adapter.Moves.Last() == (680, 0, 560, 200) && adapter.RegionsSet == regionsBefore,
                "Wide mode expands host to 560 centered and waits for updated XAML measurement");

            // Second frame with MeasuredHostWidth=560 commits region
            controller.UpdateSurfaceRegion(new IslandSurfaceLayoutEventArgs(
                20, 0, 520, 140, 24, 1.0, 0, null, 140, measuredHostWidth: 560, requestedHostWidth: 560));
            check(adapter.RegionsSet == regionsBefore + 1,
                "Wide mode commits surface region once XAML reports 560 host width");

            // Compact / idle returns host width to 460
            controller.UpdateSurfaceRegion(new IslandSurfaceLayoutEventArgs(
                186, 0, 88, 26, 12, 1.0, 0, null, null, measuredHostWidth: 460, requestedHostWidth: null));
            check(adapter.Moves.Last().Width == 460,
                "collapsing from Wide restores 460 DIP host width");

            // 5. Viewport width clamping at high DPI / constrained screens
            check(IslandPrototypeGeometry.GetClampedPanelWidth(TaskbarWidthMode.Compact, 1920) == 420
                && IslandPrototypeGeometry.GetClampedPanelWidth(TaskbarWidthMode.Wide, 1920) == 520
                && IslandPrototypeGeometry.GetClampedPanelWidth(TaskbarWidthMode.Wide, 500) == 460
                && IslandPrototypeGeometry.GetClampedPanelWidth(TaskbarWidthMode.Wide, 300) == 260
                && IslandPrototypeGeometry.GetClampedPanelWidth(TaskbarWidthMode.Wide, 80) == IslandPrototypeGeometry.NotchWidth,
                "panel width clamps safely to constrained DIP viewport without clipping below NotchWidth");
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class FakeStartupRegistration : IStartupRegistration
    {
        public bool Enabled { get; set; }
        public bool IsEnabled() => Enabled;
        public void SetEnabled(bool enabled) => Enabled = enabled;
    }

    private sealed class FakeDisplayService : IDisplayService
    {
        public (int X, int Y, int Width, int Height) Bounds { get; set; }
        public (int X, int Y, int Width, int Height) GetPrimaryDisplayBounds() => Bounds;
    }

    private sealed class FakeWindowAdapter : IIslandWindowAdapter
    {
        public double RasterizationScale { get; set; } = 1.0;
        public List<(int X, int Y, int Width, int Height)> Moves { get; } = new();
        public int RegionsSet { get; private set; }
        public void ConfigureOverlay() { }
        public void ShowWithoutActivation() { }
        public void MoveAndResize(int x, int y, int width, int height) => Moves.Add((x, y, width, height));
        public void SetSurfaceRegion(int left, int top, int width, int height, int lowerCornerRadius, int upperCornerRadius = 0) => RegionsSet++;
        public void SetSurfacePolygon(int[] coordinates) => RegionsSet++;
        public void EnsureTopmost() { }
        public void Dispose() { }
    }
}
