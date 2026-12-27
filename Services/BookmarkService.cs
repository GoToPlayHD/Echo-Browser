using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using EchoBrowser.Models;

namespace EchoBrowser.Services
{
    /// <summary>Lesezeichen – eine Instanz für alle Fenster, damit sich Fenster nicht gegenseitig überschreiben.</summary>
    public class BookmarkService
    {
        private static BookmarkService? _instance;
        public static BookmarkService Instance => _instance ??= new BookmarkService();

        private readonly DataFile _file;

        public ObservableCollection<Bookmark> Bookmarks { get; } = new();

        /// <summary>
        /// Nach jeder Änderung (auch in Gruppen): Lesezeichenleiste, Seitenleiste und Stern aller Fenster
        /// zeigen dieselben Daten und aktualisieren sich darüber.
        /// </summary>
        public event Action? Changed;

        private BookmarkService()
        {
            _file = new DataFile(AppPaths.File("bookmarks.json"), keepBackup: true);
            LoadBookmarks();
            // Frühere Favoriten der Seitenleiste einmalig übernehmen (seitdem eine gemeinsame Liste)
            SidebarService.MigrateInto(this);
        }

        public void LoadBookmarks()
        {
            Bookmarks.Clear();
            foreach (var item in _file.LoadJson<List<Bookmark?>>()?.OfType<Bookmark>() ?? Array.Empty<Bookmark>())
            {
                Bookmarks.Add(item);
            }

            // Vorgaben nur, wenn es noch keine Lesezeichen gab (oder sie nicht zu retten waren) – nicht nach dem Löschen aller
            if (!_file.WasLoaded)
            {
                Bookmarks.Add(new Bookmark("DuckDuckGo", "https://duckduckgo.com"));
                Bookmarks.Add(new Bookmark("GitHub", "https://github.com"));
                Bookmarks.Add(new Bookmark("Wikipedia", "https://de.wikipedia.org"));
                Bookmarks.Add(new Bookmark("Hacker News", "https://news.ycombinator.com"));
                SaveBookmarks();
            }
        }

        private static readonly JsonSerializerOptions SaveOptions = new() { WriteIndented = true };

        public void SaveBookmarks()
        {
            _file.Save(JsonSerializer.Serialize(Bookmarks, SaveOptions));
            Changed?.Invoke();
        }

        public bool IsBookmarked(string? url)
        {
            return Find(url).Bookmark != null;
        }

        /// <summary>
        /// Lesezeichen zu einer Adresse, mit seiner Gruppe. Groß- und Kleinschreibung zählt im Pfad: youtu.be/AbC und
        /// youtu.be/abc sind verschiedene Videos.
        /// </summary>
        public (Bookmark? Bookmark, Bookmark? Group) Find(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return (null, null);
            string key = UrlHelper.NormalizeForComparison(url);
            foreach (var bookmark in Bookmarks)
            {
                if (!bookmark.IsGroup)
                {
                    if (UrlHelper.NormalizeForComparison(bookmark.Url) == key) return (bookmark, null);
                    continue;
                }
                var child = bookmark.Children.FirstOrDefault(c => UrlHelper.NormalizeForComparison(c.Url) == key);
                if (child != null) return (child, bookmark);
            }
            return (null, null);
        }

        public bool ToggleBookmark(string title, string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            var (existing, group) = Find(url);
            if (existing != null)
            {
                RemoveBookmark(existing, group);
                return false;
            }

            Bookmarks.Add(new Bookmark(title, url));
            SaveBookmarks();
            return true;
        }

        public Bookmark AddBookmark(string title, string url, Bookmark? targetGroup = null, string? iconKey = null, string? iconColor = null)
        {
            var bm = new Bookmark(title, url) { IconKey = iconKey, IconColor = iconColor };
            if (targetGroup != null && targetGroup.IsGroup)
            {
                targetGroup.Children.Add(bm);
            }
            else
            {
                Bookmarks.Add(bm);
            }
            SaveBookmarks();
            return bm;
        }

        /// <summary>
        /// Importierte Lesezeichen als neue Gruppe anlegen. Bereits vorhandene Adressen werden übersprungen.
        /// Gibt die Anzahl der neu angelegten Lesezeichen zurück (0 = keine Gruppe angelegt).
        /// </summary>
        public int ImportAsGroup(string groupName, IEnumerable<ImportedBookmark> items)
        {
            var known = new HashSet<string>(
                Bookmarks.SelectMany(b => b.IsGroup ? b.Children : new ObservableCollection<Bookmark> { b })
                         .Select(b => UrlHelper.NormalizeForComparison(b.Url)));

            var group = Bookmark.CreateGroup(groupName);
            foreach (var item in items)
            {
                if (known.Add(UrlHelper.NormalizeForComparison(item.Url)))
                {
                    group.Children.Add(new Bookmark(item.Title, item.Url));
                }
            }

            if (group.Children.Count == 0) return 0;
            Bookmarks.Add(group);
            SaveBookmarks();
            return group.Children.Count;
        }

        /// <summary>
        /// Favoriten der früheren, eigenen Seitenleisten-Liste übernehmen: vorhandene Adressen bekommen nur das
        /// Symbol, neue werden hinten angehängt. Gibt die Anzahl neu angelegter Lesezeichen zurück.
        /// </summary>
        public int MergeSidebarFavorites(IEnumerable<SidebarFavorite> favorites)
        {
            int added = MergeSidebarFavorites(Bookmarks, favorites);
            SaveBookmarks();
            return added;
        }

        internal static int MergeSidebarFavorites(ObservableCollection<Bookmark> bookmarks, IEnumerable<SidebarFavorite> favorites)
        {
            var all = bookmarks.SelectMany(b => b.IsGroup ? b.Children.AsEnumerable() : new[] { b }).ToList();
            int added = 0;
            foreach (var fav in favorites)
            {
                if (string.IsNullOrWhiteSpace(fav.Url)) continue;
                string key = UrlHelper.NormalizeForComparison(fav.Url);
                string? iconKey = string.IsNullOrEmpty(fav.IconKey) || fav.IconKey == "globe" ? null : fav.IconKey;

                var existing = all.FirstOrDefault(b => UrlHelper.NormalizeForComparison(b.Url) == key);
                if (existing != null)
                {
                    if (existing.IconKey == null && iconKey != null)
                    {
                        existing.IconKey = iconKey;
                        existing.IconColor = fav.IconColor;
                    }
                    continue;
                }

                var bm = new Bookmark(fav.Title, fav.Url) { IconKey = iconKey, IconColor = iconKey != null ? fav.IconColor : null };
                bookmarks.Add(bm);
                all.Add(bm);
                added++;
            }
            return added;
        }

        public Bookmark AddGroup(string groupName, string color = "#8A8F99")
        {
            var group = Bookmark.CreateGroup(groupName, color);
            Bookmarks.Add(group);
            SaveBookmarks();
            return group;
        }

        public void RemoveBookmark(Bookmark bookmark, Bookmark? parentGroup = null)
        {
            if (parentGroup != null && parentGroup.Children.Contains(bookmark))
            {
                parentGroup.Children.Remove(bookmark);
                SaveBookmarks();
            }
            else if (Bookmarks.Contains(bookmark))
            {
                Bookmarks.Remove(bookmark);
                SaveBookmarks();
            }
            else
            {
                foreach (var g in Bookmarks.Where(b => b.IsGroup))
                {
                    if (g.Children.Contains(bookmark))
                    {
                        g.Children.Remove(bookmark);
                        SaveBookmarks();
                        break;
                    }
                }
            }
        }
    }
}
