using System;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace IslandTaskbar.Presentation.Backdrops
{
    using Windows = global::Windows;

    internal sealed class TransparentIslandBackdrop : SystemBackdrop
    {
        // CU1-02: warm obsidian fallback for unavailable acrylic; keeps text legible over any wallpaper.
        private static readonly Windows.UI.Color FallbackColor = Windows.UI.Color.FromArgb(248, 22, 20, 19);
        private Windows.UI.Composition.CompositionColorBrush? _fallbackBrush;
        private Windows.UI.Composition.Compositor? _fallbackCompositor;
        private ICompositionSupportsSystemBackdrop? _fallbackTarget;
        private readonly BackdropLifetime<DesktopAcrylicController> _lifetime = new(controller => controller.RemoveAllSystemBackdropTargets());
        private readonly Func<bool> _isHighContrast;
        private readonly Action<Exception> _failed;
        private SystemBackdropConfiguration? _configurationSource;

        internal TransparentIslandBackdrop(Func<bool> isHighContrast, Action<Exception> failed)
        {
            _isHighContrast = isHighContrast;
            _failed = failed;
        }

        protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot root)
        {
            try
            {
                // Recheck at actual connection time: HC may change after window construction.
                if (_isHighContrast())
                    throw new InvalidOperationException("Acrylic is unavailable; use the opaque island surface.");
                base.OnTargetConnected(target, root);
                if (!DesktopAcrylicController.IsSupported())
                {
                    // SystemBackdrop uses Windows composition, unlike the XAML visual compositor.
                    _fallbackCompositor = new Windows.UI.Composition.Compositor();
                    _fallbackBrush = _fallbackCompositor.CreateColorBrush(FallbackColor);
                    _fallbackTarget = target;
                    target.SystemBackdrop = _fallbackBrush;
                    _failed(new InvalidOperationException("Acrylic is unsupported; select the opaque system-color fallback."));
                    return;
                }
                _configurationSource = new SystemBackdropConfiguration
                {
                    IsInputActive = true,
                    Theme = SystemBackdropTheme.Dark
                };
                _lifetime.Connect(() => new DesktopAcrylicController(), controller =>
                {
                    controller.TintColor = Windows.UI.Color.FromArgb(255, 20, 18, 17);
                    controller.FallbackColor = FallbackColor;
                    controller.TintOpacity = 0.78f;
                    controller.LuminosityOpacity = 0.90f;
                    if (!controller.AddSystemBackdropTarget(target))
                        throw new InvalidOperationException("Could not connect acrylic to the island window.");
                    controller.SetSystemBackdropConfiguration(_configurationSource);
                });
            }
            catch (Exception error)
            {
                Release();
                _failed(error);
            }
        }

        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
        {
            try { base.OnTargetDisconnected(target); }
            catch (Exception error) { _failed(error); }
            finally { Release(); }
        }

        internal void Release()
        {
            var target = _fallbackTarget;
            var brush = _fallbackBrush;
            var compositor = _fallbackCompositor;
            _fallbackTarget = null;
            _fallbackBrush = null;
            _fallbackCompositor = null;
            _configurationSource = null;
            BackdropCleanup.Run(_failed,
                () => { if (target is not null) target.SystemBackdrop = null; },
                () => brush?.Dispose(),
                () => compositor?.Dispose(),
                () => _lifetime.Dispose());
        }
    }
}
