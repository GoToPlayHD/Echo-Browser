using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser.Services
{
    [Flags]
    public enum BrowsingData
    {
        None = 0,
        /// <summary>Verlauf, Downloadliste, Website-Symbole, Zoom pro Website, Protokolle.</summary>
        History = 1,
        /// <summary>Cookies und alles, was Websites lokal speichern.</summary>
        SiteData = 2,
        Cache = 4,
        Passwords = 8,
        FormData = 16,
        /// <summary>Kamera, Standort … sowie Popup- und Shield-Ausnahmen.</summary>
        Permissions = 32
    }

    /// <summary>
    /// Löscht Browserdaten vollständig: die im WebView2-Profil und die in Echos eigenen Dateien. Immer im normalen Profil –
    /// auch wenn die Einstellungen in einem Inkognito-Fenster offen sind (dessen Daten verschwinden ohnehin).
    /// </summary>
    public static class BrowsingDataService
    {
        /// <summary>Beim Beenden zu löschen, aber noch nicht erledigt (Windows fährt herunter, Update-Neustart, Absturz).</summary>
        private static string PendingMarker => AppPaths.File("clear-browsing-data");

        /// <summary>Was »Beim Beenden löschen« umfasst: wie das Löschen von Hand, aber nie Passwörter und Berechtigungen.</summary>
        public const BrowsingData OnExit = BrowsingData.History | BrowsingData.SiteData | BrowsingData.Cache;

        /// <summary>Verlauf gelöscht – die Fenster vergessen dann auch ihre zuletzt geschlossenen Tabs.</summary>
        public static event Action? HistoryCleared;

        internal static CoreWebView2BrowsingDataKinds ProfileKinds(BrowsingData what)
        {
            CoreWebView2BrowsingDataKinds kinds = 0;
            if (what.HasFlag(BrowsingData.History)) kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory | CoreWebView2BrowsingDataKinds.DownloadHistory;
            if (what.HasFlag(BrowsingData.SiteData)) kinds |= CoreWebView2BrowsingDataKinds.AllSite;
            if (what.HasFlag(BrowsingData.Cache)) kinds |= CoreWebView2BrowsingDataKinds.DiskCache;
            if (what.HasFlag(BrowsingData.Passwords)) kinds |= CoreWebView2BrowsingDataKinds.PasswordAutosave;
            if (what.HasFlag(BrowsingData.FormData)) kinds |= CoreWebView2BrowsingDataKinds.GeneralAutofill;
            return kinds;
        }

        /// <summary>Anfang des Zeitraums aus der Auswahl der Einstellungsseite; null: gesamte Zeit.</summary>
        internal static DateTime? RangeStart(string? range, DateTime now) => range switch
        {
            "hour" => now.AddHours(-1),
            "day" => now.AddDays(-1),
            "week" => now.AddDays(-7),
            "month" => now.AddDays(-28),
            _ => null
        };

        /// <param name="profile">Das normale Profil eines offenen Tabs; null: es wird kurz eines geöffnet.</param>
        /// <returns>false, wenn etwas nicht gelöscht werden konnte.</returns>
        public static async Task<bool> ClearAsync(BrowsingData what, DateTime? since, CoreWebView2Profile? profile)
        {
            bool complete = true;
            if (what.HasFlag(BrowsingData.History)) complete &= ClearOwnHistory(since);

            CoreWebView2Controller? controller = null;
            try
            {
                if (profile == null)
                {
                    var env = await BrowserEnvironment.GetAsync();
                    controller = await env.CreateCoreWebView2ControllerAsync(MessageOnlyWindow);
                    profile = controller.CoreWebView2.Profile;
                }

                var kinds = ProfileKinds(what);
                if (kinds != 0)
                {
                    if (since is { } from) await profile.ClearBrowsingDataAsync(kinds, from, DateTime.Now);
                    else await profile.ClearBrowsingDataAsync(kinds);
                }
                // Berechtigungen tragen kein Datum – sie werden immer ganz zurückgesetzt
                if (what.HasFlag(BrowsingData.Permissions)) await ClearPermissionsAsync(profile);
            }
            catch (Exception ex)
            {
                Log.Error("Browserdaten konnten nicht (vollständig) gelöscht werden", ex);
                complete = false;
            }
            finally
            {
                controller?.Close();
            }
            return complete;
        }

        /// <summary>HWND_MESSAGE: für ein Profil ohne sichtbares Fenster.</summary>
        private static readonly IntPtr MessageOnlyWindow = new(-3);

        private static async Task ClearPermissionsAsync(CoreWebView2Profile profile)
        {
            foreach (var setting in await profile.GetNonDefaultPermissionSettingsAsync())
            {
                await profile.SetPermissionStateAsync(setting.PermissionKind, setting.PermissionOrigin, CoreWebView2PermissionState.Default);
            }
            var settings = AppSettingsService.Instance;
            settings.Settings.PopupAllowedDomains.Clear();
            settings.Settings.WhitelistedShieldDomains.Clear();
            settings.Save();
        }

        /// <summary>Alles, woran Echo selbst besuchte Websites erkennen lässt.</summary>
        private static bool ClearOwnHistory(DateTime? since)
        {
            bool complete = HistoryService.Instance.ClearHistory(since);
            complete &= DownloadService.Instance.ClearHistory(since);
            HistoryCleared?.Invoke();
            if (since != null) return complete; // Die folgenden Daten haben kein Datum

            complete &= ZoomService.Instance.Clear();
            FaviconCache.Instance.ClearExcept(OwnUrls());

            foreach (string pattern in new[] { "history.json.corrupt-*", "downloads.json.corrupt-*", "session.json.corrupt-*", "zoom.json.corrupt-*" })
            {
                complete &= DeleteFiles(AppPaths.DataFolder, pattern);
            }
            return complete & DeleteFiles(AppPaths.LogFolder, "echo-*.log");
        }

        /// <summary>Lesezeichen und Verknüpfungen behalten ihre Symbole: Sie sagen nichts über Besuche.</summary>
        private static IEnumerable<string> OwnUrls() =>
            BookmarkService.Instance.Bookmarks
                .SelectMany(b => b.IsGroup ? b.Children.AsEnumerable() : new[] { b })
                .Select(b => b.Url)
                .Concat(AppSettingsService.Instance.Settings.StartpageShortcuts.Select(s => s.Url));

        private static bool DeleteFiles(string folder, string pattern)
        {
            bool complete = true;
            try
            {
                if (!Directory.Exists(folder)) return true;
                foreach (string file in Directory.GetFiles(folder, pattern))
                {
                    try { File.Delete(file); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { complete = false; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                complete = false;
            }
            return complete;
        }

        #region Beim Beenden

        /// <summary>
        /// Vermerken, dass beim Beenden gelöscht werden soll. Bleibt der Vermerk stehen, holt der nächste Start das Löschen
        /// nach, bevor er eine Seite lädt.
        /// </summary>
        public static void MarkPending()
        {
            try { File.WriteAllText(PendingMarker, ""); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Löschvermerk konnte nicht angelegt werden", ex); }
        }

        /// <summary>Echo läuft doch weiter (Update-Neustart gescheitert) oder alles ist gelöscht.</summary>
        public static void ClearPending()
        {
            try { File.Delete(PendingMarker); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Löschvermerk konnte nicht entfernt werden", ex); }
        }

        /// <summary>Beim Beenden löschen, höchstens <paramref name="timeout"/> lang – den Rest holt der nächste Start nach.</summary>
        /// <param name="releasePages">
        /// Gibt die Seiten und Downloads des Fensters frei. Sie dürfen beim Löschen nicht mehr laufen, sonst kommen Verlauf,
        /// Cookies und Downloads gleich wieder dazu.
        /// </param>
        public static async Task ClearOnExitAsync(Action releasePages, TimeSpan timeout)
        {
            MarkPending();
            ClearOwnHistory(since: null); // braucht WebView2 nicht – auch wenn dessen Prozess hängt, ist danach nichts mehr zu sehen
            var clearing = ReleaseAndClearAsync(releasePages);
            if (await Task.WhenAny(clearing, Task.Delay(timeout)) == clearing && await clearing) ClearPending();
            else ClearOwnHistory(since: null); // was laufende Seiten in der Zwischenzeit noch eingetragen haben
        }

        private static async Task<bool> ReleaseAndClearAsync(Action releasePages)
        {
            CoreWebView2Controller? controller = null;
            try
            {
                // Erst eine eigene, leere Seite: Ohne jede Seite beendet sich der Browserprozess mitten im Löschen
                var env = await BrowserEnvironment.GetAsync();
                controller = await env.CreateCoreWebView2ControllerAsync(MessageOnlyWindow);
            }
            catch (Exception ex)
            {
                Log.Error("Browserdaten konnten beim Beenden nicht gelöscht werden", ex);
            }

            try
            {
                releasePages();
                return controller != null && await ClearAsync(OnExit, since: null, controller.CoreWebView2.Profile);
            }
            finally
            {
                controller?.Close();
            }
        }

        private static Task? _finishPending;

        /// <summary>Beim letzten Beenden nicht fertig geworden: jetzt nachholen (einmal pro Start, vor der ersten Seite).</summary>
        public static Task FinishPendingAsync(CoreWebView2Profile profile) => _finishPending ??= FinishPendingCoreAsync(profile);

        private static async Task FinishPendingCoreAsync(CoreWebView2Profile profile)
        {
            if (!File.Exists(PendingMarker)) return;
            Log.Info("Browserdaten vom letzten Beenden werden jetzt gelöscht");
            if (await ClearAsync(OnExit, since: null, profile)) ClearPending();
        }

        #endregion
    }
}
