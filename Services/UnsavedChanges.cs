using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Ginge beim Schließen oder Verwerfen einer Seite etwas verloren? WebView2 fragt beim Freigeben eines Tabs nicht
    /// nach (<c>beforeunload</c> läuft nur bei Navigationen) – deshalb stellt Echo die Frage selbst.
    /// </summary>
    public readonly record struct UnsavedChanges(bool AsksBeforeLeaving, bool HasInput, bool WasUsed = false)
    {
        /// <summary>Hängende Seiten antworten nie. Sie müssen sich trotzdem schließen lassen.</summary>
        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(500);

        /// <summary>
        /// Schickt der Seite ein eigenes beforeunload-Ereignis und liest, ob sie nachfragen würde. Wie in Chrome nur, wenn
        /// der Nutzer mit der Seite gearbeitet hat – sonst könnte jede Seite das Schließen erschweren.
        /// Ohne <c>ask</c> bekommt die Seite nichts mit: Viele räumen bei beforeunload schon auf oder zeigen »Bitte warten«.
        /// </summary>
        internal const string Script = """
            (ask => {
                const used = !navigator.userActivation || navigator.userActivation.hasBeenActive;
                let asks = false, input = false;
                try {
                    if (used && ask) {
                        const e = document.createEvent('BeforeUnloadEvent');
                        e.initEvent('beforeunload', false, true);
                        window.dispatchEvent(e);
                        asks = e.defaultPrevented || (typeof e.returnValue === 'string' && e.returnValue !== '');
                    }
                } catch { }
                try {
                    for (const el of used ? document.querySelectorAll('input, textarea, select, [contenteditable]') : []) {
                        if (el.localName === 'input' && /^(checkbox|radio)$/.test(el.type)) input = el.checked !== el.defaultChecked;
                        else if (el.localName === 'input') input = !/^(hidden|submit|button|reset|image|search)$/.test(el.type) && el.value !== el.defaultValue;
                        else if (el.localName === 'textarea') input = el.value.trim() !== '' && el.offsetParent !== null;
                        else if (el.localName === 'select') input = [...el.options].some(o => o.defaultSelected && !o.selected);
                        else input = el.isContentEditable && el.textContent.trim() !== '' && el.offsetParent !== null;
                        if (input) break;
                    }
                } catch { }
                return [asks, input, used];
            })
            """;

        /// <param name="ask">
        /// Die Seite fragen (beforeunload) – nur, wenn sie danach wirklich verschwinden soll. Sonst wird nur nach Eingaben geschaut.
        /// </param>
        public static async Task<UnsavedChanges> ProbeAsync(CoreWebView2? core, bool ask)
        {
            if (core == null) return default;
            try
            {
                // Eingefroren: Skripte laufen nicht
                if (core.IsSuspended || InternalPages.IsInternalUrl(core.Source)) return default;

                var probe = core.ExecuteScriptAsync($"{Script}({(ask ? "true" : "false")})");
                if (await Task.WhenAny(probe, Task.Delay(Timeout)) != probe)
                {
                    _ = probe.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    return default;
                }
                return Parse(await probe);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
            {
                return default; // Seite oder WebView gibt es nicht mehr
            }
        }

        internal static UnsavedChanges Parse(string? json)
        {
            try
            {
                return JsonSerializer.Deserialize<bool[]>(json ?? "") is [var asks, var input, var used] ? new UnsavedChanges(asks, input, used) : default;
            }
            catch (JsonException)
            {
                return default;
            }
        }
    }
}
