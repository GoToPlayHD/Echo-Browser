using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EchoBrowser.Services
{
    /// <summary>manifest.json so lesen wie Chromium: Kommentare und Kommas am Ende sind erlaubt, bei doppelten Schlüsseln gilt der letzte.</summary>
    internal static class ExtensionManifest
    {
        private static readonly JsonDocumentOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

        /// <returns>null, wenn die Datei kein JSON-Objekt enthält.</returns>
        /// <exception cref="JsonException">Kein gültiges JSON.</exception>
        public static JsonObject? Read(string path)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path), Options);
            return ToNode(document.RootElement) as JsonObject;
        }

        /// <summary>ID, die Chromium aus dem öffentlichen Schlüssel im Manifest berechnet (Base64, auch als PEM), oder null.</summary>
        public static string? IdFromKey(JsonElement manifest)
        {
            if (!manifest.TryGetProperty("key", out var key) || DecodeKey(key) is not { } bytes) return null;
            return ExtensionUpdates.IdFromBytes(SHA256.HashData(bytes).AsSpan(0, 16));
        }

        private static byte[]? DecodeKey(JsonElement key)
        {
            if (key.ValueKind != JsonValueKind.String) return null;
            string text = Regex.Replace(key.GetString()!, @"-----[^-]*-----|\s", "");
            var bytes = new byte[text.Length];
            return Convert.TryFromBase64String(text, bytes, out int length) && length > 0 ? bytes[..length] : null;
        }

        /// <summary>
        /// Manifest eines fremden Pakets so aufschreiben, wie Echo es verstanden hat. Chromium liest manches anders (Ende eines
        /// Kommentars, unvollständiges PEM) und fände darin sonst Rechte oder eine ID, die in der Nachfrage nicht zu sehen waren.
        /// </summary>
        public static void Normalize(string path)
        {
            var manifest = Read(path) ?? throw new JsonException("manifest.json");
            if (manifest["key"] is JsonValue value && value.TryGetValue(out JsonElement key) && DecodeKey(key) is { } bytes) manifest["key"] = Convert.ToBase64String(bytes);
            else manifest.Remove("key"); // unbrauchbar: Die Erweiterung bekommt eine eigene ID
            AtomicFile.WriteAllText(path, ToText(manifest));
        }

        internal const string EmptyScript = "echo-tryout.js", EmptyPage = "echo-tryout.html";

        /// <summary>
        /// Manifest für <see cref="ExtensionService.TryOutAsync"/>: eigene ID, und der Hintergrund läuft leer. Was an ihm nicht
        /// stimmt (fehlende Dateien, falsche Angaben), bleibt stehen, denn das soll auffallen.
        /// </summary>
        public static string ForTryOut(string folder)
        {
            var manifest = Read(Path.Combine(folder, "manifest.json")) ?? throw new JsonException("manifest.json");
            manifest.Remove("key");
            if (manifest["background"] is JsonObject background)
            {
                if (Exists(background["service_worker"])) background["service_worker"] = EmptyScript;
                if (Exists(background["page"])) background["page"] = EmptyPage;
                var scripts = background["scripts"] as JsonArray ?? new JsonArray();
                for (int i = 0; i < scripts.Count; i++)
                {
                    if (Exists(scripts[i])) scripts[i] = EmptyScript;
                }
            }
            return ToText(manifest);

            bool Exists(JsonNode? node)
            {
                if (node is not JsonValue value || !value.TryGetValue(out string? file)) return false;
                string path = Path.GetFullPath(Path.Combine(folder, file.TrimStart('/')));
                return ExtensionService.IsInside(folder, path) && File.Exists(path);
            }
        }

        // Nicht JsonNode.Parse: Das wirft bei doppelten Schlüsseln erst beim Zugriff, irgendwo später
        private static JsonNode? ToNode(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    var result = new JsonObject();
                    foreach (var property in element.EnumerateObject()) result[property.Name] = ToNode(property.Value);
                    return result;
                case JsonValueKind.Array:
                    var list = new JsonArray();
                    foreach (var item in element.EnumerateArray()) list.Add(ToNode(item));
                    return list;
                case JsonValueKind.Null:
                    return null;
                default:
                    return JsonValue.Create(element.Clone());
            }
        }

        public static string ToText(JsonObject manifest) => manifest.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }
}
