using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace IslandTaskbar.Presentation.Controls
{
    /// <summary>Owns interaction-wash brush state separately from control Tag payloads.</summary>
    public sealed class ButtonInteraction
    {
        private ButtonInteraction() { }

        public static readonly DependencyProperty WashBrushProperty =
            DependencyProperty.RegisterAttached(
                "WashBrush",
                typeof(Brush),
                typeof(ButtonInteraction),
                new PropertyMetadata(null));

        public static Brush? GetWashBrush(DependencyObject obj) =>
            (Brush?)obj.GetValue(WashBrushProperty);

        public static void SetWashBrush(DependencyObject obj, Brush? value) =>
            obj.SetValue(WashBrushProperty, value);
    }
}
