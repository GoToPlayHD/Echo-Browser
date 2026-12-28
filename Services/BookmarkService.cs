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

        /// <summary>
        /// Lesezeichen oder Gruppe entfernen. Das Ergebnis merkt sich die Stelle für <see cref="Restore"/>; null, wenn es
        /// nicht (mehr) vorhanden ist.
        /// </summary>
        public RemovedBookmark? RemoveBookmark(Bookmark bookmark)
        {
            if (ListOf(bookmark) is not var (list, group)) return null;

            int index = list.IndexOf(bookmark);
            list.RemoveAt(index);
            SaveBookmarks();
            return new RemovedBookmark(bookmark, group, index);
        }

        /// <summary>Löschen zurücknehmen: an die alte Stelle, oder in die Leiste, falls es die Gruppe nicht mehr gibt.</summary>
        public void Restore(RemovedBookmark removed)
        {
            var list = removed.Group != null && Bookmarks.Contains(removed.Group) ? removed.Group.Children : Bookmarks;
            list.Insert(Math.Clamp(removed.Index, 0, list.Count), removed.Bookmark);
            SaveBookmarks();
        }

        /// <summary>Titel, Adresse und Gruppe ändern (Gruppe null = Lesezeichenleiste). Ohne Gruppenwechsel bleibt die Stelle.</summary>
        public void UpdateBookmark(Bookmark bookmark, string title, string url, Bookmark? targetGroup)
        {
            // Inzwischen in einem anderen Fenster gelöscht: nichts wiederbeleben
            if (ListOf(bookmark) is not var (list, group)) return;

            bookmark.Title = title;
            bookmark.Url = url;
            if (targetGroup != group && (targetGroup == null || Bookmarks.Contains(targetGroup)))
            {
                list.Remove(bookmark);
                (targetGroup?.Children ?? Bookmarks).Add(bookmark);
            }
            SaveBookmarks();
        }

        /// <summary>Um eine Stelle nach vorn (-1) oder hinten (+1) – für alle, die nicht ziehen können oder wollen.</summary>
        public void Move(Bookmark bookmark, int direction)
        {
            if (ListOf(bookmark) is not var (list, _)) return;
            int index = list.IndexOf(bookmark);
            int target = index + direction;
            if (target < 0 || target >= list.Count) return;
            list.Move(index, target);
            SaveBookmarks();
        }

        /// <summary>Liste, in der das Lesezeichen steht: die Leiste (Gruppe null) oder eine Gruppe.</summary>
        private (ObservableCollection<Bookmark> List, Bookmark? Group)? ListOf(Bookmark bookmark)
        {
            if (Bookmarks.Contains(bookmark)) return (Bookmarks, null);
            var group = Bookmarks.FirstOrDefault(b => b.IsGroup && b.Children.Contains(bookmark));
            return group != null ? (group.Children, group) : null;
        }
    }

    /// <summary>Gelöschtes Lesezeichen (oder Gruppe) mit seiner bisherigen Stelle.</summary>
    public sealed record RemovedBookmark(Bookmark Bookmark, Bookmark? Group, int Index);
}
