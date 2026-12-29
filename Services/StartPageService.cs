using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using EchoBrowser.Models;

namespace EchoBrowser.Services
{
    public static class StartPageService
    {
        public const string StartPageUrl = "echo://start";

        /// <summary>Startseite mit offener Seitenleiste »Anpassen« (die Seite entfernt den Zusatz wieder aus ihrer Adresse).</summary>
        public const string CustomizeUrl = StartPageUrl + "/#anpassen";

        public static string GetStartPageHtml(bool isIncognito = false, string nonce = "")
        {
            var settings = AppSettingsService.Instance.Settings;
            // Landet in einem <script>: nur bekannte Schlüssel, und als JSON-Literal (maskiert " < > &)
            string currentEngineJson = JsonSerializer.Serialize(SettingValues.NormalizeSearchEngine(settings.SearchEngine));
            string shortcutsJson = JsonSerializer.Serialize(settings.StartpageShortcuts ?? new());

            // Erst übersetzen, dann Nutzerdaten (Verknüpfungen) einsetzen – so werden darin keine Platzhalter ersetzt
            string html = PageTemplates.Localized("start", () => PageLocalizer.Apply(RawHtmlTemplate));
            // Theme und Token zuerst einsetzen: danach eingefügte Nutzerdaten (Adressen, Titel) dürfen keine
            // Platzhalter mehr enthalten, die noch ersetzt werden – sonst landet z.B. das Token in einer fremden URL
            html = html.Replace("##THEME_CSS##", ThemeManager.Instance.GetCssVariables());
            html = InternalPageSecurity.InjectToken(html, nonce);
            html = html.Replace("##TITLE##", System.Net.WebUtility.HtmlEncode(Tr.Get(isIncognito ? "Tab_NewTabIncognito" : "Tab_NewTab")));
            html = html.Replace("##CURRENT_ENGINE##", currentEngineJson);
            html = html.Replace("##INCOGNITO_HIDDEN##", isIncognito ? "" : "hidden");
            html = html.Replace("##IS_INCOGNITO##", isIncognito ? "true" : "false");
            // Uhrzeit mit AM/PM oder 24 Stunden wie in Windows eingestellt, nicht nach der Sprache von Echo
            html = html.Replace("##HOUR_CYCLE##", CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('h') ? "h12" : "h23");

            // "Meistbesucht" aus dem Verlauf (nicht im Inkognito-Modus). Immer die größte Anzahl, die Seite zeigt davon so
            // viele wie eingestellt
            var mostVisited = isIncognito
                ? new List<MostVisitedSite>()
                : MostVisited.Calculate(
                    HistoryService.Instance.Entries.Select(h => new SuggestionSource(h.Title, h.Url, h.VisitedAt)),
                    (settings.StartpageShortcuts ?? new()).Select(s => s.Url),
                    DateTime.Now,
                    max: StartPageOptions.MostVisitedCounts[^1]);
            string mostVisitedJson = JsonSerializer.Serialize(mostVisited);
            string layoutJson = StartPageOptions.ToPageJson(settings, isIncognito);

            // Nutzerdaten zuletzt und in einem Durchgang: ein Titel wie "##MOST_VISITED_JSON##" wird so nicht ersetzt
            html = System.Text.RegularExpressions.Regex.Replace(html, "##(SHORTCUTS_JSON|MOST_VISITED_JSON|LAYOUT_JSON)##",
                m => m.Groups[1].Value switch
                {
                    "SHORTCUTS_JSON" => shortcutsJson,
                    "MOST_VISITED_JSON" => mostVisitedJson,
                    _ => layoutJson
                });

            return html;
        }

        private static string RawHtmlTemplate => PageTemplates.Raw("start.html");
    }
}
