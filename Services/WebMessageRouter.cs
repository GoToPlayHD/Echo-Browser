using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Tasks;
using EchoBrowser.Models;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Eine eingehende Nachricht einer Seite (window.chrome.webview.postMessage) samt Kontext.
    /// Nur innerhalb des Handlers gültig – das zugrunde liegende JsonDocument wird danach freigegeben.
    /// </summary>
    public sealed class WebMessageContext
    {
        public WebMessageContext(string type, JsonElement root, BrowserTab tab, CoreWebView2 core, string? source)
        {
            Type = type;
            Root = root;
            Tab = tab;
            Core = core;
            Source = source;
        }

        public string Type { get; }
        public JsonElement Root { get; }
        public BrowserTab Tab { get; }
        public CoreWebView2 Core { get; }
        public string? Source { get; }

        public bool TryGet(string name, out JsonElement value) => Root.TryGetProperty(name, out value);

        public string? GetString(string name) =>
            Root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

        public bool GetBool(string name) =>
            Root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.True;

        /// <summary>
        /// Ruft eine Callback-Funktion der Seite auf, falls sie existiert. Argumente werden als JSON übergeben.
        /// Steht inzwischen eine andere Website im Tab (die Antwort kam erst nach einem Dialog oder Download), passiert
        /// nichts – sonst bekäme eine fremde Seite z.B. den Pfad des Download-Ordners.
        /// </summary>
        public Task CallPageAsync(string functionName, params object?[] args)
        {
            if (!IsSameOrigin(Core.Source, Source)) return Task.CompletedTask;

            string json = JsonSerializer.Serialize(args);
            string argList = json.Substring(1, json.Length - 2); // [a,b] -> a,b
            return Core.ExecuteScriptAsync($"window.{functionName} && window.{functionName}({argList});");
        }

        internal static bool IsSameOrigin(string? a, string? b) =>
            Uri.TryCreate(a, UriKind.Absolute, out var first) && Uri.TryCreate(b, UriKind.Absolute, out var second) &&
            first.Scheme == second.Scheme && first.Port == second.Port &&
            string.Equals(first.Host, second.Host, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verteilt Nachrichten der internen Seiten (Startseite, Einstellungen) und des Chrome Web Store
    /// an registrierte Handler. Übernimmt Parsing, Herkunftsprüfung und Fehlerbehandlung zentral.
    /// </summary>
    public sealed class WebMessageRouter
    {
        /// <summary>Echte Nachrichten sind wenige KB groß; alles darüber wird gar nicht erst gelesen.</summary>
        private const int MaxMessageLength = 512 * 1024;

        private readonly Dictionary<string, Func<WebMessageContext, Task>> _handlers = new(StringComparer.Ordinal);

        public void Register(string type, Func<WebMessageContext, Task> handler) => _handlers[type] = handler;

        public void Register(string type, Action<WebMessageContext> handler) =>
            _handlers[type] = ctx => { handler(ctx); return Task.CompletedTask; };

        public async Task HandleAsync(BrowserTab tab, CoreWebView2 core, CoreWebView2WebMessageReceivedEventArgs args)
        {
            string? source = args.Source;
            string type = "";

            // Zuerst die Herkunft: Jede Webseite kann postMessage aufrufen, auch tausendfach und mit riesigen Texten.
            // Solche Nachrichten weder lesen noch protokollieren – das kostete Zeit auf dem UI-Thread und Festplatte.
            if (!NavigationPolicy.MayUseHostBridge(source)) return;

            try
            {
                string json = args.WebMessageAsJson;
                if (json.Length > MaxMessageLength) return;
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("type", out var typeEl) ||
                    typeEl.ValueKind != JsonValueKind.String)
                {
                    return;
                }

                type = typeEl.GetString() ?? "";

                // Jede Webseite kann postMessage aufrufen: nur interne Seiten (mit Token)
                // und der Chrome Web Store (nur Installationsanfragen) werden akzeptiert.
                if (!InternalPageSecurity.IsTrustedInternalMessage(source, root) &&
                    !InternalPageSecurity.IsAllowedFromWebStore(source, type))
                {
                    Log.Warn($"WebMessage '{Shorten(type)}' ohne gültigen Nachweis verworfen");
                    return;
                }

                if (!_handlers.TryGetValue(type, out var handler))
                {
                    Log.Warn($"Unbekannter WebMessage-Typ: '{Shorten(type)}'");
                    return;
                }

                // Erst das WebView2-Ereignis verlassen: Öffnet ein Handler darin ein Fenster, liefert WebView2 so lange
                // keine Ereignisse mehr aus und alle Tabs stehen
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Normal);
                await handler(new WebMessageContext(type, root, tab, core, source));
            }
            catch (Exception ex)
            {
                // Fehler eines Handlers dürfen den Browser nicht abstürzen lassen
                Log.Warn($"Fehler beim Verarbeiten von WebMessage '{Shorten(type)}'", ex);
            }
        }

        private static string Shorten(string text) => text.Length <= 64 ? text : text[..64] + "…";
    }
}
