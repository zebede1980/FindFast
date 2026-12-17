using System.Windows;
using System.Windows.Media;
using FastFind.App.Services;
using Xunit;

namespace FastFind.App.Tests;

public class FrostThemeTests
{
    [Fact]
    public void Switching_density_updates_existing_resources() => Ui.Run(() =>
    {
        var resources = new ResourceDictionary();
        FrostTheme.Apply(resources, "Dark", "Mint");
        Assert.Equal(38d, resources["FrostRowHeight"]);
        FrostTheme.Apply(resources, "Light", "Indigo", compact: true);
        Assert.Equal(30d, resources["FrostRowHeight"]);
        Assert.Equal(13d, resources["FrostListSize"]);
        if (!SystemParameters.HighContrast)
            Assert.Equal(FrostTheme.Accent("Indigo", false), resources["FrostAccentColor"]);
        return Task.CompletedTask;
    });

    [Fact]
    public void High_contrast_replaces_custom_colours_and_glass() => Ui.Run(() =>
    {
        var resources = new ResourceDictionary();
        FrostTheme.Apply(resources, "Dark", "Amber");
        FrostTheme.ApplyHighContrast(resources);
        Color Brush(string key) => Assert.IsType<SolidColorBrush>(resources[key]).Color;
        Assert.Equal(SystemColors.WindowColor, Brush("FrostPaneBrush"));
        Assert.Equal(SystemColors.WindowColor, Brush("FrostDialogBrush"));
        Assert.Equal(SystemColors.WindowTextColor, Brush("FrostActiveStrokeBrush"));
        Assert.Equal(SystemColors.HighlightTextColor, Brush("TextOnAccentFillColorPrimaryBrush"));
        Assert.Equal(SystemColors.HighlightColor, Brush("AccentFillColorDefaultBrush"));
        Assert.Equal(0, Brush("FrostGlowABrush").A);
        Assert.Equal(0, Brush("FrostGlowBBrush").A);
        Assert.Equal(new Thickness(2), resources["FrostSelectionThickness"]);
        return Task.CompletedTask;
    });

    [Fact]
    public void Accent_choices_follow_windows_or_use_a_readable_preset() => Ui.Run(() =>
    {
        Assert.Equal(SystemColors.AccentColorLight2, FrostTheme.Accent("Windows", true));
        Assert.Equal(SystemColors.AccentColorDark2, FrostTheme.Accent("Windows", false));
        foreach (string choice in FrostTheme.Accents.Where(c => c != "Windows"))
        {
            Assert.True(Contrast(FrostTheme.Accent(choice, true), Color.FromRgb(17, 30, 40)) >= 4.5);
            Assert.True(Contrast(FrostTheme.Accent(choice, false), Colors.White) >= 4.5);
        }
        Assert.Equal(FrostTheme.Accent("Mint", true), FrostTheme.Accent("unknown", true));
        return Task.CompletedTask;
    });

    private static double Contrast(Color a, Color b)
    {
        static double L(Color c) => .2126 * c.ScR + .7152 * c.ScG + .0722 * c.ScB;
        return (Math.Max(L(a), L(b)) + .05) / (Math.Min(L(a), L(b)) + .05);
    }
}
