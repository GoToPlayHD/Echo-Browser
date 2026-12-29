using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using EchoBrowser.Models;
using EchoBrowser.Services;
using Xunit;

namespace EchoBrowser.Tests;

/// <summary>Angepasste Startseite: erlaubte Werte, alte und beschädigte Einstellungsdateien, Inkognito, Zurücksetzen.</summary>
public class StartPageOptionsTests
{
    private static JsonElement Json(object? value) => JsonSerializer.SerializeToElement(value);

    private static JsonElement PageJson(AppSettings settings, bool isIncognito = false) =>
        JsonDocument.Parse(StartPageOptions.ToPageJson(settings, isIncognito)).RootElement;

    private static AppSettings Load(string json)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(json)!;
        settings.RepairMissingValues();
        return settings;
    }

    /// <summary>Einstellungen mit einer Bilddatei, die es wirklich gibt.</summary>
    private static AppSettings WithImage(out string file)
    {
        file = Path.Combine(AppPaths.DataFolder, $"bild-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(file, new byte[] { 1 });
        return new AppSettings { StartpageBackgroundPath = file };
    }

    [Theory]
    [InlineData("Background", "hills")]
    [InlineData("Background", " Glow ", "glow")]
    [InlineData("BackgroundColor", "#12abEF", "#12ABEF")]
    [InlineData("ImageDim", 80)]
    [InlineData("ImageBlur", 0)]
    [InlineData("Header", "greeting")]
    [InlineData("Name", "Max")]
    [InlineData("ShowSearch", false)]
    [InlineData("SearchWidth", "wide")]
    [InlineData("Columns", 4)]
    [InlineData("MostVisitedCount", 12)]
    [InlineData("TileSize", "large")]
    [InlineData("TileStyle", "filled")]
    [InlineData("ShowNote", true)]
    [InlineData("Position", "center")]
    public void AllowedValues_AreTaken(string key, object value, object? expected = null)
    {
        var page = new StartPageSettings();
        Assert.True(StartPageOptions.TrySet(page, key, Json(value)));
        Assert.Equal(expected ?? value, typeof(StartPageSettings).GetProperty(key)!.GetValue(page));
    }

    [Theory]
    [InlineData("Background", "url(https://example.com/)")]
    [InlineData("Background", 1)]
    [InlineData("Background", null)]
    [InlineData("BackgroundColor", "red")]
    [InlineData("BackgroundColor", "#fff;background:url(x)")]
    [InlineData("ImageDim", 81)]
    [InlineData("ImageDim", -1)]
    [InlineData("ImageBlur", 2.5)]
    [InlineData("ImageBlur", "4px")]
    [InlineData("Header", "\"><script>")]
    [InlineData("Name", 5)]
    [InlineData("ShowSearch", "true")]
    [InlineData("ShowSearch", 1)]
    [InlineData("SearchWidth", "huge")]
    [InlineData("Columns", 3)]
    [InlineData("Columns", 9)]
    [InlineData("Columns", 1e30)]
    [InlineData("MostVisitedCount", 5)]
    [InlineData("MostVisitedCount", 1000)]
    [InlineData("TileSize", "")]
    [InlineData("Position", "bottom")]
    [InlineData("StartpageBackgroundPath", "C:\\Windows\\win.ini")]
    [InlineData("columns", 5)]
    public void OtherValues_AreRejected_AndChangeNothing(string key, object? value)
    {
        var page = new StartPageSettings();
        Assert.False(StartPageOptions.TrySet(page, key, Json(value)));
        Assert.Equal(JsonSerializer.Serialize(new StartPageSettings()), JsonSerializer.Serialize(page));
    }

    [Fact]
    public void EveryProperty_CanBeSet()
    {
        // Neue Eigenschaft ohne Zeile in TrySet: Sie ließe sich weder ändern noch aus der Datei lesen
        var defaults = new StartPageSettings { Background = StartPageOptions.DefaultBackground };
        foreach (var property in typeof(StartPageSettings).GetProperties())
        {
            Assert.True(StartPageOptions.TrySet(new StartPageSettings(), property.Name, Json(property.GetValue(defaults))), property.Name);
        }
    }

    [Fact]
    public void Texts_AreShortenedAndCleaned()
    {
        var page = new StartPageSettings();
        Assert.True(StartPageOptions.TrySet(page, "Name", Json("  Max\r\n\u0007 Muster " + new string('x', 100))));
        Assert.StartsWith("Max Muster x", page.Name);
        Assert.Equal(StartPageOptions.MaxNameLength, page.Name.Length);

        Assert.True(StartPageOptions.TrySet(page, "Note", Json("eins\r\nzwei\tdrei\u0000 ")));
        Assert.Equal("eins\nzwei\tdrei ", page.Note);

        // Kein halbes Emoji an der Grenze
        Assert.True(StartPageOptions.TrySet(page, "Note", Json(new string('x', StartPageOptions.MaxNoteLength - 1) + "😀😀")));
        Assert.Equal(StartPageOptions.MaxNoteLength - 1, page.Note.Length);
    }

    [Fact]
    public void OldSettingsFile_LooksLikeBefore()
    {
        var settings = Load("""{"SearchEngine":"bing","IsStartpageFavoritesVisible":false}""");
        var page = PageJson(settings);
        Assert.Equal("bing", settings.SearchEngine);
        Assert.Equal("default", page.GetProperty("Background").GetString());
        Assert.Equal("logo", page.GetProperty("Header").GetString());
        Assert.Equal(6, page.GetProperty("Columns").GetInt32());
        Assert.True(page.GetProperty("ShowShortcuts").GetBoolean());
        Assert.False(page.GetProperty("AreShortcutsOpen").GetBoolean());

        // Wer schon ein eigenes Bild hatte, behält es
        WithImage(out string file);
        settings = Load($$"""{"StartpageBackgroundPath":{{JsonSerializer.Serialize(file)}}}""");
        Assert.Equal("image", PageJson(settings).GetProperty("Background").GetString());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("{}")]
    public void DamagedStartPage_FallsBackToTheDefault(string json)
    {
        var settings = Load($$"""{"StartPage":{{json}},"SearchEngine":"bing"}""");
        Assert.Equal("bing", settings.SearchEngine);
        Assert.Equal(JsonSerializer.Serialize(new StartPageSettings()), JsonSerializer.Serialize(settings.StartPage));
    }

    [Fact]
    public void DamagedValue_CostsOnlyItself()
    {
        var settings = Load("""
            {"StartPage":{"Columns":"viele","ImageDim":9000,"Header":"clock","Name":null,"Neu":{"a":[1]},"TileStyle":"plain"},"SearchEngine":"bing"}
            """);
        Assert.Equal("bing", settings.SearchEngine);
        Assert.Equal((6, 0, "clock", "", "plain"),
            (settings.StartPage.Columns, settings.StartPage.ImageDim, settings.StartPage.Header, settings.StartPage.Name, settings.StartPage.TileStyle));
    }

    [Fact]
    public void Settings_SurviveSavingAndLoading()
    {
        var settings = new AppSettings
        {
            StartPage = { Background = "color", BackgroundColor = "#A1B2C3", Name = "Zoë", ShowNote = true, Note = "a\nb <c>", Columns = 8, ShowMostVisited = false }
        };
        var loaded = Load(JsonSerializer.Serialize(settings));
        Assert.Equal(JsonSerializer.Serialize(settings.StartPage), JsonSerializer.Serialize(loaded.StartPage));
        Assert.Equal("a\nb <c>", loaded.StartPage.Note);
    }

    [Fact]
    public void Image_NeedsAnExistingFile()
    {
        var settings = WithImage(out string file);
        Assert.Equal("image", StartPageOptions.ActiveBackground(settings));

        settings.StartPage.Background = "dots";
        Assert.Equal("dots", StartPageOptions.ActiveBackground(settings));
        Assert.True(PageJson(settings).GetProperty("HasImage").GetBoolean()); // bleibt zur Auswahl

        settings.StartPage.Background = "image";
        File.Delete(file);
        Assert.Equal("default", StartPageOptions.ActiveBackground(settings));
        Assert.False(PageJson(settings).GetProperty("HasImage").GetBoolean());
    }

    [Fact]
    public void ChoosingAnImage_ShowsIt_AndRemovingKeepsAnotherBackground()
    {
        var settings = WithImage(out string file);
        settings.StartPage.Background = "dots";
        StartPageOptions.SetImage(settings, file);
        Assert.Equal("image", StartPageOptions.ActiveBackground(settings));
        StartPageOptions.SetImage(settings, "");
        Assert.Equal("default", StartPageOptions.ActiveBackground(settings));

        settings.StartPage.Background = "dots";
        StartPageOptions.SetImage(settings, "");
        Assert.Equal("dots", StartPageOptions.ActiveBackground(settings));
    }

    [Fact]
    public void Incognito_GetsTheLook_ButNothingPersonal()
    {
        var settings = WithImage(out string file);
        settings.StartPage.Header = "greeting";
        settings.StartPage.Name = "Max";
        settings.StartPage.ShowNote = true;
        settings.StartPage.Note = "geheim";

        string json = StartPageOptions.ToPageJson(settings, isIncognito: true);
        Assert.DoesNotContain("Max\"", json);
        Assert.DoesNotContain("geheim", json);
        var page = JsonDocument.Parse(json).RootElement;
        Assert.Equal("greeting", page.GetProperty("Header").GetString());
        Assert.Equal("image", page.GetProperty("Background").GetString());
        Assert.False(page.GetProperty("ShowNote").GetBoolean());
        Assert.False(page.GetProperty("ShowMostVisited").GetBoolean());
        Assert.False(page.GetProperty("AreShortcutsOpen").GetBoolean());

        // Der Pfad der Bilddatei (mit Benutzernamen) geht auch die normale Seite nichts an
        Assert.DoesNotContain(Path.GetFileName(file), StartPageOptions.ToPageJson(settings, isIncognito: false));
        Assert.Equal("geheim", settings.StartPage.Note);
    }

    [Fact]
    public void PageJson_IsSafeInsideAScript()
    {
        var settings = new AppSettings { StartPage = { Name = "</script><b>", Note = "<!-- ##SHORTCUTS_JSON## \u2028" } };
        string json = StartPageOptions.ToPageJson(settings, isIncognito: false);
        Assert.DoesNotContain("<", json);
        Assert.DoesNotContain("\u2028", json);
        Assert.Equal("</script><b>", PageJson(settings).GetProperty("Name").GetString());
    }

    [Fact]
    public void SwitchingShortcutsOn_AlsoOpensThem()
    {
        var settings = new AppSettings { IsStartpageFavoritesVisible = false };
        Assert.True(StartPageOptions.TrySetFromPage(settings, "ShowShortcuts", Json(false)));
        Assert.False(settings.IsStartpageFavoritesVisible);
        Assert.True(StartPageOptions.TrySetFromPage(settings, "ShowShortcuts", Json(true)));
        Assert.True(settings.IsStartpageFavoritesVisible);

        Assert.False(StartPageOptions.TrySetFromPage(settings, null, Json(true)));
        Assert.False(StartPageOptions.TrySetFromPage(settings, "ShowShortcuts", Json("nein")));
        Assert.True(settings.IsStartpageFavoritesVisible);
    }

    [Fact]
    public void Reset_KeepsTheNoteText_AndCanBeUndone()
    {
        var settings = WithImage(out string file);
        settings.IsStartpageFavoritesVisible = false;
        settings.StartPage.Name = "Max";
        settings.StartPage.ShowNote = true;
        settings.StartPage.Note = "Milch";
        settings.StartPage.Columns = 8;
        settings.StartpageShortcuts.Add(new("Echo", "https://example.com/"));

        var backup = StartPageOptions.Reset(settings);
        Assert.Equal(JsonSerializer.Serialize(new StartPageSettings { Note = "Milch" }), JsonSerializer.Serialize(settings.StartPage));
        Assert.Equal("", settings.StartpageBackgroundPath);
        Assert.True(settings.IsStartpageFavoritesVisible);
        Assert.Single(settings.StartpageShortcuts);

        // Inzwischen weitergeschrieben: Rückgängig gilt dem Aussehen, nicht dem Text
        settings.StartPage.Note = "Milch, Brot";
        StartPageOptions.Restore(settings, backup!);
        Assert.Equal(("Max", true, 8, file, false),
            (settings.StartPage.Name, settings.StartPage.ShowNote, settings.StartPage.Columns, settings.StartpageBackgroundPath, settings.IsStartpageFavoritesVisible));
        Assert.Equal("Milch, Brot", settings.StartPage.Note);
    }

    [Fact]
    public void ResettingTwice_StillUndoesToTheFirstState()
    {
        var settings = new AppSettings { StartPage = { Background = "hills", Name = "Max", Note = "Milch" } };
        var backup = StartPageOptions.Reset(settings);
        Assert.Same(backup, StartPageOptions.Reset(settings, backup));

        // Denselben Farbverlauf noch einmal anzuklicken ändert nichts
        settings.StartPage.Background = StartPageOptions.DefaultBackground;
        Assert.Same(backup, StartPageOptions.Reset(settings, backup));

        StartPageOptions.Restore(settings, backup!);
        Assert.Equal(("hills", "Max"), (settings.StartPage.Background, settings.StartPage.Name));

        // Seitdem Geändertes ist ein neuer Stand
        StartPageOptions.Reset(settings);
        settings.StartPage.Columns = 8;
        Assert.Equal(8, StartPageOptions.Reset(settings, backup)!.Page.Columns);
    }

    [Fact]
    public void IsDefault_NoticesEverythingAResetWouldChange()
    {
        Assert.True(StartPageOptions.IsDefault(new AppSettings()));
        Assert.True(StartPageOptions.IsDefault(new AppSettings { StartPage = { Note = "bleibt" } }));

        Assert.False(StartPageOptions.IsDefault(new AppSettings { IsStartpageFavoritesVisible = false }));
        Assert.False(StartPageOptions.IsDefault(new AppSettings { StartPage = { Background = "dots" } }));
        // Auch, was gerade nicht zu sehen ist
        Assert.False(StartPageOptions.IsDefault(new AppSettings { StartPage = { Name = "Max" } }));
        Assert.False(StartPageOptions.IsDefault(new AppSettings { StartPage = { BackgroundColor = "#123456" } }));
        var settings = WithImage(out _);
        settings.StartPage.Background = StartPageOptions.DefaultBackground;
        Assert.False(StartPageOptions.IsDefault(settings));
    }

    /// <summary>Seite und Programm müssen dieselben Namen und Grenzen kennen.</summary>
    [Fact]
    public void Page_OffersExactlyTheAllowedValues()
    {
        string html = PageTemplates.Raw("start.html");

        IEnumerable<string> Choices(string name) =>
            Regex.Matches(html, $"<input type=\"radio\"[^>]* name=\"{name}\" value=\"([^\"]+)\"").Select(m => m.Groups[1].Value);
        Assert.Equal(StartPageOptions.Backgrounds, Choices("Background"));
        Assert.Equal(StartPageOptions.Headers, Choices("Header"));
        Assert.Equal(StartPageOptions.SearchWidths, Choices("SearchWidth"));
        Assert.Equal(StartPageOptions.TileSizes, Choices("TileSize"));
        Assert.Equal(StartPageOptions.TileStyles, Choices("TileStyle"));
        Assert.Equal(StartPageOptions.Positions, Choices("Position"));
        Assert.Equal(StartPageOptions.MostVisitedCounts.Select(n => n.ToString()), Choices("MostVisitedCount"));
        Assert.Equal(Enumerable.Range(StartPageOptions.MinColumns, StartPageOptions.MaxColumns - StartPageOptions.MinColumns + 1).Select(n => n.ToString()), Choices("Columns"));

        Assert.Matches($"name=\"ImageDim\"[^>]* max=\"{StartPageOptions.MaxImageDim}\"", html);
        Assert.Matches($"name=\"ImageBlur\"[^>]* max=\"{StartPageOptions.MaxImageBlur}\"", html);
        Assert.Matches($"name=\"Name\"[^>]* maxlength=\"{StartPageOptions.MaxNameLength}\"", html);
        Assert.Matches($"id=\"txtNote\"[^>]* maxlength=\"{StartPageOptions.MaxNoteLength}\"", html);

        // Jedes Bedienelement der Seitenleiste gehört zu einer Einstellung
        string sheet = html[html.IndexOf("<dialog id=\"sheet\"", StringComparison.Ordinal)..];
        sheet = sheet[..sheet.IndexOf("</dialog>", StringComparison.Ordinal)];
        foreach (Match control in Regex.Matches(sheet, " name=\"([^\"]+)\""))
        {
            Assert.NotNull(typeof(StartPageSettings).GetProperty(control.Groups[1].Value));
        }

        // … und der Teil der Seite, den sie ins Bild holt, ist da
        foreach (Match shown in Regex.Matches(sheet, " data-shows=\"([^\"]+)\""))
        {
            Assert.Contains($"id=\"{shown.Groups[1].Value}\"", html);
        }
    }

    [Fact]
    public void EveryBackground_HasANameAndAStyle()
    {
        string html = PageTemplates.Raw("start.html");
        foreach (string background in StartPageOptions.Backgrounds)
        {
            Assert.Contains($"[data-background=\"{background}\"]", html);
            Assert.NotEqual("Start_Background" + background, Tr.Get("Start_Background" + char.ToUpperInvariant(background[0]) + background[1..]));
        }

        var settings = new AppSettings { StartPage = { Background = "rings" } };
        Assert.Contains(Tr.Get("Start_BackgroundRings"), SettingsPageService.StartBackgroundStatus(settings));
        Assert.Equal(Tr.Get("Settings_StartBackgroundNone"), SettingsPageService.StartBackgroundStatus(new AppSettings()));
    }

    /// <summary>
    /// Auf den gezeichneten Hintergründen steht Text ohne deckende Fläche: Er muss auf dem stärksten Ton lesbar sein und sich
    /// auch von den Haarlinien noch abheben, in jedem Design und mit jeder Akzentfarbe.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("#FFFF00")]
    [InlineData("#0000FF")]
    [InlineData("#000000")]
    [InlineData("#FFFFFF")]
    [InlineData("#F43F5E")]
    [InlineData("#00FF66")]
    public void Text_IsReadableOnDrawnBackgrounds(string? accent)
    {
        var tints = Regex.Matches(PageTemplates.Raw("start.html"), @"--(tint[a-z-]*): color-mix\(in srgb, var\(--echo-accent\) (\d+)%, var\(--echo-window\)\)")
            .ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / 100.0);
        Assert.Equal(4, tints.Count);
        Assert.Equal(tints["tint"], tints.Where(t => t.Key != "tint-line").Max(t => t.Value));

        foreach (var preset in new[] { ThemePreset.SilverAnthracite, ThemePreset.MidnightOled, ThemePreset.TitaniumLight, ThemePreset.CobaltSlate })
        {
            var palette = ThemePalettes.For(preset);
            if (accent != null) ThemeManager.SetAccent(palette, ThemeManager.ColorFromHex(accent));

            Color Tint(string name) => Contrast.Mix(palette["WindowBackgroundBrush"], palette["AccentSilverBrush"], tints[name]);
            foreach (string text in new[] { "TextPrimaryBrush", "TextSecondaryBrush" })
            {
                AssertContrast(palette[text], Tint("tint"), Contrast.Text, $"{preset} {accent}: {text} auf dem stärksten Ton");
                AssertContrast(palette[text], Tint("tint-line"), Contrast.Graphics, $"{preset} {accent}: {text} auf dem Rand des Horizonts");
                AssertContrast(palette[text], palette["BorderBrush"], Contrast.Text, $"{preset} {accent}: {text} auf Ringen und Punkten");
            }
        }
    }

    private static void AssertContrast(Color text, Color background, double minimum, string what)
    {
        double ratio = Contrast.Ratio(text, background);
        Assert.True(ratio >= minimum, $"{what}: {ratio:F2}:1 statt mindestens {minimum}:1");
    }
}
