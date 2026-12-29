using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using EchoBrowser.Services;

namespace EchoBrowser.Models
{
    /// <summary>
    /// Vom Nutzer angepasste Startseite. Die Standardwerte ergeben die Seite, wie sie ohne Anpassung aussieht. Erlaubte
    /// Werte stehen in <see cref="StartPageOptions"/>; nur darüber kommt etwas herein, auch aus der settings.json.
    /// <para>
    /// Was es schon vorher gab, bleibt in <see cref="AppSettings"/>: Bilddatei (StartpageBackgroundPath), auf- oder
    /// zugeklappte Kacheln (IsStartpageFavoritesVisible) und die Verknüpfungen selbst.
    /// </para>
    /// </summary>
    [JsonConverter(typeof(StartPageSettingsConverter))]
    public class StartPageSettings
    {
        // Hintergrund
        /// <summary>null = noch nie gewählt: das eigene Bild, wenn eines eingestellt ist, sonst der Farbverlauf.</summary>
        public string? Background { get; set; }
        public string BackgroundColor { get; set; } = "#3A4A63";
        /// <summary>Eigenes Bild abdunkeln, in Prozent.</summary>
        public int ImageDim { get; set; }
        /// <summary>Eigenes Bild weichzeichnen, in Pixeln.</summary>
        public int ImageBlur { get; set; }

        // Kopfbereich
        public string Header { get; set; } = "logo";
        /// <summary>Für die Begrüßung, darf leer sein.</summary>
        public string Name { get; set; } = "";

        // Suche
        public bool ShowSearch { get; set; } = true;
        public bool ShowSearchEngine { get; set; } = true;
        public bool ShowSearchButton { get; set; } = true;
        public string SearchWidth { get; set; } = "normal";

        // Kacheln
        /// <summary>Aus: Der ganze Bereich fehlt. Zugeklappt (IsStartpageFavoritesVisible) bleibt die Überschrift stehen.</summary>
        public bool ShowShortcuts { get; set; } = true;
        public string TileSize { get; set; } = "normal";
        public string TileStyle { get; set; } = "outlined";
        public int Columns { get; set; } = 6;
        public bool ShowMostVisited { get; set; } = true;
        public int MostVisitedCount { get; set; } = 6;

        // Notiz
        public bool ShowNote { get; set; }
        public string Note { get; set; } = "";

        public string Position { get; set; } = "top";
    }

    /// <summary>
    /// Liest Eigenschaft für Eigenschaft und prüft jede: Ein falscher Wert (von Hand geändert, aus einer neueren Version)
    /// kostet nur sich selbst, nicht die ganze Einstellungsdatei.
    /// </summary>
    public sealed class StartPageSettingsConverter : JsonConverter<StartPageSettings>
    {
        public override StartPageSettings Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var settings = new StartPageSettings();
            using var json = JsonDocument.ParseValue(ref reader);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return settings;

            foreach (var property in json.RootElement.EnumerateObject())
            {
                StartPageOptions.TrySet(settings, property.Name, property.Value);
            }
            return settings;
        }

        public override void Write(Utf8JsonWriter writer, StartPageSettings value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            foreach (var property in typeof(StartPageSettings).GetProperties())
            {
                writer.WritePropertyName(property.Name);
                JsonSerializer.Serialize(writer, property.GetValue(value), property.PropertyType, options);
            }
            writer.WriteEndObject();
        }
    }
}
