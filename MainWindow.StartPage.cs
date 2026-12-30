using System.Linq;
using System.Windows;
using System.Windows.Threading;
using EchoBrowser.Models;
using EchoBrowser.Services;

namespace EchoBrowser
{
    /// <summary>
    /// Startseite anpassen: Die Seitenleiste der Startseite schickt einzelne Werte, geprüft werden sie in
    /// <see cref="StartPageOptions"/>. Alle offenen Startseiten folgen über das Speichern (MainWindow.SettingsSync.cs).
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>Stand vor dem letzten Zurücksetzen – für alle Fenster derselbe, wie die Einstellungen selbst.</summary>
        private static StartPageOptions.Backup? _startPageBackup;
        /// <summary>Seit dem letzten Zurücksetzen etwas geändert: Dessen Stand ist dann nicht mehr der, den man zurückhaben will.</summary>
        private static bool _isStartPageChanged;

        private void RegisterStartPageHandlers()
        {
            _webMessageRouter.Register("updateStartPage", OnUpdateStartPageMessage);
            _webMessageRouter.Register("resetStartPage", OnResetStartPageMessage);
            _webMessageRouter.Register("undoStartPageReset", OnUndoStartPageResetMessage);
            _webMessageRouter.Register("customizeStartPage", OnCustomizeStartPageMessage);
        }

        private void OnUpdateStartPageMessage(WebMessageContext ctx)
        {
            // Im Inkognito-Fenster gibt es nichts anzupassen: Es würde das Aussehen der normalen Fenster ändern
            if (_isIncognito) return;

            string? key = ctx.GetString("key");
            if (!ctx.TryGet("value", out var value) || !StartPageOptions.TrySetFromPage(AppSettingsService.Instance.Settings, key, value))
            {
                Log.Warn($"Unbekannte Einstellung oder ungültiger Wert von der Startseite: '{key}'");
                return;
            }
            _isStartPageChanged = true;
            AppSettingsService.Instance.Changed(nameof(AppSettings.StartPage));
        }

        private void OnResetStartPageMessage(WebMessageContext ctx)
        {
            if (_isIncognito) return;
            _startPageBackup = StartPageOptions.Reset(AppSettingsService.Instance.Settings, _isStartPageChanged ? null : _startPageBackup);
            _isStartPageChanged = false;
            AppSettingsService.Instance.Changed(nameof(AppSettings.StartPage));
        }

        private void OnUndoStartPageResetMessage(WebMessageContext ctx)
        {
            if (_isIncognito || _startPageBackup == null) return;
            StartPageOptions.Restore(AppSettingsService.Instance.Settings, _startPageBackup);
            _startPageBackup = null;
            AppSettingsService.Instance.Changed(nameof(AppSettings.StartPage));
        }

        /// <summary>Knopf »Anpassen« auf der Einstellungsseite.</summary>
        private void OnCustomizeStartPageMessage(WebMessageContext ctx)
        {
            var window = _isIncognito
                ? Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(w => w.AcceptsExternalUrls)
                : this;
            if (window == null)
            {
                window = new MainWindow();
                window.Show();
            }
            window.OpenStartPageCustomizer();
        }

        /// <summary>Startseite mit offener Seitenleiste zeigen: eine schon offene benutzen, sonst einen neuen Tab.</summary>
        private void OpenStartPageCustomizer()
        {
            if (!_initialTabsOpened)
            {
                OpenExternalUrls(new[] { StartPageService.CustomizeUrl });
                return;
            }

            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            var tab = Tabs.FirstOrDefault(t => IsStartPage(t.Url) && t.WebView?.CoreWebView2 != null);
            if (tab?.WebView?.CoreWebView2 is { } core)
            {
                SelectTab(tab);
                _ = core.ExecuteScriptAsync("window.openSheet && window.openSheet();");
            }
            else
            {
                tab = AddNewTab(StartPageService.CustomizeUrl);
            }
            // Eine Startseite beginnt sonst in der Adressleiste (MoveFocusToActiveTab). Erst danach, daher so spät
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => tab?.WebView?.Focus());
        }
    }
}
