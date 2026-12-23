using System;
using System.Collections.Generic;

namespace IslandTaskbar.Models
{
    internal readonly record struct IslandSurfacePoint(double X, double Y);

    /// <summary>Shared sampled outline for the selected top-attached notch, without native handles.</summary>
    internal static class IslandSurfaceOutline
    {
        /// <summary>Even-odd polygon hit test, including points on the sampled boundary.</summary>
        internal static bool Contains(IReadOnlyList<IslandSurfacePoint> outline, double x, double y)
        {
            if (outline.Count < 3) return false;
            bool inside = false;
            IslandSurfacePoint previous = outline[outline.Count - 1];
            foreach (IslandSurfacePoint current in outline)
            {
                double cross = (x - previous.X) * (current.Y - previous.Y)
                    - (y - previous.Y) * (current.X - previous.X);
                if (cross == 0 && x >= Math.Min(previous.X, current.X) && x <= Math.Max(previous.X, current.X)
                    && y >= Math.Min(previous.Y, current.Y) && y <= Math.Max(previous.Y, current.Y))
                    return true;
                if ((previous.Y > y) != (current.Y > y)
                    && x < previous.X + (y - previous.Y) * (current.X - previous.X) / (current.Y - previous.Y))
                    inside = !inside;
                previous = current;
            }
            return inside;
        }

        internal static IReadOnlyList<IslandSurfacePoint> Create(double width, double height,
            double shoulder, double lowerRadius)
        {
            shoulder = Math.Clamp(shoulder, 0, Math.Min(width / 4, height / 2));
            double radius = Math.Clamp(lowerRadius, 0, Math.Min((width - shoulder * 2) / 2, height - shoulder));
            var points = new List<IslandSurfacePoint> { new(0, 0), new(width, 0) };
            Curve(points, new(width, 0), new(width - shoulder, 0), new(width - shoulder, shoulder));
            points.Add(new(width - shoulder, height - radius));
            Curve(points, new(width - shoulder, height - radius), new(width - shoulder, height),
                new(width - shoulder - radius, height));
            points.Add(new(shoulder + radius, height));
            Curve(points, new(shoulder + radius, height), new(shoulder, height), new(shoulder, height - radius));
            points.Add(new(shoulder, shoulder));
            Curve(points, new(shoulder, shoulder), new(shoulder, 0), new(0, 0));
            return points;
        }

        /// <summary>Closed rounded-pill outline with zero shoulder inset and equal corner radii.</summary>
        internal static IReadOnlyList<IslandSurfacePoint> CreatePill(double width, double height, double cornerRadius)
        {
            double radius = Math.Clamp(cornerRadius, 0, Math.Min(width / 2, height / 2));
            var points = new List<IslandSurfacePoint> { new(radius, 0), new(width - radius, 0) };
            Curve(points, new(width - radius, 0), new(width, 0), new(width, radius));
            points.Add(new(width, height - radius));
            Curve(points, new(width, height - radius), new(width, height), new(width - radius, height));
            points.Add(new(radius, height));
            Curve(points, new(radius, height), new(0, height), new(0, height - radius));
            points.Add(new(0, radius));
            Curve(points, new(0, radius), new(0, 0), new(radius, 0));
            return points;
        }

        private static void Curve(List<IslandSurfacePoint> points, IslandSurfacePoint from,
            IslandSurfacePoint control, IslandSurfacePoint to)
        {
            // Sixteen segments per curve are subpixel at this prototype's tested DPI range.
            for (int step = 1; step <= 16; step++)
            {
                double t = step / 16.0, u = 1 - t;
                points.Add(new(u * u * from.X + 2 * u * t * control.X + t * t * to.X,
                    u * u * from.Y + 2 * u * t * control.Y + t * t * to.Y));
            }
        }
    }
}
