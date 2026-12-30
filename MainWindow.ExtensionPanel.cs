using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using EchoBrowser.Services;
using EchoBrowser.Views;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser
{
    /// <summary>
    /// Erweiterung öffnen – als Popup unter ihrem Knopf oder angedockt in einer eigenen Spalte rechts neben der Seite.
    /// Angedockt bleibt sie beim Surfen offen, lässt sich in der Breite ziehen und folgt dem Fenster.
    /// </summary>
    public partial class MainWindow
    {
        private const double MinExtensionPanelWidth = 240, DefaultExtensionPanelWidth = 360, MaxAutoExtensionPanelWidth = 480;

        /// <summary>So viel bleibt der Webseite neben der angedockten Erweiterung mindestens.</summary>
        private const double MinPageWidth = 320;

        private ExtensionPopupWindow? _activeExtensionPopup;
        private ExtensionView? _dockedExtension;
        private string? _lastClosedExtensionPopupId;
        private DateTime _lastClosedExtensionPopupAt;

        /// <summary>In dieser Sitzung abgelehnt (»Jetzt nicht«): nicht bei jedem Klick erneut fragen.</summary>
        private static readonly HashSet<string> DeclinedSiteAccess = new(StringComparer.OrdinalIgnoreCase);

        private IEnumerable<ExtensionView> OpenExtensionViews =>
            new[] { _activeExtensionPopup?.View, _dockedExtension }.OfType<ExtensionView>().Where(v => !v.IsDisposed);

        private static bool IsDockedByDefault(string extensionId) =>
            AppSettingsService.Instance.Settings.KeepOpenExtensionPopupIds.Contains(extensionId, StringComparer.OrdinalIgnoreCase);

        internal static void SetDockedByDefault(string extensionId, bool isDocked)
        {
            var ids = AppSettingsService.Instance.Settings.KeepOpenExtensionPopupIds;
            ids.RemoveAll(x => x.Equals(extensionId, StringComparison.OrdinalIgnoreCase));
            if (isDocked) ids.Add(extensionId);
            AppSettingsService.Instance.Save();
        }

        private async void OpenExtensionPopup(CoreWebView2BrowserExtension ext, FrameworkElement anchor)
        {
            if (_webViewEnvironment == null) return;

            // Im InPrivate-Profil sperrt WebView2 Erweiterungen – das Popup liefe sonst im normalen Profil
            if (_isIncognito && !_incognitoWithExtensions)
            {
                ThemedDialogWindow.ShowMessage(this, ext.Name, Tr.Get("Ext_DisabledInIncognito"));
                return;
            }

            // Zweiter Klick auf denselben Knopf schließt wieder
            if (_dockedExtension?.Target.Id.Equals(ext.Id, StringComparison.OrdinalIgnoreCase) == true)
            {
                CloseDockedExtension();
                return;
            }
            if (_activeExtensionPopup != null)
            {
                bool isSame = _activeExtensionPopup.IsVisible && _activeExtensionPopup.View.Target.Id.Equals(ext.Id, StringComparison.OrdinalIgnoreCase);
                _activeExtensionPopup.Close();
                if (isSame) return;
            }
            // Klick auf den Knopf eines offenen Popups: Es hat sich beim Klick schon selbst geschlossen (Deactivated) – dann
            // nur schließen, nicht sofort wieder öffnen
            else if (string.Equals(_lastClosedExtensionPopupId, ext.Id, StringComparison.OrdinalIgnoreCase) &&
                     DateTime.UtcNow - _lastClosedExtensionPopupAt < TimeSpan.FromMilliseconds(400))
            {
                return;
            }

            try
            {
                if (!await AskForSiteAccessAsync(ext)) return;

                var service = ExtensionService.Instance;
                var view = new ExtensionView();
                view.Show(new ExtensionTarget(ext.Id, ext.Name, service.GetExtensionPopupPage(ext.Id, ext.Name), service.GetSidePanelPage(ext.Id, ext.Name),
                    service.GetDetails(ext.Id, ext.Name)?.OptionsPage, service.GetExtensionIconPath(ext.Id, ext.Name)));
                // Links und fremde Seiten gehören in einen Tab – dort gibt es Adressleiste, Shield und Download-Ablauf
                view.OpenInTabRequested += url => { LeavePopup(view); AddNewTab(url); };
                view.CreateTab = (url, activate, windowNumber) => CreateTabForExtensionAsync(view, url, activate, windowNumber);
                view.ManageRequested += () => { LeavePopup(view); OpenExtensionManager(ext.Id); };
                view.CaptureTab = (format, tabNumber) => CaptureTabForExtensionAsync(ext.Id, format, tabNumber);
                view.DockRequested += dock => { if (dock) DockExtension(view); else UndockExtension(view); };
                view.CloseRequested += () => CloseExtension(view);
                view.PageClosed += () => CloseExtensionSoon(view);
                view.WindowRequestedByBackground += OpenWindowForExtension;

                if (IsDockedByDefault(ext.Id)) ShowDockedExtension(view);
                else ShowExtensionPopup(view, anchor, isVisible: false); // sichtbar erst, wenn es wirklich ein Popup gibt

                var result = await view.LoadAsync(_webViewEnvironment,
                    BrowserEnvironment.CreateControllerOptions(_webViewEnvironment, _isIncognito, _incognitoWithExtensions), DescribeTabsAsync);

                async System.Threading.Tasks.Task<string> DescribeTabsAsync()
                {
                    string state = await DescribeTabsForExtensionsAsync();
                    ReportTabsToExtensions(); // andere offene Erweiterungen hielten dieses Popup sonst für einen Tab
                    return state;
                }

                // Während des Ladens geschlossen (Klick daneben): nichts mehr tun
                if (view.IsDisposed) return;
                FinishOpening(ext, view, result);
            }
            catch (Exception ex)
            {
                Log.Error("Erweiterung konnte nicht geöffnet werden", ex);
            }
        }

        private void FinishOpening(CoreWebView2BrowserExtension ext, ExtensionView view, ExtensionView.ActionResult result)
        {
            if (view.IsPageClosed) return; // hat sich beim Laden gleich wieder geschlossen (»Bitte erst anmelden«)
            switch (result)
            {
                case ExtensionView.ActionResult.PopupShown:
                    if (_activeExtensionPopup?.View == view)
                    {
                        _activeExtensionPopup.Opacity = 1;
                        // Wie Chrome: Der Fokus steht in der Seite, z.B. im Suchfeld eines Passwort-Managers
                        if (_activeExtensionPopup.IsActive) view.WebView.Focus();
                    }
                    else
                    {
                        view.WebView.Focus();
                    }
                    return;

                case ExtensionView.ActionResult.SidePanelShown:
                    // Für die Seitenleiste gemacht – also dorthin, ohne es als Wunsch des Nutzers zu speichern
                    if (_dockedExtension != view) MoveToPanel(view);
                    view.WebView.Focus();
                    return;

                case ExtensionView.ActionResult.ClickDispatched:
                    // Sie hat den Klick bekommen. Öffnet sie daraufhin einen Tab, bittet sie Echo über diese Ansicht darum
                    CloseExtensionSoon(view);
                    return;
            }

            // Es gibt nichts zu tun
            CloseExtension(view);
            if (!string.IsNullOrWhiteSpace(view.Target.OptionsPage)) AddNewTab($"chrome-extension://{ext.Id}/{view.Target.OptionsPage}");
            else ThemedDialogWindow.ShowMessage(this, ext.Name, Tr.Format("Ext_NoPopupDefined", ext.Name));
        }

        /// <summary>
        /// Möchte die Erweiterung die geöffnete Seite lesen, darf es aber noch nicht: einmal fragen. In Chrome genügt der
        /// Klick auf ihr Symbol, WebView2 kennt diesen Weg nicht (siehe <see cref="ExtensionAccess"/>). Gibt false zurück,
        /// wenn der Nutzer die Frage ohne Antwort geschlossen hat.
        /// </summary>
        private async System.Threading.Tasks.Task<bool> AskForSiteAccessAsync(CoreWebView2BrowserExtension ext)
        {
            // Im Inkognito-Fenster nicht: Die Antwort würde gespeichert
            string? url = ActiveTab == null ? null : CommittedUrl(ActiveTab);
            if (_isIncognito || !ExtensionService.Instance.NeedsSiteConsent(ext.Id, url)) return true;
            string? site = ExtensionAccess.NormalizeSite(url);
            if (site == null || DeclinedSiteAccess.Contains(ext.Id + " " + site)) return true;

            switch (ThemedDialogWindow.ShowSiteAccessPrompt(this, ext.Name, site))
            {
                case SiteAccessAnswer.ThisSite:
                    await ChangeSiteAccessAsync(ext.Id, ExtensionService.Instance.WithSite(ext.Id, site));
                    return true;
                case SiteAccessAnswer.AllSites:
                    await ChangeSiteAccessAsync(ext.Id, new Models.ExtensionSiteAccess { Mode = Models.ExtensionSiteAccess.All });
                    return true;
                case SiteAccessAnswer.NotNow:
                    DeclinedSiteAccess.Add(ext.Id + " " + site);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Bild der geöffneten Seite für eine Erweiterung, die genau diese Website lesen darf. In Chrome genügt der Klick auf ihr
        /// Symbol; Chromium erlaubt es hier sonst nur mit Zugriff auf alle Websites.
        /// </summary>
        /// <param name="tabNumber">Welcher Tab gemeint ist; nur der vordere eines Fensters lässt sich aufnehmen.</param>
        private async System.Threading.Tasks.Task<string?> CaptureTabForExtensionAsync(string extensionId, CoreWebView2CapturePreviewImageFormat format, int? tabNumber)
        {
            if (tabNumber == null) return null;
            var webView = ExtensionWindows().Select(w => w.ActiveTab?.WebView).FirstOrDefault(v => v != null && KnownExtensionWindowId(v) == tabNumber);
            if (webView?.CoreWebView2 is not { } core || !ExtensionService.Instance.MayCapture(extensionId, core.Source)) return null;
            using var image = new System.IO.MemoryStream();
            await core.CapturePreviewAsync(format, image);
            string type = format == CoreWebView2CapturePreviewImageFormat.Jpeg ? "jpeg" : "png";
            return $"data:image/{type};base64,{Convert.ToBase64String(image.GetBuffer(), 0, (int)image.Length)}";
        }

        #region Popup

        /// <summary>Gleich kommt eine andere Seite nach vorne: Das Popup läge darüber und behielte die Tastatur.</summary>
        private void LeavePopup(ExtensionView view)
        {
            if (_activeExtensionPopup?.View == view) _activeExtensionPopup.Close();
        }

        /// <summary>
        /// chrome.tabs.create() aus dem Popup. Öffnet es mehrere Tabs nacheinander, darf es sich nicht beim ersten schließen –
        /// und bei Hintergrund-Tabs gar nicht (wie Chrome).
        /// </summary>
        /// <param name="windowNumber">Fenster, in das der Tab gehört, wenn es nicht dieses ist: Der Hintergrund der Erweiterung
        /// meint das zuletzt benutzte, angedockt sein kann sie in einem anderen.</param>
        private async System.Threading.Tasks.Task<int?> CreateTabForExtensionAsync(ExtensionView view, string? url, bool activate, int? windowNumber)
        {
            var window = ExtensionWindows().FirstOrDefault(w => w._extensionWindowNumber == windowNumber) ?? this;
            var popup = activate && _activeExtensionPopup?.View == view ? _activeExtensionPopup : null;
            if (window.AddNewTab(url, activateTab: activate) is not { } tab) return null;
            popup?.CloseSoon();

            // Der Tab ist erst nach einem Augenblick bereit. Die Seite wartet darauf, bevor sie weitermacht
            for (int i = 0; i < 40 && !view.IsDisposed && window.Tabs.Contains(tab); i++)
            {
                if (await ExtensionWindowIdOf(tab.WebView) is { } id) return id;
                await System.Threading.Tasks.Task.Delay(50);
            }
            return null;
        }

        /// <summary>Wie <see cref="HandleNewWindowRequested"/>, für ein Fenster, das der Hintergrund einer Erweiterung öffnet.</summary>
        private void OpenWindowForExtension(CoreWebView2NewWindowRequestedEventArgs args)
        {
            if (InternalPages.IsInternalUrl(args.Uri)) return;
            string url = string.IsNullOrWhiteSpace(args.Uri) ? BlankUrl : args.Uri;
            AddNewTab(url, title: UrlHelper.ShortHost(url) ?? BlankUrl, openerRequest: args);
        }

        private void ShowExtensionPopup(ExtensionView view, FrameworkElement button, bool isVisible)
        {
            view.IsDocked = false;
            FrameworkElement Anchor() => PresentationSource.FromVisual(button) != null ? button : ExtensionAnchor(view.Target.Id);
            var popup = new ExtensionPopupWindow(view, Anchor) { Owner = this, Opacity = isVisible ? 1 : 0 };
            popup.Closed += (_, _) =>
            {
                if (_activeExtensionPopup != popup) return;
                _activeExtensionPopup = null;
                if (popup.IsLeaving) return; // längst nicht mehr zu sehen
                _lastClosedExtensionPopupId = view.Target.Id;
                _lastClosedExtensionPopupAt = DateTime.UtcNow;
            };
            _activeExtensionPopup = popup;
            bool hasSize = _sizeBeforeDocking.TryGetValue(view, out var size);
            if (isVisible && hasSize) popup.StartWith((Size)size!);
            else if (isVisible && view.IsSidePanel) popup.StartWith(new Size(view.WebView.ActualWidth, MaxHeightWithoutPopup));
            else popup.StartSmall();
            popup.Show();
            if (isVisible && !hasSize && !view.IsSidePanel) _ = view.FitToContentAsync(); // war nie ein Popup: Größe erst ermitteln
        }

        /// <summary>Knopf der angehefteten Erweiterung, sonst der allgemeine Erweiterungen-Knopf.</summary>
        private FrameworkElement ExtensionAnchor(string extensionId) =>
            pnlPinnedExtensions.Children.OfType<FrameworkElement>()
                .FirstOrDefault(b => b.Tag is CoreWebView2BrowserExtension e && e.Id.Equals(extensionId, StringComparison.OrdinalIgnoreCase)) ?? btnExtensions;

        #endregion

        #region Angedockt

        /// <summary>Als Popup kommt eine Erweiterung beim Lösen in ihrer alten Größe zurück, nicht so hoch wie die Spalte.</summary>
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ExtensionView, object> _sizeBeforeDocking = new();

        /// <summary>Höhe für eine Erweiterung, die noch nie ein Popup war (reine Seitenleiste).</summary>
        private const double MaxHeightWithoutPopup = 600;

        private void DockExtension(ExtensionView view)
        {
            SetDockedByDefault(view.Target.Id, true);
            _ = RefreshExtensionManagersAsync();
            MoveToPanel(view);
            view.WebView.Focus();
        }

        private void UndockExtension(ExtensionView view)
        {
            SetDockedByDefault(view.Target.Id, false);
            _ = RefreshExtensionManagersAsync();
            if (_dockedExtension != view) return;
            ReleaseDockedExtension();
            // Erst wenn das Umschalten zu Ende ist: Es setzt den Fokus ins Hauptfenster, und das Popup schlösse sich wieder
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                if (view.IsDisposed) return;
                ShowExtensionPopup(view, ExtensionAnchor(view.Target.Id), isVisible: true);
                _activeExtensionPopup?.Activate();
                view.WebView.Focus();
            });
        }

        /// <summary>Ansicht aus dem Popup in die Spalte holen. Die WebView zieht mit um, die Seite lädt nicht neu.</summary>
        private void MoveToPanel(ExtensionView view)
        {
            if (_activeExtensionPopup?.View == view)
            {
                var popup = _activeExtensionPopup;
                double width = view.ActualWidth;
                _sizeBeforeDocking.AddOrUpdate(view, new Size(view.WebView.ActualWidth, view.WebView.ActualHeight));
                popup.ReleaseView();
                ShowDockedExtension(view, width);
                _activeExtensionPopup = null;
                popup.Hide(); // geschlossen wird es mit der Ansicht (ExtensionPopupWindow.ReleaseView)
            }
            else if (_dockedExtension != view)
            {
                ShowDockedExtension(view);
            }
        }

        private void ShowDockedExtension(ExtensionView view, double contentWidth = DefaultExtensionPanelWidth)
        {
            CloseDockedExtension();
            _dockedExtension = view;
            view.IsDocked = true;
            view.ContentOverflow += GrowExtensionPanel;
            extensionPanelHost.Child = view;

            double saved = AppSettingsService.Instance.Settings.ExtensionPanelWidth;
            SetExtensionPanelWidth(saved >= MinExtensionPanelWidth ? saved : Math.Min(contentWidth, MaxAutoExtensionPanelWidth));
            UpdateExtensionPanelVisibility();
        }

        private void CloseDockedExtension()
        {
            var view = _dockedExtension;
            if (view == null) return;
            bool hadFocus = PageHasFocus(view.WebView) || view.IsKeyboardFocusWithin;
            ReleaseDockedExtension();
            view.Dispose();
            if (hadFocus) ActiveTab?.WebView?.Focus();
        }

        private void ReleaseDockedExtension()
        {
            if (_dockedExtension != null) _dockedExtension.ContentOverflow -= GrowExtensionPanel;
            _dockedExtension = null;
            extensionPanelHost.Child = null;
            UpdateExtensionPanelVisibility();
        }

        private void CloseExtension(ExtensionView view)
        {
            if (_dockedExtension == view) CloseDockedExtension();
            else if (_activeExtensionPopup?.View == view) _activeExtensionPopup.Close();
        }

        /// <summary>Wie <see cref="CloseExtension"/>, aber die Seite eines Popups läuft noch einen Augenblick unsichtbar weiter.</summary>
        private void CloseExtensionSoon(ExtensionView view)
        {
            if (_activeExtensionPopup?.View == view) _activeExtensionPopup.CloseSoon();
            else CloseExtension(view);
        }

        /// <summary>Erweiterung ausgeschaltet, entfernt oder neu geladen: Ihre offenen Seiten sind tot, in allen Fenstern.</summary>
        private static void CloseExtensionEverywhere(string extensionId)
        {
            foreach (var window in Application.Current.Windows.OfType<MainWindow>().ToList())
            {
                foreach (var view in window.OpenExtensionViews.Where(v => v.Target.Id.Equals(extensionId, StringComparison.OrdinalIgnoreCase)).ToList()) window.CloseExtension(view);
            }
        }

        /// <summary>Im Vollbild gehört das ganze Bild der Seite; danach ist die Erweiterung wieder da.</summary>
        private void UpdateExtensionPanelVisibility()
        {
            bool isVisible = _dockedExtension != null && !_isFullscreen;
            bool losesFocus = !isVisible && _dockedExtension is { } view && (view.IsKeyboardFocusWithin || PageHasFocus(view.WebView));
            borderExtensionPanel.Visibility = splitterExtension.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
            ApplyExtensionPanelWidth();
            // Erst wenn das Fenster umgebaut ist; sonst landen Bild ab und Leertaste im Vollbild nirgends
            if (losesFocus) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => ActiveTab?.WebView?.Focus());
        }

        /// <summary>Gewünschte Breite. Die wirkliche kann kleiner sein, wenn das Fenster nicht mehr hergibt.</summary>
        private double _extensionPanelWidth = DefaultExtensionPanelWidth;

        private void SetExtensionPanelWidth(double width)
        {
            _extensionPanelWidth = Math.Max(width, MinExtensionPanelWidth);
            ApplyExtensionPanelWidth();
        }

        /// <summary>Auch nach jeder Änderung der Fenstergröße: Sonst ragte die Spalte samt ihren Knöpfen aus dem Fenster.</summary>
        private void ApplyExtensionPanelWidth()
        {
            bool isVisible = borderExtensionPanel.Visibility == Visibility.Visible;
            // Vom ganzen Fenster aus: Ragt die Spalte schon hinaus, ist auch gridContent breiter als das, was man sieht
            double available = rootGrid.ActualWidth - borderSidebar.ActualWidth - borderVerticalTabs.ActualWidth - splitterExtension.Width;
            // Reicht es nicht für beide Mindestbreiten, gibt die Seite nach
            colPage.MinWidth = isVisible ? Math.Clamp(available - MinExtensionPanelWidth, 0, MinPageWidth) : 0;
            colExtensionPanel.MinWidth = isVisible ? MinExtensionPanelWidth : 0;
            colExtensionPanel.Width = new GridLength(isVisible ? Math.Clamp(_extensionPanelWidth, MinExtensionPanelWidth, Math.Max(MinExtensionPanelWidth, available - colPage.MinWidth)) : 0);
        }

        private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e) => FitExtensionPanelToWindow();

        /// <summary>Fenster, Seitenleiste oder Tabs links haben sich geändert – nach dem Layout, dann stimmen ihre Breiten.</summary>
        private void FitExtensionPanelToWindow()
        {
            if (_dockedExtension != null) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, ApplyExtensionPanelWidth);
        }

        /// <summary>Solange der Nutzer keine Breite gewählt hat, so breit wie der Inhalt (die Höhe gibt das Fenster vor).</summary>
        private void GrowExtensionPanel(Size missing)
        {
            if (missing.Width <= 0 || AppSettingsService.Instance.Settings.ExtensionPanelWidth > 0) return;
            SetExtensionPanelWidth(Math.Min(_extensionPanelWidth + missing.Width, MaxAutoExtensionPanelWidth));
        }

        private void SplitterExtension_DragCompleted(object sender, DragCompletedEventArgs e) => RememberExtensionPanelWidth();

        private void SplitterExtension_KeyUp(object sender, System.Windows.Input.KeyEventArgs e)
        {
            // Nicht jede Taste: Wer mit Tab vorbeikommt, hat keine Breite gewählt
            if (e.Key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Right) RememberExtensionPanelWidth();
        }

        private void RememberExtensionPanelWidth()
        {
            _extensionPanelWidth = colExtensionPanel.ActualWidth;
            AppSettingsService.Instance.Settings.ExtensionPanelWidth = Math.Round(_extensionPanelWidth);
            AppSettingsService.Instance.Save();
        }

        #endregion
    }
}
