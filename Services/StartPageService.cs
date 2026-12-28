using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using EchoBrowser.Models;

namespace EchoBrowser.Services
{
    public static class StartPageService
    {
        public const string StartPageUrl = "echo://start";

        public static string GetStartPageHtml(bool isIncognito = false, string nonce = "")
        {
            var settings = AppSettingsService.Instance.Settings;
            // Landet in einem <script>: nur bekannte Schlüssel, und als JSON-Literal (maskiert " < > &)
            string currentEngineJson = JsonSerializer.Serialize(SettingValues.NormalizeSearchEngine(settings.SearchEngine));
            bool showFavorites = !isIncognito && settings.IsStartpageFavoritesVisible;
            string shortcutsJson = JsonSerializer.Serialize(settings.StartpageShortcuts ?? new());

            // Erst übersetzen, dann Nutzerdaten (Verknüpfungen) einsetzen – so werden darin keine Platzhalter ersetzt
            string html = PageTemplates.Localized("start", () => PageLocalizer.Apply(RawHtmlTemplate));
            // Theme und Token zuerst einsetzen: danach eingefügte Nutzerdaten (Adressen, Titel) dürfen keine
            // Platzhalter mehr enthalten, die noch ersetzt werden – sonst landet z.B. das Token in einer fremden URL
            html = html.Replace("##THEME_CSS##", ThemeManager.Instance.GetCssVariables());
            html = InternalPageSecurity.InjectToken(html, nonce);
            html = html.Replace("##TITLE##", System.Net.WebUtility.HtmlEncode(Tr.Get(isIncognito ? "Tab_NewTabIncognito" : "Tab_NewTab")));
            html = html.Replace("##CURRENT_ENGINE##", currentEngineJson);
            html = html.Replace("##SHOW_FAVORITES##", showFavorites ? "true" : "false");
            html = html.Replace("##SHORTCUTS_HIDDEN##", showFavorites ? "" : "hidden");
            html = html.Replace("##INCOGNITO_HIDDEN##", isIncognito ? "" : "hidden");

            // "Meistbesucht" aus dem Verlauf (nicht im Inkognito-Modus)
            var mostVisited = isIncognito
                ? new List<MostVisitedSite>()
                : MostVisited.Calculate(
                    HistoryService.Instance.Entries.Select(h => new SuggestionSource(h.Title, h.Url, h.VisitedAt)),
                    (settings.StartpageShortcuts ?? new()).Select(s => s.Url),
                    DateTime.Now);
            string mostVisitedJson = JsonSerializer.Serialize(mostVisited);

            // Eigenes Hintergrundbild
            string wallpaper = settings.StartpageBackgroundPath ?? "";
            bool hasWallpaper = wallpaper.Length > 0 && System.IO.File.Exists(wallpaper);
            html = html.Replace("##WALLPAPER_CLASS##", hasWallpaper ? "has-wallpaper" : "");
            html = html.Replace("##WALLPAPER_VERSION##", hasWallpaper ? System.IO.File.GetLastWriteTimeUtc(wallpaper).Ticks.ToString() : "0");

            // Nutzerdaten zuletzt und in einem Durchgang: ein Titel wie "##MOST_VISITED_JSON##" wird so nicht ersetzt
            html = System.Text.RegularExpressions.Regex.Replace(html, "##(SHORTCUTS_JSON|MOST_VISITED_JSON)##",
                m => m.Groups[1].Value == "SHORTCUTS_JSON" ? shortcutsJson : mostVisitedJson);

            return html;
        }

        private static string RawHtmlTemplate => PageTemplates.Raw("start.html");
    }
}
