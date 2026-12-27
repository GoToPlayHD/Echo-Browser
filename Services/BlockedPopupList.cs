using System;
using System.Collections.Generic;
using System.Linq;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Popups, die eine Seite ohne Klick öffnen wollte. Die Adressen kommen von der Seite: gemerkt werden nur wenige,
    /// verschiedene Webadressen. Sonst könnte eine Seite in einer Schleife zehntausende sammeln und das Menü
    /// (oder »Immer erlauben«) den Rechner lahmlegen. Gezählt wird trotzdem jedes.
    /// </summary>
    public sealed class BlockedPopupList
    {
        public const int MaxRemembered = 20;
        public const int MaxUrlLength = 2048;

        /// <summary>So viele der zuletzt blockierten Popups öffnet »Immer erlauben« höchstens nachträglich.</summary>
        public const int MaxReopened = 3;

        private readonly List<string> _urls = new();

        /// <summary>Alle blockierten Versuche seit dem Laden der Seite.</summary>
        public int Count { get; private set; }

        public IReadOnlyList<string> Urls => _urls;

        /// <summary>true, wenn sich dadurch die Anzeige ändert.</summary>
        public bool Add(string? url)
        {
            if (!NavigationPolicy.MayOpenFromWebContent(url) || url!.Length > MaxUrlLength) return false;
            if (Count < int.MaxValue) Count++;
            if (_urls.Count >= MaxRemembered || _urls.Contains(url, StringComparer.Ordinal)) return Count <= MaxRemembered;
            _urls.Add(url);
            return true;
        }

        public void Remove(string url)
        {
            if (_urls.Remove(url)) Count--;
            if (_urls.Count == 0) Count = 0;
        }

        public void Clear()
        {
            _urls.Clear();
            Count = 0;
        }

        /// <summary>Liste leeren und die zuletzt blockierten Adressen zurückgeben, die nachträglich geöffnet werden.</summary>
        public IReadOnlyList<string> TakeForReopen()
        {
            var last = _urls.TakeLast(MaxReopened).ToList();
            Clear();
            return last;
        }
    }
}
