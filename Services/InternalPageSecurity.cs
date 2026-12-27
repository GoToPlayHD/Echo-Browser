using System;
using System.Security.Cryptography;
using System.Text.Json;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Schützt die Host-Bridge (WebMessageReceived) vor fremden Webseiten.
    /// Jede Webseite kann window.chrome.webview.postMessage aufrufen – deshalb
    /// werden privilegierte Nachrichten nur von den internen Seiten (Startseite,
    /// Einstellungen) akzeptiert, die ein pro Sitzung zufällig erzeugtes Token mitsenden.
    /// </summary>
    public static class InternalPageSecurity
    {
        public const string TokenPlaceholder = "##ECHO_BRIDGE_TOKEN##";
        public const string TokenPropertyName = "__echoToken";

        /// <summary>Zufälliges Token, nur in den unter echo:// ausgelieferten internen Seiten enthalten.</summary>
        public static string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        /// <summary>Nachrichten, die von Chrome-Web-Store-Seiten gesendet werden dürfen.</summary>
        private static readonly string[] WebStoreMessageTypes = { "installExtensionFromWebStore" };

        /// <summary>
        /// Prüft, ob eine Nachricht vom internen Echo-Dokument stammt: Quelle muss eine
        /// echo://-Seite sein und das Token muss passen.
        /// </summary>
        public static bool IsTrustedInternalMessage(string? source, JsonElement root)
        {
            if (!IsInternalPageSource(source)) return false;
            if (!root.TryGetProperty(TokenPropertyName, out var tokenEl) || tokenEl.ValueKind != JsonValueKind.String) return false;

            string? token = tokenEl.GetString();
            if (token == null) return false;

            return CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(token),
                System.Text.Encoding.UTF8.GetBytes(Token));
        }

        /// <summary>Darf die Nachricht dieses Typs von der angegebenen (externen) Quelle kommen?</summary>
        public static bool IsAllowedFromWebStore(string? source, string type)
        {
            return Array.IndexOf(WebStoreMessageTypes, type) >= 0 && IsWebStorePage(source);
        }

        /// <summary>Seite des Chrome Web Store (neue Adresse oder der alte Store unter chrome.google.com/webstore).</summary>
        public static bool IsWebStorePage(string? source)
        {
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri)) return false;
            if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;

            if (uri.Host.Equals("chromewebstore.google.com", StringComparison.OrdinalIgnoreCase))
                return true;

            // Alter Store unter chrome.google.com/webstore
            return uri.Host.Equals("chrome.google.com", StringComparison.OrdinalIgnoreCase) &&
                   uri.AbsolutePath.StartsWith("/webstore", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsInternalPageSource(string? source)
        {
            // Interne Seiten werden ausschließlich unter echo:// ausgeliefert (MainWindow.InternalPages.cs).
            // Alles andere – Webseiten, Dateien, Erweiterungen, about:blank, data: – ist nie intern.
            // Das eigentliche Vertrauen kommt zusätzlich erst durch das Token zustande.
            return InternalPages.IsInternalUrl(source);
        }

        public const string NoncePlaceholder = "##CSP_NONCE##";

        /// <summary>Einmalwert, der die eigenen Skripte einer ausgelieferten Seite kennzeichnet (siehe <see cref="Headers"/>).</summary>
        public static string NewNonce() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));

        /// <summary>
        /// Setzt Token und Skript-Kennzeichen in das HTML-Template einer internen Seite ein. Vor den Nutzerdaten aufrufen:
        /// Was danach eingesetzt wird, bekommt weder das eine noch das andere.
        /// </summary>
        public static string InjectToken(string html, string nonce = "") =>
            html.Replace(TokenPlaceholder, Token).Replace(NoncePlaceholder, nonce);

        /// <summary>
        /// Antwort-Header der internen Seiten. Zweite Verteidigungslinie: Selbst wenn ein Seitentitel oder eine Adresse
        /// einmal unzureichend maskiert wäre, liefe dadurch kein Skript (nur Skripte mit dem Kennzeichen dieser Antwort),
        /// und es ließen sich keine Daten nach außen schicken. Außerdem nie in fremden Seiten einbettbar.
        /// </summary>
        public static string Headers(string nonce) => string.Join("\r\n",
            "Content-Type: text/html; charset=utf-8",
            "Cache-Control: no-store",
            "Content-Security-Policy: default-src 'none'; " +
                $"script-src 'nonce-{nonce}'; style-src 'unsafe-inline'; img-src {InternalPages.Scheme}: data:; " +
                "base-uri 'none'; form-action 'none'; frame-ancestors 'none'",
            "X-Content-Type-Options: nosniff",
            "X-Frame-Options: DENY",
            "Cross-Origin-Opener-Policy: same-origin",
            "Cross-Origin-Resource-Policy: same-origin",
            "Referrer-Policy: no-referrer");
    }
}
