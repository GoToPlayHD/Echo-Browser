using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using EchoBrowser.Models;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Browserverlauf – eine Instanz für alle Fenster (muss auf dem UI-Thread erzeugt werden, wegen DispatcherTimer).
    /// </summary>
    public class HistoryService
    {
        private static HistoryService? _instance;
        public static HistoryService Instance => _instance ??= new HistoryService();

        private readonly DataFile _file;
        private const int MaxEntries = 5000;

        /// <summary>
        /// Längere Adressen und Titel kommen praktisch nur von Skripten (history.pushState): Sie blähen die Datei auf und
        /// bremsen Start und Adressleiste.
        /// </summary>
        internal const int MaxUrlLength = 4096;
        internal const int MaxTitleLength = 300;

        private readonly SaveScheduler _saver;

        public ObservableCollection<HistoryItem> Entries { get; } = new();

        private HistoryService() : this(AppPaths.File("history.json"))
        {
        }

        internal HistoryService(string filePath)
        {
            _file = new DataFile(filePath);
            _saver = new SaveScheduler(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(20), () => _file.Save(Serialize()));
            LoadHistory();
        }

        public void LoadHistory()
        {
            Entries.Clear();
            var items = _file.LoadJson<List<HistoryItem?>>();
            if (items == null) return;

            foreach (var item in items.OfType<HistoryItem>().Where(i => !string.IsNullOrWhiteSpace(i.Url) && i.Url.Length <= MaxUrlLength)
                         .OrderByDescending(x => x.VisitedAt).Take(MaxEntries))
            {
                if (item.Title.Length > MaxTitleLength) item.Title = item.Title[..MaxTitleLength];
                Entries.Add(item);
            }
        }

        private string Serialize() => JsonSerializer.Serialize(Entries);

        /// <summary>Plant ein verzögertes Speichern.</summary>
        public void ScheduleSave() => _saver.Schedule();

        /// <summary>Speichert sofort und synchron, z.B. beim Schließen des Fensters.</summary>
        public void SaveHistory()
        {
            _saver.Cancel();
            _file.SaveNow(Serialize());
        }

        /// <summary>
        /// Titel einer schon eingetragenen Seite hat sich geändert ("(3) Posteingang"): den jüngsten Eintrag dieser Adresse
        /// aktualisieren. Legt nie einen neuen an – sonst füllten zwei blinkende Tabs den Verlauf abwechselnd.
        /// </summary>
        public void UpdateTitle(string? url, string? title)
        {
            string newTitle = Shorten(title);
            if (string.IsNullOrWhiteSpace(url) || newTitle.Length == 0 || newTitle == url) return;

            // Nur unter den jüngsten Einträgen suchen: Titel ändern sich, solange die Seite offen ist
            var entry = Entries.Take(200).FirstOrDefault(e => e.Url.Equals(url, StringComparison.Ordinal));
            if (entry == null || entry.Title == newTitle) return;
            entry.Title = newTitle;
            ScheduleSave();
        }

        /// <summary>Eintrag auf eine neue Adresse derselben Seite umschreiben (rasche Adresswechsel per Skript).</summary>
        public void ReplaceEntry(HistoryItem entry, string? title, string url)
        {
            if (url.Length > MaxUrlLength || Entries.IndexOf(entry) is var index && index < 0) return;
            string newTitle = Shorten(title);
            entry.Url = url;
            entry.Title = newTitle.Length == 0 ? url : newTitle;
            ScheduleSave();
        }

        private static string Shorten(string? title)
        {
            string text = title?.Trim() ?? "";
            return text.Length > MaxTitleLength ? text[..MaxTitleLength] : text;
        }

        /// <summary>Besuch eintragen. Gibt den (neuen oder aktualisierten) Eintrag zurück, null wenn nichts eingetragen wird.</summary>
        public HistoryItem? AddEntry(string? title, string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;

            // Nur echte Seiten: keine internen Adressen, keine data:-Adressen (sie enthalten die ganze Seite)
            string cleanUrl = url.Trim();
            if (cleanUrl.Length > MaxUrlLength || !SessionSerializer.IsRestorableUrl(cleanUrl) ||
                cleanUrl.StartsWith("chrome:", StringComparison.OrdinalIgnoreCase) ||
                cleanUrl.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            // Gleiche Adresse kurz hintereinander (Neuladen): kein neuer Besuch, nur den Titel aktuell halten
            string cleanTitle = Shorten(title);
            var mostRecent = Entries.FirstOrDefault();
            if (mostRecent != null && mostRecent.Url.Equals(cleanUrl, StringComparison.Ordinal) &&
                (DateTime.Now - mostRecent.VisitedAt).TotalSeconds < 15)
            {
                UpdateTitle(cleanUrl, cleanTitle);
                return mostRecent;
            }

            var item = new HistoryItem(cleanTitle.Length == 0 ? cleanUrl : cleanTitle, cleanUrl);
            Entries.Insert(0, item);
            while (Entries.Count > MaxEntries)
            {
                Entries.RemoveAt(Entries.Count - 1);
            }

            ScheduleSave();
            return item;
        }

        public void RemoveEntry(HistoryItem item) => RemoveEntries(new[] { item });

        /// <summary>Einträge löschen und einmal speichern (sofort – Löschen soll auch bei einem Absturz gelten).</summary>
        public void RemoveEntries(IEnumerable<HistoryItem> items)
        {
            bool removed = false;
            foreach (var item in items.ToList())
            {
                removed |= Entries.Remove(item);
            }
            if (removed) SaveHistory();
        }

        /// <param name="since">Nur Besuche ab diesem Zeitpunkt löschen (null: alles).</param>
        /// <returns>false, wenn die Datei gesperrt ist und der alte Verlauf darin stehen bleibt.</returns>
        public bool ClearHistory(DateTime? since = null)
        {
            if (since is { } from)
            {
                RemoveEntries(Entries.Where(e => e.VisitedAt >= from));
                return !_file.IsWriteBlocked;
            }
            Entries.Clear();
            _saver.Cancel();
            return _file.Replace(Serialize());
        }
    }
}
