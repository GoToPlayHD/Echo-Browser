using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EchoBrowser.Models;
using EchoBrowser.Services;
using Microsoft.Web.WebView2.Core;
using Xunit;

namespace EchoBrowser.Tests;

/// <summary>Nutzerdaten dürfen weder durch gesperrte noch durch beschädigte Dateien verloren gehen.</summary>
public sealed class PersistenceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("echo-persistence-").FullName;

    public void Dispose()
    {
        BackgroundFileWriter.Flush();
        Directory.Delete(_folder, recursive: true);
    }

    private string PathOf(string name) => Path.Combine(_folder, name);

    [Fact]
    public void DataFile_MissingFile_IsNotAnError()
    {
        var file = new DataFile(PathOf("a.json"), keepBackup: true);
        Assert.Null(file.LoadJson<List<string>>());
        Assert.False(file.WasLoaded);
        Assert.False(file.IsWriteBlocked);
    }

    [Fact]
    public void DataFile_LockedFile_IsNeverOverwritten()
    {
        string path = PathOf("bookmarks.json");
        File.WriteAllText(path, "[\"wichtig\"]");
        var file = new DataFile(path);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Null(file.LoadJson<List<string>>());
        }

        Assert.True(file.IsWriteBlocked);
        Assert.Contains("bookmarks.json", DataFile.BlockedFiles);
        file.SaveNow("[]");
        file.Save("[]");
        BackgroundFileWriter.Flush();
        Assert.Equal("[\"wichtig\"]", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[\"a\", ")]
    [InlineData("\0\0\0\0")]
    public void DataFile_DamagedFile_UsesBackupAndKeepsTheDamagedOne(string damaged)
    {
        string path = PathOf("settings.json");
        File.WriteAllText(path, "[\"gut\"]");
        Assert.NotNull(new DataFile(path, keepBackup: true).LoadJson<List<string>>()); // legt die Sicherung an

        File.WriteAllText(path, damaged);
        var file = new DataFile(path, keepBackup: true);
        Assert.Equal(new[] { "gut" }, file.LoadJson<List<string>>());
        Assert.True(file.WasLoaded);
        Assert.True(file.WasRestored); // seitdem Gespeichertes kann fehlen
        Assert.Single(Directory.GetFiles(_folder, "settings.json.corrupt-*"));
        Assert.Contains(new DamagedFile(path, WasRestored: true), DataFile.DamagedFiles);

        // Auch der übernächste Start findet die Daten, selbst wenn bis dahin niemand gespeichert hat
        Assert.Equal(new[] { "gut" }, new DataFile(path, keepBackup: true).LoadJson<List<string>>());
        Assert.Equal(new[] { "gut" }, new DataFile(path, keepBackup: true).LoadJson<List<string>>());
    }

    [Fact]
    public void DataFile_Replace_AlsoClearsAFileThatWasLockedAtStart()
    {
        string path = PathOf("history.json");
        File.WriteAllText(path, "[\"alt\"]");
        var file = new DataFile(path);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Null(file.LoadJson<List<string>>());
        }

        Assert.True(file.Replace("[]"));
        Assert.Equal("[]", File.ReadAllText(path));
        Assert.False(file.IsWriteBlocked);
    }

    [Fact]
    public void DataFile_DamagedFileWithoutBackup_IsReportedAsLost()
    {
        string path = PathOf("bookmarks.json");
        File.WriteAllText(path, "[\"a\", ");
        var file = new DataFile(path, keepBackup: true);
        Assert.Null(file.LoadJson<List<string>>());
        Assert.False(file.IsWriteBlocked);
        Assert.Contains(new DamagedFile(path, WasRestored: false), DataFile.DamagedFiles);
    }

    [Fact]
    public void DataFile_WithoutBackup_LeavesNoCopyBehind()
    {
        string path = PathOf("history.json");
        File.WriteAllText(path, "[]");
        new DataFile(path).LoadJson<List<string>>();
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void Writer_NewerContentWins_EvenIfOlderOneIsStillWaiting()
    {
        string path = PathOf("order.json");
        for (int i = 0; i < 50; i++) BackgroundFileWriter.Enqueue(path, $"alt {i}");
        BackgroundFileWriter.WriteNow(path, "neu");
        BackgroundFileWriter.Flush();
        Assert.Equal("neu", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void Writer_RetriesWhileFileIsLocked()
    {
        string path = PathOf("locked.json");
        File.WriteAllText(path, "alt");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            BackgroundFileWriter.WriteNow(path, "neu");
            Assert.True(File.Exists(path));
        }
        BackgroundFileWriter.Flush();
        Assert.Equal("neu", File.ReadAllText(path));
    }

    /// <summary>Etwa von einer Sicherung länger festgehalten: Aufgeben hieße, dass die Änderung beim nächsten Start weg ist.</summary>
    [Fact]
    public void Writer_LockedForLong_IsWrittenAtTheEnd()
    {
        string path = PathOf("long.json");
        File.WriteAllText(path, "alt");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(BackgroundFileWriter.WriteNow(path, "neu"));
            Thread.Sleep(2400); // sechs Versuche im Abstand von 0,3 Sekunden
        }
        Assert.Equal("alt", File.ReadAllText(path));
        BackgroundFileWriter.Flush();
        Assert.Equal("neu", File.ReadAllText(path));
    }

    /// <summary>Der aufgegebene ältere Stand darf dem neuen nicht im Weg stehen, egal in welchem Augenblick er kommt.</summary>
    [Fact]
    public void Writer_NewContentAfterGivingUp_IsNotLost()
    {
        var paths = Enumerable.Range(0, 12).Select(i => PathOf($"again{i}.json")).ToList();
        foreach (string path in paths) File.WriteAllText(path, "alt");
        var locks = paths.Select(path => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)).ToList();
        try
        {
            foreach (string path in paths) BackgroundFileWriter.WriteNow(path, "eins");
            Thread.Sleep(1200);
            foreach (string path in paths)
            {
                Thread.Sleep(80);
                BackgroundFileWriter.WriteNow(path, "zwei");
            }
        }
        finally
        {
            locks.ForEach(stream => stream.Dispose());
        }
        BackgroundFileWriter.Flush();
        Assert.All(paths, path => Assert.Equal("zwei", File.ReadAllText(path)));
    }

    [Fact]
    public void SaveDelay_IsBoundedByMaximum()
    {
        var quiet = TimeSpan.FromSeconds(2);
        var max = TimeSpan.FromSeconds(20);
        var start = new DateTime(2026, 1, 1);
        Assert.Equal(quiet, SaveScheduler.NextDelay(start, start, quiet, max));
        Assert.Equal(TimeSpan.FromSeconds(1), SaveScheduler.NextDelay(start.AddSeconds(19), start, quiet, max));
        Assert.Equal(TimeSpan.Zero, SaveScheduler.NextDelay(start.AddSeconds(25), start, quiet, max));
    }

    [Fact]
    public void History_IgnoresOversizedAddresses_AndShortensTitles()
    {
        var history = new HistoryService(PathOf("history.json"));
        Assert.Null(history.AddEntry("x", "https://a.example/" + new string('a', HistoryService.MaxUrlLength)));
        Assert.Null(history.AddEntry("x", "data:text/html,hallo"));
        history.AddEntry(new string('t', 5000), "https://a.example/");
        Assert.Equal(HistoryService.MaxTitleLength, Assert.Single(history.Entries).Title.Length);
    }

    [Fact]
    public void History_PathsAreCaseSensitive()
    {
        var history = new HistoryService(PathOf("history.json"));
        history.AddEntry("A", "https://youtu.be/AbC");
        history.AddEntry("B", "https://youtu.be/abc");
        Assert.Equal(2, history.Entries.Count);
    }

    [Fact]
    public void History_ClearRange_KeepsOlderVisits_AndIsOnDiskImmediately()
    {
        string path = PathOf("history.json");
        var history = new HistoryService(path);
        history.AddEntry("alt", "https://alt.example/");
        history.Entries[0].VisitedAt = DateTime.Now.AddDays(-3);
        history.AddEntry("neu", "https://neu.example/");

        history.ClearHistory(DateTime.Now.AddDays(-1));

        Assert.Equal("alt", Assert.Single(history.Entries).Title);
        string saved = File.ReadAllText(path);
        Assert.Contains("alt.example", saved);
        Assert.DoesNotContain("neu.example", saved);
    }

    [Fact]
    public void Session_DamagedGroupsAndTabs_DoNotLoseTheRest()
    {
        var session = SessionSerializer.Deserialize("""
            {"Windows":[null,{"ActiveIndex":9,
              "Tabs":[null,{"Url":"https://a.example/","GroupId":"g"},{"Url":"about:blank"}],
              "Groups":[null,{"Id":"g","Name":"1"},{"Id":"g","Name":"doppelt"},{"Id":null}]}]}
            """);
        var window = Assert.Single(session.Windows);
        Assert.Equal("https://a.example/", Assert.Single(window.Tabs).Url);
        Assert.Equal("1", Assert.Single(window.Groups).Name);
        Assert.Equal(0, window.ActiveIndex);
    }

    [Fact]
    public void Settings_NullValues_AreReplacedByDefaults()
    {
        var settings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
            """{"SearchEngine":null,"PinnedExtensionIds":null,"PopupAllowedDomains":["Example.com"],"StartpageShortcuts":[null],"DownloadPath":null}""")!;
        settings.RepairMissingValues();
        Assert.Equal("duckduckgo", settings.SearchEngine);
        Assert.Empty(settings.PinnedExtensionIds);
        Assert.Empty(settings.StartpageShortcuts);
        Assert.False(string.IsNullOrEmpty(settings.DownloadPath));
        Assert.Contains("example.com", settings.PopupAllowedDomains);
    }

    [Theory]
    [InlineData("[true,false,true]", true, false, true)]
    [InlineData("[false,true,true]", false, true, true)]
    [InlineData("[true,false]", false, false)]
    [InlineData("null", false, false)]
    [InlineData("", false, false)]
    [InlineData("{\"a\":1}", false, false)]
    public void UnsavedChanges_ParsesPageAnswer(string json, bool asks, bool input, bool used = false) =>
        Assert.Equal(new UnsavedChanges(asks, input, used), UnsavedChanges.Parse(json));

    [Fact]
    public void TabWithUnsavedInput_IsNeverDiscarded()
    {
        var now = DateTime.Now;
        var state = new TabSleepState(false, true, true, false, false, false, false, now.AddDays(-1), HasUnsavedInput: true);
        Assert.Equal(TabSleepAction.None, TabSleepPolicy.Decide(state, now, 30));
        Assert.Equal(TabSleepAction.Discard, TabSleepPolicy.Decide(state with { HasUnsavedInput = false }, now, 30));
    }

    [Fact]
    public void BrowsingData_CoversAllSiteStorage_ButPasswordsOnlyOnRequest()
    {
        var onExit = BrowsingDataService.ProfileKinds(BrowsingDataService.OnExit);
        Assert.True(onExit.HasFlag(CoreWebView2BrowsingDataKinds.AllSite));
        Assert.True(onExit.HasFlag(CoreWebView2BrowsingDataKinds.BrowsingHistory));
        Assert.False(onExit.HasFlag(CoreWebView2BrowsingDataKinds.PasswordAutosave));
        Assert.Equal(CoreWebView2BrowsingDataKinds.PasswordAutosave, BrowsingDataService.ProfileKinds(BrowsingData.Passwords));

        var now = new DateTime(2026, 5, 1, 12, 0, 0);
        Assert.Equal(now.AddHours(-1), BrowsingDataService.RangeStart("hour", now));
        Assert.Null(BrowsingDataService.RangeStart("all", now));
        Assert.Null(BrowsingDataService.RangeStart(null, now));
    }
}
