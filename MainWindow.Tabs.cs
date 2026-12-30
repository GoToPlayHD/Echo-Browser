using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using EchoBrowser.Models;
using EchoBrowser.Services;
using EchoBrowser.Views;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace EchoBrowser
{
    /// <summary>Tabs: Anlegen, Auswählen, Schließen, Drag & Drop sowie die WebView-Ereignisse pro Tab.</summary>
    public partial class MainWindow
    {
        #region Multi-Tab Management & Drag-Drop Reordering

        /// <summary>Leeres Dokument – von Webseiten geöffnete Fenster beginnen damit.</summary>
        private const string BlankUrl = "about:blank";

        /// <param name="deferLoad">
        /// Nur für Tabs im Hintergrund: noch keine WebView anlegen, die Seite lädt erst beim Aktivieren
        /// (schnellere Wiederherstellung der Sitzung).
        /// </param>
        /// <param name="openerRequest">
        /// window.open/target=_blank: Die neue WebView wird der Seite als Fenster übergeben (args.NewWindow),
        /// damit window.opener und postMessage funktionieren (OAuth-/SSO- und Zahlungs-Popups).
        /// </param>
        public BrowserTab? AddNewTab(string? targetUrl = null, bool activateTab = true, string? title = null, bool deferLoad = false,
            CoreWebView2NewWindowRequestedEventArgs? openerRequest = null)
        {
            if (_webViewEnvironment == null) return null;

            string initialUrl = string.IsNullOrWhiteSpace(targetUrl) ? StartPageService.StartPageUrl : targetUrl;
            // Von einer Seite geöffnetes Fenster: Bis die Zieladresse wirklich geladen ist, steht dort ein leeres
            // Dokument, in das die öffnende Seite schreiben darf. Deshalb nicht die Zieladresse anzeigen, sonst stünde
            // z.B. die Adresse einer Bank über dem Inhalt der Angreiferseite.
            string shownUrl = openerRequest != null ? BlankUrl : initialUrl;
            var settings = AppSettingsService.Instance.Settings;
            var tab = new BrowserTab
            {
                // Vor Url setzen: Url bewertet die Sicherheit der Adresse sofort
                CertificateErrors = CertificateErrorTracker.ForProfile(_isIncognito),
                Title = !string.IsNullOrWhiteSpace(title)
                    ? title
                    : Tr.Get(initialUrl == SettingsPageService.SettingsPageUrl ? "Tab_Settings" : "Tab_NewTab"),
                Url = shownUrl,
                JavaScriptEnabled = settings.EnableJavaScript
            };
            ApplySiteExceptions(tab, shownUrl);
            if (InternalPages.IsInternalUrl(shownUrl))
            {
                tab.Favicon = AppIcon;
            }
            else if (!_isIncognito && openerRequest == null)
            {
                // Gespeichertes Symbol im Hintergrund laden (wichtig beim Wiederherstellen vieler Tabs)
                _ = LoadCachedFaviconAsync(tab, initialUrl);
            }

            // Adresse oder Titel geändert -> Sitzung (verzögert) sichern (an das Fenster gebunden: MainWindow.TabTransfer.cs)
            tab.Host = this;
            BindTabToHost(tab);

            if (deferLoad && !activateTab && openerRequest == null)
            {
                tab.IsDiscarded = true;
            }
            else
            {
                CreateTabWebView(tab, initialUrl, openerRequest);
            }

            Tabs.Add(tab);
            if (activateTab)
            {
                SelectTab(tab);
            }
            return tab;
        }

        /// <summary>Legt das WebView2-Steuerelement eines Tabs an (auch zum Neuaufbau nach einem Browser-Absturz).</summary>
        private void CreateTabWebView(BrowserTab tab, string url, CoreWebView2NewWindowRequestedEventArgs? openerRequest = null)
        {
            var webView = new WebView2
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Visibility = tab.IsActive ? Visibility.Visible : Visibility.Collapsed
            };

            tab.WebView = webView;
            Grid.SetColumnSpan(webView, 3);
            WebViewContainer.Children.Add(webView);

            AttachWebViewEvents(tab, webView, url, openerRequest);
        }

        /// <summary>
        /// Initialisiert die WebView eines Tabs und hängt alle Ereignisse an.
        /// WebView2-Ereignisse feuern auf dem UI-Thread – ein Dispatcher.Invoke ist nicht nötig.
        /// </summary>
        private async void AttachWebViewEvents(BrowserTab tab, WebView2 webView, string initialUrl,
            CoreWebView2NewWindowRequestedEventArgs? openerRequest = null)
        {
            // Die öffnende Seite wartet, bis die neue WebView bereit ist – auch im Fehlerfall freigeben
            var openerDeferral = openerRequest?.GetDeferral();
            try
            {
                // Nach einem Absturz des Browser-Prozesses liefert das eine neue Umgebung
                var env = _webViewEnvironment = await BrowserEnvironment.GetAsync();
                // Tab schon wieder geschlossen/verworfen (schnelles Öffnen und Schließen): nichts mehr anlegen
                if (IsStaleWebView(tab, webView)) return;
                await webView.EnsureCoreWebView2Async(env, BrowserEnvironment.CreateControllerOptions(env, _isIncognito, _incognitoWithExtensions));
                if (IsStaleWebView(tab, webView)) return;

                var core = webView.CoreWebView2;
                tab.Environment = env;
                if (core != null) PageClosing.KeepWindowOpen(webView);
                // Beim letzten Beenden nicht fertig gelöschte Browserdaten: vor der ersten Seite nachholen
                if (core != null && !_isIncognito) await BrowsingDataService.FinishPendingAsync(core.Profile);
                if (core != null && (!_isIncognito || _incognitoWithExtensions))
                {
                    // Temporäres Inkognito-Profil: startet leer, die installierten Erweiterungen hineinladen – vor der
                    // ersten Seite, sonst fehlen dort ihre Inhaltsskripte.
                    // Normales Profil: kennt seine Erweiterungen schon; nach einem Umzug des Datenordners vergessene neu
                    // laden und geänderte Hintergrund-Skripte neu starten – das läuft parallel zum Laden der Seite.
                    var extensionSetup = ExtensionService.Instance.EnsureProfileExtensionsAsync(core.Profile, isTemporaryProfile: _isIncognito);
                    if (_isIncognito) await extensionSetup;
                    ShowPinnedExtensionsOnce(extensionSetup);
                    if (IsStaleWebView(tab, webView)) return;
                }
                if (core != null)
                {
                    // Einmalig am Core: Filter für interne Seiten, Einstellungen und Skripte –
                    // sie bleiben bei einem Wechsel in ein anderes Fenster erhalten
                    AttachInternalPagesFilter(core);
                    await ConfigureCoreWebViewAsync(tab, webView, core);
                    if (IsStaleWebView(tab, webView)) return;
                    AttachWindowIndependentEvents(tab, core);
                }

                // Der Tab kann während der Initialisierung in ein anderes Fenster gezogen worden sein: die
                // fensterabhängigen Handler gehören dann dorthin. Ist er gerade unterwegs (Host = null),
                // meldet das neue Fenster sie beim Übernehmen an (MainWindow.TabTransfer.cs AdoptTab).
                if (tab.WebView == webView)
                {
                    tab.IsWebViewSetUp = true;
                    if (tab.Host is MainWindow host) host.BindWebViewToHost(tab, webView);
                    ReportTabsToExtensions(); // erst jetzt hat der Tab eine Nummer, unter der Erweiterungen ihn kennen
                }

                if (openerRequest != null && core != null)
                {
                    // WebView2 lädt die Adresse selbst und verbindet window.opener mit der öffnenden Seite
                    openerRequest.NewWindow = core;
                }
                else
                {
                    // Während der Initialisierung eingegebene Adresse hat Vorrang (MainWindow.Navigation.cs NavigateToInput)
                    string target = tab.PendingNavigationUrl ?? initialUrl;
                    tab.PendingNavigationUrl = null;
                    NavigateInitially(tab, webView, target);
                }
            }
            catch (Exception ex) when (IsStaleWebView(tab, webView))
            {
                // Tab wurde während der Initialisierung geschlossen – erwartbar, kein Fehler
                Log.Info($"Initialisierung eines geschlossenen Tabs abgebrochen ({ex.GetType().Name})");
            }
            catch (Exception ex)
            {
                Log.Error($"WebView eines Tabs konnte nicht initialisiert werden ({SiteForLog(initialUrl)})", ex);
                (tab.Host as MainWindow ?? this).ShowTabStartFailure(tab, webView, initialUrl);
            }
            finally
            {
                openerDeferral?.Complete();
            }
        }

        /// <summary>
        /// Die WebView ließ sich nicht anlegen (Browser-Prozess gerade abgestürzt, zu wenig Speicher): Hinweis mit
        /// »Erneut versuchen« statt eines leeren Tabs, der auf nichts reagiert.
        /// </summary>
        private void ShowTabStartFailure(BrowserTab tab, WebView2 webView, string initialUrl)
        {
            tab.Url = tab.PendingNavigationUrl ?? initialUrl;
            tab.PendingNavigationUrl = null;
            WebViewContainer.Children.Remove(webView);
            tab.ReleaseWebView();
            tab.StartFailed = true;
            if (tab == ActiveTab)
            {
                ShowAddress(tab);
                UpdateNavigationControls();
            }
            UpdateTabStartFailure();
        }

        private void UpdateTabStartFailure() =>
            panelTabStartFailed.Visibility = ActiveTab?.StartFailed == true ? Visibility.Visible : Visibility.Collapsed;

        private void RetryTabStart(BrowserTab tab)
        {
            tab.StartFailed = false;
            UpdateTabStartFailure();
            CreateTabWebView(tab, tab.Url);
            ApplySplitLayout();
        }

        private void BtnRetryTabStart_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveTab is { StartFailed: true } tab) RetryTabStart(tab);
        }

        /// <summary>Die WebView gehört nicht mehr zum Tab (geschlossen, verworfen oder nach einem Absturz ersetzt).</summary>
        private static bool IsStaleWebView(BrowserTab tab, WebView2 webView) => !ReferenceEquals(tab.WebView, webView);

        /// <summary>
        /// Handler, die am Tab hängen und das Fenster brauchen (Sitzung sichern). Werden beim Wechsel des Tabs in ein
        /// anderes Fenster gelöst und dort neu angemeldet (MainWindow.TabTransfer.cs).
        /// </summary>
        private void BindTabToHost(BrowserTab tab)
        {
            System.ComponentModel.PropertyChangedEventHandler onChanged = (s, e) =>
            {
                if (e.PropertyName is nameof(BrowserTab.Url) or nameof(BrowserTab.Title) or nameof(BrowserTab.IsActive))
                {
                    ScheduleSessionSave();
                }
            };
            tab.PropertyChanged += onChanged;
            tab.AddHostBinding(() => tab.PropertyChanged -= onChanged, webViewBound: false);
        }

        /// <summary>
        /// Alle Ereignisse der WebView, die dieses Fenster brauchen (Adressleiste, Popups, Downloads, Berechtigungen …).
        /// Jeder Handler wird über <see cref="BrowserTab.AddHostBinding"/> abmeldbar registriert, damit ein Tab samt
        /// laufender WebView in ein anderes Fenster wechseln kann, ohne neu zu laden.
        /// </summary>
        private void BindWebViewToHost(BrowserTab tab, WebView2 webView)
        {
            if (tab.WebView != webView) return; // inzwischen verworfen oder ersetzt

            AttachSplitFocusEvents(tab, webView);

            var core = webView.CoreWebView2;
            if (core != null)
            {
                // Interne Seiten (echo://start, echo://settings …) -> MainWindow.InternalPages.cs
                var env = tab.Environment ?? _webViewEnvironment;
                if (env != null) AttachInternalPages(tab, env, core);
                AttachAdBlocker(tab, core);

                // Nachrichten der internen Seiten & des Web Store -> MainWindow.WebMessages.cs
                Bind(tab, h => core.WebMessageReceived += h, h => core.WebMessageReceived -= h,
                    new EventHandler<CoreWebView2WebMessageReceivedEventArgs>(async (s, args) => await _webMessageRouter.HandleAsync(tab, core, args)));

                // Neue Fenster / Popups als Tab öffnen – ungefragte Popups blockieren
                Bind(tab, h => core.NewWindowRequested += h, h => core.NewWindowRequested -= h,
                    new EventHandler<CoreWebView2NewWindowRequestedEventArgs>((s, args) => HandleNewWindowRequested(tab, args)));

                // Downloads -> MainWindow.Downloads.cs
                Bind(tab, h => core.DownloadStarting += h, h => core.DownloadStarting -= h,
                    new EventHandler<CoreWebView2DownloadStartingEventArgs>((s, args) => HandleDownloadStarting(tab, core, args)));

                // Abstürze des Renderers oder Browsers -> MainWindow.InternalPages.cs
                Bind(tab, h => core.ProcessFailed += h, h => core.ProcessFailed -= h,
                    new EventHandler<CoreWebView2ProcessFailedEventArgs>((s, args) => HandleProcessFailed(tab, webView, args)));

                // Website-Symbol -> MainWindow.TabActions.cs
                AttachTabIndicatorEvents(tab, core);

                // Zoom pro Website & Vollbild-Videos -> MainWindow.Zoom.cs / MainWindow.Fullscreen.cs
                AttachZoomEvents(tab, webView);
                AttachFullscreenEvents(tab, core);

                // Kamera, Mikrofon, Standort … -> MainWindow.Permissions.cs
                AttachPermissionEvents(tab, core);

                // Zertifikatsfehler: kein »Sicher« nach »Trotzdem fortfahren« -> MainWindow.Shield.cs
                AttachCertificateErrorEvents(tab, core);

                AttachPageStateEvents(tab, webView, core);

                // Link-Kontextmenü "In geteilter Ansicht öffnen" -> MainWindow.SplitView.cs
                AttachSplitLinkMenu(tab, core);

                // window.close() aus einem Popup (z.B. nach der OAuth-Anmeldung) schließt den Tab.
                // Chromium erlaubt das nur Fenstern, die per Skript geöffnet wurden.
                Bind(tab, h => core.WindowCloseRequested += h, h => core.WindowCloseRequested -= h,
                    new EventHandler<object>((s, args) => Dispatcher.BeginInvoke(() => CloseTab(tab, rememberForReopen: false, returnToOpener: true))));
            }

            AttachNavigationEvents(tab, webView);
        }

        /// <summary>Handler anmelden und seine Abmeldung am Tab merken (siehe <see cref="BindWebViewToHost"/>).</summary>
        private static void Bind<THandler>(BrowserTab tab, Action<THandler> add, Action<THandler> remove, THandler handler)
            where THandler : Delegate
        {
            add(handler);
            tab.AddHostBinding(() => remove(handler));
        }

        /// <summary>Angeheftete Erweiterungen erst zeigen, wenn das Profil eines Tabs dieses Fensters bereit ist.</summary>
        private void ShowPinnedExtensionsOnce(Task extensionSetup)
        {
            if (_pinnedExtensionsShown) return;
            // Erst danach kennt das Profil alle Erweiterungen – vorher bliebe die Leiste leer
            _pinnedExtensionsShown = true;
            _ = ShowPinnedExtensionsWhenReadyAsync(extensionSetup);
        }

        /// <summary>
        /// Shield- und Popup-Ausnahmen der Website übernehmen, die im Tab geladen ist (Services/SiteExceptions.cs).
        /// </summary>
        private void ApplySiteExceptions(BrowserTab tab, string url)
        {
            var exceptions = SiteExceptions.ForProfile(_isIncognito);
            tab.TrackingProtectionEnabled = !exceptions.IsShieldOff(url);
            tab.PopupsBlocked = AppSettingsService.Instance.Settings.BlockPopups && !exceptions.ArePopupsAllowed(url);
        }

        /// <summary>Adresse fürs Protokoll: nur die Website, im Inkognito-Modus nichts davon.</summary>
        private string SiteForLog(string? url) => Log.Site(url, _isIncognito);

        /// <summary>
        /// Links mit target=_blank und window.open: als Tab öffnen. Popups, die eine Seite ohne Klick des Nutzers
        /// öffnen will, werden blockiert und in der Adressleiste angeboten (MainWindow.Popups.cs).
        /// </summary>
        private void HandleNewWindowRequested(BrowserTab tab, CoreWebView2NewWindowRequestedEventArgs args)
        {
            args.Handled = true;

            if (InternalPages.IsInternalUrl(args.Uri))
            {
                // Webseiten dürfen interne Seiten nicht öffnen – sonst könnten sie den Nutzer in den Einstellungen zu
                // Klicks verleiten. Interne Seiten untereinander schon, dann als eigenständiger Tab ohne window.opener.
                if (InternalPages.IsInternalUrl(tab.WebView?.CoreWebView2?.Source)) AddNewTab(args.Uri);
                return;
            }

            if (!args.IsUserInitiated && tab.PopupsBlocked)
            {
                // Ohne Adresse (window.open() ohne URL) gibt es nichts anzubieten
                if (tab.BlockedPopups.Add(args.Uri) && tab == ActiveTab)
                {
                    UpdatePopupBlockedIndicator();
                }
                return;
            }

            // Per Skript geöffnete Fenster (OAuth, Zahlung) immer im Vordergrund, Links mit target=_blank
            // wie eingestellt; die Seite behält über window.opener die Verbindung zum neuen Tab
            bool isScriptPopup = args.WindowFeatures?.HasPosition == true || args.WindowFeatures?.HasSize == true;
            // Strg+U aus der Seite führt Chromium aus: vorne und neben der Seite, wie bei Echos eigenem Befehl
            bool isSource = args.Uri.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase);
            bool activate = isSource || isScriptPopup || !AppSettingsService.Instance.Settings.OpenNewTabInBackground;
            string url = string.IsNullOrWhiteSpace(args.Uri) ? BlankUrl : args.Uri;
            // Der Tab-Titel gehört ohnehin der Seite – dort darf das Ziel schon während des Ladens stehen
            var newTab = AddNewTab(url, activateTab: activate, title: UrlHelper.ShortHost(url) ?? BlankUrl, openerRequest: args);
            if (newTab != null) newTab.Opener = new WeakReference<BrowserTab>(tab);
            if (isSource && newTab != null) PlaceNewTab(newTab, Tabs.IndexOf(tab) + 1, tab);
        }

        private async Task ConfigureCoreWebViewAsync(BrowserTab tab, WebView2 webView, CoreWebView2 core)
        {
            var settings = AppSettingsService.Instance.Settings;

            // Zeigt beim Überfahren eines Links unten links sein wirkliches Ziel
            core.Settings.IsStatusBarEnabled = true;
            // Echo stellt Webseiten keine eigenen Objekte bereit; der Datenaustausch läuft nur über geprüfte Nachrichten
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsScriptEnabled = tab.JavaScriptEnabled;
            core.Settings.AreDevToolsEnabled = true;

            // Zoom der ersten Seite; danach stellt ContentLoading den Zoom jeder Website her (MainWindow.Zoom.cs)
            double startZoom = ZoomService.Instance.Get(tab.Url) ?? ZoomService.DefaultFactor;
            if (!ZoomLevels.AreEqual(startZoom, 1.0))
            {
                SetZoom(webView, startZoom, remember: false);
            }

            // Die Skripte der Seite unabhängig voneinander gleichzeitig registrieren (spart Wartezeit vor dem ersten Laden):
            // "Do Not Track" & Global Privacy Control (MainWindow.Privacy.cs), Shield (nur wenn aktiv)
            await Task.WhenAll(
                AttachPrivacySignalsAsync(tab, core),
                SyncShieldStateAsync(tab));

            // Installationsknopf im Web Store: erst dort einsetzen, dann passt er auch zu Sprache und Design von jetzt
            core.DOMContentLoaded += async (s, e) => await ShowWebStoreHelperAsync(core);

            // Erweiterungen aus dem Web Store ohne Rückfrage speichern. Nur .crx und nur von Google – alles andere
            // durchläuft weiterhin die Chromium-Sicherheitsprüfung.
            core.SaveFileSecurityCheckStarting += (s, args) =>
            {
                string ext = (args.FileExtension ?? "").TrimStart('.');
                if (ext.Equals("crx", StringComparison.OrdinalIgnoreCase) && DownloadService.IsTrustedCrxSource(args.DocumentOriginUri))
                {
                    args.CancelSave = false;
                    args.SuppressDefaultPolicy = true;
                }
            };

            ApplyAutofillSettings(core);
            ApplyColorScheme(core);

            try
            {
                core.Profile.PreferredTrackingPreventionLevel = ToTrackingPreventionLevel(settings.TrackingPreventionLevel);
            }
            catch (Exception ex)
            {
                Log.Warn("Tracking-Prävention konnte nicht gesetzt werden", ex);
            }
        }

        /// <summary>
        /// Network-level Ad and Tracker blocking.
        /// Der Filter selbst wird in SyncShieldStateAsync nur bei aktivem Shield registriert,
        /// sonst würde jede Anfrage (Bilder, Fonts, ...) über den UI-Thread laufen.
        /// </summary>
        private void AttachAdBlocker(BrowserTab tab, CoreWebView2 core)
        {
            EventHandler<CoreWebView2WebResourceRequestedEventArgs> onRequest = (s, args) =>
            {
                if (!AppSettingsService.Instance.Settings.IsAdBlockerEnabled) return;
                if (!tab.TrackingProtectionEnabled) return;

                try
                {
                    if (!Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var reqUri)) return;
                    if (!reqUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
                        !reqUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return;

                    // Wie uBlock Origin/Brave im Standardmodus: Ruft der Nutzer eine gelistete Website selbst auf
                    // (Adressleiste, Link), wird die Seite geladen – blockiert werden nur ihre Unterressourcen
                    // und eingebettete Frames. Sonst bleibt der Tab ohne Erklärung leer.
                    if (args.ResourceContext == CoreWebView2WebResourceContext.Document &&
                        AdBlockerService.IsSameDocumentUrl(args.Request.Uri, tab.MainFrameNavigationUri)) return;

                    if (!AdBlockerService.Instance.IsBlocked(reqUri.Host) && !IsAdScriptPath(reqUri.AbsolutePath)) return;

                    if (_webViewEnvironment != null)
                    {
                        args.Response = _webViewEnvironment.CreateWebResourceResponse(Stream.Null, 403, "Forbidden", "");
                    }
                    tab.BlockedTrackersCount++;
                    if (tab == ActiveTab)
                    {
                        ScheduleShieldBadgeUpdate();
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("Fehler im Shield-Netzwerkfilter", ex);
                }
            };
            Bind(tab, h => core.WebResourceRequested += h, h => core.WebResourceRequested -= h, onRequest);
        }

        private static bool IsAdScriptPath(string path) =>
            path.EndsWith("/ads.js", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("/pagead.js", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/widget/ads.js", StringComparison.OrdinalIgnoreCase);

        /// <summary>Titel und Zurück/Vor-Status eines Tabs aktuell halten.</summary>
        private void AttachPageStateEvents(BrowserTab tab, WebView2 webView, CoreWebView2 core)
        {
            Bind(tab, h => core.DocumentTitleChanged += h, h => core.DocumentTitleChanged -= h, new EventHandler<object>((s, args) =>
            {
                // Interne Seiten behalten ihren übersetzten Tab-Titel ("Neuer Tab", "Einstellungen")
                if (InternalPages.IsInternalUrl(tab.Url)) return;

                tab.Title = core.DocumentTitle;
                // Während des Ladens trägt NavigationCompleted den Besuch ein (und weiß, ob er gelungen ist);
                // danach halten Titeländerungen den Eintrag aktuell (auch Seitenwechsel per pushState)
                if (!tab.IsLoading) RecordHistory(tab, byScript: true);
            }));

            Bind(tab, h => core.HistoryChanged += h, h => core.HistoryChanged -= h, new EventHandler<object>((s, args) =>
            {
                tab.CanGoBack = webView.CanGoBack;
                tab.CanGoForward = webView.CanGoForward;
                if (tab == ActiveTab)
                {
                    UpdateNavigationControls();
                }
            }));
        }

        private void AttachNavigationEvents(BrowserTab tab, WebView2 webView)
        {
            // Neues Dokument übernommen (auch beim Neuladen): Erst jetzt gelten die Ausnahmen der neuen Website. Nach dem
            // Ziel einer Navigation zu gehen, wäre eine Lücke – eine Seite könnte eine erlaubte Website aufrufen, die nie
            // lädt, und sich so selbst freischalten.
            Bind(tab, h => webView.ContentLoading += h, h => webView.ContentLoading -= h,
                new EventHandler<CoreWebView2ContentLoadingEventArgs>((s, args) =>
            {
                ApplySiteExceptions(tab, webView.CoreWebView2?.Source ?? "");
                tab.BlockedTrackersCount = 0;
                tab.BlockedPopups.Clear();
                if (tab == ActiveTab)
                {
                    UpdateShieldBadge();
                    UpdatePopupBlockedIndicator();
                }
            }));

            Bind(tab, h => webView.NavigationStarting += h, h => webView.NavigationStarting -= h,
                new EventHandler<CoreWebView2NavigationStartingEventArgs>(async (s, args) =>
            {
                bool isInternal = InternalPages.IsInternalUrl(args.Uri);
                string committed = webView.CoreWebView2?.Source ?? "";

                // Von Echo gestartet (Adressleiste, Lesezeichen, erste Seite eines Tabs)? Nur dann das Ziel schon jetzt
                // anzeigen, und auch dann keine Weiterleitungen: Solange nichts geladen ist, steht noch die alte Seite da.
                bool startedByEcho = !args.IsRedirected && tab.TakeExpectedNavigation(args.Uri);

                if (isInternal && !NavigationPolicy.MayOpenInternalPage(committed, startedByEcho, args.IsRedirected,
                        isHistoryOrReload: args.NavigationKind != CoreWebView2NavigationKind.NewDocument))
                {
                    args.Cancel = true;
                    Log.Warn("Eine Webseite wollte eine interne Seite öffnen – abgebrochen");
                    return;
                }

                tab.MainFrameNavigationUri = args.Uri;
                tab.CurrentNavigationId = args.NavigationId;
                tab.LoadFailed = false;
                if (tab.LastNetError is { } lastError && lastError.Url != args.Uri) tab.LastNetError = null;

                if (webView.CoreWebView2 != null)
                {
                    // Interne Seiten brauchen immer JavaScript – auch wenn es für Webseiten abgeschaltet ist
                    webView.CoreWebView2.Settings.IsScriptEnabled = isInternal || tab.JavaScriptEnabled;
                    // Nachrichten an Echo gar nicht erst annehmen, außer von Seiten, die welche schicken dürfen
                    webView.CoreWebView2.Settings.IsWebMessageEnabled = NavigationPolicy.MayUseHostBridge(args.Uri);
                }

                // Die Absturzseite behält die ursprüngliche Adresse (für Adressleiste, Sitzung und "Neu laden").
                // Von der Seite gestartete Navigationen: Adresse erst nach dem Laden (SourceChanged)
                if (startedByEcho && !InternalPages.Is(args.Uri, InternalPages.Crashed))
                {
                    PrepareFaviconForNavigation(tab, args.Uri);
                    tab.Url = InternalPages.Normalize(args.Uri);
                }
                else if (!startedByEcho && committed.Length > 0 && !args.IsRedirected && !InternalPages.Is(committed, InternalPages.Crashed))
                {
                    // Die Seite löst eine von Echo gestartete Navigation durch eine eigene ab: Das angekündigte Ziel kommt
                    // nicht mehr, also wieder die Adresse zeigen, deren Inhalt zu sehen ist
                    tab.Url = InternalPages.Normalize(committed);
                }

                DiscardPermissionRequests(tab);
                if (tab == _unresponsiveTab) HideUnresponsiveNotice();
                tab.IsLoading = true;
                if (tab == ActiveTab)
                {
                    ShowAddress(tab);
                    UpdateNavigationControls();
                    UpdateShieldBadge();
                    UpdatePopupBlockedIndicator();
                    if (popupShield.IsOpen)
                    {
                        UpdateShieldUi();
                    }
                }

                // Schutz für das Ziel schon jetzt einschalten; Ausnahmen gelten erst, wenn die Seite wirklich da ist
                await SyncShieldStateAsync(tab, upcomingUrl: args.Uri);
            }));

            Bind(tab, h => webView.NavigationCompleted += h, h => webView.NavigationCompleted -= h,
                new EventHandler<CoreWebView2NavigationCompletedEventArgs>((s, args) =>
            {
                // Abgelöste Navigation (schnell hintereinander geklickt): die neue lädt noch
                if (args.NavigationId != tab.CurrentNavigationId) return;

                tab.IsLoading = false;

                // Wurde die Navigation nicht übernommen (Download, abgebrochen, 204), gilt weiter die alte Adresse
                string currentSource = webView.CoreWebView2?.Source ?? "";
                if (currentSource.Length > 0 && !InternalPages.Is(currentSource, InternalPages.Crashed))
                {
                    tab.Url = InternalPages.Normalize(currentSource);
                }
                _ = SyncShieldStateAsync(tab);

                if (tab == ActiveTab)
                {
                    ShowAddress(tab);
                    UpdateNavigationControls();
                    CheckBookmarkStatus();
                    UpdateZoomIndicator();

                    // Offene Suchleiste: auf der neuen Seite weitersuchen
                    if (IsFindBarOpen && !string.IsNullOrEmpty(findBar.SearchText))
                    {
                        _ = StartFindAsync(findBar.SearchText, findBar.MatchCase);
                    }
                }

                // Nicht erreichbare Seiten (DNS, offline, abgebrochen) gehören nicht in den Verlauf,
                // stattdessen zeigt Echo eine eigene Fehlerseite
                tab.LoadFailed = !args.IsSuccess;
                if (args.IsSuccess)
                {
                    tab.LastNetError = null;
                    RecordHistory(tab);
                }
                else
                {
                    _ = ShowNetErrorPageAsync(tab, webView, args.WebErrorStatus);
                }
            }));

            Bind(tab, h => webView.SourceChanged += h, h => webView.SourceChanged -= h,
                new EventHandler<CoreWebView2SourceChangedEventArgs>((s, args) =>
            {
                // CoreWebView2.Source statt webView.Source: Uri.ToString() würde %20 & Co. entschlüsseln
                string currentSrc = webView.CoreWebView2?.Source ?? "";
                if (currentSrc.Length > 0 && !InternalPages.Is(currentSrc, InternalPages.Crashed))
                {
                    if (args.IsNewDocument)
                    {
                        PrepareFaviconForNavigation(tab, currentSrc);
                        // Eingetippt oder über »Zurück« erreicht: Sonst bliebe der Titel der vorigen Website stehen
                        tab.Title = InternalPageTitle(currentSrc) ?? tab.Title;
                    }
                    tab.Url = InternalPages.Normalize(currentSrc);
                }

                // Sprung innerhalb der Seite (#abschnitt): dafür kommt kein NavigationStarting
                if (!args.IsNewDocument) tab.ExpectedNavigationUrl = null;
                if (tab == ActiveTab)
                {
                    ShowAddress(tab);
                    CheckBookmarkStatus();
                    UpdateShieldUi();
                }
            }));
        }

        /// <summary>Verlaufseintrag anlegen – nicht im Inkognito-Modus und nicht für interne Seiten.</summary>
        /// <param name="byScript">
        /// Titeländerung nach dem Laden: bei gleicher Adresse nur den Titel aktualisieren; hat die Seite ihre Adresse selbst
        /// geändert (pushState), ist das ein neuer Besuch – aber höchstens alle paar Sekunden. Sonst könnte eine Seite in
        /// einer Schleife den ganzen echten Verlauf verdrängen.
        /// </param>
        private void RecordHistory(BrowserTab tab, bool byScript = false)
        {
            // Die tatsächlich geladene Seite – tab.Url zeigt während einer Navigation schon auf das neue Ziel,
            // der Titel gehört dann aber noch zur alten Seite
            string url = tab.WebView?.CoreWebView2?.Source ?? "";
            if (_isIncognito || tab.LoadFailed || string.IsNullOrWhiteSpace(url)) return;
            if (InternalPages.IsInternalUrl(url) ||
                url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return;
            // Absturzseite (zeigt die alte Adresse) – kein Verlaufseintrag "Seite abgestürzt"; interne Seiten: s.o.

            url = AddressDisplay.WithoutCredentials(url);
            if (!byScript)
            {
                tab.HistoryEntry = _historyService.AddEntry(tab.Title, url);
                tab.ScriptedHistoryEntryAt = DateTime.MinValue;
            }
            else if (tab.HistoryEntry?.Url == url)
            {
                _historyService.UpdateTitle(url, tab.Title);
            }
            else if (tab.HistoryEntry is { } previous && DateTime.UtcNow - tab.ScriptedHistoryEntryAt < ScriptedHistoryInterval)
            {
                _historyService.ReplaceEntry(previous, tab.Title, url);
            }
            else
            {
                tab.HistoryEntry = _historyService.AddEntry(tab.Title, url);
                tab.ScriptedHistoryEntryAt = DateTime.UtcNow;
            }
        }

        private static readonly TimeSpan ScriptedHistoryInterval = TimeSpan.FromSeconds(5);

        private static async Task ShowWebStoreHelperAsync(CoreWebView2 core)
        {
            try
            {
                if (!InternalPageSecurity.IsWebStorePage(core.Source)) return;
                await core.ExecuteScriptAsync(ExtensionService.GetWebStoreHelperScript());
            }
            catch (Exception ex)
            {
                // Tab inzwischen geschlossen oder Prozess beendet
                Log.Warn("Web-Store-Hilfsskript konnte nicht eingesetzt werden", ex);
            }
        }

        private async Task ShowPinnedExtensionsWhenReadyAsync(Task extensionSetup)
        {
            try
            {
                await extensionSetup;
            }
            catch (Exception ex)
            {
                Log.Warn("Erweiterungen konnten nicht vorbereitet werden", ex);
            }
            UpdatePinnedExtensionsToolbar();
            StartExtensionUpdateChecks();
        }

        /// <summary>Eigene Fehlerseite statt Chromiums Standardseite (Services/NetErrorPageService.cs).</summary>
        private async Task ShowNetErrorPageAsync(BrowserTab tab, WebView2 webView, CoreWebView2WebErrorStatus status)
        {
            var core = webView.CoreWebView2;
            if (core == null) return;

            string url = core.Source;
            var kind = NetErrorPageService.Classify(status);

            // Chromium lädt seine Fehlerseite kurz darauf selbst neu und meldet dann "ConnectionAborted":
            // die ursprüngliche Fehlerart (z.B. Adresse nicht gefunden) behalten
            if (status == CoreWebView2WebErrorStatus.ConnectionAborted && tab.LastNetError is { } last && last.Url == url)
            {
                kind = last.Kind;
                status = last.Status;
            }
            if (kind == null) return;
            tab.LastNetError = (url, kind.Value, status);

            try
            {
                await core.ExecuteScriptAsync(NetErrorPageService.BuildInjectionScript(url, kind.Value, status));
            }
            catch (Exception ex)
            {
                // Tab inzwischen geschlossen oder weiter navigiert
                Log.Warn($"Fehlerseite für {SiteForLog(url)} konnte nicht angezeigt werden", ex);
            }
        }

        /// <summary>Tab-Titel einer internen Seite in der Sprache von Echo, sonst null.</summary>
        private string? InternalPageTitle(string url) => InternalPages.GetPageName(url) switch
        {
            InternalPages.Start or InternalPages.NewTab => Tr.Get(_isIncognito ? "Tab_NewTabIncognito" : "Tab_NewTab"),
            InternalPages.Settings => Tr.Get("Tab_Settings"),
            InternalPages.Extensions => Tr.Get("Ext_Title"),
            _ => null
        };

        /// <summary>Erste Navigation: Startseite, Einstellungen oder die angeforderte URL.</summary>
        private void NavigateInitially(BrowserTab tab, WebView2 webView, string initialUrl)
        {
            if (initialUrl == StartPageService.StartPageUrl || initialUrl == BlankUrl)
            {
                initialUrl = StartPageService.StartPageUrl;
            }
            tab.Title = InternalPageTitle(initialUrl) ?? tab.Title;

            if (webView.CoreWebView2 is not { } core) return;
            if (!NavigateTab(tab, core, initialUrl))
            {
                // Ungültige Adresse (z.B. aus einer alten Sitzung) – lieber die Startseite als ein leerer Tab
                NavigateTab(tab, core, StartPageService.StartPageUrl);
            }
        }

        public void SelectTab(BrowserTab tab)
        {
            if (tab == null) return;

            ExpandGroupOf(tab);

            // Der bisherige Tab ist ab jetzt inaktiv – ab hier läuft seine Zeit bis zum Tab-Schlaf
            if (ActiveTab != null && ActiveTab != tab) ActiveTab.LastActiveAt = DateTime.Now;
            tab.LastActiveAt = DateTime.Now;

            foreach (var t in Tabs)
            {
                bool isActive = (t == tab);
                t.IsActive = isActive;
                if (t.WebView != null)
                {
                    t.WebView.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
                }
            }

            WakeTab(tab);
            ActiveTab = tab;
            ApplySplitLayout();
        }

        /// <param name="returnToOpener">Die Seite hat sich selbst geschlossen (Anmeldung fertig): zurück zu der, die sie geöffnet hat.</param>
        public void CloseTab(BrowserTab tab, bool rememberForReopen = true, bool returnToOpener = false)
        {
            if (tab == null) return;

            int index = Tabs.IndexOf(tab);
            if (index < 0) return;

            // Wie in Chrome/Edge: Mit dem letzten Tab schließt sich das Fenster (Sitzung wie beim Schließen per X).
            // Verzögert, weil der Aufruf auch aus einem WebView2-Ereignis des Tabs kommen kann (window.close()).
            if (Tabs.Count == 1)
            {
                Dispatcher.BeginInvoke(Close);
                return;
            }

            // In der geteilten Ansicht bleibt die andere Hälfte stehen
            BrowserTab? next = tab == _splitLeft ? _splitRight : tab == _splitRight ? _splitLeft : null;
            if (next == null && returnToOpener && tab.Opener?.TryGetTarget(out var opener) == true && Tabs.Contains(opener)) next = opener;
            OnTabClosingForSplit(tab);

            // Für Strg+Umschalt+T merken
            if (rememberForReopen)
            {
                _closedTabs.Push(tab.Url, tab.Title, index);
            }

            if (tab.ActiveDownloads > 0 && tab.WebView != null)
            {
                // Laufende Downloads hängen an der WebView: unsichtbar weiterleben lassen, bis sie fertig sind
                tab.WebView.Visibility = Visibility.Collapsed;
                _tabsKeptForDownloads.Add(tab);
                StopPageKeptForDownload(tab);
            }
            else
            {
                if (tab.WebView != null)
                {
                    WebViewContainer.Children.Remove(tab.WebView);
                }
                tab.Dispose();
            }
            Tabs.Remove(tab);

            // If we closed the active tab, select an adjacent one (der letzte Tab schließt oben das Fenster)
            if (ActiveTab == tab)
            {
                SelectTab(next ?? Tabs[Math.Clamp(index, 0, Tabs.Count - 1)]);
            }
        }

        private void OnActiveTabChanged(BrowserTab? previous = null)
        {
            if (ActiveTab == null) return;

            // Video-Vollbild gehört zum bisherigen Tab: nach Tabwechsel oder Schließen nicht im Vollbild hängen bleiben.
            // Das Video selbst im bisherigen Tab beenden – sonst steckt es beim Zurückwechseln noch im Vollbild.
            if (_isFullscreen && _fullscreenFromPage && ActiveTab.WebView?.CoreWebView2?.ContainsFullScreenElement != true)
            {
                if (previous?.WebView?.CoreWebView2 is { ContainsFullScreenElement: true } previousCore)
                {
                    _ = previousCore.ExecuteScriptAsync("document.fullscreenElement && document.exitFullscreen()");
                }
                SetFullscreen(false, fromPage: true);
            }

            // Getippter, nicht abgeschickter Text gehört zum vorherigen Tab – nicht in den neuen übernehmen
            CloseOmniboxPopup();
            FinishAddressEditing();
            ShowAddress(ActiveTab);
            UpdateNavigationControls();
            CheckBookmarkStatus();
            UpdateShieldBadge();
            UpdateShieldUi();
            UpdatePopupBlockedIndicator();
            UpdateZoomIndicator();
            CloseFindBar();
            HideUnresponsiveNotice();
            UpdateTabStartFailure();
            OnActiveTabChangedForPermissions();

            // Bei vielen Tabs zum aktiven Tab scrollen
            FindVisualChild<EchoBrowser.Views.Controls.TabStripPanel>(itemsTabs)?.InvalidateArrange();
            UpdateVerticalTabsForActiveTab();
            MoveFocusToActiveTab();
            ReportTabsToExtensions();
        }

        /// <summary>Tab-Breiten halten, solange die Maus in der Leiste bleibt (Views/Controls/TabStripPanel.cs).</summary>
        private void FreezeTabStripWidths() =>
            FindVisualChild<EchoBrowser.Views.Controls.TabStripPanel>(itemsTabs)?.FreezeTabWidth();

        private void BtnNewTab_Click(object sender, RoutedEventArgs e)
        {
            AddNewTab(StartPageService.StartPageUrl);
        }

        private void BtnCloseTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is BrowserTab tab)
            {
                FreezeTabStripWidths();
                RequestCloseTab(tab);
            }
        }

        #endregion
    }
}
