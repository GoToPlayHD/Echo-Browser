using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Gleicht Lücken der Erweiterungs-Schnittstellen von WebView2 aus, indem Echo in seine eigene, entpackte Kopie
    /// einer Erweiterung eine kleine Kompatibilitätsschicht vor den Hintergrund-Code setzt.
    /// <para>
    /// Konkret: Für Erweiterungen ist in WebView2 jeder Tab ein eigenes Fenster. Der »aktive Tab im aktuellen Fenster«
    /// lässt sich so nicht finden, und chrome.tabs.create/update liefern kein Tab-Objekt zurück. Die Schicht zeigt der
    /// Erweiterung die Tabs so, wie Chrome es täte. In Popup und Seitenleiste setzt Echo dasselbe Skript direkt ein
    /// (Views/ExtensionView.xaml.cs).
    /// </para>
    /// Ordner außerhalb von Echos Erweiterungsordner (vom Nutzer selbst geladene) werden nie verändert.
    /// </summary>
    public static class ExtensionCompat
    {
        internal const string CompatFileName = "echo-compat.js";
        internal const string WrapperFileName = "echo-service-worker.js";

        /// <summary>
        /// Merker: WebView2 hat den Service Worker mit dem Wrapper registriert. Fehlt er, muss die Erweiterung einmal
        /// aus- und wieder eingeschaltet werden – WebView2 übernimmt einen geänderten Service Worker einer bereits
        /// installierten Erweiterung beim Start nicht, und ohne Hintergrund laden Popups wie 1Password oder LastPass nie.
        /// </summary>
        internal const string RegisteredMarkerFileName = "echo-service-worker.registered";

        /// <summary>Kompatibilitätsschicht (InternalPages/extension-compat.js), läuft vor dem Code der Erweiterung.</summary>
        internal static string CompatScript => PageTemplates.Raw("extension-compat.js");

        /// <summary>
        /// Kompatibilitätsschicht in die entpackte Kopie einer Erweiterung einbauen (oder aktualisieren).
        /// Ohne Service Worker (Manifest V2, reine Inhaltsskripte) passiert nichts. Gibt true zurück, wenn sie aktiv ist.
        /// </summary>
        public static bool Apply(string extensionFolder)
        {
            try
            {
                string manifestPath = Path.Combine(extensionFolder, "manifest.json");
                if (!File.Exists(manifestPath)) return false;

                var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
                var manifest = JsonNode.Parse(File.ReadAllText(manifestPath), documentOptions: options)?.AsObject();
                if (manifest?["background"] is not JsonObject background) return false;
                if (background["scripts"] is JsonArray scripts) return ApplyToBackgroundPage(extensionFolder, manifestPath, manifest, scripts);
                if (background["service_worker"]?.GetValue<string>() is not { Length: > 0 } worker) return false;

                bool isModule = background["type"]?.GetValue<string>() == "module";
                WriteCompatScript(extensionFolder);

                string original = worker.TrimStart('/');
                string? oldWrapper = null;
                if (Path.GetFileName(original) == WrapperFileName)
                {
                    // Schon umgestellt: nur die Schicht aktualisieren (der Verweis auf das Original steht im Wrapper) …
                    if (original != WrapperFileName || OriginalInOldWrapper(extensionFolder) is not { } moved) return true;
                    // … außer der Wrapper stammt aus einer älteren Version und liegt im falschen Ordner
                    oldWrapper = Path.GetFullPath(Path.Combine(extensionFolder, WrapperFileName));
                    original = moved;
                }

                // Der Wrapper gehört in den Ordner des Originals: importScripts() und fetch() lösen relative Pfade gegen die
                // Adresse des Service Workers auf – läge er im Hauptordner, fände "js/background.js" sein "util.js" nicht mehr
                int slash = original.LastIndexOf('/');
                string directory = original[..(slash + 1)];
                string wrapperPath = Path.GetFullPath(Path.Combine(extensionFolder, directory, WrapperFileName));
                if (!ExtensionService.IsInside(extensionFolder, wrapperPath) || !Directory.Exists(Path.GetDirectoryName(wrapperPath)))
                {
                    return false;
                }

                // Nach einer Rückkehr zu 1.3.1 zeigt deren Wrapper auf unseren: Der ist schon richtig, neu geschrieben riefe er
                // sich selbst auf
                if (original[(slash + 1)..] != WrapperFileName)
                {
                    string compat = JsString("/" + CompatFileName);
                    string file = JsString("./" + original[(slash + 1)..]);
                    const string note = "// Von Echo-Browser eingefügt: Kompatibilitätsschicht vor dem eigentlichen Service Worker laden.\n";
                    File.WriteAllText(wrapperPath, note + (isModule ? $"import {compat};\nimport {file};\n" : $"importScripts({compat}, {file});\n"));
                }
                else if (!File.Exists(wrapperPath))
                {
                    return false;
                }

                background["service_worker"] = directory + WrapperFileName;
                File.Delete(Path.Combine(extensionFolder, RegisteredMarkerFileName));
                AtomicFile.WriteAllText(manifestPath, ManifestText(manifest));
                // Erst jetzt: Nur der alte Wrapper kennt das Original. Bricht der Umzug vorher ab, klappt er beim nächsten Start
                if (oldWrapper != null && !oldWrapper.Equals(wrapperPath, StringComparison.OrdinalIgnoreCase)) File.Delete(oldWrapper);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn($"Kompatibilitätsschicht konnte nicht eingebaut werden: {Path.GetFileName(extensionFolder)}", ex);
                return false;
            }
        }

        /// <summary>Skript ablegen; ein neuer Stand muss einmal neu registriert werden (<see cref="RegisteredMarkerFileName"/>).</summary>
        private static void WriteCompatScript(string extensionFolder)
        {
            string path = Path.Combine(extensionFolder, CompatFileName);
            if (File.Exists(path) && File.ReadAllText(path) == CompatScript) return;
            File.WriteAllText(path, CompatScript);
            File.Delete(Path.Combine(extensionFolder, RegisteredMarkerFileName));
        }

        /// <summary>Manifest V2 mit Hintergrundseite: Das Skript kommt einfach als erstes in die Liste.</summary>
        private static bool ApplyToBackgroundPage(string extensionFolder, string manifestPath, JsonObject manifest, JsonArray scripts)
        {
            WriteCompatScript(extensionFolder);
            if (scripts.Count > 0 && scripts[0]?.GetValue<string>() == CompatFileName) return true;
            scripts.Insert(0, CompatFileName);
            AtomicFile.WriteAllText(manifestPath, ManifestText(manifest));
            return true;
        }

        internal static string ManifestText(JsonObject manifest) => manifest.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });

        private static string JsString(string text) => JsonSerializer.Serialize(text);

        private static readonly Regex OldWrapperTarget = new(
            @"(?:importScripts\('echo-compat\.js', '|import '\./(?!echo-compat\.js))([^']+/[^']+)'", RegexOptions.Compiled);

        /// <summary>
        /// Bis Version 1.3.1 lag der Wrapper immer im Hauptordner. Gibt den Pfad des Originals zurück, wenn es in einem
        /// Unterordner liegt und der Wrapper deshalb umziehen muss, sonst null.
        /// </summary>
        private static string? OriginalInOldWrapper(string extensionFolder)
        {
            string path = Path.Combine(extensionFolder, WrapperFileName);
            return File.Exists(path) && OldWrapperTarget.Match(File.ReadAllText(path)) is { Success: true } match ? match.Groups[1].Value : null;
        }

        private static bool UsesWrapper(string extensionFolder)
        {
            try
            {
                string manifestPath = Path.Combine(extensionFolder, "manifest.json");
                if (!File.Exists(manifestPath)) return false;
                var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
                return JsonNode.Parse(File.ReadAllText(manifestPath), documentOptions: options)?["background"]?["service_worker"] is JsonValue worker &&
                       worker.TryGetValue(out string? file) && Path.GetFileName(file) == WrapperFileName;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary>True, wenn der Service Worker der Erweiterung seit dem Einbau des Wrappers nicht neu registriert wurde.</summary>
        public static bool NeedsServiceWorkerRefresh(string extensionFolder) =>
            !File.Exists(Path.Combine(extensionFolder, RegisteredMarkerFileName)) && UsesWrapper(extensionFolder);

        /// <summary>Merken, dass WebView2 den Service Worker mit dem Wrapper registriert hat.</summary>
        public static void MarkServiceWorkerRegistered(string extensionFolder)
        {
            try
            {
                if (UsesWrapper(extensionFolder))
                {
                    File.WriteAllText(Path.Combine(extensionFolder, RegisteredMarkerFileName), "");
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Merker für den Service Worker konnte nicht geschrieben werden: {extensionFolder}", ex);
            }
        }
    }
}
