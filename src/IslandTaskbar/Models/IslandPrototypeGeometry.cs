using System;

namespace IslandTaskbar.Models
{
    /// <summary>
    /// PROVISIONAL Phase 3.2 dimensions in DIPs; the Phase 3.1 idle notch is preserved.
    /// </summary>
    internal static class IslandPrototypeGeometry
    {
        internal const double NotchWidth = 88;
        internal const double NotchHeight = 26;
        internal const double ExpandedWidth = 352;
        internal const double ExpandedHeight = 64;
        // US-026: temporary top-edge status pill dimensions, DIP.
        internal const double StatusWidth = 268;
        internal const double StatusHeight = 46;
        internal const double ShoulderInset = 12;
        internal const double TaskbarWidth = 420;
        // US-027: optional wide panel width and host margin, DIP.
        internal const double TaskbarWideWidth = 520;
        internal const double TaskbarPanelHostMargin = 40;
        // Phase 5.1 host accommodates multi-row Taskbar Mode; native regions still exclude all margins.
        internal const double HostWidth = 460;
        internal const double HostHeight = 200;

        internal static double GetPanelWidth(TaskbarWidthMode mode) =>
            mode == TaskbarWidthMode.Wide ? TaskbarWideWidth : TaskbarWidth;

        internal static double GetClampedPanelWidth(TaskbarWidthMode mode, double availableDisplayWidthDip)
        {
            double target = GetPanelWidth(mode);
            if (!double.IsFinite(availableDisplayWidthDip) || availableDisplayWidthDip <= 0)
                return target;
            double maxPanelWidth = Math.Max(NotchWidth, availableDisplayWidthDip - TaskbarPanelHostMargin);
            return Math.Min(target, maxPanelWidth);
        }

        internal static double GetRequestedHostWidth(TaskbarWidthMode mode) =>
            mode == TaskbarWidthMode.Wide ? TaskbarWideWidth + TaskbarPanelHostMargin : HostWidth;
    }
}
