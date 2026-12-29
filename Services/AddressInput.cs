using System;

namespace EchoBrowser.Services
{
    public enum AddressTargetKind { StartPage, Settings, Url, Search }

    /// <summary>Ergebnis einer Eingabe in Adressleiste, Startseite oder "In neuem Tab öffnen".</summary>
    public readonly record struct AddressTarget(AddressTargetKind Kind, string Url);

    /// <summary>
    /// Was bedeutet eine Eingabe? Startseite, Einstellungen (auch unter den von Chrome/Edge/Firefox gewohnten
    /// Adressen), eine Webadresse oder eine Suche mit der eingestellten Suchmaschine.
    /// Eine Stelle für Adressleiste, Alt+Enter und Startseite – ohne UI, daher direkt testbar.
    /// </summary>
    public static class AddressInput
    {
        /// <summary>
        /// Zeigt dieser Tab Echos Startseite? about:blank gehört ausdrücklich nicht dazu: Ein Fenster, das eine Webseite
        /// mit window.open('') öffnet, hat genau diese Adresse, und die Seite kann dort beliebigen Inhalt anzeigen.
        /// Mit leerer Adressleiste und Echo-Symbol sähe eine Fälschung sonst aus wie die echte Startseite.
        /// </summary>
        public static bool IsStartPage(string? url) =>
            string.IsNullOrWhiteSpace(url) ||
            InternalPages.Is(url, InternalPages.Start) ||
            InternalPages.Is(url, InternalPages.NewTab);

        /// <summary>Eingaben, die die Startseite öffnen (about:blank tippt man für eine leere Seite).</summary>
        private static bool OpensStartPage(string input) =>
            IsStartPage(input) || input.Equals("about:blank", StringComparison.OrdinalIgnoreCase);

        public static bool IsSettingsAlias(string input) =>
            InternalPages.Is(input, InternalPages.Settings) ||
            input.Equals("about:settings", StringComparison.OrdinalIgnoreCase) ||
            input.Equals("about:preferences", StringComparison.OrdinalIgnoreCase) ||
            input.Equals("chrome://settings", StringComparison.OrdinalIgnoreCase) ||
            input.Equals("edge://settings", StringComparison.OrdinalIgnoreCase) ||
            input.Equals("settings", StringComparison.OrdinalIgnoreCase);

        private static readonly HashSet<string> ExtensionAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ExtensionManagerPage.Url, "chrome://extensions", "edge://extensions", "about:addons"
        };

        /// <summary>Eingabe auflösen; die Suche nutzt die eingestellte Suchmaschine.</summary>
        public static AddressTarget Resolve(string input) =>
            Resolve(input, AppSettingsService.Instance.GetSearchUrl);

        /// <param name="searchUrl">Baut die Such-URL für einen Suchbegriff (Tests übergeben eine feste Suchmaschine).</param>
        public static AddressTarget Resolve(string input, Func<string, string> searchUrl)
        {
            string target = (input ?? "").Trim();
            if (OpensStartPage(target)) return new(AddressTargetKind.StartPage, StartPageService.StartPageUrl);
            if (IsSettingsAlias(target)) return new(AddressTargetKind.Settings, SettingsPageService.SettingsPageUrl);

            if (ExtensionAliases.Contains(target.TrimEnd('/'))) return new(AddressTargetKind.Url, ExtensionManagerPage.Url);

            // Erkennung von Adressen: UrlHelper.ToNavigableUrl
            return UrlHelper.ToNavigableUrl(target) is { } url
                ? new(AddressTargetKind.Url, url)
                : new(AddressTargetKind.Search, searchUrl(target));
        }
    }
}
