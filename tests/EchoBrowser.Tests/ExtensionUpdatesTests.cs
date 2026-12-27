using System.IO;
using System.IO.Compression;
using System.Text;
using EchoBrowser.Services;
using Xunit;

namespace EchoBrowser.Tests;

/// <summary>
/// Erweiterungs-Updates (Audit S1): Abfrage beim Web Store, Versionsvergleich, neue Rechte,
/// Store-ID aus dem signierten CRX3-Kopf und das Einspielen in denselben Ordner beim Start.
/// </summary>
public class ExtensionUpdatesTests
{
    private const string IdA = "cjpalhdlnbpafiamejdnhcphjbkeiagm";
    private const string IdB = "nngceckbapebfimnlniiiahkandclblb";

    [Fact]
    public void UpdateCheckUrl_ListsEveryExtensionWithItsVersion()
    {
        string url = ExtensionUpdates.BuildUpdateCheckUrl(new[] { (IdA, "1.60.0"), (IdB, "2024.1.2") }, "142.0.1.2");

        Assert.StartsWith("https://clients2.google.com/service/update2/crx?response=updatecheck&acceptformat=crx3&prodversion=142.0.1.2", url);
        Assert.Contains($"&x=id%3D{IdA}%26v%3D1.60.0%26uc", url);
        Assert.Contains($"&x=id%3D{IdB}%26v%3D2024.1.2%26uc", url);
    }

    [Fact]
    public void UpdateCheckResponse_KeepsOnlyRealHttpsUpdates()
    {
        string xml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <gupdate xmlns="http://www.google.com/update2/response" protocol="2.0" server="prod">
              <daystart elapsed_days="6880" elapsed_seconds="100"/>
              <app appid="{IdA}" status="ok">
                <updatecheck codebase="https://clients2.googleusercontent.com/crx/blobs/abc/ublock.crx" hash_sha256="ABCDEF0123" status="ok" version="1.61.0"/>
              </app>
              <app appid="{IdB}" status="ok"><updatecheck status="noupdate"/></app>
              <app appid="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" status="ok">
                <updatecheck codebase="http://insecure.example/x.crx" status="ok" version="9.9"/>
              </app>
              <app appid="not-an-id" status="ok">
                <updatecheck codebase="https://example.com/x.crx" status="ok" version="1.0"/>
              </app>
            </gupdate>
            """;

        var offer = Assert.Single(ExtensionUpdates.ParseUpdateCheck(xml));
        Assert.Equal(IdA, offer.Id);
        Assert.Equal("1.61.0", offer.Version);
        Assert.Equal("https://clients2.googleusercontent.com/crx/blobs/abc/ublock.crx", offer.Codebase);
        Assert.Equal("abcdef0123", offer.Sha256);
    }

    [Fact]
    public void UpdateCheckResponse_Broken_GivesNothing()
    {
        Assert.Empty(ExtensionUpdates.ParseUpdateCheck("<gupdate><app"));
    }

    [Theory]
    [InlineData("1.2.10", "1.2.9", true)]
    [InlineData("2", "1.9.9.9", true)]
    [InlineData("1.2", "1.2.0", false)]
    [InlineData("1.0", "1.0.1", false)]
    [InlineData("1.0", "1.0", false)]
    [InlineData("abc", "1.0", false)]
    [InlineData("1.0.0.0.1", "1.0", false)]
    [InlineData(null, "1.0", false)]
    public void VersionComparison(string? candidate, string installed, bool expected)
    {
        Assert.Equal(expected, ExtensionUpdates.IsNewerVersion(candidate, installed));
    }

    private static ExtensionPermissionSummary Perms(bool all = false, string[]? sites = null, string[]? warnings = null, string[]? other = null) =>
        new(all, sites ?? Array.Empty<string>(), warnings ?? Array.Empty<string>(), other ?? Array.Empty<string>());

    [Fact]
    public void NewConsent_OnlyWhenTheUpdateWantsMore()
    {
        var installed = Perms(sites: new[] { "mail.example" }, warnings: new[] { "Ext_Perm_Tabs" });

        Assert.False(ExtensionUpdates.NeedsNewConsent(installed, installed));
        Assert.False(ExtensionUpdates.NeedsNewConsent(installed, Perms()));                                       // weniger
        Assert.True(ExtensionUpdates.NeedsNewConsent(installed, Perms(all: true)));                               // alle Websites
        Assert.True(ExtensionUpdates.NeedsNewConsent(installed, Perms(sites: new[] { "mail.example", "bank.example" })));
        Assert.True(ExtensionUpdates.NeedsNewConsent(installed, Perms(warnings: new[] { "Ext_Perm_History" })));
        Assert.True(ExtensionUpdates.NeedsNewConsent(installed, Perms(other: new[] { "somethingNew" })));
        Assert.False(ExtensionUpdates.NeedsNewConsent(Perms(all: true), Perms(sites: new[] { "bank.example" }))); // schon alle
    }

    [Fact]
    public void IdFromBytes_MapsHexDigitsToAtoP()
    {
        byte[] bytes = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        Assert.Equal("aaabacadaeafagahaiajakalamanaoap", ExtensionUpdates.IdFromBytes(bytes));
    }

    [Theory]
    [InlineData("download_" + IdA + "_0123abcd_4567ef", IdA)]
    [InlineData("MyExtension_0123abcd", null)]
    [InlineData("download_tooshort_0123", null)]
    public void LegacyFolderNames_RevealTheStoreId(string folder, string? expected)
    {
        Assert.Equal(expected, ExtensionUpdates.StoreIdFromFolderName(folder));
    }

    [Fact]
    public void PrepareFromCrx_ReadsTheStoreId()
    {
        string crx = WriteTemp(CrxBuilder.Signed(ZipWith(Manifest("1.0")), out string id));
        var prepared = ExtensionService.Instance.PrepareFromCrx(crx);
        try
        {
            Assert.Equal(id, prepared.StoreId);
            Assert.Equal(CrxOrigin.Developer, prepared.Origin);
        }
        finally
        {
            ExtensionService.Instance.DiscardPrepared(prepared);
            File.Delete(crx);
        }
    }

    [Fact]
    public void SwapFolder_ReplacesContent_AndRollsBackOnFailure()
    {
        string root = Path.Combine(Path.GetTempPath(), "echo-swap-" + Guid.NewGuid().ToString("N"));
        string target = Path.Combine(root, "ext");
        string replacement = Path.Combine(root, "new");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(replacement);
        File.WriteAllText(Path.Combine(target, "v.txt"), "1");
        File.WriteAllText(Path.Combine(replacement, "v.txt"), "2");
        try
        {
            ExtensionService.SwapFolder(target, replacement);
            Assert.Equal("2", File.ReadAllText(Path.Combine(target, "v.txt")));
            Assert.False(Directory.Exists(replacement));
            Assert.Single(Directory.GetDirectories(root));   // keine alte Kopie übrig

            // Ersatz fehlt: die bisherige Version muss bleiben
            Assert.ThrowsAny<IOException>(() => ExtensionService.SwapFolder(target, Path.Combine(root, "missing")));
            Assert.Equal("2", File.ReadAllText(Path.Combine(target, "v.txt")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PendingUpdate_IsAppliedIntoTheSameFolder()
    {
        var service = ExtensionService.Instance;
        string extensions = Path.Combine(AppPaths.DataFolder, "Extensions");
        string target = Path.Combine(extensions, $"download_{IdA}_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "manifest.json"), Manifest("1.0")["manifest.json"]);
        File.WriteAllText(Path.Combine(target, "old-only.js"), "// alte Version");

        Directory.CreateDirectory(service.UpdateStagingDirectory);
        string crx = WriteTemp(CrxBuilder.Signed(ZipWith(Manifest("2.0")), out _));
        var staged = service.PrepareFromCrx(crx, service.UpdateStagingDirectory);
        File.Delete(crx);
        try
        {
            Assert.Equal(IdA, service.GetStoreId(target));   // aus dem Ordnernamen älterer Installationen

            service.AddPendingUpdate(new PendingExtensionUpdate(target, staged.RootFolder, staged.ManifestFolder, IdA, "2.0"));
            Assert.True(service.UpdateStatus.PendingCount >= 1);

            service.ApplyPendingUpdates();

            Assert.Contains("\"2.0\"", File.ReadAllText(Path.Combine(target, "manifest.json")));
            Assert.False(File.Exists(Path.Combine(target, "old-only.js")));
            Assert.False(Directory.Exists(staged.RootFolder));
            Assert.Equal(0, service.UpdateStatus.PendingCount);
            Assert.Empty(Directory.GetDirectories(extensions, "*.echo-old-*"));
        }
        finally
        {
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            service.DiscardPrepared(staged);
        }
    }

    [Fact]
    public void InterruptedSwap_BringsTheOldVersionBack()
    {
        // Echo wurde genau zwischen den beiden Umbenennungen beendet: Der Ordner der Erweiterung fehlt
        string target = Path.Combine(AppPaths.DataFolder, "Extensions", $"swap_{Guid.NewGuid():N}");
        string backup = target + ".echo-old-1234abcd";
        Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(backup, "manifest.json"), Manifest("1.0")["manifest.json"]);
        try
        {
            ExtensionService.Instance.ApplyPendingUpdates();
            Assert.True(File.Exists(Path.Combine(target, "manifest.json")));
            Assert.False(Directory.Exists(backup));
        }
        finally
        {
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
        }
    }

    [Theory]
    [InlineData("\\\\\\\\evil.example\\\\share")]
    [InlineData("../../secret")]
    public void DefaultLocale_CannotLeaveThePackage(string locale)
    {
        var files = new Dictionary<string, string>
        {
            ["manifest.json"] = $$"""{ "manifest_version": 3, "name": "__MSG_x__", "version": "1", "default_locale": "{{locale}}" }"""
        };
        string crx = WriteTemp(CrxBuilder.Signed(ZipWith(files), out _));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var prepared = ExtensionService.Instance.PrepareFromCrx(crx);
        try
        {
            // Ein Zugriff auf den fremden Server würde sekundenlang warten
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2));
        }
        finally
        {
            ExtensionService.Instance.DiscardPrepared(prepared);
            File.Delete(crx);
        }
    }

    private static Dictionary<string, string> Manifest(string version) => new()
    {
        ["manifest.json"] = $$"""{ "manifest_version": 3, "name": "Test", "version": "{{version}}", "permissions": ["storage"] }"""
    };

    private static byte[] ZipWith(Dictionary<string, string> files)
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
        return zip.ToArray();
    }

    private static string WriteTemp(byte[] data)
    {
        string path = Path.Combine(Path.GetTempPath(), $"echo-update-test-{Guid.NewGuid():N}.crx");
        File.WriteAllBytes(path, data);
        return path;
    }
}
