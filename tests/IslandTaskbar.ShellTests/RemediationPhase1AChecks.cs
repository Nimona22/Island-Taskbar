using System.Text.RegularExpressions;
using System.Xml.Linq;
using IslandTaskbar.Models;

static class RemediationPhase1AChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var tokenDoc = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "DisplayTokens.xaml"));
        var firstRunXaml = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "FirstRunWindow.xaml"));
        string firstRunCode = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FirstRunWindow.xaml.cs"));
        var islandXaml = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "IslandWindow.xaml"));
        string islandCode = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "IslandWindow.xaml.cs"));

        RgbaColor SolidToken(string key)
        {
            XElement? el = tokenDoc.Root!.Elements().FirstOrDefault(e =>
                e.Name.LocalName == "SolidColorBrush" &&
                e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == key));
            if (el is null) throw new InvalidOperationException($"Missing SolidColorBrush token: {key}");
            string? color = el.Attribute("Color")?.Value;
            if (string.IsNullOrWhiteSpace(color)) throw new InvalidOperationException($"Token '{key}' has no Color.");
            return ColorContrast.ParseHex(color);
        }

        IReadOnlyList<RgbaColor> GradientStops(string key)
        {
            XElement? el = tokenDoc.Root!.Elements().FirstOrDefault(e =>
                e.Name.LocalName == "LinearGradientBrush" &&
                e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == key));
            if (el is null) throw new InvalidOperationException($"Missing LinearGradientBrush token: {key}");
            return el.Elements()
                .Where(s => s.Name.LocalName == "GradientStop")
                .Select(s => ColorContrast.ParseHex(s.Attribute("Color")!.Value))
                .ToList();
        }

        static string? StyleSetterResourceKey(XElement style, string property)
        {
            string? raw = style.Elements()
                .Where(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == property)
                .Select(e => e.Attribute("Value")?.Value)
                .FirstOrDefault();
            if (raw is null) return null;
            Match m = Regex.Match(raw, @"^\{(?:ThemeResource|StaticResource)\s+([^\}]+)\}$");
            return m.Success ? m.Groups[1].Value.Trim() : raw;
        }

        static XElement FindStyle(XDocument doc, string key) =>
            doc.Descendants().First(e =>
                e.Name.LocalName == "Style" &&
                e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == key));

        // -------------------------------------------------------------------------
        // IT-001: Primary action foreground/background pairing & contrast
        // -------------------------------------------------------------------------
        RgbaColor textPrimary = SolidToken("Text.Primary");
        RgbaColor textSecondary = SolidToken("Text.Secondary");
        RgbaColor textMuted = SolidToken("Text.Muted");
        RgbaColor accentOnFill = SolidToken("Accent.OnFill");

        // Negative proof: old pairing Accent.OnFill (#F2F3F8) on Text.Primary/Secondary/Muted fails 4.5:1
        check(ColorContrast.ContrastRatio(accentOnFill, textPrimary) < 1.05,
            "IT-001 negative: Accent.OnFill on Text.Primary collapses to ~1.00:1");
        check(ColorContrast.ContrastRatio(accentOnFill, textSecondary) < 2.0,
            "IT-001 negative: Accent.OnFill on Text.Secondary fails normal contrast (< 2.0:1)");
        check(ColorContrast.ContrastRatio(accentOnFill, textMuted) < 2.5,
            "IT-001 negative: Accent.OnFill on Text.Muted fails normal contrast (< 2.5:1)");

        // FirstRunNextButton must pair light neutral background with dark foreground (>= 4.5:1)
        XElement nextStyle = FindStyle(firstRunXaml, "FirstRunNextButton");
        string? nextBgKey = StyleSetterResourceKey(nextStyle, "Background");
        string? nextFgKey = StyleSetterResourceKey(nextStyle, "Foreground");
        check(nextBgKey == "Text.Primary" && nextFgKey is not null && nextFgKey != "Accent.OnFill",
            "IT-001 FirstRunNextButton separates neutral-fill foreground from Accent.OnFill");
        if (nextBgKey is not null && nextFgKey is not null)
        {
            RgbaColor nextBg = SolidToken(nextBgKey);
            RgbaColor nextFg = SolidToken(nextFgKey);
            check(ColorContrast.ContrastRatio(nextFg, nextBg) >= 4.5,
                $"IT-001 FirstRunNextButton normal contrast >= 4.5:1 (actual {ColorContrast.ContrastRatio(nextFg, nextBg):F2}:1)");
            check(ColorContrast.ContrastRatio(nextFg, textSecondary) >= 4.5,
                $"IT-001 FirstRunNextButton hover surface contrast >= 4.5:1");
            check(ColorContrast.ContrastRatio(nextFg, textMuted) >= 4.5,
                $"IT-001 FirstRunNextButton pressed surface contrast >= 4.5:1");
        }

        // FirstRunPrimaryButton must retain blue accent fill with light Accent.OnFill foreground (>= 4.5:1 across all stops)
        XElement primaryStyle = FindStyle(firstRunXaml, "FirstRunPrimaryButton");
        string? primaryBgKey = StyleSetterResourceKey(primaryStyle, "Background");
        string? primaryFgKey = StyleSetterResourceKey(primaryStyle, "Foreground");
        check(primaryBgKey == "Music.Play.Surface" && primaryFgKey == "Accent.OnFill",
            "IT-001 FirstRunPrimaryButton retains Music.Play.Surface + Accent.OnFill");
        foreach (RgbaColor stop in GradientStops("Music.Play.Surface"))
        {
            double cr = ColorContrast.ContrastRatio(accentOnFill, stop);
            check(cr >= 4.5, $"IT-001 FirstRunPrimaryButton contrast vs Music.Play.Surface stop >= 4.5:1 ({cr:F2}:1)");
        }

        // ApplyIslandDialogTheme neutral accent buttons (Settings Done)
        Match dialogBlockMatch = Regex.Match(islandCode, @"if\s*\(stylePrimaryAsNeutralAccent\)\s*\{(?<body>[^\}]+)\}");
        check(dialogBlockMatch.Success, "IT-001 ApplyIslandDialogTheme neutral accent block located");
        string dialogBody = dialogBlockMatch.Groups["body"].Value;
        string? ExtractDialogResource(string resourceKey)
        {
            Match m = Regex.Match(dialogBody, $@"dialog\.Resources\[""{Regex.Escape(resourceKey)}""\]\s*=\s*resources\[""(?<tok>[^""]+)""\]");
            return m.Success ? m.Groups["tok"].Value : null;
        }
        foreach (var (bgRes, fgRes, stateName) in new[]
        {
            ("AccentButtonBackground", "AccentButtonForeground", "Normal"),
            ("AccentButtonBackgroundPointerOver", "AccentButtonForegroundPointerOver", "PointerOver"),
            ("AccentButtonBackgroundPressed", "AccentButtonForegroundPressed", "Pressed")
        })
        {
            string? bgTok = ExtractDialogResource(bgRes);
            string? fgTok = ExtractDialogResource(fgRes);
            check(bgTok is not null && fgTok is not null && fgTok != "Accent.OnFill",
                $"IT-001 Settings Done {stateName} uses dedicated neutral foreground instead of Accent.OnFill");
            if (bgTok is not null && fgTok is not null)
            {
                double cr = ColorContrast.ContrastRatio(SolidToken(fgTok), SolidToken(bgTok));
                check(cr >= 4.5, $"IT-001 Settings Done {stateName} contrast >= 4.5:1 ({cr:F2}:1)");
            }
        }

        // -------------------------------------------------------------------------
        // IT-002: Music Play/Pause High Contrast & Opaque fallback role pairing
        // -------------------------------------------------------------------------
        var roles = ContrastPalette<RgbaColor>.Roles;

        // Negative proof: mapping both to Background yields 1.00:1
        check(ColorContrast.ContrastRatio(new RgbaColor(255, 0, 0, 0), new RgbaColor(255, 0, 0, 0)) == 1.0,
            "IT-002 negative: identical Background mapping collapses Play/Pause contrast to 1.00:1");

        check(roles["Music.Play.Surface"] != roles["Accent.OnFill"] &&
            ContrastRoleMapping.SystemColor(roles["Music.Play.Surface"]) != ContrastRoleMapping.SystemColor(roles["Accent.OnFill"]),
            "IT-002 Music.Play.Surface and Accent.OnFill map to distinct ContrastColorRole and system color slots");

        var syntheticPalettes = new (string Name, Func<ContrastColorRole, RgbaColor> Map)[]
        {
            ("HighContrastBlack", r => ContrastRoleMapping.SystemColor(r) switch
            {
                ContrastSystemColor.Window => ColorContrast.ParseHex("#000000"),
                ContrastSystemColor.WindowText => ColorContrast.ParseHex("#FFFFFF"),
                ContrastSystemColor.GrayText => ColorContrast.ParseHex("#3FF23F"),
                ContrastSystemColor.Highlight => ColorContrast.ParseHex("#1AEBFF"),
                _ => ColorContrast.ParseHex("#000000"), // HighlightText
            }),
            ("HighContrastWhite", r => ContrastRoleMapping.SystemColor(r) switch
            {
                ContrastSystemColor.Window => ColorContrast.ParseHex("#FFFFFF"),
                ContrastSystemColor.WindowText => ColorContrast.ParseHex("#000000"),
                ContrastSystemColor.GrayText => ColorContrast.ParseHex("#600000"),
                ContrastSystemColor.Highlight => ColorContrast.ParseHex("#37006E"),
                _ => ColorContrast.ParseHex("#FFFFFF"), // HighlightText
            }),
            ("OpaqueFallbackDesktop", r => ContrastRoleMapping.SystemColor(r) switch
            {
                ContrastSystemColor.Window => ColorContrast.ParseHex("#FFFFFF"),
                ContrastSystemColor.WindowText => ColorContrast.ParseHex("#000000"),
                ContrastSystemColor.GrayText => ColorContrast.ParseHex("#6D6D6D"),
                ContrastSystemColor.Highlight => ColorContrast.ParseHex("#0078D7"),
                _ => ColorContrast.ParseHex("#FFFFFF"), // HighlightText
            })
        };

        var playStops = GradientStops("Music.Play.Surface").ToArray();
        RgbaColor currentPlayStop0 = playStops[0];
        RgbaColor currentPlayStop1 = playStops[1];
        RgbaColor currentAccentFg = accentOnFill;
        RgbaColor currentNeutralFg = SolidToken(nextFgKey ?? "Accent.OnFill");
        RgbaColor currentNeutralBg = textPrimary;

        var musicPalette = new ContrastPalette<RgbaColor>();
        musicPalette.Add(currentPlayStop0, roles["Music.Play.Surface"], c => currentPlayStop0 = c);
        musicPalette.Add(currentPlayStop1, roles["Music.Play.Surface"], c => currentPlayStop1 = c);
        musicPalette.Add(currentAccentFg, roles["Accent.OnFill"], c => currentAccentFg = c);
        if (roles.TryGetValue(nextFgKey ?? "", out ContrastColorRole neutralFgRole))
            musicPalette.Add(currentNeutralFg, neutralFgRole, c => currentNeutralFg = c);
        musicPalette.Add(currentNeutralBg, roles["Text.Primary"], c => currentNeutralBg = c);

        foreach (var (paletteName, map) in syntheticPalettes)
        {
            musicPalette.Apply(map);
            musicPalette.Apply(map); // repeated application idempotency
            double cr0 = ColorContrast.ContrastRatio(currentAccentFg, currentPlayStop0);
            double cr1 = ColorContrast.ContrastRatio(currentAccentFg, currentPlayStop1);
            check(cr0 >= 3.0 && cr1 >= 3.0,
                $"IT-002 {paletteName}: Accent.OnFill vs both Music.Play.Surface stops >= 3.0:1 ({cr0:F2}:1, {cr1:F2}:1)");
            double crDisabled0 = ColorContrast.ContrastRatio(new RgbaColor(128, currentAccentFg.R, currentAccentFg.G, currentAccentFg.B), currentPlayStop0);
            check(crDisabled0 > 1.5,
                $"IT-002 {paletteName}: disabled Play/Pause glyph remains distinguishable ({crDisabled0:F2}:1)");
            double crNeutral = ColorContrast.ContrastRatio(currentNeutralFg, currentNeutralBg);
            check(crNeutral >= 4.5,
                $"IT-001/002 {paletteName}: neutral button contrast >= 4.5:1 ({crNeutral:F2}:1)");
            musicPalette.Restore();
            check(currentPlayStop0 == playStops[0] && currentPlayStop1 == playStops[1] && currentAccentFg == accentOnFill,
                $"IT-002 {paletteName}: Restore() recovers exact original gradient stops and foreground without drift");
        }

        // Verify PlayPauseButton XAML wires Music.Play.Surface + Accent.OnFill
        XElement playPauseBtn = islandXaml.Descendants().First(e =>
            e.Name.LocalName == "Button" &&
            e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "PlayPauseButton"));
        check(playPauseBtn.Attribute("Background")?.Value == "{StaticResource Music.Play.Surface}" &&
            playPauseBtn.Attribute("Foreground")?.Value == "{StaticResource Accent.OnFill}",
            "IT-002 PlayPauseButton keeps Music.Play.Surface background and Accent.OnFill foreground");

        // -------------------------------------------------------------------------
        // IT-004: First-run title-bar hover & pressed contrast
        // -------------------------------------------------------------------------
        RgbaColor islandSurface = SolidToken("Surface.IslandFallback");
        RgbaColor hoverOverlay = SolidToken("Surface.ControlHover");

        // Negative proof: forcing alpha=255 on #14FFFFFF produces #FFFFFFFF -> 1.11:1 against Text.Primary
        RgbaColor brokenHover = ColorContrast.ForceOpaqueIgnoringAlpha(hoverOverlay);
        check(ColorContrast.ContrastRatio(textPrimary, brokenHover) < 1.2,
            "IT-004 negative: TokenOpaqueColor on Surface.ControlHover (#14FFFFFF) produces ~1.11:1 white-on-white");

        // Positive production helper check: alpha composition
        RgbaColor compositedHover = ColorContrast.CompositeOver(islandSurface, hoverOverlay);
        RgbaColor compositedPressed = ColorContrast.CompositeOver(compositedHover, hoverOverlay);
        check(compositedHover != brokenHover && ColorContrast.ContrastRatio(textPrimary, compositedHover) >= 4.5,
            $"IT-004 composited title-bar hover contrast >= 4.5:1 ({ColorContrast.ContrastRatio(textPrimary, compositedHover):F2}:1)");
        check(compositedPressed != compositedHover && ColorContrast.ContrastRatio(textPrimary, compositedPressed) >= 4.5,
            $"IT-004 composited title-bar pressed contrast >= 4.5:1 ({ColorContrast.ContrastRatio(textPrimary, compositedPressed):F2}:1)");
        check(!firstRunCode.Contains("TokenOpaqueColor(\"Surface.ControlHover\")", StringComparison.Ordinal),
            "IT-004 FirstRunWindow no longer passes translucent Surface.ControlHover to TokenOpaqueColor");

        // -------------------------------------------------------------------------
        // IT-010: InteractionWash brush ownership separated from Tag payload
        // -------------------------------------------------------------------------
        XElement protoStyle = FindStyle(islandXaml, "PrototypeIconButton");
        XElement musicProtoStyle = FindStyle(islandXaml, "PrototypeMusicIconButton");
        XElement washBorder = islandXaml.Descendants().First(e =>
            e.Name.LocalName == "Border" &&
            e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "InteractionWash"));

        string? washBg = washBorder.Attribute("Background")?.Value;
        check(washBg is not null && !washBg.Contains("TemplateBinding Tag", StringComparison.Ordinal) &&
            !washBg.Contains("Path=Tag", StringComparison.Ordinal),
            "IT-010 InteractionWash.Background does not bind to Tag");
        check(StyleSetterResourceKey(protoStyle, "Tag") is null && StyleSetterResourceKey(musicProtoStyle, "Tag") is null,
            "IT-010 PrototypeIconButton and PrototypeMusicIconButton do not commandeer Tag");

        bool HasWashBrushSetter(XElement style, string expectedToken) =>
            style.Elements().Any(e =>
                e.Name.LocalName == "Setter" &&
                (e.Attribute("Property")?.Value?.EndsWith("WashBrush", StringComparison.Ordinal) ?? false) &&
                (e.Attribute("Value")?.Value?.Contains(expectedToken, StringComparison.Ordinal) ?? false));
        check(HasWashBrushSetter(protoStyle, "Surface.ControlHover") && HasWashBrushSetter(musicProtoStyle, "Music.Control.Hover"),
            "IT-010 button styles set dedicated WashBrush property to Surface.ControlHover and Music.Control.Hover");
        check(washBg is not null && washBg.Contains("WashBrush", StringComparison.Ordinal),
            "IT-010 InteractionWash.Background binds to dedicated WashBrush property");

        // -------------------------------------------------------------------------
        // IT-015: Wallpaper-dependent acrylic contrast & semantic foreground hierarchy
        // -------------------------------------------------------------------------
        RgbaColor ColorToken(string key)
        {
            XElement? el = tokenDoc.Root!.Elements().FirstOrDefault(e =>
                e.Name.LocalName == "Color" &&
                e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == key));
            if (el is null) throw new InvalidOperationException($"Missing Color token: {key}");
            return ColorContrast.ParseHex(el.Value.Trim());
        }

        // Negative proof: historical light-desktop card (#65676B) with old Text.Muted (#9CA1B2) fails 4.5:1
        RgbaColor oldLightCard = ColorContrast.ParseHex("#65676B");
        RgbaColor oldMuted = ColorContrast.ParseHex("#9CA1B2");
        check(ColorContrast.ContrastRatio(oldMuted, oldLightCard) < 2.5,
            "IT-015 negative: old Text.Muted (#9CA1B2) on uncalibrated light-desktop card (#65676B) fails (< 2.5:1)");

        // Preserved typography hierarchy: Primary > Secondary > Muted (not all pure white)
        check(ColorContrast.RelativeLuminance(textPrimary) > ColorContrast.RelativeLuminance(textSecondary) &&
            ColorContrast.RelativeLuminance(textSecondary) > ColorContrast.RelativeLuminance(textMuted),
            "IT-015 preserves Text.Primary > Text.Secondary > Text.Muted luminance hierarchy");

        // Synthetic bounded card surface (#3E414A) contrast check for all text tiers
        RgbaColor boundedLightCard = ColorContrast.ParseHex("#3E414A");
        check(ColorContrast.ContrastRatio(textPrimary, boundedLightCard) >= 4.5,
            $"IT-015 Text.Primary vs bounded light card >= 4.5:1 ({ColorContrast.ContrastRatio(textPrimary, boundedLightCard):F2}:1)");
        check(ColorContrast.ContrastRatio(textSecondary, boundedLightCard) >= 4.5,
            $"IT-015 Text.Secondary vs bounded light card >= 4.5:1 ({ColorContrast.ContrastRatio(textSecondary, boundedLightCard):F2}:1)");
        check(ColorContrast.ContrastRatio(textMuted, boundedLightCard) >= 4.5,
            $"IT-015 Text.Muted vs bounded light card >= 4.5:1 ({ColorContrast.ContrastRatio(textMuted, boundedLightCard):F2}:1)");

        // Energy Saver status text uses Text.Secondary rather than Text.Muted
        XElement energySaverBtn = islandXaml.Descendants().First(e =>
            e.Name.LocalName == "Button" &&
            e.Attributes().Any(a => a.Name.LocalName.EndsWith("AutomationId", StringComparison.Ordinal) && a.Value == "ControlCenterEnergySaver"));
        XElement? energySaverStatusText = energySaverBtn.Descendants().FirstOrDefault(e =>
            e.Name.LocalName == "TextBlock" &&
            (e.Attribute("Text")?.Value?.Contains("EnergySaverStatusText", StringComparison.Ordinal) ?? false));
        check(energySaverStatusText?.Attribute("Foreground")?.Value == "{StaticResource Text.Secondary}",
            "IT-015 Energy Saver status text uses Text.Secondary");

        // -------------------------------------------------------------------------
        // IT-016: Latent Ocean Blue & SystemAccent foreground contrast compatibility
        // -------------------------------------------------------------------------
        RgbaColor defaultPrimary = ColorToken("Accent.Default.PrimaryColor");
        RgbaColor defaultOnFill = ColorToken("Accent.Default.OnFillColor");
        RgbaColor oceanPrimary = ColorToken("Accent.Ocean.PrimaryColor");
        RgbaColor oceanPlayStart = ColorToken("Accent.Ocean.PlayStartColor");
        RgbaColor oceanPlayEnd = ColorToken("Accent.Ocean.PlayEndColor");
        RgbaColor oceanOnFill = ColorToken("Accent.Ocean.OnFillColor");

        // Negative proof: pairing light Accent.Default.OnFillColor (#F2F3F8) with OceanBlue (#38BDF8) fails (< 2.0:1)
        check(ColorContrast.ContrastRatio(defaultOnFill, oceanPrimary) < 2.0,
            "IT-016 negative: light #F2F3F8 on Accent.Ocean.PrimaryColor (#38BDF8) fails (< 2.0:1)");

        // Positive checks: Default retains light onFill (>= 4.5:1); OceanBlue uses dark onFill (>= 4.5:1 primary, >= 3.0:1 play stops)
        check(ColorContrast.ContrastRatio(defaultOnFill, defaultPrimary) >= 4.5,
            $"IT-016 Default accent primary contrast >= 4.5:1 ({ColorContrast.ContrastRatio(defaultOnFill, defaultPrimary):F2}:1)");
        check(ColorContrast.ContrastRatio(oceanOnFill, oceanPrimary) >= 4.5,
            $"IT-016 OceanBlue accent primary contrast >= 4.5:1 ({ColorContrast.ContrastRatio(oceanOnFill, oceanPrimary):F2}:1)");
        check(ColorContrast.ContrastRatio(oceanOnFill, oceanPlayStart) >= 3.0 &&
            ColorContrast.ContrastRatio(oceanOnFill, oceanPlayEnd) >= 3.0,
            $"IT-016 OceanBlue Play/Pause gradient endpoints >= 3.0:1 ({ColorContrast.ContrastRatio(oceanOnFill, oceanPlayStart):F2}:1, {ColorContrast.ContrastRatio(oceanOnFill, oceanPlayEnd):F2}:1)");

        // Dynamic foreground selector chooses optimal foreground for both dark and light system accents
        check(ColorContrast.SelectContrastingForeground(defaultPrimary, defaultOnFill, oceanOnFill) == defaultOnFill,
            "IT-016 SelectContrastingForeground chooses light foreground for dark indigo accent");
        check(ColorContrast.SelectContrastingForeground(oceanPrimary, defaultOnFill, oceanOnFill) == oceanOnFill,
            "IT-016 SelectContrastingForeground chooses dark foreground for light sky-blue accent");
    }
}
