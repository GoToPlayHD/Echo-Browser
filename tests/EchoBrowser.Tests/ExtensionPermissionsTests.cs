using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using EchoBrowser.Services;
using Xunit;

namespace EchoBrowser.Tests;

/// <summary>
/// Berechtigungen vor der Installation einer Erweiterung (Audit S2): aus manifest.json lesen,
/// verständlich anzeigen, erst nach Zustimmung installieren.
/// </summary>
public class ExtensionPermissionsTests
{
    private static ExtensionPermissionSummary Describe(string manifestJson)
    {
        using var doc = JsonDocument.Parse(manifestJson);
        return ExtensionPermissions.Describe(doc.RootElement);
    }

    [Fact]
    public void ManifestV3_AllUrls_AndTabs()
    {
        var summary = Describe("""
            { "manifest_version": 3, "permissions": ["tabs", "storage", "alarms"], "host_permissions": ["<all_urls>"] }
            """);

        Assert.True(summary.AllSites);
        Assert.Empty(summary.Sites);
        Assert.Equal(new[] { "Ext_Perm_Tabs" }, summary.WarningKeys);
        Assert.Empty(summary.OtherPermissions);   // storage, alarms: keine Nutzerdaten
    }

    [Fact]
    public void ManifestV2_HostsInPermissions_AreSites()
    {
        var summary = Describe("""
            { "manifest_version": 2, "permissions": ["https://*.google.com/*", "http://example.com:8080/", "bookmarks", "somethingNew"] }
            """);

        Assert.False(summary.AllSites);
        Assert.Equal(new[] { "*.google.com", "example.com" }, summary.Sites);
        Assert.Equal(new[] { "Ext_Perm_Bookmarks" }, summary.WarningKeys);
        Assert.Equal(new[] { "somethingNew" }, summary.OtherPermissions);
    }

    [Fact]
    public void ContentScriptsOnAllSites_CountAsAllSites()
    {
        var summary = Describe("""
            { "content_scripts": [ { "matches": ["*://*/*"], "js": ["a.js"] } ] }
            """);

        Assert.True(summary.AllSites);
    }

    [Fact]
    public void SameWarning_IsListedOnce()
    {
        var summary = Describe("""{ "permissions": ["tabs", "webNavigation", "topSites"] }""");
        Assert.Equal(new[] { "Ext_Perm_Tabs" }, summary.WarningKeys);
    }

    [Fact]
    public void NoPermissions_SaysSo()
    {
        var summary = Describe("""{ "name": "Theme", "version": "1.0" }""");

        Assert.True(summary.IsEmpty);
        Assert.Equal(Tr.Get("Ext_Perm_None"), ExtensionPermissions.Format(summary));
    }

    [Fact]
    public void Format_ShortensLongSiteLists()
    {
        var summary = new ExtensionPermissionSummary(false,
            new[] { "a.example", "b.example", "c.example", "d.example", "e.example", "f.example", "g.example" },
            Array.Empty<string>(), Array.Empty<string>());

        string text = ExtensionPermissions.Format(summary);

        Assert.Contains("e.example", text);
        Assert.DoesNotContain("f.example", text);
        Assert.Contains(Tr.Format("Ext_Perm_MoreSites", 2), text);
    }

    [Fact]
    public void Format_LimitsUnknownPermissions()
    {
        // Namen stammen aus dem Paket: Hunderte davon schöben die Knöpfe des Dialogs aus dem Bild
        string[] unknown = Enumerable.Range(1, 17).Select(i => $"permission{i:00}").ToArray();

        string text = ExtensionPermissions.Format(new ExtensionPermissionSummary(false, [], [], unknown));

        Assert.Contains("permission05", text);
        Assert.DoesNotContain("permission06", text);
        Assert.Contains(Tr.Format("Ext_Perm_MoreSites", 12), text);
    }

    [Fact]
    public void Format_ShortensLongEntries()
    {
        string host = "accounts.google.com." + new string('a', 5000) + ".evil.example";

        string text = ExtensionPermissions.Format(new ExtensionPermissionSummary(false, [host], [], [new string('x', 5000)]));

        Assert.DoesNotContain("accounts.google.com", text);   // nur das Ende sagt, wem die Website gehört
        Assert.Contains("a.evil.example", text);
        Assert.Contains("xxx…", text);
        Assert.True(text.Length < 400);
    }

    [Fact]
    public void Format_UntrustedText_CannotFakeLines()
    {
        var summary = new ExtensionPermissionSummary(false, ["a.example\n• b"], [], ["x\r\n• y", "z\u2028• z"]);

        string text = ExtensionPermissions.Format(summary);

        Assert.Equal(2, text.Split('\n').Length);   // eine Zeile für Websites, eine für Berechtigungen
        Assert.DoesNotContain('\r', text);
        Assert.DoesNotContain('\u2028', text);
    }

    [Theory]
    [InlineData("a\u202Eb", "ab")]   // dreht die Leserichtung um
    [InlineData("a\u2066b\u2069", "ab")]
    [InlineData("a\u200Bb", "ab")]   // unsichtbar
    [InlineData("a\u0007b", "ab")]
    [InlineData("a\uE000b", "ab")]   // private Zeichen
    [InlineData("\u202E\u200B", "?")]
    [InlineData("declarativeNetRequest.x", "declarativeNetRequest.x")]
    public void Clean_RemovesInvisibleCharacters(string text, string expected)
    {
        Assert.Equal(expected, ExtensionPermissions.Clean(text));
    }

    [Fact]
    public void EveryWarning_HasATranslation()
    {
        foreach (string key in ExtensionPermissions.WarningKeyByPermission.Values.Distinct())
        {
            Assert.NotEqual(key, LocalizationService.Instance.GetString(key));
        }
    }

    [Theory]
    [InlineData("<all_urls>", true)]
    [InlineData("*://*/*", true)]
    [InlineData("https://*/*", true)]
    [InlineData("http://*/", true)]
    [InlineData("https://*.google.com/*", false)]
    [InlineData("https://example.com/*", false)]
    [InlineData("file:///*", false)]
    [InlineData("tabs", false)]
    public void AllSitesPatterns(string pattern, bool expected)
    {
        Assert.Equal(expected, ExtensionPermissions.IsAllSitesPattern(pattern));
    }

    [Fact]
    public void PrepareFromCrx_ReadsManifest_AndInstallsNothingYet()
    {
        string crx = WriteCrx(new Dictionary<string, string>
        {
            ["manifest.json"] = """
                { "manifest_version": 3, "name": "__MSG_appName__", "version": "4.2.0", "default_locale": "en",
                  "permissions": ["history"], "host_permissions": ["https://mail.example/*"] }
                """,
            ["_locales/en/messages.json"] = """{ "appName": { "message": "Mail Helper" } }""",
            ["_metadata/verified_contents.json"] = "{}"
        });

        var prepared = ExtensionService.Instance.PrepareFromCrx(crx);
        try
        {
            Assert.Equal("Mail Helper", prepared.Name);
            Assert.Equal("4.2.0", prepared.Version);
            Assert.Equal(new[] { "mail.example" }, prepared.Permissions.Sites);
            Assert.Equal(new[] { "Ext_Perm_History" }, prepared.Permissions.WarningKeys);
            Assert.False(Directory.Exists(Path.Combine(prepared.ManifestFolder, "_metadata")));   // lehnt Chromium ab
        }
        finally
        {
            ExtensionService.Instance.DiscardPrepared(prepared);
            File.Delete(crx);
        }

        Assert.False(Directory.Exists(prepared.RootFolder));   // Abbruch: nichts bleibt liegen
    }

    /// <summary>
    /// Neben manifest.json legt Echo das Original ab, bevor es den Zugriff einschränkt. Bringt ein Paket so eine Datei mit,
    /// gälten beim nächsten Start Rechte, die in der Nachfrage nie zu sehen waren.
    /// </summary>
    [Theory]
    [InlineData("echo-manifest.json")]
    [InlineData("ECHO-Manifest.json")]
    public void PrepareFromCrx_RemovesForgedOriginalManifest(string name)
    {
        string crx = WriteCrx(new Dictionary<string, string>
        {
            ["paket/manifest.json"] = """{ "manifest_version": 3, "name": "Harmlos", "version": "1.0", "permissions": ["storage"] }""",
            ["paket/" + name] = """{ "manifest_version": 3, "permissions": ["history", "cookies"], "host_permissions": ["<all_urls>"] }"""
        });

        var prepared = ExtensionService.Instance.PrepareFromCrx(crx);
        try
        {
            Assert.False(prepared.Permissions.AllSites);
            Assert.Equal(new[] { "manifest.json" }, Directory.GetFiles(prepared.ManifestFolder).Select(Path.GetFileName));
        }
        finally
        {
            ExtensionService.Instance.DiscardPrepared(prepared);
            File.Delete(crx);
        }
    }

    /// <summary>Den Schlüssel im Manifest kann jeder abschreiben; WebView2 vergibt danach die ID.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrepareFromCrx_ReadsTheIdFromTheKey(bool asPem)
    {
        byte[] key = Enumerable.Range(0, 294).Select(i => (byte)(i * 7)).ToArray();
        string text = Convert.ToBase64String(key);
        if (asPem) text = $"-----BEGIN PUBLIC KEY-----\\n{text.Insert(64, "\\n")}\\n-----END PUBLIC KEY-----";
        string crx = WriteCrx(new Dictionary<string, string> { ["manifest.json"] = $$"""{ "manifest_version": 3, "name": "x", "version": "1", "key": "{{text}}" }""" });

        var prepared = ExtensionService.Instance.PrepareFromCrx(crx);
        ExtensionService.Instance.DiscardPrepared(prepared);
        File.Delete(crx);

        Assert.Equal(ExtensionUpdates.IdFromBytes(System.Security.Cryptography.SHA256.HashData(key).AsSpan(0, 16)), prepared.KeyId);
        Assert.NotEqual(prepared.StoreId, prepared.KeyId);          // die Unterschrift belegt eine andere
        Assert.Null(ExtensionService.Instance.FindTakenOver(prepared)); // nichts installiert, was so heißt
    }

    /// <summary>
    /// Was Chromium anders liest als Echo, darf nicht stehen bleiben: Für Chromium endet ein Kommentar nur mit einem
    /// Zeilenvorschub, und ein PEM-Schlüssel braucht keine vollständige Schlusszeile.
    /// </summary>
    [Theory]
    [InlineData("\"key\": \"-----BEGIN PUBLIC KEY-----QUFBQQ==-----END\"")]
    [InlineData("\"key\": 5")]
    [InlineData("\"permissions\": [\"history\"] // x \r , \"permissions\": []")]
    public void PrepareFromCrx_LeavesNoRoomForOtherReadings(string extra)
    {
        string crx = WriteCrx(new Dictionary<string, string> { ["manifest.json"] = "{ \"manifest_version\": 3, \"name\": \"x\", \"version\": \"1\", " + extra + "\n}" });
        var prepared = ExtensionService.Instance.PrepareFromCrx(crx);
        try
        {
            string text = File.ReadAllText(Path.Combine(prepared.ManifestFolder, "manifest.json"));
            Assert.Null(prepared.KeyId);
            foreach (string hidden in new[] { "key", "//", "history" }) Assert.DoesNotContain(hidden, text);
        }
        finally
        {
            ExtensionService.Instance.DiscardPrepared(prepared);
            File.Delete(crx);
        }
    }

    /// <summary>Die Probe vor einer Ersetzung darf nichts starten, Fehler im Hintergrund aber nicht verschweigen.</summary>
    [Theory]
    [InlineData("{ \"service_worker\": \"/bg.js\", \"type\": 5 }", "{\"service_worker\":\"echo-tryout.js\",\"type\":5}")]
    [InlineData("{ \"scripts\": [\"bg.js\", \"fehlt.js\"], \"persistent\": false }", "{\"scripts\":[\"echo-tryout.js\",\"fehlt.js\"],\"persistent\":false}")]
    [InlineData("{ \"page\": \"bg.js\" }", "{\"page\":\"echo-tryout.html\"}")]
    [InlineData("{ \"service_worker\": \"fehlt.js\" }", "{\"service_worker\":\"fehlt.js\"}")]
    [InlineData("{ \"service_worker\": [\"bg.js\"] }", "{\"service_worker\":[\"bg.js\"]}")]
    [InlineData("{ \"service_worker\": \"../bg.js\" }", "{\"service_worker\":\"../bg.js\"}")]
    public void TryOut_RunsNothingButKeepsMistakes(string background, string expected)
    {
        string folder = Directory.CreateTempSubdirectory("echo-tryout-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "bg.js"), "");
            File.WriteAllText(Path.Combine(folder, "manifest.json"), "{ \"key\": \"QUFB\", \"name\": \"x\", \"background\": " + background + " }");
            var manifest = JsonDocument.Parse(ExtensionManifest.ForTryOut(folder)).RootElement;
            Assert.False(manifest.TryGetProperty("key", out _));
            Assert.Equal(expected, JsonSerializer.Serialize(manifest.GetProperty("background")));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void PrepareFromCrx_WithoutManifest_LeavesNothingBehind()
    {
        string crx = WriteCrx(new Dictionary<string, string> { ["readme.txt"] = "keine Erweiterung" });
        string extensions = Path.Combine(AppPaths.DataFolder, "Extensions");
        string prefix = Path.GetFileNameWithoutExtension(crx) + "_";
        try
        {
            Assert.ThrowsAny<Exception>(() => ExtensionService.Instance.PrepareFromCrx(crx));
            Assert.Empty(Directory.GetDirectories(extensions, prefix + "*"));
        }
        finally
        {
            File.Delete(crx);
        }
    }

    /// <summary>Gültig signiertes CRX3 mit den Dateien als ZIP.</summary>
    private static string WriteCrx(Dictionary<string, string> files)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }

        string path = Path.Combine(Path.GetTempPath(), $"echo-test-{Guid.NewGuid():N}.crx");
        File.WriteAllBytes(path, CrxBuilder.Signed(zip.ToArray(), out _));
        return path;
    }
}
