using System;
using System.IO;
using System.Text;
using System.Web;
using System.Windows;
using EchoBrowser.Models;
using EchoBrowser.Services;
using EchoBrowser.Views;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace EchoBrowser
{
    /// <summary>
    /// Interne Seiten unter echo:// (Startseite, Einstellungen, Absturzseite) und die Erholung nach Abstürzen.
    /// Die Seiten werden bei jedem Aufruf frisch erzeugt – Sprache, Einstellungen und Token sind so immer aktuell.
    /// </summary>
    public partial class MainWindow
    {

        /// <summary>Einmal pro WebView: Anfragen an echo:// abfangen, interne Seiten nie in fremde Seiten einbetten.</summary>
        private static void AttachInternalPagesFilter(CoreWebView2 core)
        {
            core.AddWebResourceRequestedFilter(InternalPages.Scheme + "://*", CoreWebView2WebResourceContext.All);

            // Interne Seiten nie in fremde Seiten einbetten lassen (Schutz vor Clickjacking)
            core.FrameNavigationStarting += (s, args) =>
            {
                if (InternalPages.IsInternalUrl(args.Uri))
                {
                    args.Cancel = true;
                }
            };
        }

        /// <summary>Liefert die internen Seiten – an das Fenster gebunden, weil sie dessen Zustand zeigen (z.B. Inkognito).</summary>
        private void AttachInternalPages(BrowserTab tab, CoreWebView2Environment env, CoreWebView2 core)
        {
            EventHandler<CoreWebView2WebResourceRequestedEventArgs> onRequest = async (s, args) =>
            {
                if (!InternalPages.IsInternalUrl(args.Request.Uri)) return;

                string? page = InternalPages.GetPageName(args.Request.Uri);
                if (page is InternalPages.Favicon or InternalPages.Wallpaper)
                {
                    // Bilder nur für interne Seiten – sonst könnte eine Webseite per <img src="echo://favicon/…">
                    // ausprobieren, welche Websites im Verlauf stehen
                    args.Response = InternalPages.IsInternalUrl(core.Source)
                        ? BuildInternalImage(env, page, args.Request.Uri)
                        : env.CreateWebResourceResponse(null, 403, "Forbidden", "");
                    return;
                }

                // Nur als Seite ausliefern, nie als Skript, Bild oder fetch-Antwort: Eine Webseite dürfte sonst mit
                // <script src="echo://settings"> Token und Einstellungen in ihren eigenen Prozess laden
                if (args.ResourceContext != CoreWebView2WebResourceContext.Document)
                {
                    args.Response = env.CreateWebResourceResponse(null, 403, "Forbidden", "");
                    return;
                }

                if (page == InternalPages.Extensions)
                {
                    using (args.GetDeferral()) // die Liste kommt von WebView2, die Seite wartet so lange
                    {
                        await LoadKnownExtensionsAsync(core.Profile);
                        Respond(args);
                    }
                    return;
                }
                Respond(args);
            };

            void Respond(CoreWebView2WebResourceRequestedEventArgs args)
            {
                string nonce = InternalPageSecurity.NewNonce();
                string? html = BuildInternalPageHtml(args.Request.Uri, nonce);
                args.Response = html == null
                    ? env.CreateWebResourceResponse(null, 404, "Not Found", "")
                    : env.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)), 200, "OK", InternalPageSecurity.Headers(nonce));
            }
            Bind(tab, h => core.WebResourceRequested += h, h => core.WebResourceRequested -= h, onRequest);
        }

        private static CoreWebView2WebResourceResponse BuildInternalImage(CoreWebView2Environment env, string page, string url)
        {
            byte[]? bytes = null;
            string contentType = "image/png";

            if (page == InternalPages.Favicon && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                bytes = FaviconCache.Instance.ReadPng(Uri.UnescapeDataString(uri.AbsolutePath.Trim('/')));
            }
            else if (page == InternalPages.Wallpaper)
            {
                string path = AppSettingsService.Instance.Settings.StartpageBackgroundPath;
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    bytes = ReadWallpaper(path);
                    contentType = Path.GetExtension(path).ToLowerInvariant() switch
                    {
                        ".jpg" or ".jpeg" => "image/jpeg",
                        ".webp" => "image/webp",
                        ".gif" => "image/gif",
                        ".bmp" => "image/bmp",
                        _ => "image/png"
                    };
                }
            }

            return bytes == null
                ? env.CreateWebResourceResponse(null, 404, "Not Found", "")
                : env.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK", $"Content-Type: {contentType}\r\nCache-Control: max-age=600");
        }

        // Hintergrundbild der Startseite (oft mehrere MB): bei jedem neuen Tab gebraucht, daher zwischengespeichert
        private static (string Path, DateTime Modified, byte[] Bytes)? _wallpaperCache;

        private static byte[] ReadWallpaper(string path)
        {
            DateTime modified = File.GetLastWriteTimeUtc(path);
            if (_wallpaperCache is { } cache && cache.Path == path && cache.Modified == modified) return cache.Bytes;

            byte[] bytes = File.ReadAllBytes(path);
            _wallpaperCache = (path, modified, bytes);
            return bytes;
        }

        private string? BuildInternalPageHtml(string url, string nonce)
        {
            switch (InternalPages.GetPageName(url))
            {
                case InternalPages.Start:
                case InternalPages.NewTab:
                    return StartPageService.GetStartPageHtml(_isIncognito, nonce);

                case InternalPages.Settings:
                    var updateStatus = new
                    {
                        status = UpdateService.Instance.Status.ToString(),
                        message = UpdateService.Instance.StatusMessage,
                        progress = UpdateService.Instance.DownloadProgress,
                        version = UpdateService.Instance.AvailableVersion
                    };
                    return SettingsPageService.GetSettingsPageHtml(
                        AppSettingsService.Instance.Settings,
                        _webViewEnvironment?.BrowserVersionString ?? "",
                        UpdateService.Instance.CurrentVersion,
                        updateStatus,
                        nonce);

                case InternalPages.Extensions:
                    return ExtensionManagerPage.GetHtml(DescribeExtensions(), nonce);

                case InternalPages.Crashed:
                    string? originalUrl = Uri.TryCreate(url, UriKind.Absolute, out var uri)
                        ? HttpUtility.ParseQueryString(uri.Query)["url"]
                        : null;
                    return CrashPageService.GetCrashPageHtml(originalUrl, nonce);

                default:
                    return null;
            }
        }

        /// <summary>
        /// Renderer abgestürzt: eigene Absturzseite mit "Neu laden". Renderer hängt: nachfragen (nur für den sichtbaren Tab).
        /// Browser-Prozess weg: WebView neu aufbauen, die Umgebung wird dabei neu erzeugt. Stürzt es mehrmals kurz
        /// hintereinander ab, lädt Echo nichts mehr von selbst (<see cref="CrashLoopGuard"/>).
        /// </summary>
        private void HandleProcessFailed(BrowserTab tab, WebView2 webView, CoreWebView2ProcessFailedEventArgs args)
        {
            Log.Warn($"Prozessfehler {args.ProcessFailedKind} ({args.Reason}, Exit-Code {args.ExitCode}) in Tab {SiteForLog(tab.Url)}");

            switch (args.ProcessFailedKind)
            {
                case CoreWebView2ProcessFailedKind.RenderProcessExited:
                    ShowCrashPage(tab, webView);
                    break;

                case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                    if (tab == ActiveTab) ShowUnresponsiveNotice(tab, webView);
                    break;

                case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                    _ = HandleBrowserExitedAsync(tab, webView, args.ExitCode);
                    break;
            }
        }

        /// <summary>
        /// Schließt eine Erweiterung ihr Anmeldefenster mit chrome.windows.remove(), meldet WebView2 dasselbe wie bei einem
        /// Absturz, nur mit dem Exit-Code eines laufenden Programms. Dann ist der Tab zu schließen und nicht neu zu laden.
        /// </summary>
        private async Task HandleBrowserExitedAsync(BrowserTab tab, WebView2 webView, int exitCode)
        {
            const int stillActive = 259;
            if (exitCode == stillActive && Tabs.Contains(tab) && await IsBrowserRunningAsync())
            {
                if (tab.WebView != webView) return;
                AbandonDownloadsOf(t => t == tab);
                tab.ActiveDownloads = 0;
                CloseTab(tab, rememberForReopen: false, returnToOpener: true);
                return;
            }

            if (_webViewEnvironment != null) BrowserEnvironment.Invalidate(_webViewEnvironment);
            RecreateTabWebView(tab, webView);
        }

        /// <summary>
        /// Antwortet der Browser noch über irgendeine andere Seite? Auch ein abstürzender Prozess kann einen Augenblick lang
        /// noch als laufend gelten, antworten kann er nicht.
        /// </summary>
        private static async Task<bool> IsBrowserRunningAsync()
        {
            var windows = Application.Current.Windows.OfType<MainWindow>().ToList();
            var views = windows.SelectMany(w => w.Tabs).Select(t => t.WebView).Concat(windows.SelectMany(w => w.OpenExtensionViews).Select(v => v.WebView));
            return (await Task.WhenAll(views.OfType<WebView2>().ToList().Select(AnswersAsync))).Contains(true);

            static async Task<bool> AnswersAsync(WebView2 webView)
            {
                try
                {
                    if (webView.CoreWebView2 is not { IsSuspended: false } core) return false;
                    var answer = core.CallDevToolsProtocolMethodAsync("Browser.getVersion", "{}");
                    return await Task.WhenAny(answer, Task.Delay(1000)) == answer && (await answer).Length > 0;
                }
                catch (Exception)
                {
                    return false; // abgestürzt oder gerade geschlossen
                }
            }
        }

        private void ShowCrashPage(BrowserTab tab, WebView2 webView)
        {
            if (webView.CoreWebView2 is not { } core) return;
            bool looping = tab.RendererCrashes.Record(DateTime.UtcNow);
            string url = CommittedUrl(tab);

            if (InternalPages.IsInternalUrl(url) && !looping)
            {
                // Interne Seiten lassen sich einfach neu erzeugen
                try
                {
                    core.Reload();
                }
                catch (Exception ex)
                {
                    Log.Warn("Interne Seite konnte nach einem Absturz nicht neu geladen werden", ex);
                }
                return;
            }
            NavigateTab(tab, core, InternalPages.CrashedPageFor(url));
        }

        #region Seite reagiert nicht

        private BrowserTab? _unresponsiveTab;

        /// <summary>So lange nach »Warten« nicht erneut fragen – WebView2 meldet eine hängende Seite alle paar Sekunden.</summary>
        private static readonly TimeSpan UnresponsiveSnooze = TimeSpan.FromSeconds(30);

        private void InitializePageNotice()
        {
            pageNotice.PrimaryChosen += () =>
            {
                var tab = _unresponsiveTab;
                HideUnresponsiveNotice();
                try
                {
                    tab?.WebView?.CoreWebView2?.Reload();
                }
                catch (Exception ex)
                {
                    Log.Warn("Hängende Seite konnte nicht neu geladen werden", ex);
                }
            };
            pageNotice.SecondaryChosen += SnoozeUnresponsiveNotice;
        }

        private void SnoozeUnresponsiveNotice()
        {
            if (_unresponsiveTab != null) _unresponsiveTab.UnresponsiveSnoozedUntil = DateTime.UtcNow + UnresponsiveSnooze;
            HideUnresponsiveNotice();
        }

        /// <summary>
        /// Hinweis neben der Seite statt eines Dialogs: Das Fenster bleibt bedienbar, der hängende Tab lässt sich also
        /// auch einfach schließen.
        /// </summary>
        private void ShowUnresponsiveNotice(BrowserTab tab, WebView2 webView)
        {
            if (popupPageNotice.IsOpen || tab.WebView != webView || DateTime.UtcNow < tab.UnresponsiveSnoozedUntil) return;

            _unresponsiveTab = tab;
            string site = UrlHelper.HostOf(CommittedUrl(tab)) ?? tab.Title;
            pageNotice.Show(Tr.Get("Unresponsive_Title"), Tr.Format("Unresponsive_Message", site),
                Tr.Get("Unresponsive_Reload"), Tr.Get("Unresponsive_Wait"));
            // Ist gerade ein anderes Fenster vorne, erscheint der Hinweis erst bei der Rückkehr (MainWindow.Flyouts.cs)
            if (!IsActive) return;
            popupPageNotice.IsOpen = true;
            Announce(Tr.Format("Unresponsive_Message", site));
        }

        /// <summary>Tab gewechselt, geschlossen oder Seite neu geladen: Der Hinweis gilt nicht mehr.</summary>
        private void HideUnresponsiveNotice()
        {
            _unresponsiveTab = null;
            popupPageNotice.IsOpen = false;
        }

        #endregion

        /// <summary>Ersetzt die (tote) WebView eines Tabs durch eine neue und lädt die bisherige Adresse.</summary>
        private void RecreateTabWebView(BrowserTab tab, WebView2 deadWebView)
        {
            if (tab.WebView != deadWebView) return;

            // Mit dem Browser-Prozess sind auch die Downloads dieser WebView tot – es kommt kein StateChanged mehr
            AbandonDownloadsOf(t => t == tab);
            tab.ActiveDownloads = 0;

            // Nur noch für Downloads aufbewahrter (geschlossener) Tab: jetzt endgültig freigeben
            if (_tabsKeptForDownloads.Remove(tab))
            {
                WebViewContainer.Children.Remove(deadWebView);
                tab.Dispose();
                return;
            }
            if (!Tabs.Contains(tab)) return;

            // Offene Suche hängt am alten Core
            if (tab == ActiveTab) CloseFindBar();

            bool visible = tab.IsActive || tab.IsSplitVisible;
            WebViewContainer.Children.Remove(deadWebView);
            tab.ReleaseWebView();
            tab.IsSleeping = false;

            if (!visible)
            {
                // Mit dem Browser-Prozess stürzen alle Tabs auf einmal ab. Nur die sichtbaren sofort neu laden, die
                // übrigen beim Anklicken – sonst starten Dutzende WebViews gleichzeitig.
                tab.IsDiscarded = true;
                tab.IsSleeping = true;
                return;
            }

            // Reißt eine Seite den Browser wiederholt mit, erst nachfragen statt sie sofort wieder zu laden
            CreateTabWebView(tab, BrowserEnvironment.IsCrashLooping && !InternalPages.IsInternalUrl(tab.Url)
                ? InternalPages.CrashedPageFor(tab.Url)
                : tab.Url);
            ApplySplitLayout(); // neue WebView in die richtige Spalte der geteilten Ansicht
        }
    }
}
