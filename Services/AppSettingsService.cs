using System;
using System.Collections.Generic;
using System.Text.Json;
using EchoBrowser.Models;

namespace EchoBrowser.Services
{
    public class AppSettingsService
    {
        private static AppSettingsService? _instance;
        public static AppSettingsService Instance => _instance ??= new AppSettingsService();

        private readonly DataFile _file;
        public AppSettings Settings { get; private set; } = new();

        public event Action? SettingsChanged;

        /// <summary>
        /// Eine einzelne Einstellung hat sich geändert (Schlüssel = Eigenschaftsname in AppSettings).
        /// Jedes Fenster wendet sie auf sich an – so gilt eine Änderung sofort in allen Fenstern.
        /// </summary>
        public event Action<string>? SettingChanged;

        /// <summary>Einstellung geändert: speichern und alle Fenster benachrichtigen.</summary>
        public void Changed(string key)
        {
            Save();
            SettingChanged?.Invoke(key);
        }

        /// <summary>Nach dem Zurücksetzen: Alle Fenster wenden jede Einstellung neu an.</summary>
        public void AllChanged()
        {
            foreach (var property in typeof(AppSettings).GetProperties()) SettingChanged?.Invoke(property.Name);
        }

        private AppSettingsService()
        {
            _file = new DataFile(AppPaths.File("settings.json"), keepBackup: true);
            Load();
        }

        public void Load()
        {
            // Standard-Verknüpfungen nur beim ersten Start (bzw. wenn die Datei sie nie enthielt) –
            // hat der Nutzer alle gelöscht, bleibt die Liste leer
            bool hasStoredShortcuts = false;
            Settings = _file.Load(json =>
            {
                hasStoredShortcuts = json.Contains("\"StartpageShortcuts\"", StringComparison.Ordinal);
                return JsonSerializer.Deserialize<AppSettings>(json);
            }) ?? new AppSettings();
            Settings.RepairMissingValues();

            if (!hasStoredShortcuts && Settings.StartpageShortcuts.Count == 0)
            {
                Settings.StartpageShortcuts = DefaultShortcuts();
                Save();
            }

            if (string.IsNullOrWhiteSpace(Settings.DownloadPath))
            {
                Settings.DownloadPath = AppSettings.GetDefaultDownloadPath();
                Save();
            }
        }

        private static List<StartpageShortcut> DefaultShortcuts() => new()
        {
            new StartpageShortcut("Google", "https://www.google.com", "google"),
            new StartpageShortcut("YouTube", "https://www.youtube.com", "youtube"),
            new StartpageShortcut("GitHub", "https://github.com", "github"),
            new StartpageShortcut("ChatGPT", "https://chatgpt.com", "chatgpt"),
            new StartpageShortcut("Wikipedia", "https://de.wikipedia.org", "wikipedia"),
            new StartpageShortcut("Reddit", "https://reddit.com", "reddit")
        };

        /// <summary>
        /// Einstellungen zurücksetzen. Was der Nutzer selbst angelegt hat, bleibt: Verknüpfungen, der Text der Notiz, angeheftete
        /// Erweiterungen, Ausnahmen pro Website – und die Sprache, sonst käme die Einrichtung vom ersten Start wieder.
        /// </summary>
        public void ResetToDefaults()
        {
            var old = Settings;
            Settings = new AppSettings
            {
                Language = old.Language,
                HasCompletedFirstRunLanguageSetup = old.HasCompletedFirstRunLanguageSetup,
                StartpageShortcuts = old.StartpageShortcuts.Count > 0 ? old.StartpageShortcuts : DefaultShortcuts(),
                StartPage = new StartPageSettings { Note = old.StartPage.Note },
                PinnedExtensionIds = old.PinnedExtensionIds,
                DisabledExtensionIds = old.DisabledExtensionIds,
                KeepOpenExtensionPopupIds = old.KeepOpenExtensionPopupIds,
                ExtensionSiteAccess = old.ExtensionSiteAccess,
                ExtensionsBlockedInIncognito = old.ExtensionsBlockedInIncognito,
                WhitelistedShieldDomains = old.WhitelistedShieldDomains,
                PopupAllowedDomains = old.PopupAllowedDomains
            };
            Save();
        }

        private static readonly JsonSerializerOptions SaveOptions = new() { WriteIndented = true };

        /// <summary>
        /// Speichern: Inhalt jetzt erzeugen (aufrufender Thread), schreiben im Hintergrund – Schieberegler der
        /// Einstellungsseite rufen das sehr oft auf. Beim Beenden wartet App auf BackgroundFileWriter.Flush.
        /// </summary>
        public void Save()
        {
            try
            {
                _file.Save(JsonSerializer.Serialize(Settings, SaveOptions));
                SettingsChanged?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Warn("Einstellungen konnten nicht gespeichert werden", ex);
            }
        }

        public void SetSearchEngine(string engineKey)
        {
            string? engine = SettingValues.Match(SettingValues.SearchEngines, engineKey);
            if (engine == null)
            {
                Log.Warn($"Unbekannte Suchmaschine '{engineKey}' ignoriert");
                return;
            }
            Settings.SearchEngine = engine;
            Changed(nameof(AppSettings.SearchEngine));
        }

        public string GetSearchUrl(string query)
        {
            string encoded = Uri.EscapeDataString(query);
            return Settings.SearchEngine switch
            {
                "google" => $"https://www.google.com/search?q={encoded}",
                "bing" => $"https://www.bing.com/search?q={encoded}",
                "ecosia" => $"https://www.ecosia.org/search?q={encoded}",
                "brave" => $"https://search.brave.com/search?q={encoded}",
                "startpage" => $"https://www.startpage.com/do/dsearch?query={encoded}",
                _ => $"https://duckduckgo.com/?q={encoded}" // Default: DuckDuckGo
            };
        }

        public string GetSearchEngineDisplayName()
        {
            return Settings.SearchEngine switch
            {
                "google" => "Google",
                "bing" => "Bing",
                "ecosia" => "Ecosia",
                "brave" => "Brave",
                "startpage" => "Startpage",
                _ => "DuckDuckGo"
            };
        }
    }
}
