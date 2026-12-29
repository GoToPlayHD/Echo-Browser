using System;
using System.Collections.Generic;
using System.IO;

namespace EchoBrowser.Models
{
    public class AppSettings
    {
        // 1. General & Startup
        public string StartupBehavior { get; set; } = "startpage"; // "startpage", "restore_session", "custom_url"
        public string CustomStartupUrl { get; set; } = "https://www.google.com";
        public bool ShowHomeButton { get; set; } = true;

        // 2. Search
        public string SearchEngine { get; set; } = "duckduckgo"; // duckduckgo, google, bing, ecosia, brave, startpage
        public bool EnableSearchSuggestions { get; set; } = true;

        // 3. Appearance
        public string ThemePreset { get; set; } = "SilverAnthracite"; // SilverAnthracite, MidnightOled, TitaniumLight, CobaltSlate
        public string AccentColor { get; set; } = "#C4C7CC";
        public bool IsBookmarksBarVisible { get; set; } = true;
        public bool IsSidebarVisible { get; set; } = true;
        public bool IsStartpageFavoritesVisible { get; set; } = true;
        /// <summary>Eigenes Hintergrundbild der Startseite (Dateipfad, leer = Farbverlauf des Themes).</summary>
        public string StartpageBackgroundPath { get; set; } = "";
        /// <summary>Angepasste Startseite (Hintergrund, Kopfbereich, Suche, Kacheln, Notiz).</summary>
        public StartPageSettings StartPage { get; set; } = new();
        /// <summary>Windows-11-Transparenzeffekt (Mica) in der Tab-Leiste.</summary>
        public bool UseMica { get; set; } = true;
        public int DefaultZoomPercent { get; set; } = 100; // 75, 90, 100, 110, 125, 150

        // Toolbar Buttons Visibility
        public bool ShowSidebarButton { get; set; } = true;
        public bool ShowBackButton { get; set; } = true;
        public bool ShowForwardButton { get; set; } = true;
        public bool ShowReloadButton { get; set; } = true;
        public bool ShowSearchEngineSelector { get; set; } = true;
        public bool ShowExtensionsButton { get; set; } = true;
        public bool ShowDownloadsButton { get; set; } = true;
        public bool ShowSplitViewButton { get; set; } = true;

        // 4. Privacy & Security
        public bool IsAdBlockerEnabled { get; set; } = true;
        public string AdBlockerFilterUrl { get; set; } = "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts";
        public string TrackingPreventionLevel { get; set; } = "balanced"; // "none", "balanced", "strict"
        public bool BlockPopups { get; set; } = true;
        public bool EnableJavaScript { get; set; } = true;
        public bool SendDoNotTrack { get; set; } = true;
        /// <summary>
        /// Erweiterungen in Inkognito-Fenstern: Diese nutzen dann statt InPrivate ein eigenes, temporäres Profil
        /// (WebView2 sperrt Erweiterungen im InPrivate-Profil), das beim Schließen des letzten Inkognito-Fensters gelöscht wird.
        /// </summary>
        public bool AllowExtensionsInIncognito { get; set; } = false;
        public bool ClearDataOnExit { get; set; } = false;
        public bool SavePasswords { get; set; } = true;
        public bool AutofillForms { get; set; } = true;

        // 5. Downloads
        public string DownloadPath { get; set; } = GetDefaultDownloadPath();
        public bool AskDownloadLocation { get; set; } = false;

        // 6. Tabs & Behavior
        public bool OpenNewTabInBackground { get; set; } = false;
        public bool WarnOnClosingMultipleTabs { get; set; } = true;

        /// <summary>Inaktive Tabs nach so vielen Minuten schlafen legen (0 = nie), siehe TabSleepPolicy.</summary>
        public int TabSleepMinutes { get; set; } = Services.TabSleepPolicy.DefaultMinutes;

        /// <summary>Tabs als Liste links statt oben (wie Edge); schmal = nur Symbole.</summary>
        public bool VerticalTabs { get; set; } = false;
        public bool VerticalTabsNarrow { get; set; } = false;

        // 7. Startpage Shortcuts
        public List<StartpageShortcut> StartpageShortcuts { get; set; } = new();

        // 8. Extensions
        public List<string> PinnedExtensionIds { get; set; } = new();
        /// <summary>Vom Nutzer ausgeschaltete Erweiterungen (siehe ExtensionService.RememberEnabled).</summary>
        public List<string> DisabledExtensionIds { get; set; } = new();
        /// <summary>Lesezeichenleiste gesperrt: Lesezeichen und Gruppen lassen sich nicht verschieben.</summary>
        public bool IsBookmarksBarLocked { get; set; } = false;
        /// <summary>Erweiterungen, die rechts im Fenster angedockt öffnen statt als Popup unter der Symbolleiste.</summary>
        public List<string> KeepOpenExtensionPopupIds { get; set; } = new();
        /// <summary>Breite der angedockten Erweiterung; 0 = so breit wie ihr Inhalt.</summary>
        public double ExtensionPanelWidth { get; set; } = 0;
        /// <summary>Vom Nutzer festgelegter Zugriff auf Websites je Erweiterungs-ID (fehlt = wie die Erweiterung es verlangt).</summary>
        public Dictionary<string, ExtensionSiteAccess> ExtensionSiteAccess { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Erweiterungen, die trotz <see cref="AllowExtensionsInIncognito"/> nicht in Inkognito-Fenstern laufen.</summary>
        public List<string> ExtensionsBlockedInIncognito { get; set; } = new();

        // 9. Localization
        public string Language { get; set; } = "de"; // "de", "en", "fr", "es"
        /// <summary>Ersteinrichtung erledigt oder übersprungen (früher nur die Sprachauswahl, daher der Name).</summary>
        public bool HasCompletedFirstRunLanguageSetup { get; set; } = false;
        /// <summary>Schritt der noch offenen Ersteinrichtung, 0 = noch nie gezeigt (siehe FirstRunSetup).</summary>
        public int FirstRunStep { get; set; } = 0;

        // 10. Shield Whitelist (Domains where tracking protection is turned off)
        public HashSet<string> WhitelistedShieldDomains { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        // Websites, die Popups ohne Klick öffnen dürfen
        public HashSet<string> PopupAllowedDomains { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        // 11. Updates (Velopack)
        // Die Update-Quelle ist fest (UpdateService.DefaultUpdateUrl). Ein "UpdateUrl" aus älteren
        // settings.json wird beim Laden ignoriert und beim nächsten Speichern entfernt.
        public bool AutoCheckForUpdates { get; set; } = true;
        public bool CheckPrereleaseUpdates { get; set; } = false;

        /// <summary>
        /// Fehlende oder auf null stehende Werte (alte oder von Hand geänderte settings.json) durch die Standardwerte
        /// ersetzen – der Rest von Echo verlässt sich darauf, dass sie da sind.
        /// </summary>
        public void RepairMissingValues()
        {
            var defaults = new AppSettings();
            foreach (var property in typeof(AppSettings).GetProperties())
            {
                if (property.CanWrite && !property.PropertyType.IsValueType && property.GetValue(this) == null)
                {
                    property.SetValue(this, property.GetValue(defaults));
                }
            }
            StartpageShortcuts.RemoveAll(s => s == null);
            // Beim Lesen von JSON geht der Vergleich ohne Groß-/Kleinschreibung verloren
            WhitelistedShieldDomains = new(WhitelistedShieldDomains, StringComparer.OrdinalIgnoreCase);
            PopupAllowedDomains = new(PopupAllowedDomains, StringComparer.OrdinalIgnoreCase);
            ExtensionSiteAccess = new(ExtensionSiteAccess.Where(e => e.Value != null), StringComparer.OrdinalIgnoreCase);
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, PreserveSig = false)]
        private static extern string SHGetKnownFolderPath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid folder, uint flags, IntPtr token);

        /// <summary>Der Downloads-Ordner von Windows – auch wenn der Nutzer ihn verschoben hat (z.B. auf ein anderes Laufwerk).</summary>
        public static string GetDefaultDownloadPath()
        {
            try
            {
                string downloads = SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero);
                if (Directory.Exists(downloads)) return downloads;
            }
            catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.COMException or ArgumentException)
            {
                // Ordner nicht (mehr) vorhanden
            }

            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }
    }
}

