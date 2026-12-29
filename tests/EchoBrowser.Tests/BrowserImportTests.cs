using System.IO;
using EchoBrowser.Services;
using Xunit;

namespace EchoBrowser.Tests;

/// <summary>Lesezeichen aus einem nachgebauten Profilordner übernehmen – nie aus den echten Browsern dieses PCs.</summary>
[Collection("BookmarkService")]
public class BrowserImportTests : IDisposable
{
    private readonly string _localAppData = Directory.CreateTempSubdirectory("echo-import-").FullName;
    private readonly BookmarkService _service = BookmarkService.Instance;

    public BrowserImportTests() => _service.Bookmarks.Clear();

    public void Dispose() => Directory.Delete(_localAppData, recursive: true);

    private string AddProfile(string folder, string content, string name = "Default")
    {
        string profile = Path.Combine(_localAppData, folder, "User Data", name);
        Directory.CreateDirectory(profile);
        string file = Path.Combine(profile, "Bookmarks");
        File.WriteAllText(file, content);
        return file;
    }

    private static string Json(params string[] urls) =>
        """{"roots":{"bookmark_bar":{"type":"folder","children":[""" +
        string.Join(",", urls.Select(u => $$"""{"type":"url","name":"{{u}}","url":"{{u}}"}""")) + "]}}}";

    [Fact]
    public void InstalledBrowsers_ListsOnlyThoseWithBookmarks()
    {
        Assert.Empty(BookmarkImportService.InstalledBrowsers(_localAppData));

        AddProfile(@"BraveSoftware\Brave-Browser", Json());
        AddProfile(@"Google\Chrome", Json());
        Directory.CreateDirectory(Path.Combine(_localAppData, @"Microsoft\Edge\User Data\Default"));

        Assert.Equal(new[] { "chrome", "brave" }, BookmarkImportService.InstalledBrowsers(_localAppData));
    }

    [Fact]
    public void OtherProfiles_CountOnlyWhenTheDefaultOneHasNoBookmarks()
    {
        Directory.CreateDirectory(Path.Combine(_localAppData, @"Google\Chrome\User Data\Default"));
        AddProfile(@"Google\Chrome", Json(), "System Profile"); // legt Chrome selbst an
        Assert.Empty(BookmarkImportService.InstalledBrowsers(_localAppData));

        string recent = AddProfile(@"Google\Chrome", Json(), "Profile 1");
        string old = AddProfile(@"Google\Chrome", Json(), "Profile 2");
        File.SetLastWriteTimeUtc(old, File.GetLastWriteTimeUtc(recent).AddDays(-30));
        Assert.Equal(new[] { "chrome" }, BookmarkImportService.InstalledBrowsers(_localAppData));
        Assert.Equal(recent, BookmarkImportService.ChromiumBookmarksPath("chrome", _localAppData));

        string standard = AddProfile(@"Google\Chrome", Json());
        File.SetLastWriteTimeUtc(standard, File.GetLastWriteTimeUtc(old).AddDays(-30));
        Assert.Equal(standard, BookmarkImportService.ChromiumBookmarksPath("chrome", _localAppData));
    }

    [Fact]
    public async Task Import_CreatesOneGroupPerBrowser_WithoutDuplicates()
    {
        AddProfile(@"Google\Chrome", Json("https://a.example/", "https://b.example/", "javascript:alert(1)"));
        AddProfile(@"Microsoft\Edge", Json("https://b.example/", "https://c.example/"));

        Assert.Equal(2, await BookmarkImportService.ImportFromBrowserAsync("chrome", _service, _localAppData));
        Assert.Equal(1, await BookmarkImportService.ImportFromBrowserAsync("edge", _service, _localAppData));
        // Noch einmal: nichts Neues, keine leere Gruppe
        Assert.Equal(0, await BookmarkImportService.ImportFromBrowserAsync("chrome", _service, _localAppData));

        Assert.Equal(new[] { 2, 1 }, _service.Bookmarks.Select(b => b.Children.Count));
        Assert.All(_service.Bookmarks, b => Assert.True(b.IsGroup));
    }

    [Fact]
    public async Task Import_ReadsAFileTheOtherBrowserHasOpen()
    {
        string file = AddProfile(@"Google\Chrome", Json("https://a.example/"));
        using var open = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        Assert.Equal(1, await BookmarkImportService.ImportFromBrowserAsync("chrome", _service, _localAppData));
    }

    [Fact]
    public async Task Import_WithoutTheBrowser_ReturnsNull_AndADamagedFileChangesNothing()
    {
        Assert.Null(await BookmarkImportService.ImportFromBrowserAsync("brave", _service, _localAppData));
        Assert.Null(await BookmarkImportService.ImportFromBrowserAsync("netscape", _service, _localAppData));

        AddProfile(@"BraveSoftware\Brave-Browser", "{ kaputt");
        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => BookmarkImportService.ImportFromBrowserAsync("brave", _service, _localAppData));
        Assert.Empty(_service.Bookmarks);
    }
}
