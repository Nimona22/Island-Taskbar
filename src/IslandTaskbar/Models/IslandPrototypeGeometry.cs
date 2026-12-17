namespace IslandTaskbar.Models
{
    /// <summary>
    /// PROVISIONAL Phase 3.2 dimensions in DIPs; the Phase 3.1 idle notch is preserved.
    /// </summary>
    internal static class IslandPrototypeGeometry
    {
        internal const double NotchWidth = 88;
        internal const double NotchHeight = 26;
        internal const double ExpandedWidth = 380;
        internal const double ExpandedHeight = 72;
        // US-026: temporary top-edge status pill dimensions, DIP.
        internal const double StatusWidth = 228;
        internal const double StatusHeight = 34;
        internal const double ShoulderInset = 12;
        internal const double TaskbarWidth = 420;
        // Phase 5.1 host accommodates multi-row Taskbar Mode; native regions still exclude all margins.
        internal const double HostWidth = 460;
        internal const double HostHeight = 200;
    }
}
