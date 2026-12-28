using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Alle Farben der Oberfläche an einer Stelle: eine Zeile pro Token, eine Spalte pro Design. Oberfläche und interne
    /// Seiten benutzen nur diese Token (docs/DESIGN.md). Die Kontraste nach WCAG 2.2 AA prüft ThemePaletteTests.
    /// </summary>
    public static class ThemePalettes
    {
        // Silber & Anthrazit | Midnight OLED | Titanium Light | Cobalt Slate
        private static readonly (string Key, string Silver, string Oled, string Titanium, string Cobalt)[] Table =
        {
            // Flächen, von hinten nach vorn
            ("TabBarBackgroundBrush",        "#16171A", "#050507", "#DEE2E8", "#0D1321"),
            ("WindowBackgroundBrush",        "#1C1D21", "#07080A", "#E8EBEF", "#111827"),
            ("BookmarksBarBackgroundBrush",  "#202227", "#0E0F13", "#E9EDF2", "#151F33"),
            ("ToolbarBackgroundBrush",       "#25272D", "#111317", "#F3F5F8", "#1A253C"),
            ("SurfaceBrush",                 "#222429", "#0F1014", "#FFFFFF", "#172136"),
            ("SurfaceHoverBrush",            "#2E3138", "#1A1C22", "#EEF1F5", "#212F4B"),
            ("OmniboxBackgroundBrush",       "#18191D", "#090A0D", "#FFFFFF", "#0E1626"),
            ("ButtonHoverBackgroundBrush",   "#353841", "#1E2129", "#E0E4EB", "#263756"),
            ("ButtonPressedBackgroundBrush", "#444853", "#2A2E39", "#D2D7E0", "#32476E"),
            ("BookmarkItemHoverBrush",       "#2E3139", "#1C1E26", "#DAE0E8", "#223352"),

            // Tabs
            ("TabBackgroundBrush",           "#202227", "#0C0D10", "#E6E9EE", "#151F32"),
            ("TabHoverBackgroundBrush",      "#282A31", "#15171C", "#EFF1F5", "#1C2942"),
            ("TabActiveBackgroundBrush",     "#2B2E35", "#16181F", "#FFFFFF", "#1F2D48"),
            ("TabActiveIndicatorBrush",      "#C4C7CC", "#E6E8ED", "#4A5260", "#60A5FA"),
            ("TabBorderBrush",               "#363A42", "#1C1F26", "#CBD1DA", "#2A3C5C"),

            // Linien: Border* trennt nur, ControlBorder* begrenzt Bedienelemente (Kontrast mindestens 3:1)
            ("BorderSubtleBrush",            "#25272D", "#14161B", "#E0E4EB", "#1C273E"),
            ("BorderBrush",                  "#353942", "#20232B", "#CCD2DC", "#263654"),
            ("SurfaceBorderBrush",           "#3B3F48", "#22252D", "#D1D6DE", "#2E4166"),
            ("OmniboxBorderBrush",           "#363942", "#252830", "#C8CED8", "#2B3E63"),
            ("ControlBorderBrush",           "#7B8190", "#666C79", "#747D8C", "#7587AB"),
            ("OmniboxFocusBorderBrush",      "#D6D9DE", "#E2E5EB", "#3E4654", "#60A5FA"),
            // Silberkante: das Licht auf der Oberkante erhabener Flächen
            ("EdgeHighlightBrush",           "#6E737E", "#4B505C", "#FFFFFF", "#4C6796"),

            // Schrift
            ("TextPrimaryBrush",             "#F0F2F5", "#FFFFFF", "#181B20", "#F1F5F9"),
            ("TextSecondaryBrush",           "#B4B8BF", "#A6ABB6", "#454C5A", "#AAB8CC"),
            ("TextMutedBrush",               "#A0A5AF", "#8A92A0", "#525A69", "#98A7BC"),

            // Akzent (vom Nutzer änderbar)
            ("AccentSilverBrush",            "#C4C7CC", "#D0D3D9", "#4E5664", "#93C5FD"),
            ("AccentSilverBrightBrush",      "#F0F2F5", "#FFFFFF", "#1C2028", "#E0F2FE"),
            ("AccentSilverDimBrush",         "#969BA5", "#7E8390", "#5F6775", "#7A97BF"),

            // Zustände
            ("ShieldActiveBrush",            "#38BDF8", "#38BDF8", "#075985", "#38BDF8"),
            ("StatusSuccessBrush",           "#34D399", "#34D399", "#065F46", "#34D399"),
            ("StatusWarningBrush",           "#FBBF24", "#FBBF24", "#8A3F06", "#FBBF24"),
            ("StatusDangerBrush",            "#FC9A9A", "#F98080", "#A81616", "#FC9A9A"),
            ("DangerBackgroundBrush",        "#B3261E", "#B3261E", "#B3261E", "#B3261E"),
            ("DangerHoverBackgroundBrush",   "#C5352C", "#C5352C", "#9B1C15", "#C5352C"),
            ("DangerPressedBackgroundBrush", "#8F1B14", "#8F1B14", "#7E140E", "#8F1B14"),
            ("DangerForegroundBrush",        "#FFFFFF", "#FFFFFF", "#FFFFFF", "#FFFFFF"),

            // Bildlaufleisten
            ("ScrollBarTrackBrush",          "#18191D", "#0A0B0E", "#E8EBEF", "#0E1626"),
            ("ScrollBarThumbBrush",          "#6A707D", "#5A606D", "#7D8694", "#5A74A3"),
            ("ScrollBarThumbHoverBrush",     "#8A909D", "#7A808D", "#5F6775", "#7A94C3"),
        };

        /// <summary>Farben, die in jedem Design gleich sind.</summary>
        private static readonly (string Key, string Color)[] Constant =
        {
            ("CloseHoverBackgroundBrush",    "#C42B1C"), // Schließen-Knopf wie in Windows 11
            ("ClosePressedBackgroundBrush",  "#A72316"),
            ("CloseHoverForegroundBrush",    "#FFFFFF"),
            ("GroupForegroundBrush",         "#202124"), // Schrift auf den Pastelltönen der Tab-Gruppen
        };

        public static Dictionary<string, Color> For(ThemePreset preset)
        {
            var palette = new Dictionary<string, Color>();
            foreach (var row in Table)
            {
                palette[row.Key] = ThemeManager.ColorFromHex(preset switch
                {
                    ThemePreset.MidnightOled => row.Oled,
                    ThemePreset.TitaniumLight => row.Titanium,
                    ThemePreset.CobaltSlate => row.Cobalt,
                    _ => row.Silver
                });
            }
            foreach (var (key, color) in Constant) palette[key] = ThemeManager.ColorFromHex(color);
            return palette;
        }

        /// <summary>Zwei Farben für die Vorschau in der Auswahl: Hintergrund und Akzent; »System« zeigt dunkel und hell.</summary>
        public static (Color First, Color Second) Preview(ThemePreset preset) => preset == ThemePreset.System
            ? (For(ThemePreset.SilverAnthracite)["WindowBackgroundBrush"], For(ThemePreset.TitaniumLight)["WindowBackgroundBrush"])
            : (For(preset)["WindowBackgroundBrush"], For(preset)["AccentSilverBrush"]);

        /// <summary>
        /// Windows-Kontrastdesign: ausschließlich die Farben, die der Nutzer dort gewählt hat – ohne eigene Zwischentöne.
        /// </summary>
        public static Dictionary<string, Color> HighContrast()
        {
            Color back = SystemColors.WindowColor, text = SystemColors.WindowTextColor;
            Color highlight = SystemColors.HighlightColor, onHighlight = SystemColors.HighlightTextColor;

            var palette = new Dictionary<string, Color>();
            foreach (var row in Table)
            {
                palette[row.Key] = row.Key switch
                {
                    "TextPrimaryBrush" or "TextSecondaryBrush" or "TextMutedBrush" => text,
                    "OmniboxFocusBorderBrush" or "TabActiveIndicatorBrush" or "ScrollBarThumbHoverBrush" => highlight,
                    "DangerForegroundBrush" => onHighlight,
                    "DangerBackgroundBrush" or "DangerHoverBackgroundBrush" or "DangerPressedBackgroundBrush" => highlight,
                    _ when row.Key.Contains("Background", StringComparison.Ordinal) || row.Key.Contains("Hover", StringComparison.Ordinal)
                        || row.Key is "SurfaceBrush" or "ScrollBarTrackBrush" => back,
                    _ => text // Linien, Symbole, Zustände
                };
            }
            palette["CloseHoverBackgroundBrush"] = highlight;
            palette["ClosePressedBackgroundBrush"] = highlight;
            palette["CloseHoverForegroundBrush"] = onHighlight;
            palette["GroupForegroundBrush"] = ThemeManager.ColorFromHex("#202124");
            return palette;
        }
    }

    /// <summary>Kontrast nach WCAG 2.2.</summary>
    public static class Contrast
    {
        public const double Text = 4.5;
        /// <summary>Für Symbole, Rahmen von Bedienelementen und den Fokusrahmen.</summary>
        public const double Graphics = 3.0;

        /// <summary>Relative Leuchtdichte, 0 (schwarz) bis 1 (weiß).</summary>
        public static double Luminance(Color c)
        {
            static double Linear(byte value)
            {
                double v = value / 255.0;
                return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        }

        public static double Ratio(Color a, Color b)
        {
            double first = Luminance(a), second = Luminance(b);
            return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
        }

        /// <summary>
        /// Farbe so weit aufhellen oder abdunkeln, bis sie sich von allen Hintergründen genug abhebt. Der Farbton bleibt.
        /// </summary>
        public static Color Ensure(Color color, double ratio, params Color[] backgrounds)
        {
            double average = 0;
            foreach (var background in backgrounds) average += Luminance(background) / backgrounds.Length;
            Color target = average > 0.18 ? Colors.Black : Colors.White;

            for (int step = 0; step <= 20; step++)
            {
                Color candidate = Mix(color, target, step / 20.0);
                if (Array.TrueForAll(backgrounds, b => Ratio(candidate, b) >= ratio)) return candidate;
            }
            return target;
        }

        public static Color Mix(Color from, Color to, double amount) => Color.FromRgb(
            (byte)Math.Round(from.R + (to.R - from.R) * amount),
            (byte)Math.Round(from.G + (to.G - from.G) * amount),
            (byte)Math.Round(from.B + (to.B - from.B) * amount));

        /// <summary>Dunkle oder weiße Schrift – was sich auf der Fläche besser abhebt.</summary>
        public static Color TextOn(Color background)
        {
            Color dark = ThemeManager.ColorFromHex("#16171A");
            return Ratio(dark, background) >= Ratio(Colors.White, background) ? dark : Colors.White;
        }
    }
}
