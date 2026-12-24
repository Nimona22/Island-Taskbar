using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Controllers;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

static class MultiMonitorChecks
{
    public static void Run(Action<bool, string> check)
    {
        var monitors = new List<MonitorTopologyEntry>
        {
            new((0, 0, 1920, 1080), 1.25),
            new((1920, 0, 2560, 1440), 1.0),
            new((-1920, 120, 1920, 1080), 1.5),
        };
        var display = new TopologyDisplayService(monitors, primaryIndex: 0);
        var window = new DynamicDpiWindowAdapter(monitors);
        using var controller = new IslandWindowController(window, display);
        controller.Initialize();

        check(window.ConfigureCalls == 1 && window.ShowCalls == 1,
            "single island window initializes once without extra host instances");
        check(window.Bounds == (672, 0, 575, 250) && window.RasterizationScale == 1.25,
            "initial primary monitor centers 125% host at top edge");

        // a) Right-hand secondary becomes Primary (X=1920, Y=0, 2560x1440, DPI shifts 125% -> 100%).
        var source = new FakeDisplayChangeSource();
        var queue = new Queue<Action>();
        var initial = display.GetPrimaryDisplayBounds();
        var lastDisplay = (initial.X, initial.Y, initial.Width, initial.Height, window.RasterizationScale);
        int layoutHeightUpdates = 0;
        double lastLayoutHeight = initial.Height;
        using var coordinator = new DisplayRefreshCoordinator(
            source,
            action => { queue.Enqueue(action); return true; },
            () =>
            {
                var bounds = display.GetPrimaryDisplayBounds();
                var current = (bounds.X, bounds.Y, bounds.Width, bounds.Height, window.RasterizationScale);
                if (lastDisplay == current) return;
                controller.RefreshDisplay();
                var postMoveScale = window.RasterizationScale;
                lastLayoutHeight = bounds.Height;
                layoutHeightUpdates++;
                lastDisplay = (bounds.X, bounds.Y, bounds.Width, bounds.Height, postMoveScale);
            });

        int movesBeforeRightSwitch = window.Moves;
        display.PrimaryIndex = 1;
        source.Notify();
        check(queue.Count == 1, "primary switch queues one display refresh");
        queue.Dequeue()();
        check(window.Bounds == (2970, 0, 460, 200) && window.RasterizationScale == 1.0,
            "right-hand secondary becoming primary converges to exact 100% centered bounds in one refresh");
        check(window.Moves == movesBeforeRightSwitch + 2,
            "mixed-DPI primary switch moves onto target monitor and re-centers at post-move DPI in one pass");
        check(lastDisplay == (1920, 0, 2560, 1440, 1.0) && lastLayoutHeight == 1440 && layoutHeightUpdates == 1,
            "display coordinator caches post-move scale and updates layout height");

        int movesBeforeFollowUpDpi = window.Moves;
        source.Notify();
        queue.Dequeue()();
        check(window.Moves == movesBeforeFollowUpDpi,
            "follow-up DPI notification after post-move cache update performs zero redundant moves");

        // b) Left-hand negative-coordinate monitor becomes Primary (X=-1920, Y=120, DPI 100% -> 150%).
        display.PrimaryIndex = 2;
        source.Notify();
        queue.Dequeue()();
        check(window.Bounds == (-1305, 120, 690, 300) && window.RasterizationScale == 1.5,
            "left-hand negative-X monitor becoming primary converges to exact 150% centered bounds without clamping");

        int regionsBeforeStale = window.Regions;
        controller.UpdateSurfaceRegion(new(186, 0, 88, 26, 12, 1.0, measuredHostWidth: 460));
        check(window.Regions == regionsBeforeStale,
            "negative-X migrated host rejects stale 100% surface layout");
        controller.UpdateSurfaceRegion(new(186, 0, 88, 26, 12, 1.5, measuredHostWidth: 460));
        check(window.Regions == regionsBeforeStale + 1 && window.Region == (279, 0, 132, 39),
            "negative-X migrated host applies 150% surface region");

        // c) Primary monitor detach reverting back to original monitor.
        monitors.RemoveAt(2);
        display.PrimaryIndex = 0;
        source.Notify();
        queue.Dequeue()();
        check(window.Bounds == (672, 0, 575, 250) && window.RasterizationScale == 1.25,
            "detaching negative-X primary monitor cleanly reverts and re-centers on original monitor");
        check(window.ConfigureCalls == 1 && window.ShowCalls == 1,
            "monitor detach preserves the single island window instance with zero orphans");

        // d) Degenerate and constrained bounds handling without corrupting prior _hostBounds.
        var priorBounds = window.Bounds;
        int priorMoves = window.Moves;
        foreach (var invalidBounds in new[] { (-1920, 120, 0, 1080), (-1920, 120, 1920, 0), (0, 0, -640, 480) })
        {
            bool threw = false;
            display.OverrideBounds = invalidBounds;
            try
            {
                controller.RefreshDisplay();
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }
            finally
            {
                display.OverrideBounds = null;
            }
            check(threw && window.Bounds == priorBounds && window.Moves == priorMoves,
                $"degenerate display bounds {invalidBounds} throws without corrupting prior host bounds");
        }

        controller.RefreshDisplay();
        check(window.Bounds == priorBounds && window.Moves == priorMoves,
            "valid refresh after degenerate bounds error preserves exact prior state with zero moves");

        display.OverrideBounds = (-400, 50, 300, 150);
        controller.RefreshDisplay();
        check(window.Bounds == (-400, 50, 300, 150),
            "constrained positive monitor clamps size while preserving negative/offset origin");
        display.OverrideBounds = null;
    }

    private sealed record MonitorTopologyEntry((int X, int Y, int Width, int Height) Bounds, double Scale);

    private sealed class TopologyDisplayService : IDisplayService
    {
        private readonly List<MonitorTopologyEntry> _monitors;
        internal int PrimaryIndex { get; set; }
        internal (int X, int Y, int Width, int Height)? OverrideBounds { get; set; }

        internal TopologyDisplayService(List<MonitorTopologyEntry> monitors, int primaryIndex)
        {
            _monitors = monitors;
            PrimaryIndex = primaryIndex;
        }

        public (int X, int Y, int Width, int Height) GetPrimaryDisplayBounds()
            => OverrideBounds ?? _monitors[PrimaryIndex].Bounds;
    }

    private sealed class DynamicDpiWindowAdapter : IIslandWindowAdapter
    {
        private readonly List<MonitorTopologyEntry> _monitors;

        internal DynamicDpiWindowAdapter(List<MonitorTopologyEntry> monitors)
        {
            _monitors = monitors;
        }

        public double RasterizationScale
        {
            get
            {
                int centerX = Bounds.X + Bounds.Width / 2;
                int centerY = Bounds.Y + Bounds.Height / 2;
                foreach (var monitor in _monitors)
                {
                    if (centerX >= monitor.Bounds.X && centerX < monitor.Bounds.X + monitor.Bounds.Width
                        && centerY >= monitor.Bounds.Y && centerY < monitor.Bounds.Y + monitor.Bounds.Height)
                    {
                        return monitor.Scale;
                    }
                }
                return _monitors[0].Scale;
            }
        }

        internal (int X, int Y, int Width, int Height) Bounds { get; private set; }
        internal (int X, int Y, int Width, int Height) Region { get; private set; }
        internal int ConfigureCalls { get; private set; }
        internal int ShowCalls { get; private set; }
        internal int Moves { get; private set; }
        internal int Regions { get; private set; }

        public void ConfigureOverlay() => ConfigureCalls++;

        public void MoveAndResize(int x, int y, int width, int height)
        {
            Bounds = (x, y, width, height);
            Moves++;
        }

        public void ShowWithoutActivation() => ShowCalls++;

        public void SetSurfaceRegion(int left, int top, int width, int height, int lowerCornerRadius, int upperCornerRadius)
        {
            Region = (left, top, width, height);
            Regions++;
        }

        public void SetSurfacePolygon(int[] coordinates) { }

        public void EnsureTopmost() { }

        public void Dispose() { }
    }

    private sealed class FakeDisplayChangeSource : IDisplayChangeSource
    {
        public event EventHandler? Changed;
        internal void Notify() => Changed?.Invoke(this, EventArgs.Empty);
        public void Dispose() { }
    }
}
