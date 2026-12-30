using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using EchoBrowser.Models;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Zugriff einer Erweiterung auf Websites. WebView2 hat dafür keine Schnittstelle, es gilt allein das Manifest. Echo
    /// ändert deshalb die Angaben zu Websites in seiner entpackten Kopie und lädt die Erweiterung neu.
    /// <para>
    /// Das ist auch nötig, damit »activeTab« wirkt: Chrome gibt der Erweiterung beim Klick auf ihr Symbol die geöffnete
    /// Seite frei. Diesen Klick gibt es in WebView2 nicht, solche Erweiterungen könnten nie eine Seite lesen. Echo fragt
    /// beim ersten Mal nach (MainWindow.Extensions.cs) und trägt die Antwort hier ein.
    /// </para>
    /// </summary>
    public static class ExtensionAccess
    {
        /// <summary>Unverändertes Manifest neben dem geänderten – Grundlage für jede weitere Änderung.</summary>
        internal const string OriginalFileName = "echo-manifest.json";

        private const string AllUrls = "<all_urls>";
        private static readonly string[] AccessProperties = { "permissions", "host_permissions", "optional_permissions", "optional_host_permissions", "content_scripts" };

        /// <summary>
        /// Festlegung des Nutzers ins Manifest eintragen. Gibt zurück, ob sich das Manifest geändert hat; wirft, wenn es sich
        /// nicht lesen oder schreiben lässt.
        /// </summary>
        public static bool Apply(string extensionFolder, ExtensionSiteAccess? access)
        {
            string manifestPath = Path.Combine(extensionFolder, "manifest.json");
            string originalPath = Path.Combine(extensionFolder, OriginalFileName);
            bool isUntouched = access == null || (access.Mode == ExtensionSiteAccess.Requested && access.Sites.Count == 0);
            if (isUntouched && !File.Exists(originalPath)) return false;

            var manifest = ExtensionManifest.Read(manifestPath) ?? throw new InvalidDataException("manifest.json");
            string before = ExtensionManifest.ToText(manifest);
            // Zuerst sichern: Bricht es danach ab, ist nichts verloren
            if (!File.Exists(originalPath)) AtomicFile.WriteAllText(originalPath, before);
            var original = ExtensionManifest.Read(originalPath) ?? throw new InvalidDataException(OriginalFileName);

            foreach (string property in AccessProperties)
            {
                manifest.Remove(property);
                if (original[property] is { } value) manifest[property] = value.DeepClone();
            }
            if (!isUntouched) Change(manifest, access!);

            string after = ExtensionManifest.ToText(manifest);
            if (after != before) AtomicFile.WriteAllText(manifestPath, after);
            if (isUntouched) File.Delete(originalPath);
            return after != before;
        }

        /// <summary>
        /// Festlegung aus dem geänderten Manifest ablesen, falls die Datei damit verloren ging. Null: Es gibt keine. Passt nichts
        /// genau, gilt die engste.
        /// </summary>
        /// <param name="saved">Festlegung aus der Sicherung. Führt sie zum selben Manifest, ist sie es: Raten ließe sich nur die Wirkung.</param>
        public static ExtensionSiteAccess? Recover(string extensionFolder, ExtensionSiteAccess? saved = null)
        {
            string originalPath = Path.Combine(extensionFolder, OriginalFileName);
            if (!File.Exists(originalPath)) return null;
            var original = ExtensionManifest.Read(originalPath) ?? throw new InvalidDataException(OriginalFileName);
            var manifest = ExtensionManifest.Read(Path.Combine(extensionFolder, "manifest.json")) ?? throw new InvalidDataException("manifest.json");

            if (saved != null && Fits(saved)) return saved;
            var hosts = HostPatterns(manifest).Where(p => p != AllUrls).ToList();
            var added = hosts.Except(HostPatterns(original), StringComparer.Ordinal);
            var restricted = Normalize(hosts.Count > 0 ? ExtensionSiteAccess.OnlySites : ExtensionSiteAccess.OnClick, hosts.Select(ExtensionPermissions.HostOfPattern));
            return new[] { restricted, Normalize(ExtensionSiteAccess.Requested, added.Select(ExtensionPermissions.HostOfPattern)), Normalize(ExtensionSiteAccess.All, null) }
                .FirstOrDefault(Fits) ?? restricted;

            bool Fits(ExtensionSiteAccess access)
            {
                var changed = (JsonObject)original.DeepClone();
                Change(changed, access);
                return AccessProperties.All(p => JsonNode.DeepEquals(Reread(changed[p]), Reread(manifest[p])));
            }

            // Eingetragenes und Gelesenes vergleicht DeepEquals sonst nicht als gleich
            static JsonNode? Reread(JsonNode? node) => node == null ? null : JsonNode.Parse(node.ToJsonString());
        }

        private static void Change(JsonObject manifest, ExtensionSiteAccess access)
        {
            switch (access.Mode)
            {
                case ExtensionSiteAccess.All:
                    AddHosts(manifest, new[] { AllUrls });
                    break;
                case ExtensionSiteAccess.Requested:
                    // Was die Erweiterung verlangt, bleibt unverändert; dazu kommen nur die einzeln erlaubten Websites
                    AddHosts(manifest, access.Sites.Select(PatternFor));
                    break;
                default:
                    RestrictTo(manifest, access.Sites);
                    break;
            }
        }

        private static void RestrictTo(JsonObject manifest, IReadOnlyList<string> sites)
        {
            foreach (string property in new[] { "permissions", "host_permissions", "optional_permissions" }) RemoveHosts(manifest, property);
            // Sonst blieben früher erteilte Rechte wirksam
            manifest.Remove("optional_host_permissions");
            AddHosts(manifest, sites.Select(PatternFor));

            if (manifest["content_scripts"] is not JsonArray scripts) return;
            foreach (var script in scripts.OfType<JsonObject>().ToList())
            {
                var matches = Strings(script["matches"]).SelectMany(pattern => Intersect(pattern, sites)).Distinct(StringComparer.Ordinal).ToList();
                if (matches.Count == 0) scripts.Remove(script);
                else script["matches"] = new JsonArray(matches.Select(m => (JsonNode)m!).ToArray());
            }
            if (scripts.Count == 0) manifest.Remove("content_scripts");
        }

        /// <summary>Manifest V3 führt Websites getrennt, V2 zusammen mit den übrigen Berechtigungen.</summary>
        private static string HostProperty(JsonObject manifest) =>
            manifest["manifest_version"] is JsonValue version && version.TryGetValue(out int number) && number >= 3 ? "host_permissions" : "permissions";

        private static void AddHosts(JsonObject manifest, IEnumerable<string> patterns)
        {
            string property = HostProperty(manifest);
            var list = Strings(manifest[property]).Concat(patterns).Distinct(StringComparer.Ordinal).ToList();
            if (list.Count > 0) manifest[property] = new JsonArray(list.Select(p => (JsonNode)p!).ToArray());
        }

        private static void RemoveHosts(JsonObject manifest, string property)
        {
            if (manifest[property] is not JsonArray list) return;
            manifest[property] = new JsonArray(Strings(list).Where(p => !ExtensionPermissions.LooksLikeHostPattern(p)).Select(p => (JsonNode)p!).ToArray());
        }

        /// <summary>Muster des Inhaltsskripts auf die erlaubten Websites einengen; der Pfad bleibt, wie er war.</summary>
        private static IEnumerable<string> Intersect(string pattern, IReadOnlyList<string> sites)
        {
            string? host = pattern == AllUrls ? "*" : ExtensionPermissions.HostOfPattern(pattern);
            if (host == null) yield break;

            string path = pattern == AllUrls ? "/*" : PathOfPattern(pattern);
            string scheme = pattern == AllUrls ? "*" : pattern[..pattern.IndexOf("://", StringComparison.Ordinal)];
            foreach (string site in sites)
            {
                string bare = host.StartsWith("*.", StringComparison.Ordinal) ? host[2..] : host;
                if (IsSameOrSubdomain(bare, site)) yield return pattern;            // das Skript will weniger als erlaubt
                else if (host == "*" || (host.StartsWith("*.", StringComparison.Ordinal) && IsSameOrSubdomain(site, bare)))
                {
                    yield return $"{scheme}://{HostPattern(site)}{path}";           // erlaubt ist weniger, als das Skript will
                }
            }
        }

        private static string PathOfPattern(string pattern)
        {
            int slash = pattern.IndexOf('/', pattern.IndexOf("://", StringComparison.Ordinal) + 3);
            return slash < 0 ? "/*" : pattern[slash..];
        }

        private static bool IsSameOrSubdomain(string host, string site) =>
            host.Equals(site, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + site, StringComparison.OrdinalIgnoreCase);

        internal static string PatternFor(string site) => $"*://{HostPattern(site)}/*";

        // »*.example.org« schließt example.org selbst ein; Adressen aus Zahlen und Namen im Heimnetz haben keine Unterdomains
        private static string HostPattern(string site) => IPAddress.TryParse(site.Trim('[', ']'), out _) || !site.Contains('.') ? site : "*." + site;

        /// <summary>Hostname aus einer Eingabe wie »https://www.example.org/seite«, oder null.</summary>
        public static string? NormalizeSite(string? input)
        {
            string text = (input ?? "").Trim();
            if (text.StartsWith("*.", StringComparison.Ordinal)) text = text[2..];
            if (text.Length == 0 || text.Length > 300) return null;
            if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
            if (!NavigationPolicy.IsWebUrl(text) || !Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;

            string host = uri.IdnHost.ToLowerInvariant();
            if (uri.HostNameType == UriHostNameType.IPv6) host = $"[{host}]";
            if (host.StartsWith("www.", StringComparison.Ordinal) && host.Count(c => c == '.') > 1) host = host[4..];
            return host.Contains('*') || Uri.CheckHostName(host.Trim('[', ']')) == UriHostNameType.Unknown ? null : host;
        }

        /// <summary>Eingaben prüfen, Doppelte und Ungültiges entfernen (Werte kommen von einer Seite oder aus settings.json).</summary>
        public static ExtensionSiteAccess Normalize(string? mode, IEnumerable<string?>? sites) => new()
        {
            Mode = SettingValues.Match(ExtensionSiteAccess.Modes, mode) ?? ExtensionSiteAccess.Requested,
            Sites = (sites ?? Array.Empty<string>()).Select(NormalizeSite).OfType<string>().Distinct(StringComparer.Ordinal).Take(200).ToList()
        };

        /// <summary>
        /// Chromium merkt sich, welche Websites eine Erweiterung schon lesen durfte. Verlangt sie Websites auch »optional«, behält
        /// sie ein zurückgenommenes Recht, sobald ihr eigenes Manifest wieder gilt. Dann muss sie erst einmal ohne laufen.
        /// </summary>
        public static bool WouldKeepGranted(string extensionFolder, ExtensionSiteAccess previous, ExtensionSiteAccess wanted)
        {
            if (wanted.Mode != ExtensionSiteAccess.Requested) return false; // sonst fehlt das Optionale im Manifest ohnehin
            if (previous.Mode != ExtensionSiteAccess.All && !previous.Sites.Except(wanted.Sites, StringComparer.Ordinal).Any()) return false;
            var original = TryRead(extensionFolder, OriginalFileName) ?? TryRead(extensionFolder, "manifest.json");
            return original == null || OptionalHostPatterns(original).Any();
        }

        /// <summary>
        /// Muss Echo vor dem Öffnen nachfragen? Ja, wenn die Erweiterung diese Seite gern lesen würde (activeTab, oder der
        /// Nutzer hat sie eingeschränkt), es aber nicht darf.
        /// </summary>
        public static bool NeedsConsent(string extensionFolder, string? pageUrl)
        {
            if (!NavigationPolicy.IsWebUrl(pageUrl) || TryRead(extensionFolder, "manifest.json") is not { } manifest) return false;
            var uri = new Uri(pageUrl!);
            if (HostPatterns(manifest).Any(p => Matches(p, uri))) return false;

            var original = TryRead(extensionFolder, OriginalFileName) ?? manifest;
            return Strings(original["permissions"]).Contains("activeTab") || HostPatterns(original).Any(p => Matches(p, uri)) ||
                   Lost(OptionalHostPatterns) || Lost(ScriptPatterns);

            // Vor der Einschränkung erlaubt oder erbeten, jetzt nicht mehr
            bool Lost(Func<JsonObject, IEnumerable<string>> patterns) =>
                patterns(original).Any(p => Matches(p, uri)) && !patterns(manifest).Any(p => Matches(p, uri));
        }

        /// <summary>
        /// Darf Echo der Erweiterung ein Bild dieser Seite geben? Wie in Chrome: Sie verlangt activeTab, und der Nutzer hat die
        /// Website freigegeben. (Chromium selbst erlaubt es ohne echten Klick nur bei Zugriff auf alle Websites.)
        /// </summary>
        public static bool MayCapture(string extensionFolder, string? pageUrl)
        {
            if (!NavigationPolicy.IsWebUrl(pageUrl) || TryRead(extensionFolder, "manifest.json") is not { } manifest) return false;
            var uri = new Uri(pageUrl!);
            return Strings(manifest["permissions"]).Contains("activeTab") && HostPatterns(manifest).Any(p => Matches(p, uri));
        }

        /// <summary>
        /// Was die Erweiterung von sich aus verlangt: gar keine Websites, nur die geöffnete Seite, bestimmte, alle – oder sie
        /// fragt selbst danach (optional).
        /// </summary>
        public static string RequestedKind(JsonElement original)
        {
            var summary = ExtensionPermissions.Describe(original);
            if (summary.AllSites) return "all";
            if (summary.Sites.Count > 0) return "sites";
            if (ExtensionPermissions.HasPermission(original, "activeTab")) return "click";
            return ExtensionPermissions.HasOptionalHosts(original) ? "optional" : "none";
        }

        private static IEnumerable<string> OptionalHostPatterns(JsonObject manifest) =>
            Strings(manifest["optional_permissions"]).Concat(Strings(manifest["optional_host_permissions"])).Where(ExtensionPermissions.LooksLikeHostPattern);

        private static IEnumerable<string> ScriptPatterns(JsonObject manifest) =>
            manifest["content_scripts"] is JsonArray scripts ? scripts.OfType<JsonObject>().SelectMany(script => Strings(script["matches"])) : Enumerable.Empty<string>();

        private static IEnumerable<string> HostPatterns(JsonObject manifest) =>
            Strings(manifest["permissions"]).Concat(Strings(manifest["host_permissions"])).Where(ExtensionPermissions.LooksLikeHostPattern);

        internal static bool Matches(string pattern, Uri uri)
        {
            if (pattern == AllUrls) return true;
            int schemeEnd = pattern.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd <= 0) return false;
            string scheme = pattern[..schemeEnd];
            if (scheme != "*" && !scheme.Equals(uri.Scheme, StringComparison.OrdinalIgnoreCase)) return false;

            if (ExtensionPermissions.HostOfPattern(pattern)?.Trim('[', ']') is not { } host) return false;
            string page = uri.IdnHost.Trim('[', ']');
            return host == "*" || (host.StartsWith("*.", StringComparison.Ordinal)
                ? IsSameOrSubdomain(page, host[2..])
                : host.Equals(page, StringComparison.OrdinalIgnoreCase));
        }

        private static JsonObject? TryRead(string extensionFolder, string file)
        {
            string path = Path.Combine(extensionFolder, file);
            try
            {
                return File.Exists(path) ? ExtensionManifest.Read(path) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Log.Warn($"{file} einer Erweiterung nicht lesbar", ex);
                return null;
            }
        }

        private static IEnumerable<string> Strings(JsonNode? node) =>
            node is JsonArray list ? list.OfType<JsonValue>().Select(v => v.TryGetValue(out string? s) ? s : null).OfType<string>() : Enumerable.Empty<string>();
    }
}
