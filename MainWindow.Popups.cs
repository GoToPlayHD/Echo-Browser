using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using EchoBrowser.Models;
using EchoBrowser.Services;

namespace EchoBrowser
{
    /// <summary>Popup-Blocker: Symbol in der Adressleiste und Menü zum Öffnen oder dauerhaften Erlauben.</summary>
    public partial class MainWindow
    {
        private void UpdatePopupBlockedIndicator()
        {
            int count = ActiveTab?.BlockedPopups.Count ?? 0;
            btnPopupBlocked.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            btnPopupBlocked.ToolTip = Tr.Format("Popup_BlockedTooltip", count);
        }

        private void BtnPopupBlocked_Click(object sender, RoutedEventArgs e)
        {
            var tab = ActiveTab;
            if (tab == null || tab.BlockedPopups.Count == 0) return;

            var menu = new ContextMenu
            {
                Background = (Brush)FindResource("SurfaceBrush"),
                BorderBrush = (Brush)FindResource("BorderBrush"),
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                PlacementTarget = btnPopupBlocked,
                Placement = PlacementMode.Bottom
            };

            menu.Items.Add(new MenuItem
            {
                Header = Tr.Format("Popup_BlockedHeader", tab.BlockedPopups.Count),
                FontWeight = FontWeights.Bold,
                IsEnabled = false
            });
            menu.Items.Add(new Separator { Background = (Brush)FindResource("BorderSubtleBrush") });

            foreach (string url in tab.BlockedPopups.Urls.ToList())
            {
                // TextBlock statt String: Unterstriche in Adressen wären sonst Zugriffstasten
                var item = new MenuItem
                {
                    Header = new TextBlock { Text = ShortenForMenu(url), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 },
                    ToolTip = url
                };
                item.Click += (s, args) =>
                {
                    tab.BlockedPopups.Remove(url);
                    AddNewTab(url);
                    UpdatePopupBlockedIndicator();
                };
                menu.Items.Add(item);
            }

            // Die geladene Seite – tab.Url kann schon das Ziel einer laufenden Navigation sein
            string pageUrl = CommittedUrl(tab);
            if (NavigationPolicy.IsWebUrl(pageUrl) && UrlHelper.HostOf(pageUrl) is { } siteHost)
            {
                menu.Items.Add(new Separator { Background = (Brush)FindResource("BorderSubtleBrush") });
                var allow = new MenuItem { Header = new TextBlock { Text = Tr.Format("Popup_AlwaysAllow", siteHost) } };
                allow.Click += (s, args) => AllowPopupsForSite(tab, pageUrl);
                menu.Items.Add(allow);
            }

            menu.IsOpen = true;
        }

        /// <summary>
        /// Website dauerhaft erlauben (im Inkognito-Modus bis zum Ende der Sitzung) und die zuletzt blockierten Popups
        /// öffnen – nur wenige, damit eine Seite nicht hunderte Tabs auf einmal aufgehen lassen kann.
        /// </summary>
        private void AllowPopupsForSite(BrowserTab source, string pageUrl)
        {
            SiteExceptions.ForProfile(_isIncognito).SetPopupsAllowed(pageUrl, true);

            string? host = UrlHelper.HostOf(pageUrl);
            foreach (var tab in Tabs.Where(t => UrlHelper.HostOf(CommittedUrl(t)) == host))
            {
                tab.PopupsBlocked = false;
            }

            foreach (string url in source.BlockedPopups.TakeForReopen())
            {
                AddNewTab(url);
            }

            UpdatePopupBlockedIndicator();
        }

        /// <summary>Adresse der Seite, die wirklich im Tab steht (nicht das Ziel einer laufenden Navigation).</summary>
        private static string CommittedUrl(BrowserTab tab)
        {
            string source = tab.WebView?.CoreWebView2?.Source ?? "";
            return source.Length > 0 && !InternalPages.Is(source, InternalPages.Crashed) ? source : tab.Url;
        }

        private static string ShortenForMenu(string url) => url.Length <= 80 ? url : url[..77] + "…";
    }
}
