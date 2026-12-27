using EchoBrowser.Models;
using EchoBrowser.Services;
using Xunit;

namespace EchoBrowser.Tests;

/// <summary>Regeln gegen bösartige Webseiten: interne Seiten, vorgetäuschte Adressen, Popups, Protokoll.</summary>
public class NavigationSecurityTests
{
    [Theory]
    // Webseite schickt den Tab auf eine interne Seite
    [InlineData("https://evil.example/", false, false, false, false)]
    [InlineData("about:blank", false, false, false, false)]
    // Weiterleitung eines Servers, auch wenn Echo die erste Adresse geöffnet hat
    [InlineData("https://evil.example/", true, true, false, false)]
    [InlineData("echo://start/", true, true, false, false)]
    // Echo selbst, Zurück/Vor/Neu laden, Klick auf einer internen Seite
    [InlineData("https://example.com/", true, false, false, true)]
    [InlineData("https://example.com/", false, false, true, true)]
    [InlineData("echo://start/", false, false, false, true)]
    public void InternalPages_OpenOnlyFromEcho(string committed, bool byEcho, bool redirect, bool history, bool allowed)
    {
        Assert.Equal(allowed, NavigationPolicy.MayOpenInternalPage(committed, byEcho, redirect, history));
    }

    [Theory]
    [InlineData("https://example.com", "https://example.com/", true)]
    [InlineData("http://example.com/", "https://example.com/", true)]             // HSTS
    [InlineData("https://bücher.example/", "https://xn--bcher-kva.example/", true)]
    [InlineData("https://bank.example/", "https://evil.example/", false)]
    [InlineData("https://bank.example/", "https://bank.example:81/", false)]
    [InlineData("https://bank.example/", "http://bank.example/", false)]
    [InlineData("http://bank.example:8080/", "https://bank.example/", false)]
    [InlineData(null, "https://bank.example/", false)]
    public void ExpectedTarget_MustBeTheSameSite(string? expected, string actual, bool matches)
    {
        Assert.Equal(matches, NavigationPolicy.IsExpectedTarget(expected, actual));
    }

    [Theory]
    [InlineData("https://example.com/", true)]
    [InlineData("http://example.com/", true)]
    [InlineData("echo://settings/", false)]
    [InlineData("data:text/html,<h1>Bank</h1>", false)]
    [InlineData("file:///C:/Windows/win.ini", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("chrome-extension://abc/page.html", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void AddressesFromWebContent_OnlyWebSchemes(string? url, bool allowed)
    {
        Assert.Equal(allowed, NavigationPolicy.MayOpenFromWebContent(url));
    }

    [Theory]
    [InlineData("echo://start/", true)]
    [InlineData("https://chromewebstore.google.com/detail/x", true)]
    [InlineData("https://chromewebstore.google.com.evil.example/", false)]
    [InlineData("https://example.com/", false)]
    [InlineData("about:blank", false)]
    public void HostBridge_OnlyForOwnPagesAndTheStore(string url, bool allowed)
    {
        Assert.Equal(allowed, NavigationPolicy.MayUseHostBridge(url));
    }

    [Fact]
    public void ExpectedNavigation_CannotBeTakenByAnotherSite()
    {
        var tab = new BrowserTab { ExpectedNavigationUrl = "https://bank.example/" };
        // Die Seite schiebt vorher noch schnell ihre eigene Navigation ein
        Assert.False(tab.TakeExpectedNavigation("https://evil.example/"));
        Assert.True(tab.TakeExpectedNavigation("https://bank.example/"));
        Assert.False(tab.TakeExpectedNavigation("https://bank.example/"));
    }

    [Theory]
    [InlineData("https://bank.example@evil.example/login", "evil.example", "/login")]
    [InlineData("https://bank.example%2F:x@evil.example/", "evil.example", "")]
    [InlineData("https://example.com:8443/a?b#c", "example.com:8443", "/a?b#c")]
    [InlineData("https://example.com?next=https://bank.example/", "example.com", "?next=https://bank.example/")]
    public void AddressDisplay_ShowsTheRealHost(string url, string host, string rest)
    {
        var parts = AddressDisplay.Split(url);
        Assert.NotNull(parts);
        Assert.Equal(host, parts.Value.Host);
        Assert.Equal(rest, parts.Value.Rest);
    }

    [Theory]
    [InlineData("echo://settings/")]
    [InlineData("about:blank")]
    [InlineData("data:text/html,https://bank.example/")]
    [InlineData("suchbegriff")]
    public void AddressDisplay_LeavesOtherAddressesAsText(string url) => Assert.Null(AddressDisplay.Split(url));

    [Theory]
    [InlineData("https://name:geheim@example.com/a@b", "https://example.com/a@b")]
    [InlineData("https://example.com/a@b", "https://example.com/a@b")]
    [InlineData("https://name@example.com", "https://example.com")]
    [InlineData("kein link", "kein link")]
    public void Credentials_AreRemoved(string url, string expected) => Assert.Equal(expected, AddressDisplay.WithoutCredentials(url));

    [Fact]
    public void LongHost_KeepsItsEnd()
    {
        string host = "www.bank.example.anmeldung." + new string('a', 60) + ".evil.example";
        string shown = AddressDisplay.FitHost(host, 30, t => t.Length);
        Assert.True(shown.Length <= 30);
        Assert.StartsWith("…", shown);
        Assert.EndsWith(".evil.example", shown);
        Assert.Equal("kurz.example", AddressDisplay.FitHost("kurz.example", 30, t => t.Length));
    }

    [Fact]
    public void BlockedPopups_AreLimited()
    {
        var list = new BlockedPopupList();
        Assert.False(list.Add("echo://settings/"));
        Assert.False(list.Add("data:text/html,x"));
        Assert.False(list.Add("https://example.com/" + new string('x', BlockedPopupList.MaxUrlLength)));
        Assert.Equal(0, list.Count);

        for (int i = 0; i < 5000; i++) list.Add("https://example.com/" + i);
        Assert.Equal(5000, list.Count);
        Assert.Equal(BlockedPopupList.MaxRemembered, list.Urls.Count);

        Assert.Equal(BlockedPopupList.MaxReopened, list.TakeForReopen().Count);
        Assert.Equal(0, list.Count);
        Assert.Empty(list.Urls);
    }

    [Fact]
    public void CrashLoop_IsDetectedWithinAMinute()
    {
        var guard = new CrashLoopGuard();
        var start = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(guard.Record(start));
        Assert.False(guard.Record(start.AddSeconds(10)));
        Assert.True(guard.Record(start.AddSeconds(20)));
        Assert.True(guard.IsLooping(start.AddSeconds(25)));
        Assert.False(guard.IsLooping(start.AddMinutes(2)));

        // Seltene Abstürze zählen nicht als Schleife
        for (int i = 1; i < 10; i++) Assert.False(guard.Record(start.AddMinutes(10 * i)));
    }

    [Fact]
    public void Log_KeepsPrivateAndHostileTextOut()
    {
        Assert.Equal("https://example.com", Log.Site("https://name:pw@example.com/geheim?q=suche", isIncognito: false));
        Assert.Equal("(Inkognito)", Log.Site("https://example.com/", isIncognito: true));
        Assert.Equal("data:", Log.Site("data:text/html,geheim", isIncognito: false));
        Assert.DoesNotContain('\n', Log.Clean("a\r\n2026-01-01 [ERROR] gefälscht"));
        Assert.True(Log.Clean(new string('x', 1_000_000)).Length < Log.MaxEntryLength + 100);
    }

    [Fact]
    public void InternalPages_HaveStrictHeadersAndNonce()
    {
        string nonce = InternalPageSecurity.NewNonce();
        Assert.NotEqual(nonce, InternalPageSecurity.NewNonce());

        string headers = InternalPageSecurity.Headers(nonce);
        Assert.Contains("default-src 'none'", headers);
        Assert.Contains($"script-src 'nonce-{nonce}';", headers);
        Assert.DoesNotContain("script-src 'unsafe-inline'", headers);
        Assert.Contains("frame-ancestors 'none'", headers);
        Assert.Contains("X-Content-Type-Options: nosniff", headers);

        foreach (string html in new[]
                 {
                     StartPageService.GetStartPageHtml(nonce: nonce),
                     SettingsPageService.GetSettingsPageHtml(new AppSettings(), nonce: nonce),
                     CrashPageService.GetCrashPageHtml("https://example.com/", nonce)
                 })
        {
            Assert.DoesNotContain(InternalPageSecurity.NoncePlaceholder, html);
            Assert.DoesNotContain(InternalPageSecurity.TokenPlaceholder, html);
            // Jedes Skript braucht das Kennzeichen, Ereignis-Attribute würde die Richtlinie blockieren
            var scripts = System.Text.RegularExpressions.Regex.Matches(html, "<script[^>]*>");
            Assert.NotEmpty(scripts);
            Assert.All(scripts, s => Assert.Contains($"nonce=\"{nonce}\"", s.Value));
            Assert.DoesNotMatch("<[a-zA-Z][^>]*\\son[a-z]+\\s*=\\s*[\"']", html);
        }
    }

    [Theory]
    [InlineData("C:\\Users\\Max\\Dokumente\\Brief.pdf")]
    [InlineData("\\\\server\\freigabe\\datei")]
    [InlineData("admin:geheim@router.example")]
    [InlineData("https://example.com/")]
    [InlineData("intranet:8080")]
    [InlineData("")]
    public void PrivateInput_IsNotSentToTheSearchEngine(string text) => Assert.False(UrlHelper.MaySendToSearchEngine(text));

    [Theory]
    [InlineData("wetter berlin")]
    [InlineData("was bedeutet 10:30 uhr @ berlin")]
    [InlineData("c# tutorial")]
    public void OrdinarySearches_GetSuggestions(string text) => Assert.True(UrlHelper.MaySendToSearchEngine(text));
}
