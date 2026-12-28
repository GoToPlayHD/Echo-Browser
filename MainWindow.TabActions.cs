using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EchoBrowser.Models;
using EchoBrowser.Services;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser
{
    /// <summary>
    /// Tab-Aktionen wie in Chrome/Edge: Kontextmenü, Mittelklick, Stummschalten, Tabs wechseln,
    /// geschlossene Tabs wiederherstellen sowie Website-Symbole (Favicons) und Ton-Anzeige.
    /// </summary>
    public partial class MainWindow
    {
        private readonly ClosedTabStack _closedTabs = new();

        private static ImageSource? _appIcon;

        /// <summary>Symbol für interne Seiten (Startseite, Einstellungen).</summary>
        private static ImageSource AppIcon
        {
            get
            {
                if (_appIcon == null)
                {
                    var bitmap = new BitmapImage(new Uri("pack://application:,,,/app.png"));
                    bitmap.Freeze();
                    _appIcon = bitmap;
                }
                return _appIcon;
            }
        }

        #region Favicon & Ton

        private void AttachTabIndicatorEvents(BrowserTab tab, CoreWebView2 core)
        {
            Bind(tab, h => core.FaviconChanged += h, h => core.FaviconChanged -= h,
                new EventHandler<object>(async (s, e) => await UpdateFaviconAsync(tab, core)));
        }

        /// <summary>Einmal pro WebView: Handler, die nur den Tab selbst betreffen (bleiben bei einem Fensterwechsel angemeldet).</summary>
        private static void AttachWindowIndependentEvents(BrowserTab tab, CoreWebView2 core)
        {
            core.IsDocumentPlayingAudioChanged += (s, e) => tab.IsAudible = core.IsDocumentPlayingAudio;
            core.IsMutedChanged += (s, e) => tab.IsMuted = core.IsMuted;
        }

        /// <summary>
        /// Beim Seitenwechsel: interne Seiten bekommen das Echo-Symbol, eine neue Website sofort ihr
        /// zwischengespeichertes Symbol (noch bevor die Seite geladen ist).
        /// </summary>
        private void PrepareFaviconForNavigation(BrowserTab tab, string newUrl)
        {
            if (InternalPages.Is(newUrl, InternalPages.Crashed)) return;

            if (InternalPages.IsInternalUrl(newUrl))
            {
                tab.Favicon = AppIcon;
            }
            else if (FaviconCache.HostKey(newUrl) != FaviconCache.HostKey(tab.Url))
            {
                tab.Favicon = null;
                if (!_isIncognito) _ = LoadCachedFaviconAsync(tab, newUrl);
            }
        }

        /// <summary>Zwischengespeichertes Symbol setzen – sofern der Tab dann noch auf derselben Website ist und kein neueres hat.</summary>
        private static async Task LoadCachedFaviconAsync(BrowserTab tab, string url)
        {
            var image = await FaviconCache.Instance.GetAsync(url);
            // Laufende Navigation zählt (tab.Url wird in NavigationStarting erst danach gesetzt)
            if (image != null && tab.Favicon == null && FaviconCache.HostKey(tab.MainFrameNavigationUri ?? tab.Url) == FaviconCache.HostKey(url))
            {
                tab.Favicon = image;
            }
        }

        private async Task UpdateFaviconAsync(BrowserTab tab, CoreWebView2 core)
        {
            if (InternalPages.IsInternalUrl(tab.Url)) return;

            // Seite merken: wechselt sie während des Ladens (Weiterleitung), gehört das Symbol nicht zur neuen Adresse
            string pageUrl = core.Source;

            if (string.IsNullOrEmpty(core.FaviconUri))
            {
                tab.Favicon = null;
                return;
            }

            try
            {
                using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
                if (stream == null) return;

                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer);
                byte[] png = buffer.ToArray();
                if (tab.WebView?.CoreWebView2 != core || core.Source != pageUrl) return;

                // Inkognito: nur im Tab anzeigen, nichts auf der Festplatte ablegen
                tab.Favicon = _isIncognito ? FaviconCache.Decode(png) : FaviconCache.Instance.Store(pageUrl, png);
            }
            catch (Exception ex)
            {
                Log.Warn($"Favicon für {SiteForLog(tab.Url)} konnte nicht geladen werden", ex);
            }
        }

        private void BtnTabAudio_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: BrowserTab tab })
            {
                ToggleMute(tab);
            }
            e.Handled = true;
        }

        private static void ToggleMute(BrowserTab tab)
        {
            var core = tab.WebView?.CoreWebView2;
            if (core != null)
            {
                core.IsMuted = !core.IsMuted;
            }
        }

        #endregion

        #region Maus & Kontextmenü

        /// <summary>Mittelklick schließt den Tab, Rechtsklick öffnet das Tab-Menü.</summary>
        private void Tab_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: BrowserTab tab } element) return;

            if (e.ChangedButton == MouseButton.Middle)
            {
                FreezeTabStripWidths();
                RequestCloseTab(tab);
                e.Handled = true;
            }
            else if (e.ChangedButton == MouseButton.Right)
            {
                ShowTabContextMenu(tab, element);
                e.Handled = true;
            }
        }

        private void ShowTabContextMenu(BrowserTab tab, FrameworkElement placementTarget, PlacementMode placement = PlacementMode.MousePoint)
        {
            int index = Tabs.IndexOf(tab);
            var menu = new ContextMenu { PlacementTarget = placementTarget, Placement = placement };

            menu.Items.Add(MenuEntry(Tr.Get("Tab_NewTabRight"), () => AddNewTabAt(index + 1, StartPageService.StartPageUrl)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuEntry(Tr.Get("Tab_Reload"), () => ReloadTab(tab), GestureOf("reload")));
            menu.Items.Add(MenuEntry(Tr.Get("Tab_Duplicate"), () => DuplicateTab(tab)));
            menu.Items.Add(MenuEntry(Tr.Get(tab.IsMuted ? "Tab_Unmute" : "Tab_Mute"), () => ToggleMute(tab)));
            menu.Items.Add(new Separator());
            AddPinAndGroupMenuItems(menu, tab);
            menu.Items.Add(new Separator());
            AddSplitMenuItems(menu, tab);
            var move = new MenuItem { Header = new TextBlock { Text = Tr.Get("Tab_Move") }, IsEnabled = Tabs.Count > 1 };
            move.Items.Add(MenuEntry(Tr.Get(IsVerticalTabs ? "Tab_MoveUp" : "Tab_MoveLeft"), () => MoveTab(tab, -1), enabled: index > 0));
            move.Items.Add(MenuEntry(Tr.Get(IsVerticalTabs ? "Tab_MoveDown" : "Tab_MoveRight"), () => MoveTab(tab, +1), enabled: index < Tabs.Count - 1));
            move.Items.Add(MenuEntry(Tr.Get("Tab_MoveToNewWindow"), () => MoveTabToNewWindow(tab)));
            menu.Items.Add(move);
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuEntry(Tr.Get("Tab_Close"), () => RequestCloseTab(tab), GestureOf("closeTab")));
            menu.Items.Add(MenuEntry(Tr.Get("Tab_CloseOthers"), () => CloseOtherTabs(tab), enabled: Tabs.Count > 1));
            menu.Items.Add(MenuEntry(Tr.Get("Tab_CloseRight"), () => CloseTabsToRight(tab), enabled: index < Tabs.Count - 1));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuEntry(Tr.Get("Tab_ReopenClosed"), ReopenClosedTab, GestureOf("reopenClosedTab"), enabled: _closedTabs.Count > 0));

            menu.IsOpen = true;
        }

        private static string GestureOf(string commandId) => CommandCatalog.Find(commandId)?.GestureText ?? "";

        private static MenuItem MenuEntry(string header, Action action, string? gesture = null, bool enabled = true)
        {
            // TextBlock statt String, damit Unterstriche nicht als Zugriffstasten verschluckt werden
            var item = new MenuItem
            {
                Header = new TextBlock { Text = header },
                InputGestureText = gesture ?? "",
                IsEnabled = enabled
            };
            item.Click += (s, e) => action();
            return item;
        }

        #endregion

        #region Tab-Aktionen

        /// <summary>Neuer Tab an einer Stelle; direkt hinter einem Tab einer Gruppe gehört er zu dieser Gruppe (wie Chrome).</summary>
        private void AddNewTabAt(int index, string url, string? title = null)
        {
            var opener = index > 0 && index <= Tabs.Count ? Tabs[index - 1] : null;
            var tab = AddNewTab(url, title: title);
            if (tab != null) PlaceNewTab(tab, index, opener);
        }

        /// <summary>Gerade angehängten Tab an seine Stelle und in die Gruppe des Tabs holen, aus dem er kommt.</summary>
        private void PlaceNewTab(BrowserTab tab, int index, BrowserTab? opener)
        {
            int last = Tabs.Count - 1;
            int target = Math.Clamp(index, 0, last);
            if (target != last)
            {
                Tabs.Move(last, target);
            }

            if (opener?.Group != null) tab.Group = opener.Group;
            NormalizeTabs();
        }

        private void DuplicateTab(BrowserTab tab)
        {
            AddNewTabAt(Tabs.IndexOf(tab) + 1, tab.Url, tab.Title);
        }

        private void CloseOtherTabs(BrowserTab keep) => RequestCloseTabs(Tabs.Where(t => t != keep).ToList(), keep);

        private void CloseTabsToRight(BrowserTab tab)
        {
            int index = Tabs.IndexOf(tab);
            RequestCloseTabs(Tabs.Skip(index + 1).ToList(), keep: ActiveTab != null && Tabs.IndexOf(ActiveTab) > index ? tab : null);
        }

        /// <summary>
        /// Tab in einem neuen Fenster (gleicher Modus: normal bzw. Inkognito) weiterführen – ohne Neuladen, die Seite
        /// behält Verlauf, Eingaben und Scroll-Position (MainWindow.TabTransfer.cs). Das Fenster erscheint leicht
        /// versetzt zum bisherigen.
        /// </summary>
        private void MoveTabToNewWindow(BrowserTab tab)
        {
            // Der einzige Tab ist schon allein im Fenster
            if (Tabs.Count <= 1) return;

            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var bounds = NativeScreen.WindowBounds(hwnd);
            if (bounds.IsEmpty) return;

            // Linke obere Ecke um 32 DIP versetzt: "Griffpunkt" = Fensterecke
            double scale = DeviceScale;
            var corner = new Point(bounds.Left + 32 * scale, bounds.Top + 32 * scale);
            DetachTabToNewWindow(tab, corner, new Vector(0, 0));
        }

        private void ReopenClosedTab()
        {
            if (_closedTabs.TryPop(out var closed) && closed != null)
            {
                AddNewTabAt(closed.Index, closed.Url, closed.Title);
            }
        }

        /// <summary>Strg+Tab / Strg+Umschalt+Tab: zum nächsten bzw. vorherigen Tab (am Ende wieder von vorn).</summary>
        private void SelectAdjacentTab(int direction)
        {
            if (ActiveTab == null || Tabs.Count < 2) return;
            int index = (Tabs.IndexOf(ActiveTab) + direction + Tabs.Count) % Tabs.Count;
            SelectTab(Tabs[index]);
        }

        /// <summary>Strg+Umschalt+Bild auf/ab: aktiven Tab nach links/rechts verschieben (angeheftete und Gruppen bleiben zusammen).</summary>
        private void MoveActiveTab(int direction)
        {
            if (ActiveTab != null) MoveTab(ActiveTab, direction);
        }

        private void MoveTab(BrowserTab tab, int direction)
        {
            int index = Tabs.IndexOf(tab);
            int target = index + direction;
            if (index < 0 || target < 0 || target >= Tabs.Count) return;

            Tabs.Move(index, target);
            NormalizeTabs();
        }

        /// <summary>Strg+1 … Strg+8: Tab an dieser Stelle, Strg+9: letzter Tab.</summary>
        private void SelectTabByNumber(int number)
        {
            if (Tabs.Count == 0) return;
            int index = number == 9 ? Tabs.Count - 1 : number - 1;
            if (index < Tabs.Count)
            {
                SelectTab(Tabs[index]);
            }
        }

        #endregion
    }
}
