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
