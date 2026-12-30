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
            if (!manifest.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String) return null;
            string text = Regex.Replace(key.GetString()!, @"-----[^-]*-----|\s", "");
            var bytes = new byte[text.Length];
            return Convert.TryFromBase64String(text, bytes, out int length) && length > 0
                ? ExtensionUpdates.IdFromBytes(SHA256.HashData(bytes.AsSpan(0, length)).AsSpan(0, 16))
                : null;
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
