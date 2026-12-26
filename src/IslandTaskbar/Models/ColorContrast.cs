using System;
using System.Globalization;

namespace IslandTaskbar.Models
{
    internal readonly record struct RgbaColor(byte A, byte R, byte G, byte B);

    /// <summary>Deterministic sRGB alpha-composition and WCAG 2.1 contrast helpers.</summary>
    internal static class ColorContrast
    {
        internal static RgbaColor ParseHex(string hex)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(hex);
            string raw = hex.StartsWith('#') ? hex[1..] : hex;
            if (raw.Length == 6)
            {
                return new RgbaColor(
                    255,
                    byte.Parse(raw[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    byte.Parse(raw[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    byte.Parse(raw[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            }
            if (raw.Length == 8)
            {
                return new RgbaColor(
                    byte.Parse(raw[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    byte.Parse(raw[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    byte.Parse(raw[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    byte.Parse(raw[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            }
            throw new FormatException($"Unsupported hex color format: {hex}");
        }

        internal static RgbaColor CompositeOver(RgbaColor background, RgbaColor overlay)
        {
            if (overlay.A == byte.MaxValue) return new RgbaColor(255, overlay.R, overlay.G, overlay.B);
            if (overlay.A == 0) return background;

            double a = overlay.A / 255.0;
            double inv = 1.0 - a;
            byte r = (byte)Math.Round(overlay.R * a + background.R * inv);
            byte g = (byte)Math.Round(overlay.G * a + background.G * inv);
            byte b = (byte)Math.Round(overlay.B * a + background.B * inv);
            return new RgbaColor(255, r, g, b);
        }

        internal static RgbaColor ForceOpaqueIgnoringAlpha(RgbaColor color) =>
            new(255, color.R, color.G, color.B);

        internal static RgbaColor RequireOpaque(RgbaColor color, string tokenName)
        {
            if (color.A != byte.MaxValue)
                throw new InvalidOperationException($"Token '{tokenName}' has alpha {color.A} and requires alpha composition.");
            return color;
        }

        internal static double RelativeLuminance(RgbaColor color)
        {
            static double Linearize(byte channel)
            {
                double s = channel / 255.0;
                return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Linearize(color.R) + 0.7152 * Linearize(color.G) + 0.0722 * Linearize(color.B);
        }

        internal static double ContrastRatio(RgbaColor foreground, RgbaColor background)
        {
            RgbaColor effectiveBg = background.A == 255 ? background : new RgbaColor(255, background.R, background.G, background.B);
            RgbaColor effectiveFg = foreground.A == 255 ? foreground : CompositeOver(effectiveBg, foreground);
            double l1 = RelativeLuminance(effectiveFg);
            double l2 = RelativeLuminance(effectiveBg);
            double lighter = Math.Max(l1, l2);
            double darker = Math.Min(l1, l2);
            return (lighter + 0.05) / (darker + 0.05);
        }

        internal static RgbaColor SelectContrastingForeground(RgbaColor background, RgbaColor lightCandidate, RgbaColor darkCandidate)
        {
            double lightContrast = ContrastRatio(lightCandidate, background);
            double darkContrast = ContrastRatio(darkCandidate, background);
            return lightContrast >= darkContrast ? lightCandidate : darkCandidate;
        }
    }
}
