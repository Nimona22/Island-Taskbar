using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Controllers;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

static class DisplayChecks
{
    public static void Run(Action<bool, string> check)
    {
        var display = new Display();
        var window = new Window();
        using var controller = new IslandWindowController(window, display);
        controller.Initialize();
        controller.UpdateSurfaceRegion(new(186, 0, 88, 26, 12, 1));
        display.Bounds = (0, 0, 2560, 1440);
        controller.UpdateSurfaceRegion(new(186, 0, 88, 26, 12, 1));
        check(window.Bounds == (1050, 0, 460, 200), "resolution change recenters unchanged-size host");
        display.Bounds = (-100, 80, 1921, 1080);
        controller.UpdateSurfaceRegion(new(186, 0, 88, 26, 12, 1));
        check(window.Bounds == (630, 80, 460, 200), "primary origin and odd width stay top-attached and centered");
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        {
            window.RasterizationScale = scale;
            controller.RefreshDisplay();
            int width = (int)Math.Ceiling(460 * scale);
            check(window.Bounds == (-100 + (1921 - width) / 2, 80, width, (int)Math.Ceiling(200 * scale)),
                $"{scale * 100}% host scales once and stays centered/top attached");
            int regions = window.Regions;
            controller.UpdateSurfaceRegion(new(186, 0, 88, 26, 12, scale, measuredHostWidth: 999));
            check(window.Regions == regions, $"{scale * 100}% rejects stale host-width measurement");
            controller.UpdateSurfaceRegion(new(186, 0, 88, 26, 12, scale, measuredHostWidth: 460));
            check(window.Regions == regions + 1 && window.Region == ((int)Math.Round(186 * scale), 0,
                (int)Math.Round(274 * scale) - (int)Math.Round(186 * scale), (int)Math.Round(26 * scale)),
                $"{scale * 100}% input region follows measured DIP surface");
            double row = TaskbarRowSizing.GetRowHeight(new[] { 46.0, 82.0, 60.0 }, 50);
            var viewports = TaskbarRowSizing.GetViewportHeights(row, row * 3, row, row, 200);
            check(row == 82 && viewports.Pins == 82 && viewports.Windows == 118,
                $"{scale * 100}% enlarged text retains measured row and scroll budget");
        }
        int before = window.Regions;
        controller.UpdateSurfaceRegion(new(186, 0, 88, 26, 12, 1));
        check(window.Regions == before && window.Bounds.Width == 920, "queued old-DPI geometry cannot revert current host");
        int moves = window.Moves;
        for (int i = 0; i < 100; i++) controller.RefreshDisplay();
        check(window.Moves == moves, "repeated unchanged display refresh never moves native host");
        display.Bounds = (0, 0, 500, 300);
        controller.RefreshDisplay();
        check(window.Bounds == (0, 0, 500, 300), "constrained host clamps to full primary bounds");
        foreach (var resolution in new[] { (1920, 1080), (2560, 1440) })
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        {
            display.Bounds = (0, 0, resolution.Item1, resolution.Item2);
            window.RasterizationScale = scale;
            controller.RefreshDisplay();
            check(window.Bounds.Y == 0 && Math.Abs(2 * window.Bounds.X + window.Bounds.Width - resolution.Item1) <= 1,
                $"{resolution.Item1}x{resolution.Item2} at {scale * 100}% centers within one physical pixel");
        }
        controller.UpdateSurfaceRegion(new(186, 0, 88, 26, 12, 2, hostHeight: 350, measuredHostWidth: 460));
        check(window.Bounds.Height == 700, "expanded content grows native host in physical pixels");
        controller.UpdateSurfaceRegion(new(186, 0, 88, 26, 12, 2, hostHeight: 200, measuredHostWidth: 999));
        check(window.Bounds.Height == 700, "stale host-width layout cannot shrink current expanded host");

        string tokenPath = Path.Combine(AppContext.BaseDirectory, "DisplayTokens.xaml");
        var tokens = System.Xml.Linq.XDocument.Load(tokenPath);
        double Token(string name) => double.Parse(tokens.Root!.Elements().Single(element =>
            element.Attributes().Any(attribute => attribute.Name.LocalName == "Key" && attribute.Value == name)).Value,
            System.Globalization.CultureInfo.InvariantCulture);
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        {
            check(Token("Taskbar.Icon.Size") * scale >= 20 * scale
                && Token("Taskbar.ShellAction.MinHeight") * scale >= 40 * scale
                && Token("Taskbar.Item.Height") * scale > Token("Taskbar.Icon.Size") * scale,
                $"{scale * 100}% actual icon and interaction tokens retain usable physical extents");
        }

        // Pure-function checks using synthetic caption-height cases (not actual Windows measurements).
        double minItemHeight = Token("Taskbar.Item.Height");
        double dominatedRow = TaskbarRowSizing.GetRowHeight(new[] { 40.0, 38.0 }, minItemHeight);
        check(minItemHeight == 50.0 && dominatedRow == 50.0,
            "synthetic caption-height case {40,38} is dominated by Taskbar.Item.Height minimum 50");

        var textScaleCases = new[]
        {
            (Label: "100%", Heights: new[] { 56.0, 62.0, 58.0 }, ExpectedRow: 62.0, Budget: 220.0),
            (Label: "150%", Heights: new[] { 68.0, 92.0, 74.0 }, ExpectedRow: 92.0, Budget: 220.0),
            (Label: "200%", Heights: new[] { 80.0, 118.0, 96.0 }, ExpectedRow: 118.0, Budget: 260.0),
        };
        foreach (var tc in textScaleCases)
        {
            double cellHeight = TaskbarRowSizing.GetRowHeight(tc.Heights, minItemHeight);
            check(cellHeight == tc.ExpectedRow && cellHeight == tc.Heights.Max(),
                $"{tc.Label} synthetic caption-height tallest item sets uniform ItemsWrapGrid cell height");
            double expectedPins = cellHeight;
            double expectedWindows = Math.Min(cellHeight * 3, tc.Budget - cellHeight);
            var vpFit = TaskbarRowSizing.GetViewportHeights(cellHeight, cellHeight * 3, cellHeight, cellHeight, tc.Budget);
            check(vpFit.Pins == expectedPins && vpFit.Windows == expectedWindows
                && vpFit.Pins > 0 && vpFit.Windows >= 0 && vpFit.Pins + vpFit.Windows <= tc.Budget,
                $"{tc.Label} synthetic caption-height viewport matches exact fit (pins=1 cell, windows=min(3 cells, remaining))");
            var vpTight = TaskbarRowSizing.GetViewportHeights(cellHeight * 2, cellHeight * 2, cellHeight, cellHeight, cellHeight * 1.5);
            check(vpTight.Pins == cellHeight && vpTight.Windows == cellHeight && vpTight.Pins > 0 && vpTight.Windows > 0,
                $"{tc.Label} synthetic caption-height tight viewport retains exact minimum rows for outer scroller (D-013)");
        }

        // XAML structural checks only (not desktop integration tests).
        var windowDoc = System.Xml.Linq.XDocument.Load(Path.Combine(AppContext.BaseDirectory, "IslandWindow.xaml"));
        System.Xml.Linq.XElement? Named(string xName) => windowDoc.Descendants()
            .FirstOrDefault(el => el.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == xName));
        foreach (string buttonName in new[] { "PreviousButton", "PlayPauseButton", "NextButton", "CollapseButton" })
        {
            var fontIcons = Named(buttonName)?.Descendants()
                .Where(el => el.Name.LocalName == "FontIcon")
                .ToList();
            check(fontIcons is { Count: > 0 } &&
                fontIcons.All(icon => icon.Attributes().FirstOrDefault(a => a.Name.LocalName == "IsTextScaleFactorEnabled")?.Value == "False"),
                $"{buttonName} descendant FontIcons all set IsTextScaleFactorEnabled=False (XAML structural check)");
        }
        foreach (string textName in new[] { "TrackTitleText", "TrackArtistText", "MusicStatus" })
        {
            var textEl = Named(textName);
            check(textEl != null &&
                textEl.Attributes().FirstOrDefault(a => a.Name.LocalName == "IsTextScaleFactorEnabled")?.Value != "False",
                $"{textName} remains scalable with Windows text scaling (XAML structural check)");
        }

        // UI/UX engineering checks: WCAG 24 DIP pointer minimum, accurate launcher tooltips, and grid/search keyboard hooks.
        check(Token("Notifications.Dismiss.Size") >= 24.0,
            "Notifications.Dismiss.Size meets WCAG 2.2 AA 24x24 DIP minimum pointer target size");
        check(Token("Settings.Panel.MinHeight") >= 616.0 && Token("Settings.Dialog.MaxHeight") >= 500.0,
            "Settings dialog panel tokens fit all sections without clipping controls above the scroll fold");
        string? AttrVal(System.Xml.Linq.XElement? el, string localName) =>
            el?.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value;
        check(AttrVal(Named("StartButton"), "ToolTipService.ToolTip") == "Start launcher" &&
            AttrVal(Named("SearchButton"), "ToolTipService.ToolTip") == "Search apps and windows",
            "Taskbar Start and Search tooltips accurately describe the in-Island Launcher and Search experience");
        check(AttrVal(Named("CalendarDaysGrid"), "KeyDown") == "OnCalendarDaysKeyDown" &&
            AttrVal(Named("LauncherAppsGrid"), "KeyDown") == "OnLauncherAppsGridKeyDown" &&
            AttrVal(Named("LauncherSearchResults"), "KeyDown") == "OnLauncherSearchResultsKeyDown" &&
            AttrVal(Named("LauncherSearchBox"), "PreviewKeyDown") == "OnLauncherSearchBoxPreviewKeyDown",
            "Calendar, Launcher grid, and Search expose keyboard grid/list/activation handlers (XAML structural check)");

        var source = new Source();
        var queue = new Queue<Action>();
        int refreshes = 0, state = 0, applied = 0;
        using var coordinator = new DisplayRefreshCoordinator(source, action => { queue.Enqueue(action); return true; },
            () => { refreshes++; applied = state; });
        for (int i = 0; i < 100; i++) { state = i; source.Notify(); }
        check(queue.Count == 1, "100 native notifications coalesce into one queued refresh");
        queue.Dequeue()();
        check(refreshes == 1 && applied == 99, "queued refresh reads latest state instead of stale notification payload");
        source.Notify(); coordinator.Dispose(); queue.Dequeue()(); source.Notify();
        check(refreshes == 1 && queue.Count == 0 && source.Disposed, "shutdown detaches source and suppresses queued refresh");
        var rejected = new Source(); int attempts = 0;
        using var retry = new DisplayRefreshCoordinator(rejected, _ => { attempts++; return false; }, () => { });
        rejected.Notify(); rejected.Notify();
        check(attempts == 2, "rejected dispatcher work does not permanently latch pending state");
    }
    private sealed class Display : IDisplayService
    {
        internal (int X, int Y, int Width, int Height) Bounds = (0, 0, 1920, 1080);
        public (int X, int Y, int Width, int Height) GetPrimaryDisplayBounds() => Bounds;
    }
    private sealed class Window : IIslandWindowAdapter
    {
        public double RasterizationScale { get; set; } = 1;
        internal (int X, int Y, int Width, int Height) Bounds;
        internal (int X, int Y, int Width, int Height) Region;
        internal int Regions, Moves;
        public void ConfigureOverlay() { }
        public void MoveAndResize(int x, int y, int width, int height) { Bounds = (x, y, width, height); Moves++; }
        public void ShowWithoutActivation() { }
        public void SetSurfaceRegion(int l, int t, int w, int h, int r, int u) { Region = (l,t,w,h); Regions++; }
        public void SetSurfacePolygon(int[] coordinates) { }
        public void EnsureTopmost() { }
        public void Dispose() { }
    }
    private sealed class Source : IDisplayChangeSource
    {
        public event EventHandler? Changed;
        internal bool Disposed;
        internal void Notify() => Changed?.Invoke(this, EventArgs.Empty);
        public void Dispose() => Disposed = true;
    }
}
