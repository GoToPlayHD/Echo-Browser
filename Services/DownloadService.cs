using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using EchoBrowser.Models;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Download-Liste aller Fenster (wie in Chrome eine gemeinsame Liste), gespeichert in downloads.json.
    /// Laufende Downloads, die beim Beenden nicht fertig waren, erscheinen beim nächsten Start als abgebrochen.
    /// </summary>
    public sealed class DownloadService
    {
        public const int MaxEntries = 100;

        private static DownloadService? _instance;
        public static DownloadService Instance => _instance ??= new DownloadService(AppPaths.File("downloads.json"));

        private readonly DataFile _file;

        public ObservableCollection<DownloadItem> Items { get; } = new();

        /// <summary>Fortschritt aller laufenden Downloads hat sich geändert (für den Ring am Download-Knopf).</summary>
        public event Action? ProgressChanged;

        public DownloadService(string filePath)
        {
            _file = new DataFile(filePath);
            Load();
        }

        public void Add(DownloadItem item)
        {
            Items.Insert(0, item);
            item.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName is nameof(DownloadItem.BytesReceived) or nameof(DownloadItem.IsCompleted) or nameof(DownloadItem.IsCancelled) or nameof(DownloadItem.IsPaused))
                {
                    ProgressChanged?.Invoke();
                }
                if (e.PropertyName is nameof(DownloadItem.IsCompleted) or nameof(DownloadItem.IsCancelled))
                {
                    Save();
                }
            };
            Trim();
            Save();
            ProgressChanged?.Invoke();
        }

        public void Remove(DownloadItem item)
        {
            Items.Remove(item);
            Save();
            ProgressChanged?.Invoke();
        }

        /// <summary>Fertige und abgebrochene Einträge entfernen (laufende bleiben).</summary>
        public void ClearFinished(bool incognito = false)
        {
            foreach (var item in Items.Where(i => !i.IsInProgress && i.IsIncognito == incognito).ToList())
            {
                Items.Remove(item);
            }
            Save();
        }

        /// <summary>Stammt ein .crx-Download von Google (Web Store oder Update-Server)? Nur dann wird sofort zur Installation gefragt.</summary>
        public static bool IsTrustedCrxSource(string? url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return false;
            string host = uri.Host;
            return host is "chromewebstore.google.com" or "chrome.google.com" or "clients2.google.com" or "clients2.googleusercontent.com" ||
                   host.EndsWith(".gvt1.com", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Gesamtfortschritt der laufenden Downloads (0–1) oder null, wenn keiner läuft. -1 = Größe unbekannt.</summary>
        /// <param name="incognito">Nur Downloads dieser Fensterart – normale Fenster zeigen nichts aus Inkognito.</param>
        public double? OverallProgress(bool incognito = false)
        {
            var running = Items.Where(i => i.IsInProgress && i.IsIncognito == incognito).ToList();
            if (running.Count == 0) return null;
            if (running.Any(i => !i.HasKnownSize)) return -1;

            long total = running.Sum(i => i.TotalBytes);
            return total > 0 ? Math.Clamp((double)running.Sum(i => i.BytesReceived) / total, 0, 1) : -1;
        }

        private void Trim()
        {
            while (Items.Count > MaxEntries)
            {
                var oldestFinished = Items.LastOrDefault(i => !i.IsInProgress);
                if (oldestFinished == null) break;
                Items.Remove(oldestFinished);
            }
        }

        private void Load()
        {
            foreach (var item in (_file.LoadJson<List<DownloadItem?>>() ?? new()).OfType<DownloadItem>().Take(MaxEntries))
            {
                if (!item.IsCompleted) item.IsCancelled = true; // beim letzten Beenden unterbrochen
                Items.Add(item);
            }
        }

        public void Save() => _file.Save(JsonSerializer.Serialize(Items.Where(i => !i.IsIncognito).ToList()));

        /// <summary>Einträge fertiger und abgebrochener Downloads seit einem Zeitpunkt löschen (null: alle). Dateien bleiben.</summary>
        /// <returns>false, wenn die Datei gesperrt ist und die alte Liste darin stehen bleibt.</returns>
        public bool ClearHistory(DateTime? since)
        {
            foreach (var item in Items.Where(i => !i.IsInProgress && (since == null || i.StartTime >= since)).ToList())
            {
                Items.Remove(item);
            }
            string remaining = JsonSerializer.Serialize(Items.Where(i => !i.IsIncognito).ToList());
            if (since == null) return _file.Replace(remaining);
            _file.SaveNow(remaining);
            return !_file.IsWriteBlocked;
        }
    }
}
