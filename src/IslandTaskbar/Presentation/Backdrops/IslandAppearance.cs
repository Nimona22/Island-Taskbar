using System;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace IslandTaskbar.Presentation.Backdrops
{
    /// <summary>Recolors existing token instances so cached StaticResource/programmatic consumers update together.</summary>
    internal sealed class IslandAppearance : IIslandAppearance
    {
        private readonly Window _window;
        private readonly Border _idleSurface;
        private readonly Brush _normalIdle;
        private readonly IHighContrastSource _source;
        private readonly Action<Action> _dispatch;
        private readonly Action<Exception> _failed;
        private readonly Action<bool> _opaqueModeChanged;
        private readonly ContrastPalette<Color> _palette = new();
        private readonly IIslandBackdropEffects _effects;
        private readonly UISettings _settings = new();
        private TransparentIslandBackdrop? _backdrop;
        private bool _disposed;

        internal IslandAppearance(Window window, Border idleSurface, IHighContrastSource source,
            IIslandBackdropEffects effects, Action<Action> dispatch, Action<Exception> failed, Action<bool> opaqueModeChanged)
        {
            _window = window;
            _idleSurface = idleSurface;
            _normalIdle = idleSurface.Background;
            _source = source;
            _effects = effects;
            _dispatch = dispatch;
            _failed = failed;
            _opaqueModeChanged = opaqueModeChanged;
            foreach (var entry in ContrastPalette<Color>.Roles)
            {
                object brush = Application.Current.Resources[entry.Key];
                if (brush is SolidColorBrush solid) _palette.Add(solid.Color, entry.Value, color => solid.Color = color);
                else if (brush is LinearGradientBrush gradient)
                    foreach (var stop in gradient.GradientStops) _palette.Add(stop.Color, entry.Value, color => stop.Color = color);
            }
        }

        public void ApplyHighContrast()
        {
            try { DetachBackdrop(); }
            finally
            {
                ApplySystemPalette();
                _effects.SetEnabled(false);
            }
        }

        private void ApplySystemPalette()
        {
            // All surface gradient stops are opaque Window color; no acrylic/translucent fill remains.
            _palette.Apply(role => Opaque(_settings.UIElementColor(ContrastRoleMapping.SystemColor(role) switch
            {
                ContrastSystemColor.Window => UIElementType.Window,
                ContrastSystemColor.WindowText => UIElementType.WindowText,
                ContrastSystemColor.GrayText => UIElementType.GrayText,
                ContrastSystemColor.Highlight => UIElementType.Highlight,
                ContrastSystemColor.HighlightText => UIElementType.HighlightText,
                _ => throw new ArgumentOutOfRangeException(nameof(role)),
            })));
            _idleSurface.Background = (Brush)Application.Current.Resources["Surface.IslandFallback"];
            _opaqueModeChanged(true);
        }

        private static Color Opaque(Color color) { color.A = byte.MaxValue; return color; }

        public void ApplyNormal()
        {
            DetachBackdrop();
            _palette.Restore();
            _idleSurface.Background = _normalIdle;
            _effects.SetEnabled(true);
            TransparentIslandBackdrop? backdrop = null;
            backdrop = new TransparentIslandBackdrop(() => _source.IsHighContrast, error => OnBackdropFailed(backdrop, error));
            _backdrop = backdrop;
            _window.SystemBackdrop = backdrop;
            _opaqueModeChanged(false);
        }

        private void OnBackdropFailed(TransparentIslandBackdrop? failedBackdrop, Exception error)
        {
            _dispatch(() =>
            {
                if (!_disposed && ReferenceEquals(_backdrop, failedBackdrop)) _failed(error);
            });
        }

        public void UseOpaqueFallback()
        {
            try { DetachBackdrop(); }
            finally
            {
                ApplySystemPalette();
                _effects.SetEnabled(false);
            }
        }

        private void DetachBackdrop()
        {
            var old = _backdrop;
            _backdrop = null;
            try { _window.SystemBackdrop = null; }
            finally { old?.Release(); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DetachBackdrop();
        }
    }
}
