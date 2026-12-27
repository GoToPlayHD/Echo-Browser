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
    /// <summary>Navigation und Omnibox (Adressleiste, Zurück/Vor/Neu laden/Home).</summary>
    public partial class MainWindow
    {
        #region Navigation & Omnibox

        /// <summary>
        /// Einzige Quelle für den Zustand von Zurück/Vor/Neu laden (MainWindow hat kein INotifyPropertyChanged –
        /// eine XAML-Bindung an ActiveTab würde einen Tabwechsel nicht bemerken).
        /// </summary>
        private void UpdateNavigationControls()
        {
            if (ActiveTab == null) return;

            // Verworfener/schlafender Tab: Zustand aus der WebView lesen, sobald es eine gibt
            if (ActiveTab.WebView is { CoreWebView2: not null } webView)
            {
                ActiveTab.CanGoBack = webView.CanGoBack;
                ActiveTab.CanGoForward = webView.CanGoForward;
            }
            btnBack.IsEnabled = ActiveTab.CanGoBack;
            btnForward.IsEnabled = ActiveTab.CanGoForward;

            if (ActiveTab.IsLoading)
            {
                pathReload.Visibility = Visibility.Collapsed;
                pathStop.Visibility = Visibility.Visible;
                btnReload.ToolTip = Tr.Get("Nav_StopLoading");
                progressLoading.Visibility = Visibility.Visible;
                progressLoading.IsIndeterminate = true;
            }
            else
            {
                pathReload.Visibility = Visibility.Visible;
                pathStop.Visibility = Visibility.Collapsed;
                btnReload.ToolTip = Tr.Get("Nav_Reload");
                // Unsichtbar, behält aber seine Höhe; Animation anhalten, solange nichts lädt
                progressLoading.Visibility = Visibility.Hidden;
                progressLoading.IsIndeterminate = false;
            }
        }

        public static bool IsStartPage(string? url) => AddressInput.IsStartPage(url);

        /// <summary>
        /// Verbindung wieder da: Tabs mit Offline-/DNS-Fehlerseite automatisch neu laden (wie Chrome).
        /// NetworkChange ist ein statisches Ereignis – beim Schließen des Fensters abmelden, sonst bleibt es im Speicher.
        /// </summary>
        private void InitializeNetworkRecovery()
        {
            System.Net.NetworkInformation.NetworkAvailabilityChangedEventHandler handler = (s, e) =>
            {
                if (!e.IsAvailable) return;
                // Ereignis kommt auf einem Thread-Pool-Thread; kurz warten, bis DNS/DHCP wirklich bereit sind
                Dispatcher.BeginInvoke(async () =>
                {
                    await Task.Delay(1500);
                    RetryFailedTabsAfterReconnect();
                });
            };
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += handler;
            Closed += (s, e) => System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= handler;
        }

        private void RetryFailedTabsAfterReconnect()
        {
            foreach (var tab in Tabs.ToList())
            {
                if (!tab.LoadFailed || tab.LastNetError is not { } error) continue;
                if (error.Kind is not (NetErrorPageService.ErrorKind.Offline or NetErrorPageService.ErrorKind.Dns)) continue;
                if (tab.WebView?.CoreWebView2 is not { } core) continue;
                try
                {
                    // Steht inzwischen etwas anderes im Tab (z.B. ein Formular nach »Stopp«)? Dann nicht wegnavigieren
                    if (core.Source != error.Url) continue;
                    NavigateTab(tab, core, error.Url);
                }
                catch (Exception ex)
                {
                    Log.Warn($"Automatisches Neuladen von {SiteForLog(error.Url)} fehlgeschlagen", ex);
                }
            }
        }

        /// <summary>Eingabe aus Adressleiste oder Startseite: Adresse öffnen oder mit der gewählten Suchmaschine suchen.</summary>
        private void NavigateToInput(string input, BrowserTab? tab = null)
        {
            tab ??= ActiveTab;
            if (string.IsNullOrWhiteSpace(input) || tab == null) return;

            // Bedeutung der Eingabe: Services/AddressInput.cs
            var target = AddressInput.Resolve(input);

            switch (target.Kind)
            {
                case AddressTargetKind.StartPage:
                    tab.Title = Tr.Get(_isIncognito ? "Tab_NewTabIncognito" : "Tab_NewTab");
                    break;
                case AddressTargetKind.Settings:
                    tab.Title = Tr.Get("Tab_Settings");
                    break;
            }

            if (tab.StartFailed)
            {
                tab.Url = target.Url;
                RetryTabStart(tab);
                return;
            }

            var core = tab.WebView?.CoreWebView2;
            if (core == null)
            {
                // WebView startet noch (oder der Tab ist verworfen): Ziel merken statt die Eingabe zu verlieren.
                // AttachWebViewEvents navigiert nach der Initialisierung dorthin, ein verworfener Tab lädt es beim Aktivieren.
                if (tab.IsDiscarded)
                {
                    tab.Url = target.Url;
                }
                else
                {
                    tab.PendingNavigationUrl = target.Url;
                    tab.Url = target.Url;
                }
                ShowAddress(tab);
                return;
            }

            NavigateTab(tab, core, target.Url);
        }

        /// <summary>
        /// Einziger Weg, auf dem Echo selbst einen Tab zu einer Adresse schickt. Merkt sich das Ziel, damit
        /// NavigationStarting eigene Navigationen von denen der Seite unterscheiden kann: Nur eigene dürfen interne
        /// Seiten öffnen und ihr Ziel schon vor dem Laden in der Adressleiste zeigen.
        /// </summary>
        /// <returns>false, wenn WebView2 die Adresse ablehnt.</returns>
        private bool NavigateTab(BrowserTab tab, CoreWebView2 core, string url)
        {
            tab.ExpectedNavigationUrl = url;
            try
            {
                core.Navigate(url);
                return true;
            }
            catch (Exception ex)
            {
                tab.ExpectedNavigationUrl = null;
                Log.Warn($"Navigation zu {SiteForLog(url)} fehlgeschlagen", ex);
                return false;
            }
        }

        // Enter, Esc und Pfeiltasten der Adressleiste: TxtUrl_PreviewKeyDown in MainWindow.Omnibox.cs

        private void TxtUrl_GotFocus(object sender, RoutedEventArgs e)
        {
            _typedAddressText = txtUrl.Text;
            UpdateAddressDisplay();
            txtUrl.SelectAll();
        }

        /// <summary>Erster Klick in die Adressleiste markiert alles (wie in Chrome), weitere Klicks setzen den Cursor.</summary>
        private void TxtUrl_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!txtUrl.IsKeyboardFocusWithin)
            {
                txtUrl.Focus();
                e.Handled = true;
            }
        }

        private void TxtUrl_LostFocus(object sender, RoutedEventArgs e)
        {
            CloseOmniboxPopup();
            if (ActiveTab != null && string.IsNullOrWhiteSpace(txtUrl.Text))
            {
                _isEditingAddress = false;
                ShowAddress(ActiveTab);
            }
            UpdateAddressDisplay();
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveTab?.WebView != null && ActiveTab.WebView.CanGoBack)
            {
                // Das Ziel zeigt die Adressleiste erst, wenn die Seite da ist: Zurück kann auch innerhalb der Seite bleiben
                ActiveTab.WebView.GoBack();
            }
        }

        private void BtnForward_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveTab?.WebView != null && ActiveTab.WebView.CanGoForward)
            {
                ActiveTab.WebView.GoForward();
            }
        }

        private void BtnReload_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveTab is not { } tab) return;
            if (tab.IsLoading) tab.WebView?.CoreWebView2?.Stop();
            else ReloadTab(tab);
        }

        /// <summary>»Neu laden« in jedem Zustand: auch auf der Absturzseite und wenn die WebView gar nicht erst startete.</summary>
        private void ReloadTab(BrowserTab tab)
        {
            if (tab.StartFailed)
            {
                RetryTabStart(tab);
            }
            else if (tab.WebView?.CoreWebView2 is { } core) // sonst startet sie noch – oder der Tab lädt beim Aktivieren ohnehin neu
            {
                // Auf der Absturzseite: die ursprüngliche Seite erneut öffnen
                if (InternalPages.Is(core.Source, InternalPages.Crashed)) NavigateToInput(tab.Url, tab);
                else core.Reload();
            }
        }

        private void BtnHome_Click(object sender, RoutedEventArgs e)
        {
            NavigateToInput(StartPageService.StartPageUrl);
        }

        #endregion
    }
}
