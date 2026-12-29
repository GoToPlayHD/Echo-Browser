using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace EchoBrowser.Services
{
    public enum ThemePreset
    {
        SilverAnthracite,
        MidnightOled,
        TitaniumLight,
        CobaltSlate,
        /// <summary>Folgt dem hellen bzw. dunklen Modus von Windows (Titanium Light bzw. Silber &amp; Anthrazit).</summary>
        System
    }

    public class ThemeManager
    {
        private static ThemeManager? _instance;
        public static ThemeManager Instance => _instance ??= new ThemeManager();

        private const string DefaultAccentHex = "#C4C7CC";

        /// <summary>Gewähltes Preset (kann "System" sein).</summary>
        public ThemePreset CurrentPreset { get; private set; } = ThemePreset.SilverAnthracite;

        /// <summary>Tatsächlich angezeigtes Preset ("System" aufgelöst).</summary>
        public ThemePreset EffectivePreset => CurrentPreset == ThemePreset.System
            ? (WindowsUsesLightTheme() ? ThemePreset.TitaniumLight : ThemePreset.SilverAnthracite)
            : CurrentPreset;

        /// <summary>Helles Design aktiv – für Webseiten (prefers-color-scheme) und die internen Seiten.</summary>
        public bool IsLight => SystemParameters.HighContrast
            ? Contrast.Luminance(SystemColors.WindowColor) > 0.5
            : EffectivePreset == ThemePreset.TitaniumLight;

        /// <summary>Preset oder Akzentfarbe hat sich geändert (auch durch Umschalten des Windows-Modus).</summary>
        public event Action<ThemePreset>? ThemeChanged;

        private Color? _customAccent;
        private Dictionary<string, Color> _palette = ThemePalettes.For(ThemePreset.SilverAnthracite);

        private ThemeManager()
        {
            // Heller/dunkler Modus und Kontrastdesigns von Windows können sich jederzeit ändern
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }

        /// <summary>Beim Start einmal: gespeichertes Design und Akzentfarbe laden, bevor das erste Fenster entsteht.</summary>
        public void Initialize(Models.AppSettings settings)
        {
            _customAccent = TryParseHex(settings.AccentColor) is { } accent && ToHex(accent) != DefaultAccentHex ? accent : null;
            ApplyPreset(Enum.TryParse<ThemePreset>(settings.ThemePreset, out var preset) ? preset : ThemePreset.SilverAnthracite);
        }

        public void ApplyPreset(ThemePreset preset)
        {
            CurrentPreset = preset;
            Apply();
        }

        private void Apply()
        {
            bool highContrast = SystemParameters.HighContrast;
            // Eigene Akzentfarbe gilt für alle Presets, aber nie gegen ein Kontrastdesign von Windows
            _palette = highContrast ? ThemePalettes.HighContrast() : PaletteOf(EffectivePreset);

            // Schrift auf Akzentflächen
            _palette["AccentForegroundBrush"] = Contrast.TextOn(_palette["AccentSilverBrush"]);
            _palette["AccentBrightForegroundBrush"] = Contrast.TextOn(_palette["AccentSilverBrightBrush"]);
            // Rahmen um gewählte und überfahrene Zeilen: nur im Kontrastdesign, dort fehlen die Flächentöne
            _palette["SelectionEdgeBrush"] = highContrast ? SystemColors.HighlightColor : Colors.Transparent;

            foreach (var (key, color) in _palette) SetResourceColor(key, color);
            SetEdge(highContrast ? _palette["SurfaceBorderBrush"] : _palette["EdgeHighlightBrush"], _palette["SurfaceBorderBrush"]);

            // Schatten: im hellen Design deutlich zarter (wie --echo-shadow-k auf den internen Seiten)
            bool light = IsLight;
            SetShadow("ElevationShadow", 22, 5, highContrast ? 0 : light ? 0.16 : 0.45);
            SetShadow("ElevationShadowStrong", 30, 7, highContrast ? 0 : light ? 0.22 : 0.6);

            ThemeChanged?.Invoke(CurrentPreset);
        }

        /// <summary>Farben eines Designs samt eigener Akzentfarbe: So sieht Echo aus, wenn der Nutzer es wählt.</summary>
        public Dictionary<string, Color> PaletteOf(ThemePreset preset)
        {
            var palette = ThemePalettes.For(preset);
            if (_customAccent is { } accent) SetAccent(palette, accent);
            return palette;
        }

        public void SetAccentColor(Color color)
        {
            _customAccent = string.Equals(ToHex(color), DefaultAccentHex, StringComparison.OrdinalIgnoreCase) ? null : color;
            Apply();
        }

        /// <summary>
        /// Akzentfarbe des Nutzers und die daraus abgeleiteten Töne. Sie wird auch als Schrift und Symbolfarbe benutzt –
        /// deshalb so weit aufgehellt oder abgedunkelt, bis sie überall lesbar ist (WCAG 2.2 AA).
        /// </summary>
        public static void SetAccent(Dictionary<string, Color> palette, Color chosen)
        {
            var backgrounds = new[]
            {
                palette["SurfaceBrush"], palette["SurfaceHoverBrush"], palette["ToolbarBackgroundBrush"],
                palette["WindowBackgroundBrush"], palette["TabBarBackgroundBrush"], palette["ButtonHoverBackgroundBrush"]
            };
            Color accent = Contrast.Ensure(chosen, Contrast.Text, backgrounds);
            bool light = Contrast.Luminance(palette["SurfaceBrush"]) > 0.5;

            palette["AccentSilverBrush"] = accent;
            // Hover-Ton: weiter weg vom Hintergrund
            Color bright = Contrast.Mix(accent, light ? Colors.Black : Colors.White, 0.45);
            palette["AccentSilverBrightBrush"] = bright;
            palette["OmniboxFocusBorderBrush"] = bright;
            palette["TabActiveIndicatorBrush"] = accent;
            // Zurückhaltender Ton für Nebensymbole
            palette["AccentSilverDimBrush"] = Contrast.Ensure(
                Contrast.Mix(accent, palette["SurfaceBrush"], 0.35), Contrast.Graphics, backgrounds);
        }

        /// <summary>
        /// Farbe so anpassen, dass sie auf dem aktuellen Hintergrund sichtbar bleibt (Symbolfarben, die der Nutzer gewählt
        /// hat). Ungültige Werte bleiben unverändert.
        /// </summary>
        public string ReadableOnBackground(string hex) => TryParseHex(hex) is { } color
            ? ToHex(Contrast.Ensure(color, Contrast.Graphics, _palette["SurfaceBrush"], _palette["WindowBackgroundBrush"]))
            : hex;

        /// <summary>Silberkante: der Rahmen erhabener Flächen, oben hell und nach unten auslaufend.</summary>
        private static void SetEdge(Color top, Color bottom)
        {
            // Absolute Höhe statt Anteil: Das Licht soll bei kleinen und großen Flächen gleich aussehen
            var brush = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 36)) { MappingMode = BrushMappingMode.Absolute };
            brush.Freeze();
            Application.Current.Resources["EdgeBrush"] = brush;
        }

        private static void SetShadow(string key, double blur, double depth, double opacity)
        {
            var shadow = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = blur,
                ShadowDepth = depth,
                Direction = 270,
                Color = Colors.Black,
                Opacity = opacity
            };
            shadow.Freeze();
            Application.Current.Resources[key] = shadow;
        }

        private static void SetResourceColor(string key, Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            Application.Current.Resources[key] = brush;
        }

        #region Windows-Modus (hell/dunkel)

        /// <summary>Windows-Einstellung "App-Modus": hell (true) oder dunkel (false).</summary>
        public static bool WindowsUsesLightTheme()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
            }
            catch
            {
                return false;
            }
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility)) return;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                // Das Ereignis kommt oft und aus vielen Gründen – nur reagieren, wenn sich sichtbar etwas ändert
                var expected = SystemParameters.HighContrast ? ThemePalettes.HighContrast() : ThemePalettes.For(EffectivePreset);
                if (expected["WindowBackgroundBrush"] != _palette["WindowBackgroundBrush"] ||
                    expected["TextPrimaryBrush"] != _palette["TextPrimaryBrush"])
                {
                    Apply();
                }
            });
        }

        #endregion

        #region CSS für interne Seiten

        /// <summary>
        /// Die aktuelle Palette als CSS-Variablen (--echo-…) für Start-, Einstellungs- und Absturzseite.
        /// Die Seiten übernehmen damit Preset und Akzentfarbe des Browsers.
        /// </summary>
        public string GetCssVariables()
        {
            bool light = IsLight;
            var css = new StringBuilder(":root{");
            css.Append("color-scheme:").Append(light ? "light" : "dark").Append(';');

            void Var(string name, string resourceKey) => css.Append("--echo-").Append(name).Append(':').Append(ResourceHex(resourceKey)).Append(';');
            Var("window", "WindowBackgroundBrush");
            Var("toolbar", "ToolbarBackgroundBrush");
            Var("surface", "SurfaceBrush");
            Var("surface-hover", "SurfaceHoverBrush");
            Var("surface-active", "ButtonPressedBackgroundBrush");
            Var("border", "BorderBrush");
            Var("border-subtle", "BorderSubtleBrush");
            Var("omnibox", "OmniboxBackgroundBrush");
            Var("focus", "OmniboxFocusBorderBrush");
            Var("text", "TextPrimaryBrush");
            Var("text-secondary", "TextSecondaryBrush");
            Var("text-muted", "TextMutedBrush");
            Var("accent", "AccentSilverBrush");
            Var("accent-bright", "AccentSilverBrightBrush");
            Var("accent-dim", "AccentSilverDimBrush");
            Var("accent-foreground", "AccentForegroundBrush");
            Var("accent-bright-foreground", "AccentBrightForegroundBrush");
            Var("control-border", "ControlBorderBrush");
            Var("edge", "EdgeHighlightBrush");
            Var("shield", "ShieldActiveBrush");
            Var("success", "StatusSuccessBrush");
            Var("warning", "StatusWarningBrush");
            Var("danger", "StatusDangerBrush");
            Var("danger-background", "DangerBackgroundBrush");
            Var("danger-background-hover", "DangerHoverBackgroundBrush");
            Var("danger-foreground", "DangerForegroundBrush");
            Var("scrollbar", "ScrollBarThumbBrush");
            Var("scrollbar-hover", "ScrollBarThumbHoverBrush");

            // Schatten sind im hellen Design deutlich zarter; das Logo braucht dort dunkle statt helle Töne
            css.Append("--echo-shadow-k:").Append(light ? "0.35" : "1").Append(';');
            string[] logo = light
                ? new[] { "#1C2028", "#3E4654", "#7E8796", "#A0A8B4" }
                : new[] { "#FFFFFF", "#E6E9EE", "#9DA3AF", "#525866" };
            for (int i = 0; i < logo.Length; i++)
            {
                css.Append("--echo-logo-").Append(i + 1).Append(':').Append(logo[i]).Append(';');
            }

            // Form, Schrift und Bewegung: abgestimmt auf Themes/Tokens.xaml
            css.Append(CssConstants);
            return css.Append('}').ToString();
        }

        internal const string CssConstants =
            "--echo-radius-sm:4px;--echo-radius-md:6px;--echo-radius-lg:10px;--echo-radius-xl:12px;--echo-radius-pill:999px;" +
            "--echo-font-ui:'Segoe UI Variable Text','Segoe UI',system-ui,sans-serif;" +
            "--echo-font-display:Bahnschrift,'Segoe UI Variable Display','Segoe UI',system-ui,sans-serif;" +
            "--echo-size-caption:12px;--echo-size-body:13px;--echo-size-input:14px;--echo-size-title:16px;" +
            "--echo-size-headline:22px;--echo-size-display:30px;" +
            "--echo-space-1:4px;--echo-space-2:8px;--echo-space-3:12px;--echo-space-4:16px;--echo-space-5:24px;--echo-space-6:32px;" +
            "--echo-motion-fast:120ms;--echo-motion-base:180ms;";

        private static string ResourceHex(string key) =>
            Application.Current?.Resources[key] is SolidColorBrush brush ? ToHex(brush.Color) : "#808080";

        public static string ToHex(Color color) => string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}");

        #endregion

        /// <summary>Preset anwenden und in den Einstellungen speichern. Unbekannte Namen werden ignoriert.</summary>
        public bool ApplyAndSavePreset(string presetName)
        {
            if (!Enum.TryParse<ThemePreset>(presetName, out var preset)) return false;

            ApplyPreset(preset);
            AppSettingsService.Instance.Settings.ThemePreset = presetName;
            AppSettingsService.Instance.Save();
            return true;
        }

        /// <summary>Akzentfarbe (#RRGGBB) anwenden und speichern. Ungültige Werte werden ignoriert.</summary>
        public bool ApplyAndSaveAccentColor(string hex)
        {
            if (TryParseHex(hex) is not { } color) return false;

            SetAccentColor(color);
            AppSettingsService.Instance.Settings.AccentColor = hex;
            AppSettingsService.Instance.Save();
            return true;
        }

        /// <summary>"#RRGGBB" (auch ohne #) oder null bei ungültigen Werten.</summary>
        public static Color? TryParseHex(string? hex)
        {
            string digits = hex?.Trim().TrimStart('#') ?? "";
            return digits.Length == 6 && digits.All(char.IsAsciiHexDigit) ? ColorFromHex(digits) : null;
        }

        public static Color ColorFromHex(string hex)
        {
            hex = hex.Replace("#", "").Trim();
            if (hex.Length == 6)
            {
                byte r = Convert.ToByte(hex.Substring(0, 2), 16);
                byte g = Convert.ToByte(hex.Substring(2, 2), 16);
                byte b = Convert.ToByte(hex.Substring(4, 2), 16);
                return Color.FromRgb(r, g, b);
            }
            if (hex.Length == 8)
            {
                byte a = Convert.ToByte(hex.Substring(0, 2), 16);
                byte r = Convert.ToByte(hex.Substring(2, 2), 16);
                byte g = Convert.ToByte(hex.Substring(4, 2), 16);
                byte b = Convert.ToByte(hex.Substring(6, 2), 16);
                return Color.FromArgb(a, r, g, b);
            }
            return Colors.Gray;
        }
    }
}
