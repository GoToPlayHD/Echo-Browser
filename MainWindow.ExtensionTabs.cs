using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using EchoBrowser.Services;
using Microsoft.Web.WebView2.Wpf;

namespace EchoBrowser
{
    /// <summary>
    /// Welcher Tab ist welcher? Erweiterungen kennen Echos Tabs nur als einzelne »Fenster« mit einer Nummer. Echo ermittelt
    /// die Nummer jeder WebView und sagt offenen Popups und angedockten Erweiterungen, welche Tabs zusammengehören und
    /// welcher vorne ist (InternalPages/extension-compat.js).
    /// </summary>
    public partial class MainWindow
    {
        // Die Nummer gehört zur WebView und ändert sich nie
        private static readonly ConditionalWeakTable<WebView2, object> ExtensionWindowIds = new();
        private bool _isTabReportQueued;

        /// <summary>Feste Nummer dieses Fensters für Erweiterungen: die seines ersten Tabs, auch wenn es ihn nicht mehr gibt.</summary>
        private int? _extensionWindowNumber;

        /// <summary>Nummer der WebView aus Sicht der Erweiterungen, oder null (noch nicht bereit, schläft).</summary>
        private static async Task<int?> ExtensionWindowIdOf(WebView2? webView)
        {
            if (webView == null) return null;
            if (ExtensionWindowIds.TryGetValue(webView, out var known)) return (int)known;
            if (webView.CoreWebView2 is not { IsSuspended: false } core) return null;
            try
            {
                var query = core.CallDevToolsProtocolMethodAsync("Browser.getWindowForTarget", "{}");
                if (await Task.WhenAny(query, Task.Delay(1000)) != query) return null; // hängende Seite
                using var answer = JsonDocument.Parse(await query);
                int id = answer.RootElement.GetProperty("windowId").GetInt32();
                ExtensionWindowIds.AddOrUpdate(webView, id);
                return id;
            }
            catch (Exception ex)
            {
                Log.Warn("Tab-Nummer für Erweiterungen konnte nicht ermittelt werden", ex);
                return null;
            }
        }

        /// <summary>Stand aller Tabs als JSON, dieses Fenster zuerst; nur Fenster mit demselben Browser-Profil.</summary>
        private async Task<string> DescribeTabsForExtensionsAsync()
        {
            var windows = Application.Current.Windows.OfType<MainWindow>()
                .Where(w => w._isIncognito == _isIncognito && w._incognitoWithExtensions == _incognitoWithExtensions)
                .OrderByDescending(w => w == this).ToList();

            var described = new List<object>();
            var hidden = new List<int>();
            foreach (var window in windows)
            {
                var ids = new List<int>();
                foreach (var tab in window.Tabs.ToList())
                {
                    if (await ExtensionWindowIdOf(tab.WebView) is { } id) ids.Add(id);
                }
                int active = await ExtensionWindowIdOf(window.ActiveTab?.WebView) ?? -1;
                window._extensionWindowNumber ??= ids.Count > 0 ? ids[0] : null;
                described.Add(new { id = window._extensionWindowNumber ?? active, active, ids });
                foreach (var view in window.OpenExtensionViews)
                {
                    if (await ExtensionWindowIdOf(view.WebView) is { } id) hidden.Add(id);
                }
            }
            return JsonSerializer.Serialize(new { windows = described, hidden });
        }

        /// <summary>
        /// Tab gewechselt, geöffnet, geschlossen oder gerade bereit geworden: offenen Erweiterungen melden – in allen Fenstern,
        /// denn sie sehen auch die Tabs der anderen.
        /// </summary>
        private static void ReportTabsToExtensions()
        {
            foreach (var window in Application.Current.Windows.OfType<MainWindow>().ToList()) window.QueueTabReport();
        }

        private void QueueTabReport()
        {
            if (_isTabReportQueued || !OpenExtensionViews.Any()) return;
            _isTabReportQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
            {
                _isTabReportQueued = false;
                string state = await DescribeTabsForExtensionsAsync();
                foreach (var view in OpenExtensionViews.ToList()) await view.SetTabStateAsync(state);
            });
        }
    }
}
