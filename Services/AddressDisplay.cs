using System;

namespace EchoBrowser.Services
{
    /// <summary>Teile einer Webadresse für die Anzeige ohne Fokus: Schema gedimmt, Host betont, Rest gedimmt.</summary>
    public readonly record struct AddressParts(string Prefix, string Host, string Rest);

    /// <summary>
    /// Adresse so anzeigen, dass immer erkennbar ist, auf welcher Website man ist. Die Teile kommen aus der zerlegten
    /// Adresse, nicht aus einer Textsuche – sonst ließe sich über »https://bank.example@boese.example« oder einen sehr
    /// langen Host eine fremde Website vortäuschen.
    /// </summary>
    public static class AddressDisplay
    {
        private const string Ellipsis = "…";

        /// <summary>
        /// Adresse ohne Benutzername und Passwort ("https://name:geheim@host/" → "https://host/"). Für Adressleiste,
        /// Verlauf und Lesezeichen: Zugangsdaten gehören dort nicht hin, und vor dem @ steht oft eine Täuschung.
        /// </summary>
        public static string WithoutCredentials(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length == 0) return url;
            int authority = url.IndexOf("//", StringComparison.Ordinal);
            if (authority < 0) return url;
            int start = authority + 2;
            int end = url.IndexOfAny(new[] { '/', '?', '#', '\\' }, start);
            if (end < 0) end = url.Length;
            int at = url.LastIndexOf('@', end - 1, end - start);
            return at < 0 ? url : url[..start] + url[(at + 1)..];
        }

        /// <summary>Zerlegte Webadresse oder null, wenn sie als Text gezeigt werden soll (interne Seiten, Dateien …).</summary>
        public static AddressParts? Split(string url)
        {
            if (!NavigationPolicy.IsWebUrl(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;

            string host = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
            string clean = WithoutCredentials(url);
            int pathStart = clean.IndexOfAny(new[] { '/', '?', '#', '\\' }, clean.IndexOf("//", StringComparison.Ordinal) + 2);
            string rest = pathStart < 0 ? "" : clean[pathStart..];
            return new AddressParts(uri.Scheme + "://", host, rest == "/" ? "" : rest);
        }

        /// <summary>
        /// Passt der Host nicht in die Adressleiste, wird er vorne gekürzt: Das Ende mit der eigentlichen Domain
        /// ("…anmeldung.boese.example") bleibt immer sichtbar.
        /// </summary>
        /// <param name="measure">Breite eines Textes in der Schrift der Adressleiste.</param>
        public static string FitHost(string host, double available, Func<string, double> measure)
        {
            if (available <= 0 || measure(host) <= available) return host;

            // Binäre Suche nach dem längsten Ende, das noch passt
            int low = 0, high = host.Length;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (measure(Ellipsis + host[middle..]) <= available) high = middle;
                else low = middle + 1;
            }
            return Ellipsis + host[low..];
        }
    }
}
