using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using EchoBrowser.Models;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Regeln der anpassbaren Startseite an einer Stelle, ohne Oberfläche: welche Werte erlaubt sind (von der Seite und aus
    /// der settings.json), was die Seite davon zu sehen bekommt und was Zurücksetzen bedeutet.
    /// </summary>
    public static class StartPageOptions
    {
        public const string DefaultBackground = "default";
        public const string ImageBackground = "image";

        // Dieselben Namen stehen in InternalPages/start.html (data-background, data-header …)
        public static readonly IReadOnlyList<string> Backgrounds =
            new[] { DefaultBackground, "glow", "horizon", "hills", "rings", "dots", "facets", "color", ImageBackground };
        public static readonly IReadOnlyList<string> Headers = new[] { "logo", "clock", "greeting", "none" };
        public static readonly IReadOnlyList<string> SearchWidths = new[] { "narrow", "normal", "wide" };
        public static readonly IReadOnlyList<string> TileSizes = new[] { "small", "normal", "large" };
        public static readonly IReadOnlyList<string> TileStyles = new[] { "outlined", "plain", "filled" };
        public static readonly IReadOnlyList<string> Positions = new[] { "top", "center" };
        public static readonly IReadOnlyList<int> MostVisitedCounts = new[] { 4, 6, 8, 10, 12 };

        public const int MinColumns = 4, MaxColumns = 8;
        /// <summary>Darüber wäre vom Bild nichts mehr zu sehen.</summary>
        public const int MaxImageDim = 80;
        public const int MaxImageBlur = 30;
        public const int MaxNameLength = 40;
        public const int MaxNoteLength = 2000;

        /// <summary>
        /// Einen Wert von der Startseite übernehmen. Anders als beim Lesen der Datei gehören dazu auch die beiden Einstellungen,
        /// die es schon länger gibt.
        /// </summary>
        /// <returns>false bei unbekanntem Namen oder nicht erlaubtem Wert; dann bleibt alles, wie es war.</returns>
        public static bool TrySetFromPage(AppSettings settings, string? key, JsonElement value)
        {
            if (key == null || !TrySet(settings.StartPage, key, value)) return false;

            // Wer die Verknüpfungen einschaltet, will sie sehen, nicht nur die Überschrift zum Aufklappen. Ausgeschaltet
            // zeigt auch der Schalter der Einstellungsseite »aus«.
            if (key == nameof(StartPageSettings.ShowShortcuts)) settings.IsStartpageFavoritesVisible = settings.StartPage.ShowShortcuts;
            return true;
        }

        /// <summary>Einen Wert prüfen und übernehmen (Name = Eigenschaft von <see cref="StartPageSettings"/>).</summary>
        /// <returns>false bei unbekanntem Namen oder nicht erlaubtem Wert; dann bleibt alles, wie es war.</returns>
        public static bool TrySet(StartPageSettings page, string key, JsonElement value) => key switch
        {
            nameof(page.Background) => SetChoice(Backgrounds, value, v => page.Background = v),
            nameof(page.BackgroundColor) => SetColor(value, v => page.BackgroundColor = v),
            nameof(page.ImageDim) => SetNumber(0, MaxImageDim, value, v => page.ImageDim = v),
            nameof(page.ImageBlur) => SetNumber(0, MaxImageBlur, value, v => page.ImageBlur = v),
            nameof(page.Header) => SetChoice(Headers, value, v => page.Header = v),
            nameof(page.Name) => SetText(MaxNameLength, isSingleLine: true, value, v => page.Name = v),
            nameof(page.ShowSearch) => SetSwitch(value, v => page.ShowSearch = v),
            nameof(page.ShowSearchEngine) => SetSwitch(value, v => page.ShowSearchEngine = v),
            nameof(page.ShowSearchButton) => SetSwitch(value, v => page.ShowSearchButton = v),
            nameof(page.SearchWidth) => SetChoice(SearchWidths, value, v => page.SearchWidth = v),
            nameof(page.ShowShortcuts) => SetSwitch(value, v => page.ShowShortcuts = v),
            nameof(page.TileSize) => SetChoice(TileSizes, value, v => page.TileSize = v),
            nameof(page.TileStyle) => SetChoice(TileStyles, value, v => page.TileStyle = v),
            nameof(page.Columns) => SetNumber(MinColumns, MaxColumns, value, v => page.Columns = v),
            nameof(page.ShowMostVisited) => SetSwitch(value, v => page.ShowMostVisited = v),
            nameof(page.MostVisitedCount) => SetNumber(MostVisitedCounts[0], MostVisitedCounts[^1], value, v => page.MostVisitedCount = v, MostVisitedCounts),
            nameof(page.ShowNote) => SetSwitch(value, v => page.ShowNote = v),
            nameof(page.Note) => SetText(MaxNoteLength, isSingleLine: false, value, v => page.Note = v),
            nameof(page.Position) => SetChoice(Positions, value, v => page.Position = v),
            _ => false
        };

        private static bool SetChoice(IReadOnlyList<string> allowed, JsonElement value, Action<string> set)
        {
            if (value.ValueKind != JsonValueKind.String || SettingValues.Match(allowed, value.GetString()) is not { } match) return false;
            set(match);
            return true;
        }

        private static bool SetSwitch(JsonElement value, Action<bool> set)
        {
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
            set(value.GetBoolean());
            return true;
        }

        private static bool SetNumber(int min, int max, JsonElement value, Action<int> set, IReadOnlyList<int>? allowed = null)
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number)) return false;
            if (number < min || number > max || allowed?.Contains(number) == false) return false;
            set(number);
            return true;
        }

        private static bool SetColor(JsonElement value, Action<string> set)
        {
            if (value.ValueKind != JsonValueKind.String || ThemeManager.TryParseHex(value.GetString()) is not { } color) return false;
            set(ThemeManager.ToHex(color));
            return true;
        }

        /// <summary>Freier Text: zu lange Texte kürzen statt verwerfen, Steuerzeichen weglassen.</summary>
        private static bool SetText(int maxLength, bool isSingleLine, JsonElement value, Action<string> set)
        {
            if (value.ValueKind != JsonValueKind.String) return false;

            string text = value.GetString()!.ReplaceLineEndings("\n");
            text = string.Concat(text.Where(c => !char.IsControl(c) || (!isSingleLine && c is '\n' or '\t')));
            if (isSingleLine) text = text.Trim();
            if (text.Length > maxLength)
            {
                // Kein halbes Emoji am Ende
                text = text[..(char.IsHighSurrogate(text[maxLength - 1]) ? maxLength - 1 : maxLength)];
            }
            set(text);
            return true;
        }

        /// <summary>Der Hintergrund, der wirklich zu sehen ist: ohne Bilddatei gibt es auch kein Bild.</summary>
        public static string ActiveBackground(AppSettings settings)
        {
            string chosen = settings.StartPage.Background ?? ImageBackground;
            return chosen == ImageBackground && !HasImage(settings) ? DefaultBackground : chosen;
        }

        public static bool HasImage(AppSettings settings) =>
            !string.IsNullOrEmpty(settings.StartpageBackgroundPath) && File.Exists(settings.StartpageBackgroundPath);

        /// <summary>
        /// Bilddatei übernehmen (leer = entfernen). Ein gewähltes Bild will man auch sehen; entfernt man es, bleibt ein anderer
        /// gewählter Hintergrund stehen.
        /// </summary>
        public static void SetImage(AppSettings settings, string path)
        {
            settings.StartpageBackgroundPath = path;
            if (path.Length > 0) settings.StartPage.Background = ImageBackground;
            else if (settings.StartPage.Background == ImageBackground) settings.StartPage.Background = null;
        }

        /// <summary>
        /// Was die Startseite zum Zeichnen braucht, als JSON-Literal für ein Skript. Der Pfad des Bildes gehört nicht dazu, und
        /// ein Inkognito-Fenster bekommt das Aussehen, aber nichts Persönliches (Name, Notiz, Meistbesucht).
        /// </summary>
        public static string ToPageJson(AppSettings settings, bool isIncognito)
        {
            var page = JsonSerializer.SerializeToNode(settings.StartPage)!.AsObject();
            bool hasImage = HasImage(settings);
            page[nameof(StartPageSettings.Background)] = ActiveBackground(settings);
            page["HasImage"] = hasImage;
            // Als Text: Die Zahl wäre für JavaScript zu groß
            page["ImageVersion"] = hasImage ? File.GetLastWriteTimeUtc(settings.StartpageBackgroundPath).Ticks.ToString() : "0";
            // Die Inkognito-Startseite beginnt immer eingeklappt
            page["AreShortcutsOpen"] = !isIncognito && settings.IsStartpageFavoritesVisible;

            if (isIncognito)
            {
                page[nameof(StartPageSettings.Name)] = "";
                page[nameof(StartPageSettings.Note)] = "";
                page[nameof(StartPageSettings.ShowNote)] = false;
                page[nameof(StartPageSettings.ShowMostVisited)] = false;
            }
            return page.ToJsonString();
        }

        /// <summary>Stand vor dem Zurücksetzen, für »Rückgängig«.</summary>
        public sealed record Backup(StartPageSettings Page, string BackgroundPath, bool AreShortcutsOpen);

        /// <summary>Gibt es nichts zurückzusetzen? Der Text der Notiz zählt nicht, er bleibt ohnehin.</summary>
        public static bool IsDefault(AppSettings settings)
        {
            var page = settings.StartPage;
            // Ob der Farbverlauf ausdrücklich gewählt wurde oder nie etwas anderes, sieht gleich aus
            var untouched = new StartPageSettings { Note = page.Note, Background = page.Background };
            return ActiveBackground(settings) == DefaultBackground
                && string.IsNullOrEmpty(settings.StartpageBackgroundPath)
                && settings.IsStartpageFavoritesVisible
                && JsonSerializer.Serialize(page) == JsonSerializer.Serialize(untouched);
        }

        /// <summary>
        /// Startseite wieder wie am Anfang. Was der Nutzer selbst geschrieben oder angelegt hat, bleibt: die Verknüpfungen
        /// und der Text der Notiz (sie wird nur ausgeblendet).
        /// </summary>
        /// <param name="lastBackup">
        /// Bisher gemerkter Stand. Er gilt weiter, wenn es nichts zurückzusetzen gibt: Nach einem Doppelklick brächte
        /// »Rückgängig« sonst nur die schon zurückgesetzte Seite.
        /// </param>
        public static Backup? Reset(AppSettings settings, Backup? lastBackup = null)
        {
            if (IsDefault(settings)) return lastBackup;

            var backup = new Backup(settings.StartPage, settings.StartpageBackgroundPath, settings.IsStartpageFavoritesVisible);
            settings.StartPage = new StartPageSettings { Note = backup.Page.Note };
            settings.StartpageBackgroundPath = "";
            settings.IsStartpageFavoritesVisible = true;
            return backup;
        }

        /// <summary>Zurücksetzen rückgängig machen. Die Notiz hat es nicht angerührt, also bleibt, was inzwischen darin steht.</summary>
        public static void Restore(AppSettings settings, Backup backup)
        {
            backup.Page.Note = settings.StartPage.Note;
            settings.StartPage = backup.Page;
            settings.StartpageBackgroundPath = backup.BackgroundPath;
            settings.IsStartpageFavoritesVisible = backup.AreShortcutsOpen;
        }
    }
}
