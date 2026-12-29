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
        private static readonly string[] AccessProperties = { "permissions", "host_permissions", "optional_host_permissions", "content_scripts" };

        /// <summary>Festlegung des Nutzers ins Manifest eintragen. Gibt zurück, ob sich das Manifest geändert hat.</summary>
        public static bool Apply(string extensionFolder, ExtensionSiteAccess? access)
        {
            string manifestPath = Path.Combine(extensionFolder, "manifest.json");
            string originalPath = Path.Combine(extensionFolder, OriginalFileName);
            bool isRequested = access == null || access.Mode == ExtensionSiteAccess.Requested;
            if (isRequested && !File.Exists(originalPath)) return false;

            if (Read(manifestPath) is not { } manifest) return false;
            string before = ExtensionCompat.ManifestText(manifest);
            // Zuerst sichern: Bricht es danach ab, ist nichts verloren
            if (!File.Exists(originalPath)) AtomicFile.WriteAllText(originalPath, before);
            if (Read(originalPath) is not { } original) return false;

            foreach (string property in AccessProperties)
            {
                manifest.Remove(property);
                if (original[property] is { } value) manifest[property] = value.DeepClone();
            }
            if (!isRequested) Restrict(manifest, access!);

            string after = ExtensionCompat.ManifestText(manifest);
            if (after != before) AtomicFile.WriteAllText(manifestPath, after);
            if (isRequested) File.Delete(originalPath);
            return after != before;
        }

        private static void Restrict(JsonObject manifest, ExtensionSiteAccess access)
        {
            if (access.Mode == ExtensionSiteAccess.All)
            {
                AddHosts(manifest, new[] { AllUrls });
                return;
            }

            var allowed = access.Mode == ExtensionSiteAccess.OnlySites ? access.Sites.Select(PatternFor).ToList() : new List<string>();
            RemoveHosts(manifest);
            // Sonst blieben früher erteilte Rechte wirksam
            manifest.Remove("optional_host_permissions");
            AddHosts(manifest, allowed);

            if (manifest["content_scripts"] is not JsonArray scripts) return;
            foreach (var script in scripts.OfType<JsonObject>().ToList())
            {
                var matches = Strings(script["matches"]).SelectMany(pattern => Intersect(pattern, access.Mode == ExtensionSiteAccess.OnlySites ? access.Sites : new List<string>()))
                    .Distinct(StringComparer.Ordinal).ToList();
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

        private static void RemoveHosts(JsonObject manifest)
        {
            foreach (string property in new[] { "permissions", "host_permissions" })
            {
                if (manifest[property] is JsonArray list)
                {
                    manifest[property] = new JsonArray(Strings(list).Where(p => !ExtensionPermissions.LooksLikeHostPattern(p)).Select(p => (JsonNode)p!).ToArray());
                }
            }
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
        /// Muss Echo vor dem Öffnen nachfragen? Ja, wenn die Erweiterung diese Seite gern lesen würde (activeTab, oder der
        /// Nutzer hat sie eingeschränkt), es aber nicht darf.
        /// </summary>
        public static bool NeedsConsent(string extensionFolder, string? pageUrl)
        {
            if (!NavigationPolicy.IsWebUrl(pageUrl) || Read(Path.Combine(extensionFolder, "manifest.json")) is not { } manifest) return false;
            var uri = new Uri(pageUrl!);
            if (HostPatterns(manifest).Any(p => Matches(p, uri))) return false;

            var original = Read(Path.Combine(extensionFolder, OriginalFileName)) ?? manifest;
            return Strings(original["permissions"]).Contains("activeTab") || HostPatterns(original).Any(p => Matches(p, uri));
        }

        /// <summary>Was die Erweiterung von sich aus verlangt: gar keine Websites, nur die geöffnete Seite, bestimmte oder alle.</summary>
        public static string RequestedKind(JsonElement original)
        {
            var summary = ExtensionPermissions.Describe(original);
            if (summary.AllSites) return "all";
            if (summary.Sites.Count > 0) return "sites";
            return ExtensionPermissions.HasPermission(original, "activeTab") ? "click" : "none";
        }

        private static IEnumerable<string> HostPatterns(JsonObject manifest) =>
            Strings(manifest["permissions"]).Concat(Strings(manifest["host_permissions"])).Where(ExtensionPermissions.LooksLikeHostPattern);

        internal static bool Matches(string pattern, Uri uri)
        {
            if (pattern == AllUrls) return true;
            int schemeEnd = pattern.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd <= 0) return false;
            string scheme = pattern[..schemeEnd];
            if (scheme != "*" && !scheme.Equals(uri.Scheme, StringComparison.OrdinalIgnoreCase)) return false;

            string? host = ExtensionPermissions.HostOfPattern(pattern);
            if (host == null) return false;
            return host == "*" || (host.StartsWith("*.", StringComparison.Ordinal)
                ? IsSameOrSubdomain(uri.IdnHost, host[2..])
                : host.Equals(uri.IdnHost, StringComparison.OrdinalIgnoreCase));
        }

        private static JsonObject? Read(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
                return JsonNode.Parse(File.ReadAllText(path), documentOptions: options)?.AsObject();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                Log.Warn($"{Path.GetFileName(path)} einer Erweiterung nicht lesbar", ex);
                return null;
            }
        }

        private static IEnumerable<string> Strings(JsonNode? node) =>
            node is JsonArray list ? list.OfType<JsonValue>().Select(v => v.TryGetValue(out string? s) ? s : null).OfType<string>() : Enumerable.Empty<string>();
    }
}
