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
using EchoBrowser.Views.Popups;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace EchoBrowser
{
    /// <summary>Echo Shield: Werbe-/Tracker-Blocker, Badge und Site-Info-Popup.</summary>
    public partial class MainWindow
    {
        #region Site-Info & Brave Shield Popup

        private void BtnShield_Click(object sender, RoutedEventArgs e)
        {
            if (ClosedByThisClick(popupShield)) return;
            popupShield.IsOpen = true;
            UpdateShieldUi();
        }

        private void UpdateShieldBadge()
        {
            if (ActiveTab == null)
            {
                borderShieldBadge.Visibility = Visibility.Collapsed;
                return;
            }

            bool shieldActive = AppSettingsService.Instance.Settings.IsAdBlockerEnabled && ActiveTab.TrackingProtectionEnabled;
            int count = ActiveTab.BlockedTrackersCount;

            if (shieldActive && count > 0)
            {
                txtShieldBadgeCount.Text = count > 999 ? "999+" : count.ToString();
                borderShieldBadge.Visibility = Visibility.Visible;
            }
            else
            {
                borderShieldBadge.Visibility = Visibility.Collapsed;
            }

            pathShieldIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, shieldActive ? "ShieldActiveBrush" : "TextMutedBrush");
        }

        private void InitializeShieldPanel()
        {
            shieldPanel.OptionsChanged += OnShieldOptionsChanged;
            shieldPanel.ClearSiteDataRequested += async () => await ClearActiveSiteDataAsync();
        }

        /// <summary>
        /// Zertifikatsfehler merken. Die Warnseite zeigt weiter Chromium (Action bleibt Default); geht der Nutzer
        /// trotzdem weiter, zeigen Adressleiste und Shield für diesen Host bis Sitzungsende »Nicht sicher«.
        /// </summary>
        private void AttachCertificateErrorEvents(BrowserTab tab, CoreWebView2 core)
        {
            Bind(tab, h => core.ServerCertificateErrorDetected += h, h => core.ServerCertificateErrorDetected -= h,
                new EventHandler<CoreWebView2ServerCertificateErrorDetectedEventArgs>((s, args) =>
            {
                if (!CertificateErrorTracker.ForProfile(_isIncognito).Record(args.RequestUri, args.ErrorStatus)) return;
                if (!_isIncognito && Uri.TryCreate(args.RequestUri, UriKind.Absolute, out var uri))
                {
                    Log.Info($"Zertifikatsfehler {args.ErrorStatus} für {uri.Host}");
                }

                // Andere Tabs desselben Profils können schon auf diesem Host sein
                foreach (var window in Application.Current.Windows.OfType<MainWindow>().Where(w => w._isIncognito == _isIncognito))
                {
                    window.RefreshSecurityState();
                }
            }));
        }

        private void RefreshSecurityState()
        {
            foreach (var tab in Tabs)
            {
                tab.UpdateSecurityStatus();
            }
            if (ActiveTab != null)
            {
                UpdateSecurityChip(ActiveTab);
                UpdateShieldUi();
            }
        }

        private void UpdateShieldUi()
        {
            if (ActiveTab == null) return;

            string url = ActiveTab.Url;
            string host = IsStartPage(url) ? Tr.Get("Shield_StartPageHost")
                : NavigationPolicy.IsWebUrl(url) && UrlHelper.HostOf(url) is { } siteHost ? siteHost
                : Tr.Get("Security_LocalPage");

            shieldPanel.ShowState(new ShieldViewState(
                Host: host,
                Connection: ConnectionKindOf(ActiveTab),
                GlobalOn: AppSettingsService.Instance.Settings.IsAdBlockerEnabled,
                SiteOn: ActiveTab.TrackingProtectionEnabled,
                JavaScriptOn: ActiveTab.JavaScriptEnabled,
                PopupsBlocked: ActiveTab.PopupsBlocked,
                BlockedCount: ActiveTab.BlockedTrackersCount,
                CertificateError: ActiveTab.CertificateError));

            if (popupShield.IsOpen)
            {
                _ = LoadSitePermissionsAsync();
            }
            UpdateShieldBadge();
        }

        /// <summary>Was das Shield-Panel über die Verbindung sagt – nur https ohne Zertifikatsfehler ist »verschlüsselt«.</summary>
        private static ConnectionKind ConnectionKindOf(BrowserTab tab)
        {
            if (tab.IsSecure) return ConnectionKind.Encrypted;
            if (InternalPages.IsInternalUrl(tab.Url)) return ConnectionKind.Internal;
            return NavigationPolicy.IsWebUrl(tab.Url) ? ConnectionKind.NotEncrypted : ConnectionKind.NoWebsite;
        }

        /// <summary>
        /// Anfragearten, die Werbung und Tracker tatsächlich nutzen. Jede gefilterte Anfrage läuft über den UI-Thread –
        /// Stylesheets, Schriften, Manifeste und Untertitel bleiben deshalb außen vor (Werbenetze laden darüber nichts,
        /// was Shield blocken müsste). Document = eingebettete Frames; die Hauptseite selbst wird nie blockiert.
        /// </summary>
        private static readonly CoreWebView2WebResourceContext[] AdBlockContexts =
        {
            CoreWebView2WebResourceContext.Document,
            CoreWebView2WebResourceContext.Script,
            CoreWebView2WebResourceContext.Image,
            CoreWebView2WebResourceContext.Media,
            CoreWebView2WebResourceContext.XmlHttpRequest,
            CoreWebView2WebResourceContext.Fetch,
            CoreWebView2WebResourceContext.Ping,
            CoreWebView2WebResourceContext.EventSource,
            CoreWebView2WebResourceContext.Websocket,
            CoreWebView2WebResourceContext.Other
        };

        /// <summary>
        /// Bringt Cosmetic-Script und Netzwerkfilter eines Tabs in Einklang mit dem Shield-Status
        /// (global aktiv UND für die aktuelle Website nicht deaktiviert).
        /// </summary>
        /// <param name="upcomingUrl">
        /// Ziel einer gerade gestarteten Navigation. Der Netzwerkfilter bleibt an, solange die alte oder die neue Seite ihn
        /// braucht; das Cosmetic-Script richtet sich nach der neuen (es wirkt erst im nächsten Dokument).
        /// </param>
        private async Task SyncShieldStateAsync(BrowserTab tab, string? upcomingUrl = null)
        {
            var core = tab.WebView?.CoreWebView2;
            if (core == null) return;

            bool globalOn = AppSettingsService.Instance.Settings.IsAdBlockerEnabled;
            bool activeNow = globalOn && tab.TrackingProtectionEnabled;
            bool activeNext = upcomingUrl == null
                ? activeNow
                : globalOn && !SiteExceptions.ForProfile(_isIncognito).IsShieldOff(upcomingUrl);
            bool shouldBeActive = activeNow || activeNext;

            // Netzwerkfilter nur registrieren, wenn wirklich geblockt werden soll
            try
            {
                if (shouldBeActive && !tab.IsAdBlockFilterRegistered)
                {
                    foreach (var context in AdBlockContexts) core.AddWebResourceRequestedFilter("*", context);
                    tab.IsAdBlockFilterRegistered = true;
                }
                else if (!shouldBeActive && tab.IsAdBlockFilterRegistered)
                {
                    foreach (var context in AdBlockContexts) core.RemoveWebResourceRequestedFilter("*", context);
                    tab.IsAdBlockFilterRegistered = false;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Shield-Netzwerkfilter konnte nicht aktualisiert werden", ex);
            }

            // Cosmetic element-hiding script
            try
            {
                if (activeNext && tab.CosmeticScriptId == null)
                {
                    string id = await core.AddScriptToExecuteOnDocumentCreatedAsync(AdBlockerService.Instance.GetCosmeticScript());
                    // Zwei Navigationen kurz hintereinander: nicht doppelt registrieren
                    if (tab.CosmeticScriptId == null && tab.WebView?.CoreWebView2 == core) tab.CosmeticScriptId = id;
                    else core.RemoveScriptToExecuteOnDocumentCreated(id);
                }
                else if (!activeNext && tab.CosmeticScriptId != null)
                {
                    core.RemoveScriptToExecuteOnDocumentCreated(tab.CosmeticScriptId);
                    tab.CosmeticScriptId = null;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Shield-Cosmetic-Script konnte nicht aktualisiert werden", ex);
            }
        }

        private async Task SyncShieldStateForAllTabsAsync()
        {
            foreach (var t in Tabs.ToList())
            {
                await SyncShieldStateAsync(t);
            }
        }

        /// <summary>
        /// Fasst Badge-Updates zusammen: bei vielen geblockten Requests wird die UI
        /// einmal pro Dispatcher-Durchlauf statt einmal pro Request aktualisiert.
        /// </summary>
        private void ScheduleShieldBadgeUpdate()
        {
            if (_shieldBadgeUpdatePending) return;
            _shieldBadgeUpdatePending = true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                _shieldBadgeUpdatePending = false;
                UpdateShieldBadge();
                if (popupShield.IsOpen)
                {
                    UpdateShieldUi();
                }
            }));
        }

        private async void OnShieldOptionsChanged(ShieldOptions options)
        {
            // Der Nutzer kann während der Skriptaufrufe den Tab wechseln: Alles hier gilt dem Tab, den er umgestellt hat
            if (ActiveTab is not { } tab) return;

            if (AppSettingsService.Instance.Settings.IsAdBlockerEnabled != options.GlobalOn)
            {
                AppSettingsService.Instance.Settings.IsAdBlockerEnabled = options.GlobalOn;
                AppSettingsService.Instance.Changed(nameof(AppSettings.IsAdBlockerEnabled)); // alle Tabs in allen Fenstern
            }

            // Ausnahmen pro Website merken: Shield aus bzw. Popups erlaubt (Inkognito: nur für diese Sitzung).
            // Nur, wenn deren Schalter selbst umgelegt wurde – nicht bei jedem anderen Schalter.
            string pageUrl = CommittedUrl(tab);
            var exceptions = SiteExceptions.ForProfile(_isIncognito);
            bool isSiteChanged = tab.TrackingProtectionEnabled != options.SiteOn;
            bool arePopupsChanged = tab.PopupsBlocked != options.PopupsBlocked;
            if (isSiteChanged) exceptions.SetShieldOff(pageUrl, !options.SiteOn);
            if (arePopupsChanged) exceptions.SetPopupsAllowed(pageUrl, !options.PopupsBlocked);
            if (isSiteChanged || arePopupsChanged) ApplySiteExceptionsToOtherTabs(tab, pageUrl);

            tab.TrackingProtectionEnabled = options.SiteOn;
            tab.PopupsBlocked = options.PopupsBlocked;
            tab.JavaScriptEnabled = options.JavaScriptOn;
            tab.ApplyScriptSetting();
            UpdateShieldUi();
            UpdateShieldBadge();

            await SyncShieldStateAsync(tab);

            if (tab.WebView?.CoreWebView2 is not { } core) return;
            try
            {
                await core.ExecuteScriptAsync(options.GlobalOn && options.SiteOn
                    ? "window.__echoShieldDisabled = false;"
                    : "window.__echoShieldDisabled = true; const s = document.getElementById('echo-shield-cosmetic'); if (s) s.remove();");
            }
            catch (Exception ex) { Log.Warn("Shield-Zustand der Seite konnte nicht geändert werden", ex); }

            // Webseite neu laden, damit Skripte und Inhalte zum neuen Zustand passen. Der Tab kann inzwischen geschlossen sein.
            if (tab.WebView?.CoreWebView2 == core && NavigationPolicy.IsWebUrl(core.Source)) core.Reload();
        }

        /// <summary>
        /// Die Ausnahme gilt der Website, nicht dem Tab: Andere Tabs mit ihr übernehmen sie sofort. Sonst zeigte das
        /// Shield-Panel dort den alten Stand.
        /// </summary>
        private void ApplySiteExceptionsToOtherTabs(BrowserTab changed, string pageUrl)
        {
            if (UrlHelper.HostOf(pageUrl) is not { } host) return;
            foreach (var window in Application.Current.Windows.OfType<MainWindow>().Where(w => w._isIncognito == _isIncognito))
            {
                foreach (var tab in window.Tabs)
                {
                    string url = CommittedUrl(tab);
                    if (tab == changed || !string.Equals(UrlHelper.HostOf(url), host, StringComparison.OrdinalIgnoreCase)) continue;
                    window.ApplySiteExceptions(tab, url);
                    // Lädt er gerade eine andere Website, behält er den Filter für sie
                    _ = window.SyncShieldStateAsync(tab, tab.IsLoading ? tab.MainFrameNavigationUri : null);
                }
                if (window != this) window.UpdateShieldUi();
            }
        }

        /// <summary>
        /// Cookies und gespeicherte Daten (LocalStorage, IndexedDB, Cache, Service Worker …) nur der aktuellen
        /// Website löschen. Früher wurden hier die Cookies ALLER Websites gelöscht.
        /// </summary>
        private async Task ClearActiveSiteDataAsync()
        {
            var tab = ActiveTab;
            var core = tab?.WebView?.CoreWebView2;
            if (tab == null || core == null) return;

            popupShield.IsOpen = false;

            if (!Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                ThemedDialogWindow.ShowMessage(this, "Echo Shield", Tr.Get("Shield_NoSiteData"));
                return;
            }

            try
            {
                string origin = uri.GetLeftPart(UriPartial.Authority);

                foreach (var cookie in await core.CookieManager.GetCookiesAsync(origin))
                {
                    core.CookieManager.DeleteCookie(cookie);
                }

                await core.CallDevToolsProtocolMethodAsync(
                    "Storage.clearDataForOrigin",
                    JsonSerializer.Serialize(new { origin, storageTypes = "all" }));

                ThemedDialogWindow.ShowMessage(this, "Echo Shield", Tr.Format("Shield_SiteDataClearedFor", uri.Host));
            }
            catch (Exception ex)
            {
                ThemedDialogWindow.ShowMessage(this, "Echo Shield", Tr.Format("Shield_SiteDataClearFailed", ex.Message), MessageBoxImage.Warning);
            }
        }

        #endregion
    }
}
