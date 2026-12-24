using System;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;

namespace IslandTaskbar.Controllers
{
    /// <summary>
    /// Coordinates the island window through narrow window and display adapters (D-009).
    /// </summary>
    internal sealed class IslandWindowController : IIslandWindowController
    {
        private readonly IIslandWindowAdapter _windowAdapter;
        private readonly IDisplayService _displayService;
        private bool _isInitialized;
        private bool _isDisposed;
        private double _hostScale = 1;
        private double _requestedHostWidth = IslandPrototypeGeometry.HostWidth;
        private double _requestedHostHeight = IslandPrototypeGeometry.HostHeight;
        private (int X, int Y, int Width, int Height)? _hostBounds;

        internal IslandWindowController(IIslandWindowAdapter windowAdapter, IDisplayService displayService)
        {
            ArgumentNullException.ThrowIfNull(windowAdapter);
            ArgumentNullException.ThrowIfNull(displayService);
            _windowAdapter = windowAdapter;
            _displayService = displayService;
        }

        public void Initialize()
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_isInitialized)
            {
                throw new InvalidOperationException("The island window has already been initialized.");
            }

            _windowAdapter.ConfigureOverlay();
            RefreshDisplay();
            _windowAdapter.ShowWithoutActivation();
            _isInitialized = true;
        }

        public void RefreshDisplay()
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            var display = _displayService.GetPrimaryDisplayBounds();
            double scale = _windowAdapter.RasterizationScale;
            if (display.Width <= 0 || display.Height <= 0 || !double.IsFinite(scale) || scale <= 0)
                throw new InvalidOperationException("The primary display has no usable bounds or DPI.");
            var bounds = ComputeHostBounds(display, scale);
            if (_hostBounds != bounds)
            {
                _windowAdapter.MoveAndResize(bounds.X, bounds.Y, bounds.Width, bounds.Height);
                _hostBounds = bounds;

                // US-020: moving onto a monitor with a different DPI updates GetDpiForWindow(hwnd);
                // re-measure and re-center once in the same pass if RasterizationScale changed.
                double updatedScale = _windowAdapter.RasterizationScale;
                if (!double.IsFinite(updatedScale) || updatedScale <= 0)
                    throw new InvalidOperationException("The primary display has no usable bounds or DPI.");
                if (updatedScale != scale)
                {
                    scale = updatedScale;
                    var updatedBounds = ComputeHostBounds(display, scale);
                    if (_hostBounds != updatedBounds)
                    {
                        _windowAdapter.MoveAndResize(updatedBounds.X, updatedBounds.Y, updatedBounds.Width, updatedBounds.Height);
                        _hostBounds = updatedBounds;
                    }
                }
            }
            _hostScale = scale;
        }

        private (int X, int Y, int Width, int Height) ComputeHostBounds(
            (int X, int Y, int Width, int Height) display, double scale)
        {
            int width = Math.Min(checked((int)Math.Ceiling(_requestedHostWidth * scale)), display.Width);
            int height = Math.Min(checked((int)Math.Ceiling(_requestedHostHeight * scale)), display.Height);
            return (display.X + (display.Width - width) / 2, display.Y, width, height);
        }

        public void EnsureTopmost()
        {
            if (_isDisposed || !_isInitialized)
            {
                return;
            }

            _windowAdapter.EnsureTopmost();
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _windowAdapter.Dispose();
        }

        public void UpdateSurfaceRegion(IslandSurfaceLayoutEventArgs layout)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            ArgumentNullException.ThrowIfNull(layout);
            if (!double.IsFinite(layout.RasterizationScale) || layout.RasterizationScale <= 0
                || !double.IsFinite(layout.Left) || !double.IsFinite(layout.Top)
                || !double.IsFinite(layout.Width) || !double.IsFinite(layout.Height)
                || !double.IsFinite(layout.LowerCornerRadius) || layout.LowerCornerRadius < 0
                || !double.IsFinite(layout.UpperCornerRadius) || layout.UpperCornerRadius < 0
                || layout.HostHeight is { } requestedHostHeight && (!double.IsFinite(requestedHostHeight) || requestedHostHeight < layout.Height)
                || layout.MeasuredHostWidth is { } measuredHostWidth && (!double.IsFinite(measuredHostWidth) || measuredHostWidth <= 0)
                || layout.RequestedHostWidth is { } requestedHostWidth && (!double.IsFinite(requestedHostWidth) || requestedHostWidth <= 0)
                || layout.Width <= 0 || layout.Height <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(layout), "The surface layout must be finite and positive.");
            }

            // US-014: reject an old DPI measurement before it can resize the current host.
            var previous = _hostBounds;
            double previousScale = _hostScale;
            _requestedHostWidth = Math.Max(IslandPrototypeGeometry.HostWidth,
                layout.RequestedHostWidth ?? IslandPrototypeGeometry.HostWidth);
            RefreshDisplay();
            if (layout.RasterizationScale != _hostScale) return;
            double scale = layout.RasterizationScale;
            // Width changes invalidate centered client coordinates. Wait for a current XAML measurement.
            if (layout.MeasuredHostWidth is { } measuredWidth
                && Math.Abs(measuredWidth * scale - _hostBounds!.Value.Width) > 1) return;
            if (layout.MeasuredHostWidth is null && (previous?.Width != _hostBounds?.Width || previousScale != scale)) return;
            _requestedHostHeight = layout.HostHeight ?? IslandPrototypeGeometry.HostHeight;
            RefreshDisplay();
            int left = checked((int)Math.Round(layout.Left * scale));
            int top = checked((int)Math.Round(layout.Top * scale));
            int right = checked((int)Math.Round((layout.Left + layout.Width) * scale));
            int bottom = checked((int)Math.Round((layout.Top + layout.Height) * scale));
            int radius = checked((int)Math.Round(layout.LowerCornerRadius * scale));
            int upperRadius = checked((int)Math.Round(layout.UpperCornerRadius * scale));
            if (right <= left || bottom <= top)
            {
                throw new ArgumentOutOfRangeException(nameof(layout), "The surface must occupy physical pixels.");
            }

            if (layout.Outline is not null)
            {
                if (layout.Outline.Count < 3)
                {
                    throw new ArgumentOutOfRangeException(nameof(layout), "An outline requires at least three points.");
                }

                var coordinates = new int[checked(layout.Outline.Count * 2)];
                for (int index = 0; index < layout.Outline.Count; index++)
                {
                    var point = layout.Outline[index];
                    if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
                    {
                        throw new ArgumentOutOfRangeException(nameof(layout), "Outline points must be finite.");
                    }

                    coordinates[index * 2] = checked((int)Math.Round((layout.Left + point.X) * scale));
                    coordinates[index * 2 + 1] = checked((int)Math.Round((layout.Top + point.Y) * scale));
                }

                _windowAdapter.SetSurfacePolygon(coordinates);
            }
            else
            {
                _windowAdapter.SetSurfaceRegion(left, top, right - left, bottom - top, radius, upperRadius);
            }
        }
    }
}
