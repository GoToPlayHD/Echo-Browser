using System;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Regeln dafür, wohin Webseiten einen Tab führen dürfen und wann die Adressleiste ein Ziel schon vor dem Laden
    /// zeigen darf. Eine Stelle für alle Fenster, ohne UI – direkt testbar.
    /// <para>
    /// Grundsatz: Jede Webseite ist potenziell bösartig. Was eine Seite auslöst, bekommt keine Rechte, die sie selbst
    /// nicht hätte – weder interne Seiten (echo://) noch Schemata, die Chromium Webseiten verbietet (data:, file:).
    /// </para>
    /// </summary>
    public static class NavigationPolicy
    {
        public static bool IsWebUrl(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.Host.Length > 0;

        /// <summary>
        /// Darf die Hauptseite eines Tabs auf eine interne Seite wechseln? Nur wenn Echo selbst die Navigation gestartet
        /// hat, wenn sie von einer internen Seite kommt oder wenn es Zurück/Vor/Neu laden ist. Eine Webseite könnte sonst
        /// die Einstellungen öffnen und den Nutzer dort zu Klicks verleiten. Weiterleitungen eines Servers auf echo://
        /// sind nie erlaubt, auch wenn Echo die ursprüngliche Adresse geöffnet hat.
        /// </summary>
        /// <param name="committedUrl">Adresse der Seite, die gerade im Tab steht.</param>
        public static bool MayOpenInternalPage(string? committedUrl, bool startedByEcho, bool isRedirect, bool isHistoryOrReload)
        {
            if (isRedirect) return false;
            return startedByEcho || isHistoryOrReload || InternalPages.IsInternalUrl(committedUrl);
        }

        /// <summary>
        /// Gehört die gemeldete Navigation zu der, die Echo gerade gestartet hat? Verglichen werden Schema, Host und Port
        /// (Chromium ergänzt Schrägstriche und wandelt Umlaute um). Ohne den Vergleich könnte eine Seite ihre eigene
        /// Navigation unterschieben und die Adressleiste eine fremde Adresse zeigen lassen.
        /// </summary>
        public static bool IsExpectedTarget(string? expectedUrl, string? actualUrl)
        {
            if (string.IsNullOrEmpty(expectedUrl) || string.IsNullOrEmpty(actualUrl)) return false;
            if (string.Equals(expectedUrl.TrimEnd('/'), actualUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) return true;
            if (!Uri.TryCreate(expectedUrl, UriKind.Absolute, out var expected) ||
                !Uri.TryCreate(actualUrl, UriKind.Absolute, out var actual)) return false;
            if (expected.Host.Length == 0) return expected.AbsoluteUri == actual.AbsoluteUri;
            if (!string.Equals(expected.IdnHost, actual.IdnHost, StringComparison.OrdinalIgnoreCase)) return false;

            // Chromium hebt http auf https an (HSTS, automatische Aufwertung) – dann gelten die Standard-Ports
            bool upgraded = expected.Scheme == Uri.UriSchemeHttp && actual.Scheme == Uri.UriSchemeHttps &&
                            expected.IsDefaultPort && actual.IsDefaultPort;
            return upgraded || (expected.Scheme == actual.Scheme && expected.Port == actual.Port);
        }

        /// <summary>
        /// Darf Echo diese Adresse, die von einer Webseite stammt (blockiertes Popup, Quelle eines Downloads), später
        /// selbst öffnen? Für Navigationen durch das Programm gelten Chromiums Sperren für Seiten nicht.
        /// </summary>
        public static bool MayOpenFromWebContent(string? url) => IsWebUrl(url);

        /// <summary>Dürfen Seiten dieser Adresse Nachrichten an Echo schicken? Nur interne Seiten und der Web Store.</summary>
        public static bool MayUseHostBridge(string? url) =>
            InternalPages.IsInternalUrl(url) || InternalPageSecurity.IsWebStorePage(url);
    }
}
