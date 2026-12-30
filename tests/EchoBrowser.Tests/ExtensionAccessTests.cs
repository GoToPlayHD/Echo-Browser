using System.IO;
using System.Text.Json;
using EchoBrowser.Models;
using EchoBrowser.Services;
using Xunit;

namespace EchoBrowser.Tests;

/// <summary>Zugriff einer Erweiterung auf Websites: Echo ändert die Angaben im Manifest seiner Kopie.</summary>
public sealed class ExtensionAccessTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "echo-access-" + Guid.NewGuid().ToString("N"));

    private void Write(string manifest)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "manifest.json"), manifest);
    }

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private JsonElement Manifest => JsonDocument.Parse(File.ReadAllText(Path.Combine(_dir, "manifest.json"))).RootElement;

    private string[] List(string property) =>
        Manifest.TryGetProperty(property, out var list) ? list.EnumerateArray().Select(e => e.GetString()!).ToArray() : Array.Empty<string>();

    private static ExtensionSiteAccess Access(string mode, params string[] sites) => new() { Mode = mode, Sites = sites.ToList() };

    private const string ActiveTabOnly = """{ "manifest_version": 3, "permissions": [ "activeTab", "scripting" ] }""";
    private const string EverySite = """
        { "manifest_version": 3, "permissions": [ "storage" ], "host_permissions": [ "<all_urls>" ], "optional_host_permissions": [ "*://*/*" ],
          "content_scripts": [ { "matches": [ "<all_urls>" ], "js": [ "a.js" ] }, { "matches": [ "https://*.google.com/maps/*" ], "js": [ "b.js" ] } ] }
        """;

    [Fact]
    public void WithoutChoice_NothingIsWritten()
    {
        Write(EverySite);
        Assert.False(ExtensionAccess.Apply(_dir, null));
        Assert.False(ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.Requested)));
        Assert.False(File.Exists(Path.Combine(_dir, ExtensionAccess.OriginalFileName)));
    }

    [Fact]
    public void AllSites_AddsHostAccessForActiveTabExtensions()
    {
        Write(ActiveTabOnly);
        Assert.True(ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.All)));
        Assert.Equal(new[] { "<all_urls>" }, List("host_permissions"));
        Assert.Equal(new[] { "activeTab", "scripting" }, List("permissions"));
        Assert.False(ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.All))); // schon so
    }

    [Fact]
    public void OnlySites_NarrowsHostsAndContentScripts()
    {
        Write(EverySite);
        Assert.True(ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.OnlySites, "example.org", "maps.google.com")));

        Assert.Equal(new[] { "*://*.example.org/*", "*://*.maps.google.com/*" }, List("host_permissions"));
        Assert.Empty(List("optional_host_permissions")); // früher Erteiltes bliebe sonst wirksam
        var scripts = Manifest.GetProperty("content_scripts").EnumerateArray().Select(s => s.GetProperty("matches").EnumerateArray().Select(m => m.GetString()).ToArray()).ToArray();
        Assert.Equal(new[] { "*://*.example.org/*", "*://*.maps.google.com/*" }, scripts[0]);
        Assert.Equal(new[] { "https://*.maps.google.com/maps/*" }, scripts[1]); // Schema und Pfad des Skripts bleiben
    }

    /// <summary>Geht die Datei mit den Festlegungen verloren, steht noch im Manifest, was zuletzt galt.</summary>
    [Theory]
    [InlineData(ExtensionSiteAccess.OnlySites, "example.org localhost 127.0.0.1")]
    [InlineData(ExtensionSiteAccess.OnClick, "")]
    [InlineData(ExtensionSiteAccess.Requested, "example.org")]
    [InlineData(ExtensionSiteAccess.All, "")]
    public void LostChoice_IsReadFromTheManifest(string mode, string sites)
    {
        foreach (string manifest in new[] { EverySite, ActiveTabOnly, ActiveTabOnly.Replace("3", "2"), ActiveTabOnly.Replace("\"scripting\"", "\"scripting\", \"https://*.google.com/*\"").Replace("3", "2") })
        {
            Write(manifest);
            Assert.Null(ExtensionAccess.Recover(_dir)); // unverändert

            ExtensionAccess.Apply(_dir, Access(mode, sites.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
            string applied = JsonSerializer.Serialize(Manifest);
            var recovered = ExtensionAccess.Recover(_dir);
            if (applied == JsonSerializer.Serialize(JsonDocument.Parse(manifest).RootElement)) recovered ??= new ExtensionSiteAccess(); // nichts zu ändern
            Assert.False(ExtensionAccess.Apply(_dir, recovered)); // dieselbe Wirkung
            Assert.Equal(applied, JsonSerializer.Serialize(Manifest));
            // »Alle« ändert hier nichts und ist von »wie verlangt« nicht zu unterscheiden
            if (manifest == EverySite && mode != ExtensionSiteAccess.All) Assert.Equal((mode, sites), (recovered!.Mode, string.Join(' ', recovered.Sites)));

            ExtensionAccess.Apply(_dir, null);
        }
    }

    [Fact]
    public void LostChoice_TrustsTheBackupOnlyIfItStillFits()
    {
        Write(ActiveTabOnly);
        var chosen = Access(ExtensionSiteAccess.Requested, "example.org"); // im Manifest nicht von »nur ausgewählte« zu unterscheiden
        ExtensionAccess.Apply(_dir, chosen);
        Assert.Same(chosen, ExtensionAccess.Recover(_dir, chosen));
        Assert.Equal(ExtensionSiteAccess.OnlySites, ExtensionAccess.Recover(_dir, Access(ExtensionSiteAccess.All))!.Mode); // veraltet
    }

    [Fact]
    public void OnClick_RemovesEverythingAndRequested_RestoresIt()
    {
        Write(EverySite);
        string before = JsonSerializer.Serialize(Manifest);

        Assert.True(ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.OnClick)));
        Assert.Empty(List("host_permissions"));
        Assert.False(Manifest.TryGetProperty("content_scripts", out _));

        Assert.True(ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.Requested)));
        var restored = Manifest;
        foreach (string property in new[] { "permissions", "host_permissions", "optional_host_permissions", "content_scripts" })
        {
            Assert.Equal(JsonSerializer.Serialize(JsonDocument.Parse(before).RootElement.GetProperty(property)), JsonSerializer.Serialize(restored.GetProperty(property)));
        }
        Assert.False(File.Exists(Path.Combine(_dir, ExtensionAccess.OriginalFileName)));
    }

    /// <summary>
    /// Chromium behält ein erteiltes Recht, solange das Manifest es noch »optional« nennt. Nimmt der Nutzer es zurück, muss die
    /// Erweiterung erst einmal ohne laufen – sonst läse sie weiter alle Websites.
    /// </summary>
    [Theory]
    [InlineData("all", "", "requested", "", true)]
    [InlineData("requested", "a.org,b.org", "requested", "a.org", true)]
    [InlineData("sites", "a.org", "requested", "", true)]
    [InlineData("requested", "a.org", "requested", "a.org,b.org", false)] // es kommt nur etwas dazu
    [InlineData("click", "", "requested", "", false)]
    [InlineData("all", "", "click", "", false)]                            // dort fehlt das Optionale im Manifest ohnehin
    [InlineData("all", "", "sites", "a.org", false)]
    public void TakingBack_OptionalSites_NeedsAnExtraStep(string from, string fromSites, string to, string toSites, bool expected)
    {
        static ExtensionSiteAccess Parse(string mode, string sites) => Access(mode, sites.Split(',', StringSplitOptions.RemoveEmptyEntries));

        Write(EverySite);
        ExtensionAccess.Apply(_dir, Parse(from, fromSites));
        Assert.Equal(expected, ExtensionAccess.WouldKeepGranted(_dir, Parse(from, fromSites), Parse(to, toSites)));
    }

    [Fact]
    public void TakingBack_WithoutOptionalSites_NeedsNoExtraStep()
    {
        Write(ActiveTabOnly);
        ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.All));
        Assert.False(ExtensionAccess.WouldKeepGranted(_dir, Access(ExtensionSiteAccess.All), Access(ExtensionSiteAccess.Requested)));
    }

    /// <summary>Zweite Änderung geht vom Original aus, nicht von der ersten – sonst wäre jede Einschränkung endgültig.</summary>
    [Fact]
    public void ChangingTheChoice_StartsFromTheOriginal()
    {
        Write(EverySite);
        ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.OnClick));
        ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.OnlySites, "example.org"));
        Assert.Equal("*://*.example.org/*", Manifest.GetProperty("content_scripts")[0].GetProperty("matches")[0].GetString());
    }

    [Fact]
    public void ManifestV2_KeepsHostsInPermissions()
    {
        Write("""{ "manifest_version": 2, "permissions": [ "activeTab", "http://*/*" ] }""");
        ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.OnlySites, "example.org"));
        Assert.Equal(new[] { "activeTab", "*://*.example.org/*" }, List("permissions"));
        Assert.False(Manifest.TryGetProperty("host_permissions", out _));
    }

    /// <summary>Was später nachgetragen wurde (Hülle um den Service Worker), bleibt bei jeder Änderung erhalten.</summary>
    [Fact]
    public void OtherChangesToTheManifest_Survive()
    {
        Write("""{ "manifest_version": 3, "permissions": [ "activeTab" ], "background": { "service_worker": "bg.js" } }""");
        ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.All));
        Assert.True(ExtensionCompat.Apply(_dir));
        ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.OnlySites, "example.org"));
        Assert.Equal(ExtensionCompat.WrapperFileName, Manifest.GetProperty("background").GetProperty("service_worker").GetString());
    }

    [Fact]
    public void Consent_IsNeededOnlyWhereTheExtensionWantsAccessAndLacksIt()
    {
        Write(ActiveTabOnly);
        Assert.True(ExtensionAccess.NeedsConsent(_dir, "https://www.example.org/x"));
        Assert.False(ExtensionAccess.NeedsConsent(_dir, "echo://start"));
        Assert.False(ExtensionAccess.NeedsConsent(_dir, null));

        ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.OnlySites, "example.org"));
        Assert.False(ExtensionAccess.NeedsConsent(_dir, "https://www.example.org/x"));
        Assert.True(ExtensionAccess.NeedsConsent(_dir, "https://other.org/"));
        Assert.True(ExtensionAccess.NeedsConsent(_dir, "https://notexample.org/"));
    }

    [Fact]
    public void Consent_IsNotAskedForExtensionsWithoutSiteAccess()
    {
        Write("""{ "manifest_version": 3, "permissions": [ "storage" ] }""");
        Assert.False(ExtensionAccess.NeedsConsent(_dir, "https://example.org/"));
    }

    /// <summary>»Nur diese Website« kommt dazu. Es nimmt nichts weg und macht aus www.google.com nicht ganz google.com.</summary>
    [Fact]
    public void SingleSites_AreAddedWithoutTouchingTheRest()
    {
        Write("""
            { "manifest_version": 3, "permissions": [ "activeTab" ], "host_permissions": [ "https://www.google.com/a/*" ], "optional_host_permissions": [ "*://*/*" ],
              "content_scripts": [ { "matches": [ "<all_urls>" ], "js": [ "a.js" ] } ] }
            """);
        Assert.True(ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.Requested, "example.org")));
        Assert.Equal(new[] { "https://www.google.com/a/*", "*://*.example.org/*" }, List("host_permissions"));
        Assert.Equal(new[] { "*://*/*" }, List("optional_host_permissions"));
        Assert.Equal("<all_urls>", Manifest.GetProperty("content_scripts")[0].GetProperty("matches")[0].GetString());
    }

    [Fact]
    public void OnClick_AllowsTheSitesApprovedSince()
    {
        Write(EverySite);
        ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.OnClick, "example.org"));
        Assert.Equal(new[] { "*://*.example.org/*" }, List("host_permissions"));
        Assert.True(ExtensionAccess.NeedsConsent(_dir, "https://other.org/"));
        Assert.False(ExtensionAccess.NeedsConsent(_dir, "https://example.org/"));
    }

    [Fact]
    public void Consent_IsAskedForRestrictedContentScripts()
    {
        Write("""{ "manifest_version": 3, "content_scripts": [ { "matches": [ "<all_urls>" ], "js": [ "a.js" ] } ] }""");
        Assert.False(ExtensionAccess.NeedsConsent(_dir, "https://example.org/")); // läuft ja überall
        ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.OnClick));
        Assert.True(ExtensionAccess.NeedsConsent(_dir, "https://example.org/"));
        ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.OnClick, "example.org"));
        Assert.False(ExtensionAccess.NeedsConsent(_dir, "https://example.org/"));
    }

    [Fact]
    public void OptionalSites_AreRestrictedToo()
    {
        Write("""{ "manifest_version": 2, "permissions": [ "storage" ], "optional_permissions": [ "history", "*://*/*" ] }""");
        Assert.Equal("optional", ExtensionAccess.RequestedKind(Manifest));
        ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.OnClick));
        Assert.Equal(new[] { "history" }, List("optional_permissions"));
        Assert.True(ExtensionAccess.NeedsConsent(_dir, "https://example.org/"));
    }

    /// <summary>Chromium nimmt bei doppelten Schlüsseln den letzten. Echo ließ sich davon beim Start aufhalten.</summary>
    [Fact]
    public void DuplicateKeys_AreReadLikeChromium()
    {
        Write("""{ "manifest_version": 3, "permissions": [ "tabs" ], "permissions": [ "activeTab" ], /* Kommentar */ }""");
        Assert.True(ExtensionAccess.NeedsConsent(_dir, "https://example.org/"));
        Assert.True(ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.All)));
        Assert.Equal(new[] { "activeTab" }, List("permissions"));
    }

    /// <summary>Ein Fehlschlag muss auffallen – sonst zeigte die Einstellung eine Sperre an, die es nicht gibt.</summary>
    [Fact]
    public void LockedManifest_IsReported()
    {
        Write(EverySite);
        using var locked = new FileStream(Path.Combine(_dir, "manifest.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.ThrowsAny<Exception>(() => ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.OnClick)));
    }

    [Fact]
    public void Capture_NeedsActiveTabAndThisSite()
    {
        Write(ActiveTabOnly);
        Assert.False(ExtensionAccess.MayCapture(_dir, "https://example.org/"));
        ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.Requested, "example.org"));
        Assert.True(ExtensionAccess.MayCapture(_dir, "https://example.org/"));
        Assert.False(ExtensionAccess.MayCapture(_dir, "https://other.org/"));
        Assert.False(ExtensionAccess.MayCapture(_dir, "echo://settings"));

        Write("""{ "manifest_version": 3, "host_permissions": [ "https://example.org/*" ] }"""); // verlangt activeTab nicht
        Assert.False(ExtensionAccess.MayCapture(_dir, "https://example.org/"));
    }

    [Fact]
    public void IPv6_IsRecognisedAgain()
    {
        Write(ActiveTabOnly);
        string site = ExtensionAccess.NormalizeSite("http://[::1]:3000/x")!;
        ExtensionAccess.Apply(_dir, Access(ExtensionSiteAccess.Requested, site));
        Assert.Equal(new[] { "*://[::1]/*" }, List("host_permissions"));
        Assert.False(ExtensionAccess.NeedsConsent(_dir, "http://[::1]:3000/x"));
    }

    [Theory]
    [InlineData("example.org", "example.org")]
    [InlineData(" https://www.Example.org/path?q=1 ", "example.org")]
    [InlineData("*.example.org", "example.org")]
    [InlineData("www.de", "www.de")]
    [InlineData("müller.de", "xn--mller-kva.de")]
    [InlineData("http://localhost:8080/", "localhost")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("*", null)]
    [InlineData("a b", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("chrome-extension://abc", null)]
    public void SitesAreNormalized(string? input, string? expected) => Assert.Equal(expected, ExtensionAccess.NormalizeSite(input));

    [Theory]
    [InlineData("example.org", "*://*.example.org/*")]
    [InlineData("localhost", "*://localhost/*")]
    [InlineData("127.0.0.1", "*://127.0.0.1/*")]
    public void Patterns(string site, string expected) => Assert.Equal(expected, ExtensionAccess.PatternFor(site));

    [Fact]
    public void UnknownModeAndBadSites_AreDropped()
    {
        var access = ExtensionAccess.Normalize("everything", new[] { "example.org", "*", null, "www.example.org" });
        Assert.Equal(ExtensionSiteAccess.Requested, access.Mode);
        Assert.Equal(new[] { "example.org" }, access.Sites);
    }

    [Theory]
    [InlineData(ActiveTabOnly, "click")]
    [InlineData(EverySite, "all")]
    [InlineData("""{ "manifest_version": 3, "host_permissions": [ "https://*.web.de/*" ] }""", "sites")]
    [InlineData("""{ "manifest_version": 3, "permissions": [ "storage" ] }""", "none")]
    public void RequestedKind(string manifest, string expected) => Assert.Equal(expected, ExtensionAccess.RequestedKind(JsonDocument.Parse(manifest).RootElement));
}
