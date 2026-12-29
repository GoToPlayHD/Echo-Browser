using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Xml.Linq;
using EchoBrowser.Models;
using EchoBrowser.Services;
using Xunit;

namespace EchoBrowser.Tests;

/// <summary>Ersteinrichtung: wann sie erscheint, wo sie weitergeht und ob sie auf den Bildschirm passt.</summary>
public class FirstRunSetupTests
{
    [Fact]
    public void ExistingUsers_NeverSeeIt()
    {
        // settings.json von 1.4.0: kennt FirstRunStep noch nicht
        var settings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("""{"Language":"fr","HasCompletedFirstRunLanguageSetup":true}""")!;

        Assert.False(FirstRunSetup.IsNeeded(settings));
        Assert.False(FirstRunSetup.UsesWindowsLanguage(settings));
        Assert.Equal("fr", settings.Language);
    }

    [Fact]
    public void WindowsLanguage_CountsOnlyBeforeTheFirstShow()
    {
        Assert.True(FirstRunSetup.UsesWindowsLanguage(new AppSettings()));
        // Der PC ging mittendrin aus: Die schon gewählte Sprache bleibt
        Assert.False(FirstRunSetup.UsesWindowsLanguage(new AppSettings { FirstRunStep = 1, Language = "es" }));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(3, 3)]
    [InlineData(4, 4)]
    [InlineData(-5, 1)]
    [InlineData(99, 4)]
    public void InterruptedSetup_ContinuesAtTheSameStep(int stored, int expected)
    {
        Assert.Equal(expected, FirstRunSetup.StartStep(new AppSettings { FirstRunStep = stored }));
    }

    [Fact]
    public void OpenedAgain_StartsAtTheBeginning()
    {
        Assert.Equal(1, FirstRunSetup.StartStep(new AppSettings { HasCompletedFirstRunLanguageSetup = true, FirstRunStep = 3 }));
    }

    /// <summary>1366 × 768 mit Taskleiste: bis 150 % muss die ganze Karte samt Bild Platz haben, bei 200 % entfällt das Bild.</summary>
    [Theory]
    [InlineData(1.0, true, false)]
    [InlineData(1.25, true, true)]
    [InlineData(1.5, true, true)]
    [InlineData(2.0, false, true)]
    public void SmallScreen_WindowStaysInsideTheWorkArea(double scale, bool showsPicture, bool isCompact)
    {
        var workArea = new Rect(0, 0, 1366, 768 - 48 * scale);
        var layout = FirstRunSetup.Layout(new Rect(-8, -8, 1382, 784), workArea, scale);

        var pixels = new Rect(layout.Bounds.Left * scale, layout.Bounds.Top * scale, layout.Bounds.Width * scale, layout.Bounds.Height * scale);
        pixels.Inflate(-0.01, -0.01); // Rundung
        Assert.True(workArea.Contains(pixels));
        Assert.Equal(showsPicture, layout.ShowsPicture);
        Assert.Equal(isCompact, layout.IsCompact);
    }

    /// <summary>Werte der Auswahlkarten, die Echo nicht kennt, blieben ohne Wirkung. Der Tag der Gruppe ist der Schlüssel der Einstellung.</summary>
    [Fact]
    public void EveryChoice_IsAnAllowedValue()
    {
        Assert.Equal(Enum.GetNames<ThemePreset>().Order(), Choices("ThemePreset").Order());
        Assert.Equal(SettingValues.SearchEngines, Choices("SearchEngine"));
        Assert.Equal(SettingValues.TrackingPreventionLevels.Order(), Choices("TrackingPreventionLevel").Order());
        Assert.Equal(SettingValues.StartupBehaviors, Choices("StartupBehavior"));
        Assert.All(Choices("VerticalTabs"), value => Assert.True(bool.TryParse(value, out _)));
        Assert.All(Choices("AccentColor"), value => Assert.NotNull(ThemeManager.TryParseHex(value)));
        Assert.Contains(new AppSettings().AccentColor, Choices("AccentColor"));
    }

    private static List<string> Choices(string setting, [CallerFilePath] string thisFile = "")
    {
        var window = XDocument.Load(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "Views", "FirstRunWindow.xaml"));
        var group = window.Descendants().Single(e => (string?)e.Attribute("Tag") == setting);
        // Die eigene Akzentfarbe kommt erst zur Laufzeit dazu
        return group.Elements().Select(c => (string?)c.Attribute("Tag") ?? (string?)c.Attribute("Content")).OfType<string>().ToList();
    }

    [Fact]
    public void LargeScreen_CentersOverTheMainWindow_AlsoOnASecondMonitor()
    {
        var owner = new Rect(-1700, 200, 1300, 800);
        var layout = FirstRunSetup.Layout(owner, new Rect(-1920, 0, 1920, 1040), 1);

        Assert.Equal(owner.Left + owner.Width / 2, layout.Bounds.Left + layout.Bounds.Width / 2);
        Assert.Equal(owner.Top + owner.Height / 2, layout.Bounds.Top + layout.Bounds.Height / 2);
        Assert.False(layout.IsCompact);
    }
}
