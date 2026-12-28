using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace EchoBrowser.Tests;

/// <summary>Prüft die Sprachdateien in Localization/ auf Vollständigkeit und passende Platzhalter.</summary>
public class LocalizationFileTests
{
    private const string ReferenceLanguage = "de";

    private static string LocalizationDirectory() => Path.Combine(ProjectDirectory(), "Localization");

    private static string ProjectDirectory()
    {
        // Vom Testausgabeordner nach oben bis zum Projektordner mit EchoBrowser.csproj
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "EchoBrowser.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    /// <summary>Quelltexte des Programms (ohne Tests und Ausgabeordner).</summary>
    private static IEnumerable<(string Name, string Text)> Sources(params string[] extensions)
    {
        string root = ProjectDirectory();
        var folders = new[] { "InternalPages", "Models", "Services", "Themes", "Views" };
        return Directory.GetFiles(root)
            .Concat(folders.SelectMany(f => Directory.GetFiles(Path.Combine(root, f), "*", SearchOption.AllDirectories)))
            .Where(f => extensions.Contains(Path.GetExtension(f)))
            .Select(f => (Path.GetRelativePath(root, f), File.ReadAllText(f)));
    }

    /// <summary>Ein fehlender Text erscheint sonst erst zur Laufzeit – als Name des Schlüssels in der Oberfläche.</summary>
    [Fact]
    public void EveryTextUsedInTheCode_Exists()
    {
        var known = Load(ReferenceLanguage).Keys.ToHashSet();
        var used = new Regex(@"\{loc:Loc (?<key>\w+)\}|\bTr\.(?:Get|Format)\(\s*""(?<key>\w+)""\s*[,)]|\{\{(?:t|js):(?<key>\w+)\}\}");

        var missing = Sources(".xaml", ".cs", ".html")
            .Where(s => !s.Name.EndsWith("PageLocalizer.cs", StringComparison.Ordinal)) // erklärt dort nur die Schreibweise
            .SelectMany(s => used.Matches(s.Text).Select(m => (s.Name, Key: m.Groups["key"].Value)))
            .Where(u => !known.Contains(u.Key))
            .Distinct()
            .ToList();

        Assert.Empty(missing);
    }

    /// <summary>Farben und Schriftgrößen kommen aus dem Design-System (docs/DESIGN.md), nicht aus einzelnen Oberflächen (Content = wählbare Farbe).</summary>
    [Fact]
    public void Views_HaveNoOwnColorsOrFontSizes()
    {
        var literal = new Regex(@"(?:(?<! Content)=""|>)#[0-9A-Fa-f]{6,8}\b|FontSize=""\d|Property=""FontSize"" Value=""\d");
        var found = Sources(".xaml")
            .Where(s => !s.Name.StartsWith("Themes", StringComparison.Ordinal))
            .SelectMany(s => literal.Matches(s.Text).Select(m => $"{s.Name}: {m.Value}"))
            .ToList();

        Assert.Empty(found);
    }

    private static Dictionary<string, string> Load(string lang)
    {
        string path = Path.Combine(LocalizationDirectory(), $"{lang}.json");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
    }

    public static IEnumerable<object[]> OtherLanguages() =>
        Directory.GetFiles(LocalizationDirectory(), "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(lang => lang != ReferenceLanguage)
            .Select(lang => new object[] { lang! });

    private static string[] Placeholders(string text) =>
        Regex.Matches(text, @"\{\d+(:[^}]*)?\}").Select(m => m.Value).OrderBy(p => p).ToArray();

    [Fact]
    public void AtLeastGermanAndEnglishExist()
    {
        Assert.True(File.Exists(Path.Combine(LocalizationDirectory(), "de.json")));
        Assert.True(File.Exists(Path.Combine(LocalizationDirectory(), "en.json")));
    }

    [Theory]
    [MemberData(nameof(OtherLanguages))]
    public void Language_HasExactlyTheSameKeysAsGerman(string lang)
    {
        var reference = Load(ReferenceLanguage).Keys.ToHashSet();
        var keys = Load(lang).Keys.ToHashSet();

        Assert.Empty(reference.Except(keys));   // fehlende Übersetzungen
        Assert.Empty(keys.Except(reference));   // Übersetzungen ohne deutschen Text
    }

    [Theory]
    [MemberData(nameof(OtherLanguages))]
    public void Language_KeepsAllPlaceholders(string lang)
    {
        var reference = Load(ReferenceLanguage);
        var translations = Load(lang);

        var wrong = translations
            .Where(t => reference.ContainsKey(t.Key) && !Placeholders(t.Value).SequenceEqual(Placeholders(reference[t.Key])))
            .Select(t => t.Key)
            .ToList();

        Assert.Empty(wrong);
    }

    [Theory]
    [MemberData(nameof(OtherLanguages))]
    public void Language_HasNoEmptyTexts(string lang)
    {
        Assert.Empty(Load(lang).Where(t => string.IsNullOrWhiteSpace(t.Value)).Select(t => t.Key));
    }
}
