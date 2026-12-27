using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Serilog;

namespace VoiceWink.Helpers;

/// <summary>
/// Theme mode setting — Dark, Light, or follow the Windows system setting.
/// </summary>
public enum ThemeMode { Dark, Light, System }

/// <summary>
/// Centralized theme colors and UI factory methods.
/// Supports Dark, Light, and System (follows Windows setting) modes.
/// </summary>
public static class AppTheme
{
    private static ILogger Logger => Log.ForContext(typeof(AppTheme));

    // ── Color palette (dynamic — reads from current theme) ──────
    private static Palette Current => _current ?? DarkPalette;

    public static Windows.UI.Color ContentBg => Current.ContentBg;
    public static Windows.UI.Color SidebarBg => Current.SidebarBg;
    public static Windows.UI.Color CardBg => Current.CardBg;
    public static Windows.UI.Color CardBorderColor => Current.CardBorderColor;
    public static Windows.UI.Color AccentBlue => Current.AccentBlue;
    public static Windows.UI.Color AccentGreen => Current.AccentGreen;
    public static Windows.UI.Color AccentRed => Current.AccentRed;
    public static Windows.UI.Color AccentAmber => Current.AccentAmber;
    /// <summary>The image badge's purple: its tint only; its text is <see cref="AccentPurpleText"/>.</summary>
    public static Windows.UI.Color AccentPurple => Current.AccentPurple;
    /// <summary>
    /// Blue TEXT and icons (2026-10-14, owner: "all coloured text") — links, the highlighted sidebar
    /// entry, blue badges and pills. <see cref="AccentBlue"/> stays the colour of fills, borders, dots
    /// and tints: as text it measures 3.6:1 on the light page and 3.46:1 on the dark active pill. The
    /// rule, the measured values and the test that keeps the accent out of a <c>Foreground</c> are
    /// <see cref="ThemeSwatches"/>' (the same rule <see cref="WarningText"/> set for amber).
    /// </summary>
    public static Windows.UI.Color AccentBlueText => Current.AccentBlueText;
    /// <summary>Green TEXT and icons; <see cref="AccentGreen"/> measures 2.3:1 on the light page.
    /// In the dark theme it IS the accent.</summary>
    public static Windows.UI.Color AccentGreenText => Current.AccentGreenText;
    /// <summary>Purple TEXT (the Enhancement page's image badge).</summary>
    public static Windows.UI.Color AccentPurpleText => Current.AccentPurpleText;
    /// <summary>
    /// Failure TEXT at small sizes (LIC-19) — chosen for ≥ 4.5:1 against both the page and the card
    /// background in BOTH themes. The accents were tuned for chips and borders: at 12 px on the light
    /// page, amber measures about 2:1 and the accent red about 3.2:1, so neither can carry a sentence.
    /// </summary>
    public static Windows.UI.Color FailureText => Current.FailureText;
    /// <summary>
    /// Warning TEXT at small sizes (LIC-20) — the colour of amber SENTENCES (a refused key, a seat that
    /// may still be held, the wizard's status lines — and since UI-15, 2026-09-08, every amber sentence
    /// in the views and dialogs: the advisory under a control, a status line, a callout title, the log
    /// viewer's WRN lines), chosen for ≥ 4.5:1 against both the page and the card background in BOTH
    /// themes. <see cref="AccentAmber"/> stays the colour of borders, badges and the pill tones: as
    /// 12 px text it measures 1.97:1 on the light page. In the dark theme this IS the accent value, so
    /// nothing there changed. The values live in <see cref="ThemeSwatches"/>, where
    /// <c>ThemeTextContrastTests</c> pins them — and pins that no code line under <c>src/VoiceWink</c>
    /// builds a <c>Foreground</c> from an accent, the sidebar wordmark and the mini recorder pill excepted
    /// (a colour reaching text through a variable or a parameter is the reviewer's to catch).
    /// </summary>
    public static Windows.UI.Color WarningText => Current.WarningText;

    /// <summary>
    /// The SINGLE mapping from a MiniRecorder pill tone to its accent colour — used by the
    /// pill body (status text/dot/glow/border) AND the redo/retry action button, so the button
    /// can never diverge from the rest of the pill (e.g. a green retry button on an amber
    /// "paste from clipboard" pill). Success → green, Warning → amber, Error (and any other) → red.
    /// </summary>
    public static Windows.UI.Color AccentFor(Models.Enums.MiniRecorderTone tone) => tone switch
    {
        Models.Enums.MiniRecorderTone.Success => AccentGreen,
        Models.Enums.MiniRecorderTone.Warning => AccentAmber,
        _ => AccentRed,
    };
    public static Windows.UI.Color TextPrimary => Current.TextPrimary;
    public static Windows.UI.Color TextSecondary => Current.TextSecondary;
    public static Windows.UI.Color SubtleText => Current.SubtleText;
    /// <summary>For decorative icons, dots and disabled entries only: too pale to read as text, which uses <see cref="SubtleText"/> (A11Y-6).</summary>
    public static Windows.UI.Color DimText => Current.DimText;
    public static Windows.UI.Color ActivePillBg => Current.ActivePillBg;
    public static Windows.UI.Color HoverBg => Current.HoverBg;
    public static Windows.UI.Color RowBg => Current.RowBg;
    public static Windows.UI.Color RowHoverBg => Current.RowHoverBg;

    /// <summary>True when the current effective theme is dark.</summary>
    public static bool IsDark => _effectiveMode == ThemeMode.Dark;

    /// <summary>The WinUI ElementTheme matching the current effective mode.</summary>
    public static ElementTheme ElementTheme => IsDark ? ElementTheme.Dark : ElementTheme.Light;

    /// <summary>Raised when the theme changes. MainWindow listens to rebuild UI.</summary>
    public static event Action? ThemeChanged;

    private static ThemeMode _mode = ThemeMode.Dark;
    private static ThemeMode _effectiveMode = ThemeMode.Dark;
    private static Palette? _current;

    /// <summary>Set the theme mode. Call once at startup and when user changes setting.</summary>
    public static void SetTheme(ThemeMode mode)
    {
        _mode = mode;
        var effective = mode == ThemeMode.System ? DetectSystemTheme() : mode;
        if (effective == _effectiveMode) return;

        _effectiveMode = effective;
        _current = effective == ThemeMode.Dark ? DarkPalette : LightPalette;
        _brushCache.Clear();
        TransparentBrush = new SolidColorBrush(Colors.Transparent);
        Logger.Information("Theme changed to {Mode} (effective: {Effective})", mode, effective);
        ThemeChanged?.Invoke();
    }

    /// <summary>Force-refresh brush cache and palette without firing ThemeChanged.
    /// Use after onboarding to ensure BuildUI picks up the correct palette.</summary>
    public static void EnsurePalette()
    {
        var effective = _mode == ThemeMode.System ? DetectSystemTheme() : _mode;
        _effectiveMode = effective;
        _current = effective == ThemeMode.Dark ? DarkPalette : LightPalette;
        _brushCache.Clear();
        TransparentBrush = new SolidColorBrush(Colors.Transparent);
    }

    /// <summary>Re-evaluate system theme (call when OS theme changes).</summary>
    public static void RefreshSystemTheme()
    {
        if (_mode != ThemeMode.System) return;
        var effective = DetectSystemTheme();
        if (effective == _effectiveMode) return;

        _effectiveMode = effective;
        _current = effective == ThemeMode.Dark ? DarkPalette : LightPalette;
        _brushCache.Clear();
        TransparentBrush = new SolidColorBrush(Colors.Transparent);
        Logger.Information("System theme changed -- now {Effective}", effective);
        ThemeChanged?.Invoke();
    }

    private static ThemeMode DetectSystemTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i == 1 ? ThemeMode.Light : ThemeMode.Dark;
        }
        catch { return ThemeMode.Dark; }
    }

    // ── Palettes ────────────────────────────────────────────────────

    private sealed class Palette
    {
        public Windows.UI.Color ContentBg;
        public Windows.UI.Color SidebarBg;
        public Windows.UI.Color CardBg;
        public Windows.UI.Color CardBorderColor;
        public Windows.UI.Color AccentBlue;
        public Windows.UI.Color AccentGreen;
        public Windows.UI.Color AccentRed;
        public Windows.UI.Color AccentAmber;
        public Windows.UI.Color AccentPurple;
        public Windows.UI.Color AccentBlueText;
        public Windows.UI.Color AccentGreenText;
        public Windows.UI.Color AccentPurpleText;
        public Windows.UI.Color FailureText;
        public Windows.UI.Color WarningText;
        public Windows.UI.Color TextPrimary;
        public Windows.UI.Color TextSecondary;
        public Windows.UI.Color SubtleText;
        public Windows.UI.Color DimText;
        public Windows.UI.Color ActivePillBg;
        public Windows.UI.Color HoverBg;
        public Windows.UI.Color RowBg;
        public Windows.UI.Color RowHoverBg;
    }

    // The contrast-bearing fields (the backgrounds text lands on, the accents, the *Text colours
    // and SubtleText, plus ActivePillBg, the sidebar's hover) come from the WinRT-free ThemeSwatches
    // so the test host can pin the shipped values (LIC-20, UI-24); ThemeTextContrastTests also pins
    // that every one of these lines names its own theme and field. The rest of each palette stays inline.
    private static Windows.UI.Color FromSwatch(Rgb s) => ColorHelper.FromArgb(255, s.R, s.G, s.B);
    private static Windows.UI.Color FromSwatch(Rgb s, byte alpha) => ColorHelper.FromArgb(alpha, s.R, s.G, s.B);

    private static readonly Palette DarkPalette = new()
    {
        ContentBg       = FromSwatch(ThemeSwatches.Dark.ContentBg),     // #0D0D0F
        SidebarBg       = FromSwatch(ThemeSwatches.Dark.SidebarBg),     // #1A1A1E
        CardBg          = FromSwatch(ThemeSwatches.Dark.CardBg),        // #1E1E22
        CardBorderColor = ColorHelper.FromArgb(255, 42, 42, 46),        // #2A2A2E
        AccentBlue      = FromSwatch(ThemeSwatches.Dark.AccentBlue),    // #007AFF
        AccentGreen     = FromSwatch(ThemeSwatches.Dark.AccentGreen),   // #30D158
        AccentRed       = FromSwatch(ThemeSwatches.Dark.AccentRed),     // #FF453A
        AccentAmber     = FromSwatch(ThemeSwatches.Dark.AccentAmber),   // #FF9500
        AccentPurple    = FromSwatch(ThemeSwatches.Dark.AccentPurple),  // #AF52DE
        AccentBlueText  = FromSwatch(ThemeSwatches.Dark.AccentBlueText),   // #409CFF
        AccentGreenText = FromSwatch(ThemeSwatches.Dark.AccentGreenText),  // = the accent
        AccentPurpleText = FromSwatch(ThemeSwatches.Dark.AccentPurpleText), // #C47FE7
        FailureText     = FromSwatch(ThemeSwatches.Dark.FailureText),   // #FF6B6B — 7.0:1 on ContentBg, 6.0:1 on CardBg
        WarningText     = FromSwatch(ThemeSwatches.Dark.WarningText),   // = the accent in the dark theme (8.8:1 / 7.6:1)
        TextPrimary     = ColorHelper.FromArgb(255, 255, 255, 255),     // white
        TextSecondary   = ColorHelper.FromArgb(255, 200, 200, 200),
        SubtleText      = FromSwatch(ThemeSwatches.Dark.SubtleText),    // #98989D
        DimText         = ColorHelper.FromArgb(255, 99, 99, 102),       // #636366
        ActivePillBg    = FromSwatch(ThemeSwatches.Dark.AccentBlue, ThemeSwatches.Dark.ActivePillAlpha), // AccentBlue 20%
        HoverBg         = FromSwatch(ThemeSwatches.Dark.HoverBg),       // #26262A
        RowBg           = ColorHelper.FromArgb(255, 24, 24, 28),        // #18181C
        RowHoverBg      = ColorHelper.FromArgb(255, 34, 34, 38),        // #222226
    };

    private static readonly Palette LightPalette = new()
    {
        ContentBg       = FromSwatch(ThemeSwatches.Light.ContentBg),    // #F2F2F7
        SidebarBg       = FromSwatch(ThemeSwatches.Light.SidebarBg),    // #E6E6EB
        CardBg          = FromSwatch(ThemeSwatches.Light.CardBg),       // white
        CardBorderColor = ColorHelper.FromArgb(255, 210, 210, 215),     // #D2D2D7
        AccentBlue      = FromSwatch(ThemeSwatches.Light.AccentBlue),   // #007AFF
        AccentGreen     = FromSwatch(ThemeSwatches.Light.AccentGreen),  // #28B94B — fills and tints only: 2.3:1 as text
        AccentRed       = FromSwatch(ThemeSwatches.Light.AccentRed),    // #FF3B30
        AccentAmber     = FromSwatch(ThemeSwatches.Light.AccentAmber),  // #FF9500 — borders and badges only: 1.97:1 as text
        AccentPurple    = FromSwatch(ThemeSwatches.Light.AccentPurple), // #AF52DE
        AccentBlueText  = FromSwatch(ThemeSwatches.Light.AccentBlueText),   // #0055B8
        AccentGreenText = FromSwatch(ThemeSwatches.Light.AccentGreenText),  // #186F2D
        AccentPurpleText = FromSwatch(ThemeSwatches.Light.AccentPurpleText), // #823DA4
        FailureText     = FromSwatch(ThemeSwatches.Light.FailureText),  // #B3261E — 5.9:1 on ContentBg, 6.5:1 on CardBg
        WarningText     = FromSwatch(ThemeSwatches.Light.WarningText),  // #8F5500 — 5.43:1 on ContentBg, 4.69:1 on its own tint
        TextPrimary     = ColorHelper.FromArgb(255, 0, 0, 0),           // black
        TextSecondary   = ColorHelper.FromArgb(255, 60, 60, 67),        // #3C3C43
        SubtleText      = FromSwatch(ThemeSwatches.Light.SubtleText),   // #58585C
        DimText         = ColorHelper.FromArgb(255, 174, 174, 178),     // #AEAEB2
        ActivePillBg    = FromSwatch(ThemeSwatches.Light.AccentBlue, ThemeSwatches.Light.ActivePillAlpha), // AccentBlue 15%
        HoverBg         = FromSwatch(ThemeSwatches.Light.HoverBg),      // #DCDCE1
        RowBg           = ColorHelper.FromArgb(255, 245, 245, 248),     // #F5F5F8
        RowHoverBg      = ColorHelper.FromArgb(255, 235, 235, 238),     // #EBEBEE
    };

    // ── Spacing constants ──────────────────────────────────────────
    public const double PagePadding = 32;
    public const double CardPadding = 20;
    public const double CardCornerRadius = 12;
    public const double SectionSpacing = 24;

    // ── Brush helpers ──────────────────────────────────────────────
    private static readonly Dictionary<uint, SolidColorBrush> _brushCache = new();

    /// <summary>Returns a cached SolidColorBrush for the given color. Cache is cleared on theme change.</summary>
    public static SolidColorBrush Brush(Windows.UI.Color c)
    {
        var key = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        if (!_brushCache.TryGetValue(key, out var brush))
        {
            brush = new SolidColorBrush(c);
            _brushCache[key] = brush;
        }
        return brush;
    }

    /// <summary>A cached transparent brush -- avoids repeated new SolidColorBrush(Colors.Transparent).</summary>
    public static SolidColorBrush TransparentBrush { get; private set; } = new(Colors.Transparent);

    // ── Factory methods ────────────────────────────────────────────

    /// <summary>A11Y-5: marks a title as a heading, so a screen reader can jump to it.</summary>
    internal static TextBlock AsHeading(this TextBlock title, int level)
    {
        AutomationProperties.SetHeadingLevel(title, (AutomationHeadingLevel)level);
        return title;
    }

    /// <summary>Large title + dim subtitle for page header.</summary>
    public static StackPanel CreatePageHeader(string title, string? subtitle = null, bool centered = false)
    {
        var align = centered ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        var textAlign = centered ? TextAlignment.Center : TextAlignment.Left;
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, SectionSpacing) };

        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 28,
            FontWeight = FontWeights.Bold,
            Foreground = Brush(TextPrimary),
            HorizontalAlignment = align,
            TextAlignment = textAlign
        }.AsHeading(1));

        if (subtitle != null)
        {
            panel.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 14,
                Foreground = Brush(SubtleText),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
                HorizontalAlignment = align,
                TextAlignment = textAlign
            });
        }

        return panel;
    }

    /// <summary>Card container: dark bg, rounded corners, subtle border.</summary>
    public static Border CreateCard(UIElement content, double padding = CardPadding)
    {
        return new Border
        {
            Background = Brush(CardBg),
            BorderBrush = Brush(CardBorderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(CardCornerRadius),
            Padding = new Thickness(padding),
            Margin = new Thickness(0, 0, 0, 12),
            Child = content
        };
    }

    /// <summary>
    /// Flattens a setting row's own card chrome so it can sit as one line INSIDE a
    /// <see cref="CreateCard"/> group instead of being a card of its own. The row factories
    /// (<see cref="CreateToggleSetting"/> and friends) each return a self-contained card, which is
    /// right for a lone row and wrong for a grouped one.
    ///
    /// <para>Lives here rather than on a page because two pages group rows this way: the Settings
    /// page's section cards, and (UI-11) the Models page's GPU acceleration card.</para>
    /// </summary>
    public static void StripCardBorder(Border border)
    {
        border.Background = null;
        border.BorderBrush = null;
        border.BorderThickness = new Thickness(0);
        border.CornerRadius = new CornerRadius(0);
        border.Padding = new Thickness(0, 8, 0, 8);
        border.Margin = new Thickness(0);
    }

    /// <summary>UI-37: the tinted notice box (Home's cut-out notice, the microphone test's result): one accent as tint and border.</summary>
    public static Border CreateNoticeBox(Windows.UI.Color accent, UIElement child, Thickness padding) => new()
    {
        Background = Brush(ColorHelper.FromArgb(24, accent.R, accent.G, accent.B)),
        BorderBrush = Brush(ColorHelper.FromArgb(102, accent.R, accent.G, accent.B)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = padding,
        Child = child,
    };

    /// <summary>The green "Active" marker: the active prompt, and the text-enhancement card in use.</summary>
    public static Border CreateActiveBadge() => new()
    {
        Background = Brush(ColorHelper.FromArgb(30, 48, 209, 88)),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(8, 2, 8, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = "Active",
            FontSize = 11,
            Foreground = Brush(AccentGreenText)
        }
    };

    /// <summary>A card's title (15px semibold) with a marker such as <see cref="CreateActiveBadge"/>
    /// beside it; the caller shows or collapses the marker.</summary>
    public static Grid CreateCardTitle(string text, FrameworkElement marker)
    {
        var grid = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 0, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(TextPrimary),
            VerticalAlignment = VerticalAlignment.Center,
        }.AsHeading(2));
        Grid.SetColumn(marker, 1);
        grid.Children.Add(marker);
        return grid;
    }

    /// <summary>A section header (<see cref="CreateSectionHeader(string)"/>) with a marker such as
    /// <see cref="CreateActiveBadge"/> beside it; the caller shows or collapses the marker.</summary>
    public static Grid CreateSectionHeader(string text, FrameworkElement marker)
    {
        var header = CreateSectionHeader(text);
        var grid = new Grid { ColumnSpacing = 10, Margin = header.Margin };
        header.Margin = new Thickness(0);
        header.VerticalAlignment = VerticalAlignment.Center;
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(header);
        Grid.SetColumn(marker, 1);
        grid.Children.Add(marker);
        return grid;
    }

    /// <summary>Section header text — 18px semibold with top margin.</summary>
    public static TextBlock CreateSectionHeader(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(TextPrimary),
            Margin = new Thickness(0, SectionSpacing, 0, 12)
        }.AsHeading(2);
    }

    /// <summary>
    /// A label with a hyperlink beside it, as ONE TextBlock. Returns the block plus an updater
    /// that re-targets the link — pass a null/unparsable URL to drop it entirely.
    /// </summary>
    /// <remarks>
    /// Deliberately NOT a TextBlock next to a HyperlinkButton. A HyperlinkButton is a Button, so
    /// its text sits in its own box carrying the control's padding and 32 px minimum height, and
    /// centring two boxes vertically is not the same as putting the text inside them on a common
    /// baseline — the wider the font-size gap, the more the link visibly floats. Padding, MinHeight
    /// and VerticalAlignment were each tried against that and none can fix it from outside the box
    /// (owner: "still not properly aligned", three rounds, 2026-07-31). Inlines share the line
    /// box's baseline by construction, at any mix of sizes and weights, so it cannot come back.
    /// </remarks>
    public static (TextBlock block, Action<string?, string> applyLink) CreateLabelWithLink(
        string labelText,
        double labelFontSize,
        Brush labelForeground,
        double linkFontSize,
        Windows.UI.Text.FontWeight? labelWeight = null)
        => BuildLinkedText(labelText, labelFontSize, labelForeground, linkFontSize, labelWeight);

    /// <summary>
    /// A hyperlink on its own, as a TextBlock — for a link that sits beside other elements rather
    /// than beside its own label. Same updater contract as <see cref="CreateLabelWithLink"/>.
    /// </summary>
    public static (TextBlock block, Action<string?, string> applyLink) CreateInlineLink(double fontSize)
        => BuildLinkedText(labelText: null, fontSize, labelForeground: null, fontSize, labelWeight: null);

    internal const string KeyGuideText = "API key setup guide";

    /// <summary>The key setup guide's link, for the places that ask for a cloud API key (UI-56).</summary>
    public static TextBlock CreateKeyGuideLink(double fontSize)
    {
        var (block, applyLink) = CreateInlineLink(fontSize);
        applyLink(VoiceWinkUrls.ByokSetup, KeyGuideText);
        return block;
    }

    private static (TextBlock block, Action<string?, string> applyLink) BuildLinkedText(
        string? labelText,
        double labelFontSize,
        Brush? labelForeground,
        double linkFontSize,
        Windows.UI.Text.FontWeight? labelWeight)
    {
        var hasLabel = !string.IsNullOrEmpty(labelText);
        var labelRun = new Run { Text = labelText ?? string.Empty };
        if (labelWeight.HasValue) labelRun.FontWeight = labelWeight.Value;

        // Spaces, not a Margin: the gap has to live INSIDE the text flow, or it would reintroduce
        // the box this method exists to avoid. Removed together with the link.
        var gap = new Run { Text = "   " };

        var linkRun = new Run();
        var link = new Hyperlink
        {
            FontSize = linkFontSize,
            Foreground = Brush(AccentBlueText),
            UnderlineStyle = UnderlineStyle.None // matches the HyperlinkButton look this replaced
        };
        link.Inlines.Add(linkRun);

        var block = new TextBlock
        {
            FontSize = labelFontSize,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (labelForeground != null) block.Foreground = labelForeground;
        if (hasLabel) block.Inlines.Add(labelRun);

        void ApplyLink(string? url, string text)
        {
            linkRun.Text = text;

            Uri? target = null;
            var show = !string.IsNullOrWhiteSpace(url)
                && Uri.TryCreate(url, UriKind.Absolute, out target);
            if (show) link.NavigateUri = target;

            var present = block.Inlines.Contains(link);
            if (show && !present)
            {
                if (hasLabel) block.Inlines.Add(gap);
                block.Inlines.Add(link);
            }
            else if (!show && present)
            {
                if (hasLabel) block.Inlines.Remove(gap);
                block.Inlines.Remove(link);
            }
        }

        return (block, ApplyLink);
    }

    /// <summary>Returns a stat card Border and the value TextBlock for updates.</summary>
    public static (Border card, TextBlock valueBlock) CreateStatCard(string label, string value, string glyph = "")
    {
        var valueBlock = new TextBlock
        {
            Text = value,
            FontSize = 32,
            FontWeight = FontWeights.Bold,
            Foreground = Brush(TextPrimary),
            HorizontalAlignment = HorizontalAlignment.Left
        };

        var labelBlock = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = Brush(SubtleText),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        };

        var content = new StackPanel { Children = { valueBlock, labelBlock } };

        if (!string.IsNullOrEmpty(glyph))
        {
            var icon = new FontIcon
            {
                Glyph = glyph,
                FontSize = 20,
                Foreground = Brush(AccentBlueText),
                Margin = new Thickness(0, 0, 0, 8)
            };
            content.Children.Insert(0, icon);
        }

        var card = new Border
        {
            Background = Brush(CardBg),
            BorderBrush = Brush(CardBorderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(CardCornerRadius),
            Padding = new Thickness(CardPadding),
            MinWidth = 170,
            Child = content
        };

        return (card, valueBlock);
    }

    /// <summary>Toggle switch inside a card-styled row.</summary>
    public static Border CreateToggleSetting(string title, string description, bool isOn, Action<bool> onChanged)
        => CreateToggleSetting(title, description, isOn, onChanged, out _);

    /// <summary>Overload exposing the inner <see cref="ToggleSwitch"/> — REL-17's
    /// diagnostics consent toggles must be able to REVERT the visible control when
    /// persistence fails (a switch showing a state the app is not in is a consent lie).</summary>
    public static Border CreateToggleSetting(string title, string description, bool isOn, Action<bool> onChanged, out ToggleSwitch toggleSwitch)
    {
        var grid = BuildToggleRow(title, description, isOn, onChanged, out toggleSwitch);
        return new Border
        {
            Background = Brush(CardBg),
            BorderBrush = Brush(CardBorderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 8),
            Child = grid,
        };
    }

    /// <summary>The label/description + switch grid behind the card factory above. Extracted when
    /// a nested-child variant existed; kept after that variant was deleted because it is also what
    /// makes the empty-description skip below a single, testable place.</summary>
    private static Grid BuildToggleRow(
        string title, string description, bool isOn, Action<bool> onChanged,
        out ToggleSwitch toggleSwitch)
    {
        var toggle = new ToggleSwitch
        {
            IsOn = isOn,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        toggle.Toggled += (s, e) => onChanged(toggle.IsOn);
        AllowParentScroll(toggle);

        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(TextPrimary)
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(toggle, titleBlock); // Narrator reads the title (A11Y-4)

        var leftPanel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0),
        };
        leftPanel.Children.Add(titleBlock);
        // An EMPTY description adds no TextBlock at all — a self-explanatory title should not pay
        // for a blank line plus its 2 px margin (owner, 2026-08-04: the descriptions were
        // squeezing the Log Viewer's actual log pane out of the page).
        if (!string.IsNullOrEmpty(description))
        {
            leftPanel.Children.Add(new TextBlock
            {
                Text = description,
                FontSize = 12,
                Foreground = Brush(SubtleText),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
            });
        }

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(leftPanel, 0);
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(leftPanel);
        grid.Children.Add(toggle);

        toggleSwitch = toggle;
        return grid;
    }

    /// <summary>
    /// Populates a ComboBox with hotkey options grouped by category — Modifier, Function, Extra,
    /// and (only when <paramref name="includeTypingKeys"/>) Space, Letters, Digits — with visual
    /// separator headers. This is the single source of truth for hotkey lists.
    /// </summary>
    /// <param name="includeTypingKeys">
    /// Whether to offer letters, digits and Space (HKY-3). <b>Only true where a modifier picker
    /// sits beside this control</b>: those keys are invalid on their own \u2014 a bare "D" binding
    /// would suppress every D the user types \u2014 so the prompt dialog and onboarding, which are
    /// single-key surfaces, must leave this false. <c>HotkeyBinding.Validate</c> is the
    /// enforcing gate; this flag is what keeps an invalid choice from being offered at all.
    /// </param>
    /// <remarks>
    /// Items are DISPLAY names (<see cref="HotkeyKeyDisplay"/> — "Right Alt", not "RightAlt"), so
    /// every reader of these combos converts a selection back through
    /// <c>HotkeyKeyDisplay.ToCanonicalToken</c>/<c>FromDisplay</c> before storing or comparing it.
    /// </remarks>
    public static void PopulateHotkeyCombo(ComboBox combo, bool includeNone, bool includeTypingKeys = false)
    {
        const string noneLabel = "None (disabled)";
        if (includeNone)
            combo.Items.Add(noneLabel);

        foreach (var key in Services.Input.HotkeyService.ModifierKeys)
            combo.Items.Add(HotkeyKeyDisplay.ToDisplayToken(key));

        AddHotkeyGroupHeader(combo, "Function keys");
        foreach (var key in Services.Input.HotkeyService.FunctionKeys)
            combo.Items.Add(HotkeyKeyDisplay.ToDisplayToken(key));

        AddHotkeyGroupHeader(combo, "Extra keys");
        foreach (var key in Services.Input.HotkeyService.ExtraKeys)
            combo.Items.Add(HotkeyKeyDisplay.ToDisplayToken(key));

        AddHotkeyGroupHeader(combo, "Mouse buttons");
        foreach (var key in Services.Input.HotkeyService.MouseButtonKeys)
            combo.Items.Add(HotkeyKeyDisplay.ToDisplayToken(key));

        if (!includeTypingKeys) return;

        // Three sections rather than one "Letters, Digits & Space" heap (owner, 2026-08-30).
        // Space leads: it is the most likely combo trigger, so it should not sit behind 36 rows.
        AddHotkeyGroupHeader(combo, "Space");
        foreach (var key in Services.Input.HotkeyService.SpaceKeys)
            combo.Items.Add(HotkeyKeyDisplay.ToDisplayToken(key));

        AddHotkeyGroupHeader(combo, "Letters");
        foreach (var key in Services.Input.HotkeyService.LetterKeys)
            combo.Items.Add(HotkeyKeyDisplay.ToDisplayToken(key));

        AddHotkeyGroupHeader(combo, "Digits");
        foreach (var key in Services.Input.HotkeyService.DigitKeys)
            combo.Items.Add(HotkeyKeyDisplay.ToDisplayToken(key));
    }

    private static void AddHotkeyGroupHeader(ComboBox combo, string label) => AddComboGroupHeader(combo, label);

    /// <summary>A heading inside a combo's list: a disabled item, so it is never selected, and the
    /// selection readers (which read a string <c>SelectedItem</c>) never see it.</summary>
    public static void AddComboGroupHeader(ComboBox combo, string label)
    {
        var header = new ComboBoxItem
        {
            Content = $"\u2500\u2500\u2500 {label} \u2500\u2500\u2500",
            IsEnabled = false,
            FontSize = 11
        };
        // The disabled state paints over the item's own Foreground with this resource (A11Y-6).
        header.Resources["ComboBoxItemForegroundDisabled"] = Brush(SubtleText);
        combo.Items.Add(header);
    }

    /// <summary>Adds provider display labels in <see cref="ProviderListLayout"/> order, with its
    /// "Local" / "Cloud" headings. Items stay the plain label strings every reader parses back
    /// through <c>AIProviderDisplay.TryParse</c>.</summary>
    public static void AddProviderItems(ComboBox combo, IEnumerable<Services.AIEnhancement.AIProvider> providers)
    {
        foreach (var row in ProviderListLayout.Rows(providers))
        {
            if (row.Heading is { } heading)
                AddComboGroupHeader(combo, heading);
            else
                combo.Items.Add(Services.AIEnhancement.AIProviderDisplay.Label(row.Provider!.Value));
        }
    }

    /// <summary>
    /// Populate an aspect-ratio combo with shape-indicator boxes; pre-select <paramref name="selectedAspect"/>.
    /// When <paramref name="allowedAspects"/> is non-null, only those aspect tags are shown
    /// (Auto is always shown). Used by EnhancementPage / picker dialog to gate aspects per provider.
    /// The dropdown has three groups: square, landscape (widening), portrait (tallening), and the
    /// 4 extreme ratios (the gemini-3.1 flash-image family and Nano Banana 2.1).
    /// </summary>
    public static void PopulateImageAspectComboWithIndicators(
        ComboBox combo,
        string? selectedAspect,
        global::System.Collections.Generic.IReadOnlyCollection<string>? allowedAspects = null)
    {
        // Rows live in ImageOptions (pure data) so a unit test can pin their tag set against
        // ImageOptions.AllKnownAspects — AppTheme's own static initializer needs the WinUI runtime
        // and cannot be touched from a test.
        PopulateIndicatorCombo(
            combo, IndicatorComboRows.Filter(ImageOptions.AspectComboRows, allowedAspects), selectedAspect);
    }

    /// <summary>
    /// Populate a size-tier combo with size-graded indicator boxes. <paramref name="allowedTiers"/>
    /// gates which tiers are shown (Auto is always shown). Empty list → only Auto.
    /// </summary>
    public static void PopulateImageSizeTierComboWithIndicators(
        ComboBox combo,
        string? selectedTier,
        global::System.Collections.Generic.IReadOnlyCollection<string>? allowedTiers = null)
    {
        // Rows live in ImageOptions (pure data) so a unit test pins their tag set against
        // ImageOptions.AllTiers — the same reason the aspect and quality tables moved there.
        PopulateIndicatorCombo(
            combo, IndicatorComboRows.Filter(ImageOptions.TierComboRows, allowedTiers), selectedTier);
    }

    /// <summary>
    /// Populate a quality (detail) combo with weight-graded indicator boxes.
    /// <paramref name="allowedQualities"/> gates which tiers are shown (Auto is always shown) —
    /// added by IMG-12, because a model that publishes <c>quality</c> does not necessarily publish
    /// all of them (<c>x-ai/grok-imagine-image-2.0</c> tops out at <c>medium</c>, and offering
    /// the <c>high</c> tier there earned an HTTP 400). Rows live in <see cref="ImageOptions.QualityComboRows"/>
    /// since IMG-14 (five tiers; the two gpt-image-2.5/2.6-only ones arrive through the same gate), so a
    /// unit test pins the tag set against <see cref="ImageOptions.AllQualities"/>.
    /// </summary>
    public static void PopulateImageQualityComboWithIndicators(
        ComboBox combo,
        string? selectedQuality,
        global::System.Collections.Generic.IReadOnlyCollection<string>? allowedQualities = null)
    {
        PopulateIndicatorCombo(
            combo, IndicatorComboRows.Filter(ImageOptions.QualityComboRows, allowedQualities), selectedQuality);
    }

    /// <summary>
    /// Populate a thinking-level combo (Gemini-direct image models). <paramref name="allowedLevels"/>
    /// gates which levels are shown (Auto is always shown); rows live in
    /// <see cref="ImageOptions.ThinkingComboRows"/>.
    /// </summary>
    public static void PopulateImageThinkingComboWithIndicators(
        ComboBox combo,
        string? selectedLevel,
        global::System.Collections.Generic.IReadOnlyCollection<string>? allowedLevels = null)
    {
        PopulateIndicatorCombo(
            combo, IndicatorComboRows.Filter(ImageOptions.ThinkingComboRows, allowedLevels), selectedLevel);
    }

    /// <summary>IMG-35: populate an output-format combo; rows live in <see cref="ImageOptions.FormatComboRows"/>.</summary>
    public static void PopulateImageFormatComboWithIndicators(
        ComboBox combo,
        string? selectedFormat,
        global::System.Collections.Generic.IReadOnlyCollection<string>? allowedFormats = null)
    {
        PopulateIndicatorCombo(
            combo, IndicatorComboRows.Filter(ImageOptions.FormatComboRows, allowedFormats), selectedFormat);
    }

    /// <summary>
    /// Shared helper for populating a ComboBox with indicator-box items. Atomically replaces the
    /// rows, so callers can re-populate freely (e.g. when the filter list changes after a provider
    /// switch); preserves <paramref name="selectedTag"/> when it survived filtering, otherwise falls
    /// back to Auto. Row filtering + pre-select live in <see cref="IndicatorComboRows"/>.
    /// </summary>
    private static void PopulateIndicatorCombo(ComboBox combo, (string Label, string? Tag, double Width, double Height)[] options, string? selectedTag)
    {
        var selectedIndex = IndicatorComboRows.IndexForTag(options, selectedTag);
        var template = IndicatorRowTemplate();

        // UI-21 (2026-09-20): a re-gate that produces the SAME rows, against a combo whose closed
        // box is already built, must not swap ItemsSource.
        //
        // WinUI builds the CLOSED box from the item container at SelectedIndex, and every swap
        // invalidates the containers — so the dialog's three-to-four identical re-gates per open
        // (builder, ContentDialog.Opened, the model combo's SelectionChanged once BindModels lands,
        // any provider change) were tearing down and rebuilding the rows for no change at all. On a
        // redo from History that left a stale container still rendering as selected beside the real
        // selection, and the stale one could not be clicked because the Selector had already
        // deselected it (owner, 2026-09-20). Aspect looked singled out only because a redo is the
        // one case that pre-selects a NON-ZERO index.
        //
        // The template is part of the identity check, not an afterthought: its brush is baked into
        // the parsed markup and cached per colour, so a theme change yields a NEW instance and must
        // still re-render.
        if (ReferenceEquals(combo.ItemTemplate, template)
            && combo.ItemsSource is global::System.Collections.Generic.IReadOnlyList<ComboBoxItem> current
            && current.Count == options.Length
            && IndicatorComboRows.SameRows(
                current.Select(item => item.Content).OfType<IndicatorRow>().ToArray(), options))
        {
            if (selectedIndex >= 0)
            {
                if (combo.SelectedIndex != selectedIndex)
                {
                    combo.SelectedIndex = selectedIndex;
                }
                else
                {
                    // UI-18's cure, minus the swap (Kimi + Gemini, UI-21 round 1 — both found this
                    // independently, as did the writer's own self-review). The ContentDialog.Opened
                    // re-gate exists BECAUSE the builder's pre-show populate swaps on a DETACHED
                    // control and can leave the closed box blank with the selection itself correct;
                    // its cure was landing a LIVE swap afterwards. Skip the swap and a same-value
                    // SelectedIndex assignment is a WinUI no-op, so the box would stay blank until
                    // the user's first dropdown close — and ComboSelectionBoxGuard cannot cover
                    // that, because it hooks DropDownClosed and never runs on a dialog whose
                    // dropdowns the user has not touched.
                    //
                    // So re-assert the selection the way the guard does — −1 and back — which makes
                    // WinUI re-derive the box from the container without invalidating it. That
                    // leaves UI-18's remedy intact while removing the REPEATED swaps, which is what
                    // left a stale container rendering as selected beside the real selection.
                    //
                    // Unconditional rather than gated on a blankness probe: SelectionBoxItem alone
                    // reports only ComboSelectionBoxHealth's LogicallyBlank, and a box that is
                    // VisuallyBlank (item set, presenter not laid out) would pass such a gate and
                    // stay blank — while a layout-based probe at Opened cannot tell "not laid out
                    // yet" from "never will be" and would swap on every re-gate, which is the churn
                    // being removed. Cost of always nudging: two SelectionChanged events. The
                    // quality row's tracker is scoped by every caller's BeginPopulate, and it is the
                    // only one of the three rows with a subscriber at all (verified in both files).
                    // ComboDropDownGate keeps both re-gate paths off an open dropdown.
                    // try/finally, the same shape ComboSelectionBoxGuard.ReassertCore carries for
                    // this identical operation: a SelectionChanged subscriber throwing on the −1
                    // phase must not leave the row AT −1, because the confirm path reads it and the
                    // user's pick would be lost. No subscriber throws today; the shape is what
                    // keeps that true of the next one, and the asymmetry would otherwise invite a
                    // future subscriber author to assume a protection that was not here.
                    try
                    {
                        combo.SelectedIndex = -1;
                    }
                    finally
                    {
                        combo.SelectedIndex = selectedIndex;
                    }
                }
            }
            return;
        }

        // DATA rows + an ItemTemplate — never pre-built visuals as ComboBoxItem.Content.
        //
        // A closed ComboBox renders the SELECTED item's content in its own selection-box presenter,
        // and the dropdown's container wants that same visual when the popup opens. With a UIElement
        // as item content those are one instance with two would-be parents, and the hand-off raised
        // COMException 0x800F1000 "Element is already the child of another element" — fatally, every
        // time the aspect dropdown was opened (live, 2026-08-03, four occurrences).
        //
        // Evidence it is the CONTENT and not the repopulation: the model combo in the same dialog
        // repopulates on every provider switch and has never crashed — its items are plain strings.
        // An earlier fix that only made repopulation atomic (one ItemsSource swap instead of
        // Items.Clear()+Add) did NOT stop the crash. Do not reintroduce UIElement item content here.
        // Supply stable containers whose Content is DATA, never a UIElement. WinUI's generated
        // containers can lose their initial content when recycled for the closed selection box
        // under a nonvirtualizing items panel. Own containers avoid that lifecycle mismatch;
        // the ItemTemplate still creates separate visuals for the popup and closed presenter.
        var items = new global::System.Collections.Generic.List<ComboBoxItem>(options.Length);
        foreach (var (label, tag, w, h) in options)
        {
            items.Add(new ComboBoxItem
            {
                Content = new IndicatorRow
                {
                    Label = label,
                    Tag = tag,
                    IndicatorWidth = w,
                    IndicatorHeight = h
                },
                ContentTemplate = template
            });
        }

        // Reached only when the rows (or the theme's template) actually CHANGED — a model switch
        // that regates the row set, or the first populate of a fresh combo. Both callers still
        // re-gate on ContentDialog.Opened (UI-18, 2026-09-17), which under UI-21 is a selection
        // re-assert on an unchanged row set rather than another swap.
        combo.ItemTemplate = template;
        UsePlainListPanel(combo);
        combo.ItemsSource = items;

        if (selectedIndex >= 0) combo.SelectedIndex = selectedIndex;
    }

    /// <summary>
    /// The indicator row's visual, as a template the framework instantiates per presenter.
    /// <para>WinUI 3 has no code-first <see cref="DataTemplate"/> API — a template with content can
    /// only be produced by parsing markup — so this is the one <see cref="XamlReader"/> use in the
    /// app. It parses a fixed literal, never anything user- or provider-supplied.</para>
    /// <para>Cached per theme colour: the brush is baked into the markup (a runtime-parsed template
    /// cannot reach <c>AppTheme</c>'s statics), so a theme change must produce a new template rather
    /// than keep painting the old colour.</para>
    /// </summary>
    private static DataTemplate IndicatorRowTemplate()
    {
        var c = SubtleText;
        var hex = $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
        if (_indicatorTemplate != null && _indicatorTemplateColor == hex) return _indicatorTemplate;

        var xaml =
            "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
            "<StackPanel Orientation=\"Horizontal\" VerticalAlignment=\"Center\">" +
            "<Border Width=\"24\" VerticalAlignment=\"Center\" Margin=\"0,0,8,0\">" +
            "<Border Width=\"{Binding IndicatorWidth}\" Height=\"{Binding IndicatorHeight}\" " +
            $"BorderBrush=\"{hex}\" BorderThickness=\"1.5\" CornerRadius=\"2\" " +
            "HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" />" +
            "</Border>" +
            "<TextBlock Text=\"{Binding Label}\" VerticalAlignment=\"Center\" />" +
            "</StackPanel>" +
            "</DataTemplate>";

        _indicatorTemplate = (DataTemplate)XamlReader.Load(xaml);
        _indicatorTemplateColor = hex;
        return _indicatorTemplate;
    }

    private static DataTemplate? _indicatorTemplate;
    private static string? _indicatorTemplateColor;

    /// <summary>
    /// Give a ComboBox a plain, non-wrapping dropdown (UI-20, 2026-09-19).
    /// <para>WinUI's default <c>ItemsPanel</c> for a ComboBox is <c>CarouselPanel</c>, whose purpose is
    /// to WRAP: when the popup opens in place — the selected row over the closed box — and there is room
    /// beyond an end of the list, it fills that room with rows from the other end, and scrolling never
    /// stops. The owner saw the Aspect ratio list open as <c>3:4 / 2:3 / 9:16 / 1:2</c>, a gap, then
    /// <c>Auto / 1:1 / …</c>. A <c>StackPanel</c> panel has no wrap; the popup template's own
    /// <c>ScrollViewer</c> still scrolls a list taller than the popup. The indicator rows supply
    /// their own data-bearing containers so they do not enter WinUI's generated-container
    /// recycling path, which can clear the closed selection under this panel.</para>
    /// <para>Applied to the four image-option rows (aspect / size / quality through
    /// <see cref="PopulateIndicatorCombo"/>, Versions at construction); every other ComboBox keeps the
    /// default. Idempotent — a repopulate must not re-template the panel, so the same cached template
    /// is assigned once and compared by reference after that. Parsed with <see cref="XamlReader"/>
    /// like <see cref="IndicatorRowTemplate"/> (WinUI 3 has no code-first template API) — but that
    /// proof covers a <c>DataTemplate</c> root; an <c>ItemsPanelTemplate</c> root is NEW here, and the
    /// call sits on the dialog-open path, so the parse is fail-soft: a throw is logged once and the
    /// row keeps WinUI's default panel (the wrap) rather than taking the dialog down.</para>
    /// <para>Not for long lists: a plain <c>StackPanel</c> does not virtualise and gives up the
    /// carousel's popup-height clamping. These rows hold at most 18 items — the prompt editor's
    /// ungated aspect list (Auto plus the 17 tags); the options dialog gates per model.</para>
    /// </summary>
    public static void UsePlainListPanel(ComboBox combo)
    {
        var template = PlainListPanelTemplate();
        if (template == null) return;
        if (!ReferenceEquals(combo.ItemsPanel, template)) combo.ItemsPanel = template;
    }

    private static ItemsPanelTemplate? PlainListPanelTemplate()
    {
        if (_plainListPanel != null || _plainListPanelFailed) return _plainListPanel;
        const string xaml =
            "<ItemsPanelTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
            "<StackPanel /></ItemsPanelTemplate>";
        try
        {
            _plainListPanel = (ItemsPanelTemplate)XamlReader.Load(xaml);
        }
        catch (global::System.Exception ex)
        {
            _plainListPanelFailed = true;
            Logger.Warning(ex, "Plain list panel template failed to parse; dropdowns keep the default panel");
        }
        return _plainListPanel;
    }

    private static ItemsPanelTemplate? _plainListPanel;
    private static bool _plainListPanelFailed;

    /// <summary>
    /// The tag of an indicator combo's current selection, or null for Auto / no selection.
    /// <para>The ONE reader for these combos. It exists so the item type is named in a single place:
    /// ten call sites carry the user's choice across a regate, decide what reaches the provider, and
    /// decide what is persisted — and when the item type changed, a missed site would have silently
    /// reset the user's aspect to Auto rather than failing loudly.</para>
    /// </summary>
    public static string? SelectedIndicatorTag(ComboBox? combo)
        => SelectedIndicatorRow(combo)?.Tag;

    private static IndicatorRow? SelectedIndicatorRow(ComboBox? combo)
        => combo?.SelectedItem switch
        {
            ComboBoxItem { Content: IndicatorRow row } => row,
            IndicatorRow row => row,
            _ => null
        };

    /// <summary>
    /// The same tag, but distinguishing <b>"the user selected Auto"</b> from <b>"nothing is selected
    /// yet"</b> — which <see cref="SelectedIndicatorTag"/> cannot, because both answer null.
    ///
    /// <para><b>Why that distinction is load-bearing (IMG-12 self-review).</b> A caller that carries a
    /// selection across a repopulate writes <c>SelectedIndicatorTag(combo) ?? previous ?? saved</c> —
    /// and an explicit Auto then falls straight through to the saved value. For the quality row that
    /// is a spend decision: set Quality to Auto, change the model (the only thing that regates the
    /// row), and the prompt's stored "maximum" would be re-selected and confirmed. The row used to
    /// populate exactly once, so the bug had nowhere to appear until it started repopulating.</para>
    ///
    /// <para>Returns false only when no row is selected at all, which is the genuine
    /// "fall back to the saved value" case: a combo the caller has not populated yet.</para>
    /// </summary>
    public static bool TryGetSelectedIndicatorTag(ComboBox? combo, out string? tag)
    {
        if (SelectedIndicatorRow(combo) is { } row)
        {
            tag = row.Tag;
            return true;
        }

        tag = null;
        return false;
    }

    /// <summary>ComboBox inside a card-styled row.</summary>
    public static Border CreateComboSetting(string title, string[] options, string currentValue, Action<string> onChanged)
    {
        var combo = new ComboBox
        {
            Width = 200,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        AllowParentScroll(combo);
        const string noneLabel = "None (disabled)";
        foreach (var option in options)
            combo.Items.Add(string.IsNullOrEmpty(option) ? noneLabel : option);
        combo.SelectedItem = string.IsNullOrEmpty(currentValue) ? noneLabel : currentValue;
        combo.SelectionChanged += (s, e) =>
        {
            if (combo.SelectedItem is string selected)
                onChanged(selected == noneLabel ? "" : selected);
        };

        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(TextPrimary),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(combo, titleBlock); // Narrator reads the title (A11Y-4)

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(titleBlock, 0);
        Grid.SetColumn(combo, 1);
        grid.Children.Add(titleBlock);
        grid.Children.Add(combo);

        return new Border
        {
            Background = Brush(CardBg),
            BorderBrush = Brush(CardBorderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 8),
            Child = grid
        };
    }

    /// <summary>Right padding reserved for the WinUI overlay vertical scrollbar in dialog scrollers.</summary>
    public const double DialogScrollbarClearance = 16;

    /// <summary>
    /// Wraps dialog/modal content in a fixed-height vertical <see cref="ScrollViewer"/> with right
    /// padding so the WinUI overlay scrollbar (which renders on top of content, ~12px) never hides
    /// the right edge of the text. Extracted so every scrollable dialog shares ONE fix — callers
    /// (LegalAcceptanceDialog, WhatsNewDialog, …) must not hand-roll their own ScrollViewer. The
    /// padding lives on a wrapper <see cref="Border"/> so the caller's content element is untouched.
    /// </summary>
    public static ScrollViewer CreateDialogScroller(ContentDialog dialog, UIElement content, double height, string name)
    {
        var scroller = CreateDialogScroller(content);
        // Not a fixed Height: a window too short for it would cut off the last lines with no way to scroll to them.
        scroller.MaxHeight = height;
        ((FrameworkElement)scroller.Content).MinHeight = height;
        LetKeyboardScroll(dialog, scroller, name);
        return scroller;
    }

    /// <summary>Makes a box of read-only text a Tab stop, so the arrow keys scroll it, and names it for a screen reader (DCT-19).</summary>
    public static void LetKeyboardScroll(ScrollViewer scroller, string name)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(scroller, name);
        scroller.IsTabStop = true;
    }

    /// <summary>The same in a dialog, whose first focus goes to the first Tab stop, so the box becomes one only after that move.</summary>
    public static void LetKeyboardScroll(ContentDialog dialog, ScrollViewer scroller, string name)
    {
        dialog.GettingFocus += AfterFirstFocus;

        void AfterFirstFocus(UIElement sender, GettingFocusEventArgs args)
        {
            dialog.GettingFocus -= AfterFirstFocus;
            LetKeyboardScroll(scroller, name);
        }
    }

    /// <summary>A plain message with one centred Close button (UI-37). Does nothing when the page has no
    /// <see cref="XamlRoot"/> any more (it left while a picker or an import ran) or while another
    /// dialog holds the window's slot (UI-5b), and never throws: a throw here — often the last
    /// line of an async-void click handler — would end the app or report a finished export as
    /// failed.</summary>
    public static async Task ShowMessageAsync(XamlRoot? xamlRoot, string title, string message)
    {
        if (xamlRoot is null) return;
        try
        {
            await DialogLease.MainWindow.ShowAsync(AppDialog.Message(title, message, xamlRoot), title);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Message dialog could not be shown: {Title}", title);
        }
    }

    /// <summary>
    /// Height-flexible variant: takes whatever height the ContentDialog offers and
    /// scrolls only when the content exceeds it — for FORM dialogs whose natural height
    /// varies (the enhancement/image-options dialog clipped its button row once the
    /// reference thumbnail appeared, 2026-07-11). The fixed-height overload above stays
    /// for text documents that want deterministic sizing. Same scrollbar-clearance
    /// wrapper — callers must not hand-roll ScrollViewers.
    /// </summary>
    public static ScrollViewer CreateDialogScroller(UIElement content)
    {
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border
            {
                Padding = new Thickness(0, 0, DialogScrollbarClearance, 0),
                Child = content,
            },
        };
        // REL-77: a link runs on key up and leaves the key-down unhandled, so the dialog would press its default button too.
        scroller.KeyDown += (_, e) =>
            e.Handled |= e.Key == Windows.System.VirtualKey.Enter && e.OriginalSource is Hyperlink;
        return scroller;
    }

    /// <summary>
    /// Centres the lone command button of a one-button dialog across the whole footer, for
    /// <c>WhatsNewDialog</c> and <c>ThirdPartyNoticesDialog</c> (owner, 2026-09-22).
    ///
    /// <para>Why it takes code at all: ContentDialog's <c>CommandSpace</c> is a five-column Grid, and
    /// the <c>PrimaryVisible</c> visual state — the state a dialog with only <c>PrimaryButtonText</c>
    /// enters — moves the button to <b>column 4</b>, the close column. Both outer columns are <c>*</c>,
    /// so the button stretches across the RIGHT HALF of the dialog. A <c>PrimaryButtonStyle</c> cannot
    /// fix that: it would centre the button inside that half.</para>
    ///
    /// <para>UI-46: the state's setter outranks a local Grid.Column, so the footer's other columns are zeroed instead (no state targets them).</para>
    ///
    /// <para>UI-49: started on <see cref="ContentDialog.Opened"/>, retried after each layout pass while the footer is not in the tree yet, and re-applied whenever the button's size changes.</para>
    ///
    /// <para>FAIL-SOFT by construction: a template without these parts leaves the dialog exactly as
    /// it renders today rather than throwing. Nothing here needs a template RESOURCE — the
    /// constraint that rules out unfamiliar templated controls (root CLAUDE.md #2) is untouched.</para>
    /// </summary>
    public static void CentreCommandButton(ContentDialog dialog)
    {
        dialog.Opened += (d, _) =>
        {
            // A second visible button keeps the template's columns.
            if (!string.IsNullOrEmpty(d.SecondaryButtonText) || !string.IsNullOrEmpty(d.CloseButtonText)) return;
            if (TryCentreFooter(d, 0) != FooterState.Missing) return;

            // UI-49: the footer can be missing at Opened; keep looking after each layout pass, within a bound.
            var passes = 0;
            var done = false;
            EventHandler<object>? retry = null;
            retry = (_, _) =>
            {
                if (done) return;
                passes++;
                var state = TryCentreFooter(d, passes);
                if (state == FooterState.Missing && passes < FooterSearchPassLimit) return;
                if (state == FooterState.Missing)
                    Serilog.Log.Warning("One-button dialog {Title}: footer not found after {Passes} layout passes; button left where the template puts it", d.Title, passes);
                done = true;
                d.LayoutUpdated -= retry;
            };
            d.LayoutUpdated += retry;
            d.Closed += (_, _) =>
            {
                if (done) return;
                done = true;
                d.LayoutUpdated -= retry;
                Serilog.Log.Warning("One-button dialog {Title}: closed before its footer was found", d.Title);
            };
        };
    }

    /// <summary>How many layout passes after Opened the footer search runs before giving up.</summary>
    internal const int FooterSearchPassLimit = 60;

    private enum FooterState { Missing, Centred, Unusable }

    /// <summary>Centres the button if the footer is in the tree; <see cref="FooterState.Missing"/> while it is not there yet.</summary>
    private static FooterState TryCentreFooter(ContentDialog dialog, int layoutPasses)
    {
        if (FindDescendantByName(dialog, "PrimaryButton") is not Button button) return FooterState.Missing;
        if (FindDescendantByName(dialog, CommandSpacePartName) is not Grid commandSpace) return FooterState.Missing;
        if (commandSpace.ColumnDefinitions.Count != CommandSpaceColumnCount)
        {
            Serilog.Log.Warning("One-button dialog {Title}: footer has {Count} columns, expected {Expected}; button left as is",
                dialog.Title, commandSpace.ColumnDefinitions.Count, CommandSpaceColumnCount);
            return FooterState.Unusable;
        }
        ApplyCentring(commandSpace, button);
        Serilog.Log.Information("One-button dialog {Title}: button centred {Passes} layout passes after opening (footer {FooterWidth} px wide)",
            dialog.Title, layoutPasses, commandSpace.ActualWidth);
        // UI-49: a button that only moves keeps its 160 px minimum and raises no SizeChanged of its own, so the footer and dialog are watched too.
        SizeChangedEventHandler reapply = (_, _) =>
        {
            var liveSpace = FindDescendantByName(dialog, CommandSpacePartName) as Grid ?? commandSpace;
            var liveButton = FindDescendantByName(dialog, "PrimaryButton") as Button ?? button;
            if (liveSpace.ColumnDefinitions.Count == CommandSpaceColumnCount && ApplyCentring(liveSpace, liveButton))
                Serilog.Log.Information("One-button dialog {Title}: centring re-applied after a size change", dialog.Title);
        };
        dialog.SizeChanged += reapply;
        commandSpace.SizeChanged += reapply;
        button.SizeChanged += reapply;
        return FooterState.Centred;
    }

    private static readonly int[] CollapsedColumnIndexes = [PrimaryColumnIndex, SecondSpacerIndex];

    /// <summary>Collapses the footer's other columns and centres the button; true when anything had to change.</summary>
    private static bool ApplyCentring(Grid commandSpace, Button button)
    {
        var changed = false;
        foreach (var index in CollapsedColumnIndexes)
        {
            var column = commandSpace.ColumnDefinitions[index];
            if (column.Width.IsAbsolute && column.Width.Value == 0) continue;
            column.Width = new GridLength(0);
            changed = true;
        }
        if (button.HorizontalAlignment != HorizontalAlignment.Center)
        {
            button.HorizontalAlignment = HorizontalAlignment.Center;
            changed = true;
        }
        if (button.MinWidth < CentredButtonMinWidth)
        {
            button.MinWidth = CentredButtonMinWidth;
            changed = true;
        }
        return changed;
    }

    /// <summary>The centred button's minimum width, so a short label is not a small target.</summary>
    internal const double CentredButtonMinWidth = 160;

    /// <summary>The ContentDialog template's button-row Grid, and the two of its five columns UI-46 collapses.</summary>
    internal const string CommandSpacePartName = "CommandSpace";
    internal const int CommandSpaceColumnCount = 5;
    internal const int PrimaryColumnIndex = 0;
    internal const int SecondSpacerIndex = 3;

    /// <summary>Depth-first search of the applied template for a named element.</summary>
    internal static FrameworkElement? FindDescendantByName(DependencyObject root, string name)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.Name == name) return fe;
            if (FindDescendantByName(child, name) is { } found) return found;
        }
        return null;
    }

    /// <summary>
    /// The hover tints for the two filled-button palettes, named once.
    ///
    /// <para>They were literals in FIVE places before UI-3 (<see cref="CreateAccentButton"/>,
    /// <see cref="CreateCompactButton"/>'s accent branch, <c>HomePage</c>'s record button, and both
    /// faces of <see cref="ColorFor"/>), so an accent tweak could land on one face of a button that
    /// swaps between them and not the other — the drift Kimi flagged at r7 and Codex finished
    /// counting at r8, after a first pass caught only three of the five. Only the HOVER values need
    /// naming: the resting colours are already the shared <see cref="AccentBlue"/> /
    /// <see cref="AccentRed"/> constants.</para>
    ///
    /// <para><see cref="AccentBlueHover"/> is public because <c>HomePage</c>'s record button is
    /// outside this class and shares the palette deliberately — it is the same blue affordance.
    /// <see cref="AccentRedHover"/> stays private: nothing outside uses the danger FILL (the danger
    /// COMPACT button uses a translucent wash, a different treatment), and widening it would invite
    /// exactly the copy this pair exists to stop.</para>
    /// </summary>
    public static readonly Windows.UI.Color AccentBlueHover = ColorHelper.FromArgb(255, 30, 144, 255);
    private static readonly Windows.UI.Color AccentRedHover = ColorHelper.FromArgb(255, 220, 80, 80);

    /// <summary>
    /// The one way a factory button is built (A11Y-2, 2026-10-23): a plain <see cref="Button"/>, so
    /// keyboard focus, Enter/Space and the "button" role come with the control. Until then every
    /// factory here returned a <see cref="Border"/> with a <c>Tapped</c> handler, which Tab skips —
    /// a keyboard user could not get past setup's terms step (UAT 293.23). The old look is kept
    /// through the Button's own resource keys, the sidebar's mechanism (<c>MainWindow.CreateSidebarButton</c>).
    ///
    /// <para>Each button gets its OWN brushes, never the shared <see cref="Brush"/> cache, so
    /// <see cref="SetButtonPalette"/> can recolour one button by changing brushes the template
    /// already points at. The stretch alignments are a Border's defaults (a Button's are Left and
    /// Center), so a button sits in its row exactly where the Border did. The pinned SDK's default
    /// Button style sets no MinWidth or MinHeight, so the padding decides the size as before.</para>
    /// </summary>
    private static Button NewThemedButton(UIElement content, Windows.UI.Color normal, Windows.UI.Color hover,
        Windows.UI.Color pressed, Windows.UI.Color? border, Thickness padding, double cornerRadius = 8)
    {
        var normalBrush = new SolidColorBrush(normal);
        var borderBrush = new SolidColorBrush(border ?? Colors.Transparent);
        var button = new Button
        {
            Content = content,
            Background = normalBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(border.HasValue ? 1 : 0),
            CornerRadius = new CornerRadius(cornerRadius),
            Padding = padding,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            // A click leaves focus where it was, as the Border did (a word box keeps it after Add);
            // Tab still reaches the button.
            AllowFocusOnInteraction = false,
        };
        button.Resources["ButtonBackgroundPointerOver"] = new SolidColorBrush(hover);
        button.Resources["ButtonBackgroundPressed"] = new SolidColorBrush(pressed);
        // A disabled button keeps its face; SetButtonEnabled dims it, as the Border's opacity did.
        button.Resources["ButtonBackgroundDisabled"] = normalBrush;
        foreach (var key in ButtonBorderStateKeys)
            button.Resources[key] = borderBrush;
        // Tunnelling, so it runs before the Button's own key handling (see SetButtonEnabled).
        button.PreviewKeyDown += SwallowActivationWhileInert;
        button.PreviewKeyUp += SwallowActivationWhileInert;
        return button;
    }

    private static void SwallowActivationWhileInert(object sender, KeyRoutedEventArgs e)
    {
        if (sender is Button button && InertWhileFocused.TryGetValue(button, out _)
            && e.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space)
            e.Handled = true;
    }

    /// <summary>Factory buttons SetButtonEnabled kept enabled but inert because they had focus.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Button, object> InertWhileFocused = new();
    private static readonly object InertMarker = new();

    private static readonly string[] ButtonBorderStateKeys =
        ["ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed", "ButtonBorderBrushDisabled"];

    /// <summary>
    /// Recolours a factory button's resting, hover and pressed faces in place. Use it, never a
    /// <c>Background</c> write: the template replaces <c>Background</c> under the pointer, so a raw
    /// write is lost on the first hover.
    /// </summary>
    internal static void SetButtonPalette(Button button, Windows.UI.Color normal, Windows.UI.Color hover, Windows.UI.Color pressed)
    {
        if (button.Background is SolidColorBrush resting) resting.Color = normal;
        if (button.Resources.TryGetValue("ButtonBackgroundPointerOver", out var h) && h is SolidColorBrush hoverBrush)
            hoverBrush.Color = hover;
        if (button.Resources.TryGetValue("ButtonBackgroundPressed", out var p) && p is SolidColorBrush pressedBrush)
            pressedBrush.Color = pressed;
    }

    private static TextBlock ButtonLabel(string text, double fontSize, Windows.UI.Color foreground, bool semiBold) => new()
    {
        Text = text,
        FontSize = fontSize,
        FontWeight = semiBold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = Brush(foreground),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>UI-40: a card that is a button (a template choice): card colours, hover tint, Tab and Enter reach it.</summary>
    public static Button CreateCardButton(UIElement content, RoutedEventHandler onClick)
    {
        var button = NewThemedButton(content, CardBg, HoverBg, HoverBg, CardBorderColor,
            new Thickness(16, 12, 16, 12), CardCornerRadius);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Click += onClick;
        return button;
    }

    /// <summary>A11Y-8: a button with no face of its own; a caller that needs one sets it with <see cref="SetButtonPalette"/>.</summary>
    public static Button CreatePlainButton(UIElement content, Thickness padding, double cornerRadius, RoutedEventHandler onClick)
    {
        var button = NewThemedButton(content, Colors.Transparent, Colors.Transparent, Colors.Transparent,
            border: null, padding, cornerRadius);
        button.Click += onClick;
        return button;
    }

    /// <summary>UI-69: an icon or checkbox with its text beside it; the text wraps instead of running off the card.</summary>
    public static Grid CreateStatusLine(FrameworkElement icon, TextBlock text)
    {
        text.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(text, 1);
        return new Grid
        {
            ColumnSpacing = 6,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
            },
            Children = { icon, text }
        };
    }

    /// <summary>Blue filled accent button.</summary>
    public static Button CreateAccentButton(string text, RoutedEventHandler? onClick = null)
    {
        var button = NewThemedButton(ButtonLabel(text, 13, TextPrimary, semiBold: true),
            AccentBlue, AccentBlueHover, AccentBlueHover, border: null, new Thickness(16, 8, 16, 8));
        if (onClick != null) button.Click += onClick;
        return button;
    }

    /// <summary>
    /// One button whose LABEL, PALETTE and action follow the state of a long operation — "Download
    /// X" while idle, "Cancel Download" while it runs (UI-3).
    ///
    /// <para><b>Why a type rather than two calls.</b> The palette changes with the state, so the
    /// button's faces must be re-read from the CORE at every swap — a palette captured when the
    /// button was built leaves hover showing the old colour. <see cref="Repaint"/> recolours the
    /// button's own brushes (<see cref="SetButtonPalette"/>), which the template's hover and press
    /// states already point at.</para>
    ///
    /// <para>Owner rule (UAT §91.5): *"instead of a separate cancel download button, the already
    /// existing Download button should simply change to 'Cancel Download' … This should be universal
    /// wherever it applies in the app."* A shared type is how the second and third site get the
    /// behaviour without a hand-rolled copy — the [[UI-2]] lesson.</para>
    ///
    /// <para>A <see cref="Button"/> since A11Y-2 (it was a <see cref="Border"/>, which Tab skips);
    /// Button is a templated control the CLI-launched build already renders (the sidebar, PR
    /// #1217), which is what the WinUI 3 constraint asks.</para>
    /// </summary>
    public sealed class ActionToggleButton
    {
        private readonly ActionToggleCore _core;
        private readonly TextBlock _label;

        internal ActionToggleButton(Button element, TextBlock label, ActionToggleCore core)
        {
            Element = element;
            _label = label;
            _core = core;
            Repaint();
        }

        public Button Element { get; }

        /// <summary>True while the button is showing its cancel face — what callers branch on.</summary>
        public bool IsCancelling => _core.IsCancelling;

        /// <summary>Idle: the primary action, accent-tinted. Its label was bound at construction.</summary>
        public void ShowPrimary()
        {
            _core.ShowPrimary();
            Repaint();
        }

        /// <summary>Running: the cancel action, danger-tinted so it cannot read as "start again".</summary>
        public void ShowCancel()
        {
            _core.ShowCancel();
            Repaint();
        }

        private void Repaint()
        {
            _label.Text = _core.Label;
            var hover = ColorFor(_core.Palette, hovered: true);
            SetButtonPalette(Element, ColorFor(_core.Palette, hovered: false), hover, hover);
        }
    }

    /// <summary>
    /// Maps a toggle state to its colour. Re-read on every repaint, so a theme change mid-operation
    /// gives the post-swap face the NEW palette — something captured closures can never do.
    /// </summary>
    internal static Windows.UI.Color ColorFor(TogglePalette palette, bool hovered) => palette switch
    {
        TogglePalette.Cancel => hovered ? AccentRedHover : AccentRed,
        _ => hovered ? AccentBlueHover : AccentBlue,
    };

    /// <summary>
    /// Builds an <see cref="ActionToggleButton"/> in its primary state. BOTH labels are bound here,
    /// and the transitions take no arguments, so a caller structurally cannot put the cancel label
    /// on the primary state (Codex diff review — the earlier API allowed exactly that while its doc
    /// claimed labels could not drift). The caller wires ONE <c>Click</c> handler and branches on
    /// <see cref="ActionToggleButton.IsCancelling"/>. <paramref name="compact"/> gives it the
    /// <see cref="CreateCompactButton"/> size, for a model card where it sits beside Select, Delete
    /// and <see cref="CreateActiveStatusBadge"/>.
    /// </summary>
    public static ActionToggleButton CreateActionToggleButton(string primaryText, string cancelText, bool compact = false)
    {
        var core = new ActionToggleCore(primaryText, cancelText);
        var label = ButtonLabel(string.Empty, compact ? CompactControlFontSize : 13, TextPrimary, semiBold: true);
        // Repaint (in the constructor) sets the label and the palette for the primary state.
        var button = NewThemedButton(label, AccentBlue, AccentBlueHover, AccentBlueHover, border: null,
            compact ? CompactControlPadding : new Thickness(16, 8, 16, 8));
        button.MinWidth = compact ? ModelCardControlMinWidth : 0;
        return new ActionToggleButton(button, label, core);
    }

    // One size for everything on a model card's right side: Select, Delete, Download and the Active badge.
    private const double CompactControlFontSize = 12;

    /// <summary>The minimum width of a model card's Select, Download and Active controls, so the three
    /// read as one size whichever label a card shows ("Download" is the widest, about 86 px).</summary>
    public const double ModelCardControlMinWidth = 96;
    private static Thickness CompactControlPadding => new(14, 6, 14, 6);
    private static Thickness CompactControlPaddingInsideBorder => new(13, 5, 13, 5);

    /// <summary>
    /// The green "Active" status on a model card (the Models page and the built-in AI models), the same
    /// size as the <see cref="CreateCompactButton"/> buttons it stands in for. Not
    /// <see cref="CreateActiveBadge"/>, the small marker beside a title.
    /// </summary>
    public static Border CreateActiveStatusBadge() => new()
    {
        Background = Brush(ColorHelper.FromArgb(51, 48, 209, 88)), // the green the card's status icon sits on
        CornerRadius = new CornerRadius(8),
        Padding = CompactControlPadding,
        MinWidth = ModelCardControlMinWidth,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = "Active",
            FontSize = CompactControlFontSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(AccentGreenText),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    /// <summary>The green "Best for this PC" tag after a model's name and size, on the Models and AI Enhancement pages.</summary>
    public static Microsoft.UI.Xaml.Documents.Run CreateBestForThisPcTag() => new()
    {
        // Non-breaking spaces: on a narrow page the tag moves to the next line whole
        // instead of splitting after "this" (owner, 2026-10-09).
        Text = "  Best\u00A0for\u00A0this\u00A0PC",
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Foreground = Brush(AccentGreenText),
    };

    /// <summary>Subtle secondary button with border.</summary>
    public static Button CreateSecondaryButton(string text, RoutedEventHandler? onClick = null)
    {
        var button = NewThemedButton(ButtonLabel(text, 13, TextSecondary, semiBold: false),
            Colors.Transparent, HoverBg, HoverBg, CardBorderColor, new Thickness(16, 8, 16, 8));
        if (onClick != null) button.Click += onClick;
        return button;
    }

    /// <summary>
    /// A glyph-only button — a 24×24 <see cref="Button"/> around a <see cref="Viewbox"/> holding a
    /// <see cref="FontIcon"/> — for an action that belongs BESIDE a line of text rather than in a
    /// button row (LIC-25: the License page's refresh beside the status chip). Neutral hover
    /// (<see cref="HoverBg"/>) unless the caller's hover colour carries a meaning, as History's green
    /// redo and blue "new image" do (A11Y-8). The accessible name doubles as the tooltip: a glyph
    /// names nothing, to a pointer user or to Narrator.
    ///
    /// <para><paramref name="glyphSize"/> tunes the GLYPH only; the 24 DIP border is fixed and is the
    /// pointer target (LIC-26, Codex plan round). The two were separated rather than scaled together
    /// because the License page's caller sits beside 12 px text and needed a smaller ARROW, while that
    /// same icon is the only control that force-validates a stored key without re-entering it — the
    /// documented Invalid / DisabledReadOnly / OfflineGrace recovery — so shrinking what the user has
    /// to hit would have traded a recovery path for a visual preference.</para>
    ///
    /// <para><paramref name="glyphOffsetY"/> shifts the GLYPH down (positive) or up inside the fixed
    /// border, as a translation only — the border, its hover square and the pointer target do not
    /// move. It exists because "centred" is not "aligned with text" (LIC-26 follow-up, owner
    /// 2026-09-08: the arrow "appears to be sticking out from the top a little bit"). A capital
    /// letter sits BELOW the centre of its own line box — the descender space beneath it counts
    /// toward the box and a capital uses none of it — while an icon font's em has no descender, so a
    /// centred glyph lands on the row's exact mid-line, about 0.75 DIP above 12 px capitals. Layout
    /// rounding cannot place anything at 0.75, so the License page passes 1.</para>
    /// </summary>
    public static Button CreateIconButton(string glyph, string accessibleName, RoutedEventHandler onClick,
                                          double glyphSize = 12, double glyphOffsetY = 0,
                                          Windows.UI.Color? hoverBackground = null, Windows.UI.Color? hoverForeground = null)
    {
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 11,
            Foreground = Brush(SubtleText),
        };
        // (0, +y, 0, -y) is a pure translation of a centred fixed-size child: its margin box stays
        // glyphSize tall, so the centring arithmetic is unchanged and only the ink moves.
        var glyphBox = new Viewbox
        {
            Width = glyphSize,
            Height = glyphSize,
            Margin = new Thickness(0, glyphOffsetY, 0, -glyphOffsetY),
            Child = icon,
        };
        var hoverFace = hoverBackground ?? HoverBg;
        var button = NewThemedButton(glyphBox, Colors.Transparent, hoverFace, hoverFace, border: null,
            new Thickness(0), cornerRadius: 4);
        button.Width = 24;
        button.Height = 24;
        button.VerticalAlignment = VerticalAlignment.Center;

        OnPointerHover(button,
            () => icon.Foreground = Brush(hoverForeground ?? TextSecondary),
            () => icon.Foreground = Brush(SubtleText));
        button.Click += onClick;

        SetIconLabel(button, accessibleName);
        return button;
    }

    /// <summary>
    /// Pointer enter/exit on a factory button. Registered with <c>handledEventsToo</c> because a
    /// <see cref="Button"/> handles pointer input itself; the template's resource keys already own
    /// the background, so this is only for what they cannot reach (an icon's colour).
    /// </summary>
    private static void OnPointerHover(UIElement element, Action enter, Action exit)
    {
        element.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler((_, _) => enter()), true);
        element.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, _) => exit()), true);
    }

    /// <summary>
    /// Names a glyph-only control twice, the same way: as its tooltip (a pointer user sees only the
    /// glyph) and as its accessible name (a glyph is not a name). The one way every icon-only
    /// button in the app is labelled (2026-10-14 tooltip pass), <see cref="CreateIconButton"/> included.
    /// </summary>
    public static void SetIconLabel(FrameworkElement element, string label)
    {
        ToolTipService.SetToolTip(element, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, label);
    }

    /// <summary>UI-8: the box with an X at its right edge while it holds text; a one-line TextBox has its own.</summary>
    public static Grid WithClearButton(PasswordBox box, string label)
    {
        // Focus first: the button collapses once the box is empty, and focus on it would jump elsewhere.
        var clear = CreateIconButton("\uE711", label, (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.Password = "";
        });
        clear.HorizontalAlignment = HorizontalAlignment.Right;
        clear.Margin = new Thickness(0, 0, 4, 0);

        void ShowWhenFilled() =>
            clear.Visibility = box.Password.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        box.PasswordChanged += (_, _) => ShowWhenFilled();
        ShowWhenFilled();

        void MakeRoom(object sender, RoutedEventArgs e)
        {
            box.Loaded -= MakeRoom;
            box.ApplyTemplate();
            var padding = box.Padding;
            box.Padding = new Thickness(padding.Left, padding.Top, padding.Right + clear.Width, padding.Bottom);
            // The show-password button has its own column; the negative margin moves it into the padding, beside the X.
            if (FindDescendantByName(box, RevealButtonPartName) is { } reveal)
                reveal.Margin = new Thickness(-clear.Width, 0, clear.Width, 0);
        }
        box.Loaded += MakeRoom;

        return new Grid { HorizontalAlignment = HorizontalAlignment.Left, Children = { box, clear } };
    }

    /// <summary>The PasswordBox template's show-password button.</summary>
    internal const string RevealButtonPartName = "RevealButton";

    /// <summary>
    /// The glyph-only copy button History's rows and Home's last-transcription card share (moved out
    /// of HistoryPage on 2026-10-14 so the second copy is this one, not a duplicate). A tap copies
    /// <paramref name="getText"/>'s text through <paramref name="copy"/> and says what happened:
    /// HIS-1's rules, kept whole — the feedback follows the copy's RESULT (a check mark on a failed
    /// copy would be the silent lie HIS-1 fixed), the tooltip is opened EXPLICITLY (setting it only
    /// configures hover content), each tap's own tooltip is always closed, and a generation guard
    /// keeps rapid re-taps from leaving a stuck glyph. Then the hover label comes back.
    /// </summary>
    public static Button CreateCopyButton(string label, string copiedLabel,
        Func<string> getText, Func<string, Task<bool>> copy)
    {
        const string CopyGlyph = "";
        var icon = new FontIcon { Glyph = CopyGlyph, FontSize = 11, Foreground = Brush(SubtleText) };
        var hover = ColorHelper.FromArgb(30, 142, 142, 147);
        var button = NewThemedButton(new Viewbox { Width = 12, Height = 12, Child = icon },
            Colors.Transparent, hover, hover, border: null, new Thickness(0), cornerRadius: 4);
        button.Width = 24;
        button.Height = 24;
        button.VerticalAlignment = VerticalAlignment.Center;
        SetIconLabel(button, label);
        var feedbackGeneration = 0;
        var feedbackActive = false; // hover must not overwrite the feedback tint
        OnPointerHover(button,
            () => { if (!feedbackActive) icon.Foreground = Brush(TextPrimary); },
            () => { if (!feedbackActive) icon.Foreground = Brush(SubtleText); });
        // The button sits inside History rows that react to their own tap; the Border it replaced
        // marked the tap handled, and so does this, so a copy never also acts on the row.
        button.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, e) => e.Handled = true), true);
        button.Click += async (_, _) =>
        {
            var copied = await copy(getText() ?? "");
            var generation = ++feedbackGeneration;
            feedbackActive = true;
            icon.Glyph = copied ? "" : ""; // CheckMark / Cancel
            icon.Foreground = Brush(copied ? AccentGreenText : FailureText);
            var tip = new ToolTip { Content = copied ? copiedLabel : HistoryImagePresentation.CopyFailedLabel };
            ToolTipService.SetToolTip(button, tip);
            tip.IsOpen = true;
            await Task.Delay(1200);
            tip.IsOpen = false;
            if (generation != feedbackGeneration) return;
            feedbackActive = false;
            icon.Glyph = CopyGlyph;
            icon.Foreground = Brush(SubtleText);
            // Back to the hover label, read here because Home changes it with the text it shows (ENH-55).
            ToolTipService.SetToolTip(button, Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button));
        };
        return button;
    }

    /// <summary>What a model card's status icon means — its colour alone said it (Models page, and the
    /// built-in AI models, which copy that icon).</summary>
    public static string ModelStatusTooltip(bool inUse, bool downloaded) =>
        inUse ? "In use" : downloaded ? "Downloaded" : "Not downloaded";

    /// <summary>The API key Save buttons (Models page, AI Enhancement): a save is checked first.</summary>
    public const string SaveKeyTooltip = "Checks the key with the provider, then saves it";

    /// <summary>
    /// A link's opacity under the pointer. 0.8 took <see cref="AccentBlueText"/> to 4.24:1 on the
    /// dark card; at this value it still clears 4.5:1 on the page and the card in both themes
    /// (pinned by <c>ThemeTextContrastTests</c>).
    /// </summary>
    public const double LinkHoverOpacity = 0.9;

    /// <summary>
    /// Link-style text (hover-dim + click action) for an in-page ACTION rather than a URL — the
    /// License page's lost-key and feedback links, the onboarding License step's lost-key link and
    /// Home's trial line share it (moved here from LicensePage on 2026-09-02 so the wizard did not
    /// grow a second copy). A TextBlock holding ONE inline <see cref="Hyperlink"/> since A11Y-2
    /// (2026-10-23): the Hyperlink takes keyboard focus, runs on Enter and is announced as a link,
    /// which a tapped TextBlock never was. Change its text through <see cref="SetActionLinkText"/>:
    /// assigning the TextBlock's <c>Text</c> replaces its inlines and removes the link.
    /// </summary>
    public static TextBlock CreateActionLink(string text, Action onTap, string? tooltip = null, string? accessibleName = null)
    {
        var hyperlink = new Hyperlink
        {
            Foreground = Brush(AccentBlueText),
            UnderlineStyle = UnderlineStyle.None, // the look this replaced
        };
        // The Hyperlink is what takes focus, so Narrator reads its name, not the TextBlock's.
        if (accessibleName != null)
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(hyperlink, accessibleName);
        hyperlink.Inlines.Add(new Run { Text = text });
        hyperlink.Click += (_, _) => onTap();

        var link = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };
        link.Inlines.Add(hyperlink);
        link.PointerEntered += (_, _) => link.Opacity = LinkHoverOpacity;
        link.PointerExited += (_, _) => link.Opacity = 1.0;
        if (tooltip != null) ToolTipService.SetToolTip(link, tooltip);
        return link;
    }

    /// <summary>SET-6: a dialog's link to a setting; the page opens only once the dialog is gone.</summary>
    internal static TextBlock CreateSettingLink(ContentDialog dialog, SettingEntry setting)
        => CreateActionLink("Close and open the setting", () =>
        {
            dialog.Closed += (_, _) => App.MainWindowInstance?.NavigateToSetting(setting);
            dialog.Hide();
        }, accessibleName: $"Close and open the setting {setting.Label}");

    /// <summary>Changes the text of a <see cref="CreateActionLink"/> link and keeps the link.</summary>
    public static void SetActionLinkText(TextBlock link, string text)
    {
        if (link.Inlines.Count > 0 && link.Inlines[0] is Hyperlink hyperlink
            && hyperlink.Inlines.Count > 0 && hyperlink.Inlines[0] is Run run)
            run.Text = text;
    }

    /// <summary>Danger button (red text, subtle bg).</summary>
    public static Button CreateDangerButton(string text, RoutedEventHandler? onClick = null)
    {
        var hover = ColorHelper.FromArgb(30, 255, 69, 58);
        var button = NewThemedButton(ButtonLabel(text, 13, FailureText, semiBold: false),
            Colors.Transparent, hover, hover, ColorHelper.FromArgb(80, 255, 69, 58), new Thickness(16, 8, 16, 8));
        if (onClick != null) button.Click += onClick;
        return button;
    }

    /// <summary>Compact button for use inside cards and list rows. Supports accent, danger, and default styles.</summary>
    public static Button CreateCompactButton(string text, bool isAccent = false, bool isDanger = false, RoutedEventHandler? onClick = null)
    {
        Windows.UI.Color normal, hover, foreground;
        Windows.UI.Color? border = null;

        if (isAccent)
        {
            normal = AccentBlue;
            hover = AccentBlueHover;
            foreground = TextPrimary;
        }
        else if (isDanger)
        {
            normal = Colors.Transparent;
            hover = ColorHelper.FromArgb(30, 255, 69, 58);
            foreground = FailureText;
            border = ColorHelper.FromArgb(80, 255, 69, 58);
        }
        else
        {
            normal = ColorHelper.FromArgb(128, CardBorderColor.R, CardBorderColor.G, CardBorderColor.B);
            hover = HoverBg;
            foreground = TextSecondary;
        }

        var pressed = ColorHelper.FromArgb(
            (byte)Math.Min(255, hover.A + 30),
            (byte)Math.Max(0, hover.R - 20),
            (byte)Math.Max(0, hover.G - 20),
            (byte)Math.Max(0, hover.B - 20));

        // The danger button's 1 px border comes out of the padding, so it is exactly as tall as
        // Select, Download and the Active badge (a Select beside it stretches to its height).
        var button = NewThemedButton(ButtonLabel(text, CompactControlFontSize, foreground, semiBold: true),
            normal, hover, pressed, border,
            border.HasValue ? CompactControlPaddingInsideBorder : CompactControlPadding);
        if (onClick != null) button.Click += onClick;
        return button;
    }

    /// <summary>
    /// Disable/enable a factory button. <c>IsEnabled</c> also takes a disabled button out of the
    /// Tab order and tells Narrator; the 0.5 opacity is the disabled look the Border-era buttons
    /// had. A disabled control shows no tooltip, so put a reason on a sibling.
    ///
    /// <para>The one exception: a button disabled while it has keyboard focus. Disabling it would
    /// move focus to the next control, and the user's next Enter would press THAT (Codex diff r1,
    /// A11Y-2: Enter on setup's Activate, Enter again, and Buy opened). That button stays enabled and
    /// focused but inert — dimmed, no hit testing, Enter and Space swallowed — until it is enabled
    /// again. A mouse click never focuses a factory button, so only a keyboard press reaches this.</para>
    /// </summary>
    public static void SetButtonEnabled(Button btn, bool enabled, string? text = null)
    {
        var inert = !enabled && btn.FocusState != FocusState.Unfocused;
        if (inert) InertWhileFocused.AddOrUpdate(btn, InertMarker);
        else InertWhileFocused.Remove(btn);
        btn.IsEnabled = enabled || inert;
        btn.IsHitTestVisible = enabled;
        btn.Opacity = enabled ? 1.0 : 0.5;
        if (text != null && btn.Content is TextBlock tb)
            tb.Text = text;
    }

    /// <summary>
    /// Prevent a control from capturing mouse wheel events so the parent ScrollViewer can scroll.
    /// WinUI 3 ToggleSwitch, ComboBox, and similar controls eat PointerWheelChanged by default.
    ///
    /// <para><b>An OPEN ComboBox popup is exempt</b> (owner-reported 2026-07-31: scrolling up past
    /// "Auto-detect" in the language list kept scrolling the page underneath). The
    /// <c>handledEventsToo: true</c> registration below re-dispatches wheel events the popup's own
    /// list already consumed, so a list that has hit its top/bottom leaks the wheel to the page —
    /// the opposite of standard dropdown behaviour, where the list simply stops. While a combo is
    /// dropped down, its own scrolling owns the wheel, so the un-handling is skipped.</para>
    /// </summary>
    public static void AllowParentScroll(UIElement element)
    {
        element.AddHandler(UIElement.PointerWheelChangedEvent,
            new PointerEventHandler((s, e) =>
            {
                if (s is ComboBox { IsDropDownOpen: true }) return; // popup owns the wheel
                e.Handled = false;
            }), true);
    }

    /// <summary>ScrollViewer wrapper with page padding and content bg.</summary>
    public static ScrollViewer CreatePageScrollWrapper(UIElement content)
    {
        var border = new Border
        {
            Background = Brush(ContentBg),
            Padding = new Thickness(PagePadding),
            Child = content
        };

        // Global fix: force all PointerWheelChanged events as unhandled so the
        // ScrollViewer always processes them. WinUI 3 controls (ToggleSwitch,
        // ComboBox, Slider, etc.) eat wheel events, breaking page scrolling.
        border.AddHandler(UIElement.PointerWheelChangedEvent,
            new PointerEventHandler((s, e) => e.Handled = false), true);

        return new ScrollViewer { Content = border };
    }

    /// <summary>
    /// Sets a page's content inside the shared page scroll wrapper. On a mid-session
    /// rebuild the existing ScrollViewer + Border wrapper is reused and only the inner
    /// content swaps — replacing the whole wrapper would recreate the ScrollViewer and
    /// snap the page back to the top (the Enhancement activate/deactivate scroll-reset
    /// bug). Every page's build method must set its content through this, never via
    /// Content = CreatePageScrollWrapper(...) directly.
    /// </summary>
    public static void SetPageScrollContent(Page page, UIElement content)
    {
        if (page.Content is ScrollViewer scroller && scroller.Content is Border pageHost)
            pageHost.Child = content;
        else
            page.Content = CreatePageScrollWrapper(content);
    }

    /// <summary>Opens a page scrolled so <paramref name="target"/> sits one page padding below the top, then runs <paramref name="then"/>.</summary>
    internal static void ScrollToOnLoad(Page page, Func<FrameworkElement> target, Action? then = null)
    {
        page.Loaded += OnLoaded;

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            page.Loaded -= OnLoaded; // once: a revisit never moves the page
            // Low priority, so the first layout pass has placed the target.
            page.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!page.IsLoaded) return;
                page.UpdateLayout(); // a list the page filled on load has to count, and has a width only then
                if (target() is not { } element) return; // a control added a moment ago is in the tree, but may not say IsLoaded yet
                if (page.Content is ScrollViewer scroller) // the Log Viewer's page does not scroll
                {
                    var top = element.TransformToVisual(scroller)
                        .TransformPoint(new global::Windows.Foundation.Point(0, 0)).Y + scroller.VerticalOffset;
                    scroller.ChangeView(null, Math.Max(0, top - PagePadding), null, disableAnimation: true);
                    scroller.UpdateLayout();
                }
                // One turn later, so a drop-down opens where the scrolled picker is.
                if (then is not null)
                    page.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { if (page.IsLoaded) then(); });
            });
        }
    }

    /// <summary>SET-6: opens a page at one setting and focuses it; a setting the page does not show now leaves it at its top.</summary>
    internal static void ShowSettingOnLoad(Page page, SettingEntry setting)
    {
        Control? control = null;
        ScrollToOnLoad(page, () =>
        {
            control = FindSetting(page, setting) ?? (setting.ShownBy.Length > 0 ? FindSetting(page, setting with { Label = setting.ShownBy }) : null);
            // The title, where there is one: the switch is centred beside a longer text.
            return (control is null ? null : Microsoft.UI.Xaml.Automation.AutomationProperties.GetLabeledBy(control) as FrameworkElement ?? control)!;
        }, () =>
        {
            control!.AllowFocusWhenDisabled = true; // a switch that waits for another one is still the setting asked for
            control.Focus(FocusState.Keyboard); // Keyboard, so the focus frame shows which one
        });
    }

    private static Control? FindSetting(DependencyObject root, SettingEntry setting)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            // No width: it sits in a part of the page that is hidden now.
            if (child is Control { ActualWidth: > 0 } control && SettingsIndex.Names(setting, SpokenName(control))) return control;
            if (FindSetting(child, setting) is { } found) return found;
        }
        return null;
    }

    private static string? SpokenName(Control control)
        => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(control) is { Length: > 0 } name
            ? name
            : (Microsoft.UI.Xaml.Automation.AutomationProperties.GetLabeledBy(control) as TextBlock)?.Text;

    /// <summary>Queues UI work for an element; one that left the tree detaches instead, because WinUI 3 does not always deliver Unloaded (HIS-30).</summary>
    internal static bool EnqueueWhileLoaded(this FrameworkElement element, Action detach, Action work)
        => element.DispatcherQueue.TryEnqueue(() => { if (element.IsLoaded) work(); else detach(); });

    /// <summary>Focuses a picker and opens its list.</summary>
    internal static void OpenPicker(ComboBox combo)
    {
        if (!combo.IsLoaded) return;
        combo.Focus(FocusState.Programmatic);
        combo.IsDropDownOpen = true;
    }
}
