using System.IO;
using EchoBrowser.Models;
using EchoBrowser.Services;
using Xunit;

namespace EchoBrowser.Tests;

public class DownloadPathsTests
{
    [Theory]
    [InlineData("Rechnung.pdf", "Rechnung (2).pdf")]
    [InlineData("archiv.tar.gz", "archiv (2).tar.gz")]
    [InlineData("LIESMICH", "LIESMICH (2)")]
    public void ExistingFiles_AreNeverReplaced(string name, string expected)
    {
        string folder = Path.Combine(Path.GetTempPath(), "dl");
        string first = DownloadPaths.Unique(folder, name, _ => false);
        Assert.Equal(Path.Combine(folder, name), first);

        var taken = new HashSet<string> { first };
        taken.Add(DownloadPaths.Unique(folder, name, taken.Contains));
        Assert.Equal(Path.Combine(folder, expected), DownloadPaths.Unique(folder, name, taken.Contains));
    }

    [Theory]
    [InlineData("setup.exe", true)]
    [InlineData("Rechnung.pdf.js", true)]
    [InlineData("Rechnung.PDF.EXE", true)]
    [InlineData("setup.exe.", true)]
    [InlineData("abbild.iso", true)]
    [InlineData("Rechnung.appref-ms", true)]
    [InlineData("Bericht.xlsb", true)]
    [InlineData("Bericht.xlsx", false)]
    [InlineData("Rechnung.pdf", false)]
    [InlineData("foto.jpg", false)]
    [InlineData("archiv.zip", false)]
    public void ProgramsAndScripts_AreRisky(string name, bool risky) => Assert.Equal(risky, DownloadPaths.IsRisky(name));

    [Fact]
    public void Retry_OnlyForWebAddresses()
    {
        Assert.Equal("", DownloadItem.StorableSource("data:text/html;base64,AAAA"));
        Assert.Equal("", DownloadItem.StorableSource("file:///C:/a.txt"));
        Assert.Equal("", DownloadItem.StorableSource("https://example.com/" + new string('a', 5000)));
        Assert.Equal("https://example.com/a", DownloadItem.StorableSource("https://name:pw@example.com/a"));

        Assert.True(new DownloadItem { SourceUrl = "https://example.com/a", IsCancelled = true }.CanRetry);
        Assert.False(new DownloadItem { SourceUrl = "https://example.com/a" }.CanRetry);
        // Einträge älterer Versionen können noch andere Schemata enthalten
        Assert.False(new DownloadItem { SourceUrl = "data:text/html,x", IsCancelled = true }.CanRetry);
    }
}
