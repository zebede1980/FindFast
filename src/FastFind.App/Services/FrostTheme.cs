using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace FastFind.App.Services;

public static class FrostTheme
{
    /// <summary>True when the chosen theme comes out dark: "Dark", or "System" while Windows is set to dark apps.</summary>
    public static bool IsDark(string theme) => theme switch
    {
        "Dark" => true,
        "Light" => false,
        _ => !WindowsUsesLightApps(),
    };

    private static bool WindowsUsesLightApps()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch (Exception) { return true; }
    }

    public static readonly string[] Accents = ["Mint", "Windows", "Indigo", "Sky", "Amber", "Rose", "Violet"];

    internal static Color Accent(string choice, bool dark) => choice switch
    {
        "Windows" => dark ? SystemColors.AccentColorLight2 : SystemColors.AccentColorDark2,
        "Indigo" => Rgb(dark ? 0xABB9FF : 0x384DCB),
        "Sky" => Rgb(dark ? 0x79CCFF : 0x04659A),
        "Amber" => Rgb(dark ? 0xFFC568 : 0x915100),
        "Rose" => Rgb(dark ? 0xFFABBD : 0xB02754),
        "Violet" => Rgb(dark ? 0xCCAEFF : 0x7240BB),
        _ => Rgb(dark ? 0x69E1CB : 0x006C60),
    };

    private static Color Rgb(int hex) => Color.FromRgb((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);

    public static void Apply(ResourceDictionary resources, string theme, string accentName = "Mint", bool compact = false)
    {
        resources["FrostRowHeight"] = compact ? 30d : 38d;
        resources["FrostListSize"] = compact ? 13d : 14d;
        resources["FrostNavPadding"] = new Thickness(10, compact ? 4 : 7, 10, compact ? 4 : 7);
        resources["FrostSelectionThickness"] = new Thickness(0);
        if (SystemParameters.HighContrast) { ApplyHighContrast(resources); return; }

        bool dark = IsDark(theme);
        Color accent = Accent(accentName, dark);
        void Set(string key, Color colour, int alpha = 255) => resources[key] = Tint(colour, (byte)alpha);
        ApplyAccent(resources, accent, dark ? Rgb(0x071F27) : Colors.White, accent);
        Set("FrostWarningBrush", Rgb(dark ? 0xFFB68D : 0xA53C12));
        Set("FrostWindowTintBrush", Rgb(dark ? 0x0A1926 : 0xF4F7FC), dark ? 207 : 224);
        Set("FrostWindowTintInactiveBrush", Rgb(dark ? 0x101F2D : 0xF4F7FC), 240);
        resources["FrostGlowABrush"] = Glow(accent, dark ? 42 : 22, 0, 0, .46, .87);
        resources["FrostGlowBBrush"] = Glow(Rgb(0x797FE9), dark ? 48 : 25, .92, 0, .54, .68);
        resources["FrostCaptionShadeBrush"] = Shade(dark ? Colors.Black : Colors.White, 80);
        Set("FrostPaneBrush", Rgb(dark ? 0x111E28 : 0xFFFFFF));
        Set("FrostDialogBrush", Rgb(dark ? 0x152530 : 0xF6F8FC));
        Set("FrostTextSecondaryBrush", Rgb(dark ? 0xC0D0D9 : 0x42536D));
        Set("FrostTextTertiaryBrush", Rgb(dark ? 0xABC0CE : 0x51637C));
        Color edge = dark ? Colors.White : Rgb(0x14243B);
        Set("FrostCardBrush", Colors.White, dark ? 14 : 190);
        Set("FrostCardStrokeBrush", edge, 34);
        Set("FrostFieldBrush", Rgb(dark ? 0x0D1822 : 0xF1F5FA));
        Set("FrostFieldStrokeBrush", edge, 42);
        Set("FrostHoverBrush", edge, 19);
        Set("FrostPressedBrush", edge, 30);
        Set("FrostTabSelectedBrush", accent, dark ? 38 : 26);
        Set("FrostDividerBrush", edge, 32);
        Set("RowSelectedBrush", accent, dark ? 48 : 29);
        Color menu = Rgb(dark ? 0x152530 : 0xF8FAFE);
        resources["FrostMenuTintColor"] = WithAlpha(menu, 220);
        Set("FrostMenuBrush", Colors.White, dark ? 8 : 72);
        Set("FrostMenuSolidBrush", menu);
    }

    private static void ApplyAccent(ResourceDictionary resources, Color accent, Color onAccent, Color text)
    {
        resources["FrostAccentColor"] = accent;
        foreach (string key in new[] { "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush", "FrostBrandBrush" })
            resources[key] = Tint(accent, 255);
        resources["TextOnAccentFillColorPrimaryBrush"] = Tint(onAccent, 255);
        resources["AccentTextFillColorPrimaryBrush"] = resources["FrostActiveStrokeBrush"] = Tint(text, 255);
    }

    /// <summary>
    /// With a high-contrast theme Windows draws no glass, and the user has asked for their own colours: panes become
    /// plain outlines in the text colour, highlights use the system highlight colour, and there is no coloured light.
    /// </summary>
    internal static void ApplyHighContrast(ResourceDictionary resources)
    {
        resources["FrostSelectionThickness"] = new Thickness(2);
        Color text = SystemColors.WindowTextColor, highlight = SystemColors.HighlightColor;
        void Set(string key, Color colour, byte alpha) => resources[key] = Tint(colour, alpha);
        Set("FrostWindowTintBrush", SystemColors.WindowColor, 0xFF);
        Set("FrostWindowTintInactiveBrush", SystemColors.WindowColor, 0xFF);
        Set("FrostCardBrush", SystemColors.WindowColor, 0xFF);
        Set("FrostPaneBrush", SystemColors.WindowColor, 0xFF);
        Set("FrostTextSecondaryBrush", text, 0xFF);
        Set("FrostTextTertiaryBrush", text, 0xFF);
        resources["FrostMenuTintColor"] = SystemColors.WindowColor;
        Set("FrostMenuBrush", SystemColors.WindowColor, 0xFF);
        Set("FrostMenuSolidBrush", SystemColors.WindowColor, 0xFF);
        Set("FrostCardStrokeBrush", text, 0xFF);
        Set("FrostFieldBrush", SystemColors.WindowColor, 0xFF);
        Set("FrostFieldStrokeBrush", text, 0xFF);
        Set("FrostHoverBrush", highlight, 0x40);
        Set("FrostPressedBrush", highlight, 0x59);
        Set("FrostTabSelectedBrush", highlight, 0x59);
        Set("FrostDividerBrush", text, 0x66);
        Set("RowSelectedBrush", SystemColors.WindowColor, 0xFF);
        ApplyAccent(resources, highlight, SystemColors.HighlightTextColor, text);
        resources["FrostWarningBrush"] = SystemColors.WindowTextBrush;
        resources["FrostDialogBrush"] = SystemColors.WindowBrush;
        Set("FrostCaptionShadeBrush", highlight, 0);
        Set("FrostGlowABrush", highlight, 0);
        Set("FrostGlowBBrush", highlight, 0);
    }

    /// <summary>Frozen, because a brush used in a style trigger must be.</summary>
    private static SolidColorBrush Tint(Color colour, byte alpha)
    {
        var brush = new SolidColorBrush(WithAlpha(colour, alpha));
        brush.Freeze();
        return brush;
    }

    private static Color WithAlpha(Color colour, double alpha) => Color.FromArgb((byte)Math.Clamp(Math.Round(alpha), 0, 255), colour.R, colour.G, colour.B);

    /// <summary>Clear at the left, reaching full strength a quarter of the way across and staying there.</summary>
    private static LinearGradientBrush Shade(Color colour, double alpha)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        brush.GradientStops.Add(new GradientStop(WithAlpha(colour, 0), 0));
        brush.GradientStops.Add(new GradientStop(WithAlpha(colour, alpha), 0.25));
        brush.GradientStops.Add(new GradientStop(WithAlpha(colour, alpha), 1));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// A pool of coloured light: brightest at its centre and gone at its edge. The centre and size are fractions of
    /// whatever it is painted on, so the light keeps its place as the window is resized.
    /// </summary>
    private static RadialGradientBrush Glow(Color colour, double alpha, double centreX, double centreY, double radiusX, double radiusY)
    {
        var centre = new Point(centreX, centreY);
        var brush = new RadialGradientBrush { Center = centre, GradientOrigin = centre, RadiusX = radiusX, RadiusY = radiusY };
        brush.GradientStops.Add(new GradientStop(WithAlpha(colour, alpha), 0));
        brush.GradientStops.Add(new GradientStop(WithAlpha(colour, alpha * 0.45), 0.45));
        brush.GradientStops.Add(new GradientStop(WithAlpha(colour, 0), 1));
        brush.Freeze();
        return brush;
    }

}
