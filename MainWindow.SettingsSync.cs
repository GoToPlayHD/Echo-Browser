using System;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using EchoBrowser.Models;
using EchoBrowser.Services;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser
{
    /// <summary>
    /// Einstellungen gelten für alle Fenster: Die Einstellungsseite, das Menü oder die Symbolleiste ändern nur den
    /// Wert (AppSettingsService.Changed) – jedes Fenster wendet ihn hier auf sich an.
    /// </summary>
    public partial class MainWindow
    {
        private void AttachSettingsSync()
        {
            AppSettingsService.Instance.SettingChanged += OnSettingChanged;
            AppSettingsService.Instance.SettingsChanged += OnSettingsSaved;
            Closed += (s, e) =>
            {
                AppSettingsService.Instance.SettingChanged -= OnSettingChanged;
                AppSettingsService.Instance.SettingsChanged -= OnSettingsSaved;
            };
        }

        private bool _isSettingsPageUpdateQueued;

        /// <summary>
        /// Geändert im Menü, in der Farbauswahl oder auf einer anderen Seite: Offene Einstellungs- und Startseiten zeigen den
        /// neuen Stand. Startseiten speichern ihre ganze Kachel-Liste – eine veraltete überschriebe neuere Kacheln.
        /// Zusammengefasst, weil Schieberegler sehr oft speichern.
        /// </summary>
        private void OnSettingsSaved()
        {
            if (_isSettingsPageUpdateQueued) return;
            _isSettingsPageUpdateQueued = true;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
            {
                _isSettingsPageUpdateQueued = false;
                var settings = AppSettingsService.Instance.Settings;
                foreach (var tab in Tabs.ToList())
                {
                    if (tab.WebView?.CoreWebView2 is not { IsSuspended: false } core) continue;
                    string? script = InternalPages.Is(core.Source, InternalPages.Settings) ? SettingsPageUpdate(settings)
                        : IsStartPage(core.Source) ? StartPageUpdate(settings)
                        : null;
                    if (script == null) continue;
                    try
                    {
                        await core.ExecuteScriptAsync(script);
                    }
                    catch (Exception ex)
                    {
                        // Tab wird gerade geschlossen oder sein Prozess ist beendet
                        Log.Warn("Interne Seite konnte nicht aktualisiert werden", ex);
                    }
                }
            });
        }

        private static string SettingsPageUpdate(AppSettings settings) =>
            $"window.onSettingUpdatedFromHost && window.onSettingUpdatedFromHost({JsonSerializer.Serialize(settings)}, " +
            $"{JsonSerializer.Serialize(SettingsPageService.StartBackgroundStatus(settings))});";

        private string StartPageUpdate(AppSettings settings) =>
            $"window.onStartSettingsChanged && window.onStartSettingsChanged({JsonSerializer.Serialize(settings.StartpageShortcuts)}, " +
            $"{JsonSerializer.Serialize(settings.SearchEngine)}, {StartPageOptions.ToPageJson(settings, _isIncognito)});";

        private void OnSettingChanged(string key)
        {
            var settings = AppSettingsService.Instance.Settings;
            switch (key)
            {
                case nameof(settings.IsBookmarksBarVisible):
                    ApplyBookmarksBarVisibility();
                    break;
                case nameof(settings.IsSidebarVisible):
                    ApplySidebarVisibility();
                    break;
                case nameof(settings.ShowHomeButton):
                    btnHome.Visibility = settings.ShowHomeButton ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case nameof(settings.ShowSidebarButton):
                case nameof(settings.ShowBackButton):
                case nameof(settings.ShowForwardButton):
                case nameof(settings.ShowReloadButton):
                case nameof(settings.ShowSearchEngineSelector):
                case nameof(settings.ShowSplitViewButton):
                case nameof(settings.ShowExtensionsButton):
                case nameof(settings.ShowDownloadsButton):
                    ApplyToolbarButtonVisibilities();
                    break;
                case nameof(settings.SearchEngine):
                    SyncSearchEngineComboBox();
                    break;
                case nameof(settings.DefaultZoomPercent):
                    ApplyDefaultZoom();
                    break;
                case nameof(settings.TrackingPreventionLevel):
                    ApplyTrackingPrevention(settings.TrackingPreventionLevel);
                    break;
                case nameof(settings.BlockPopups):
                    foreach (var tab in Tabs)
                    {
                        ApplySiteExceptions(tab, tab.Url);
                    }
                    break;
                case nameof(settings.EnableJavaScript):
                    // Gilt für Webseiten ab dem nächsten Laden; interne Seiten behalten JavaScript (NavigationStarting)
                    foreach (var tab in Tabs)
                    {
                        tab.JavaScriptEnabled = settings.EnableJavaScript;
                    }
                    break;
                case nameof(settings.IsAdBlockerEnabled):
                    _ = SyncShieldStateForAllTabsAsync();
                    UpdateShieldBadge();
                    if (popupShield.IsOpen) UpdateShieldUi();
                    break;
                case nameof(settings.AllowExtensionsInIncognito):
                    _ = RefreshExtensionManagersAsync(); // dort steht, ob der Schalter je Erweiterung etwas bewirkt
                    break;
                case nameof(settings.SendDoNotTrack):
                    _ = SyncPrivacySignalsForAllTabsAsync();
                    break;
                case nameof(settings.SavePasswords):
                case nameof(settings.AutofillForms):
                    // Profil-Einstellung: eine WebView des Fensters genügt (Inkognito hat ein eigenes Profil)
                    if (ActiveTab?.WebView?.CoreWebView2 is { } core) ApplyAutofillSettings(core);
                    break;
            }
        }

        private void ApplyBookmarksBarVisibility()
        {
            _isBookmarksBarVisible = AppSettingsService.Instance.Settings.IsBookmarksBarVisible;
            borderBookmarksBar.Visibility = _isBookmarksBarVisible && !_isFullscreen ? Visibility.Visible : Visibility.Collapsed;
            menuChkBookmarksBar.IsChecked = _isBookmarksBarVisible;
        }

        private void ApplySidebarVisibility()
        {
            bool visible = AppSettingsService.Instance.Settings.IsSidebarVisible;
            borderSidebar.Visibility = visible && !_isFullscreen ? Visibility.Visible : Visibility.Collapsed;
            menuChkSidebar.IsChecked = visible;
            FitExtensionPanelToWindow();
        }

        internal static CoreWebView2TrackingPreventionLevel ToTrackingPreventionLevel(string? level) =>
            (level ?? "balanced").ToLowerInvariant() switch
            {
                "strict" => CoreWebView2TrackingPreventionLevel.Strict,
                "none" => CoreWebView2TrackingPreventionLevel.None,
                _ => CoreWebView2TrackingPreventionLevel.Balanced
            };
    }
}
