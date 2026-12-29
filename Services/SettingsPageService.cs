using System;
using System.Text.Json;
using EchoBrowser.Models;

namespace EchoBrowser.Services
{
    public static class SettingsPageService
    {
        public const string SettingsPageUrl = "echo://settings";

        public static string GetSettingsPageHtml(AppSettings settings, string webViewVersion = "120.0", string appVersion = "1.2", object? initialUpdateStatus = null, string nonce = "")
        {
            string settingsJson = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = false });
            string updateStatusJson = initialUpdateStatus != null
                ? JsonSerializer.Serialize(initialUpdateStatus, new JsonSerializerOptions { WriteIndented = false })
                : "null";

            // Erst übersetzen, dann Nutzerdaten (Einstellungen) einsetzen – so werden darin keine Platzhalter ersetzt
            string html = PageTemplates.Localized("settings", () => PageLocalizer.Apply(RawHtmlTemplate));
            // Theme und Token zuerst einsetzen: danach eingefügte Nutzerdaten (Adressen, Titel) dürfen keine
            // Platzhalter mehr enthalten, die noch ersetzt werden – sonst landet z.B. das Token in einer fremden URL
            html = html.Replace("##THEME_CSS##", ThemeManager.Instance.GetCssVariables());
            html = html.Replace("##PRESET_PREVIEW_CSS##", string.Join('\n', Enum.GetValues<ThemePreset>().Select(PreviewRule)));
            html = InternalPageSecurity.InjectToken(html, nonce);
            html = html.Replace("##UPDATE_STATUS_JSON##", updateStatusJson);
            html = html.Replace("##WEBVIEW_VERSION##", webViewVersion);
            html = html.Replace("##APP_VERSION##", appVersion);
            html = html.Replace("##START_BACKGROUND_STATUS##", System.Net.WebUtility.HtmlEncode(StartBackgroundStatus(settings)));
            bool isDefault = DefaultBrowserService.IsDefault();
            html = html.Replace("##DEFAULT_BROWSER_STATUS##", System.Net.WebUtility.HtmlEncode(
                Tr.Get(isDefault ? "Settings_DefaultBrowserIs" : "Settings_DefaultBrowserIsNot")));
            html = html.Replace("##DEFAULT_BROWSER_HIDDEN##", isDefault ? "hidden" : "");
            // Einstellungen (mit Nutzertexten) zuletzt, damit darin keine Platzhalter mehr ersetzt werden
            html = html.Replace("##SETTINGS_JSON##", settingsJson);

            return html;
        }

        private static string PreviewRule(ThemePreset preset)
        {
            var (first, second) = ThemePalettes.Preview(preset);
            return $".theme-dot[data-preset=\"{preset}\"] {{ background: linear-gradient(135deg, {ThemeManager.ToHex(first)} 50%, {ThemeManager.ToHex(second)} 50%); }}";
        }

        /// <summary>Statuszeile zum Hintergrund der Startseite: Dateiname des Bildes oder was stattdessen zu sehen ist.</summary>
        public static string StartBackgroundStatus(AppSettings settings) => StartPageOptions.ActiveBackground(settings) switch
        {
            StartPageOptions.ImageBackground => Tr.Format("Settings_StartBackgroundSet", System.IO.Path.GetFileName(settings.StartpageBackgroundPath)),
            StartPageOptions.DefaultBackground => Tr.Get("Settings_StartBackgroundNone"),
            var other => Tr.Format("Settings_StartBackgroundOther", Tr.Get("Start_Background" + char.ToUpperInvariant(other[0]) + other[1..]))
        };

        private static string RawHtmlTemplate => PageTemplates.Raw("settings.html");
    }
}
