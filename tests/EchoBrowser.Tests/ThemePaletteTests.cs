using System.Windows.Media;
using EchoBrowser.Services;
using Xunit;

namespace EchoBrowser.Tests
{
    /// <summary>Kontraste aller Designs nach WCAG 2.2 AA: Text 4,5:1, Bedienelemente und Fokusrahmen 3:1.</summary>
    public class ThemePaletteTests
    {
        private static readonly string[] Backgrounds =
        {
            "WindowBackgroundBrush", "TabBarBackgroundBrush", "ToolbarBackgroundBrush", "BookmarksBarBackgroundBrush",
            "SurfaceBrush", "SurfaceHoverBrush", "OmniboxBackgroundBrush", "TabBackgroundBrush", "TabHoverBackgroundBrush",
            "TabActiveBackgroundBrush", "ButtonHoverBackgroundBrush", "BookmarkItemHoverBrush"
        };

        private static readonly string[] Readable =
        {
            "TextPrimaryBrush", "TextSecondaryBrush", "TextMutedBrush", "AccentSilverBrush", "AccentSilverBrightBrush",
            "ShieldActiveBrush", "StatusSuccessBrush", "StatusWarningBrush", "StatusDangerBrush"
        };

        public static TheoryData<ThemePreset> Presets => new()
        {
            ThemePreset.SilverAnthracite, ThemePreset.MidnightOled, ThemePreset.TitaniumLight, ThemePreset.CobaltSlate
        };

        [Theory, MemberData(nameof(Presets))]
        public void Text_IsReadableOnEveryBackground(ThemePreset preset)
        {
            var palette = ThemePalettes.For(preset);
            foreach (string text in Readable)
                foreach (string background in Backgrounds)
                    AssertContrast(palette[text], palette[background], Contrast.Text, $"{preset}: {text} auf {background}");
        }

        [Theory, MemberData(nameof(Presets))]
        public void ControlsAndFocus_StandOut(ThemePreset preset)
        {
            var palette = ThemePalettes.For(preset);
            foreach (string line in new[] { "ControlBorderBrush", "OmniboxFocusBorderBrush", "AccentSilverDimBrush" })
                foreach (string background in Backgrounds)
                    AssertContrast(palette[line], palette[background], Contrast.Graphics, $"{preset}: {line} auf {background}");

            AssertContrast(palette["ScrollBarThumbBrush"], palette["ScrollBarTrackBrush"], Contrast.Graphics, $"{preset}: Bildlaufleiste");
            foreach (string danger in new[] { "DangerBackgroundBrush", "DangerHoverBackgroundBrush", "DangerPressedBackgroundBrush" })
                AssertContrast(palette["DangerForegroundBrush"], palette[danger], Contrast.Text, $"{preset}: {danger}");
            AssertContrast(palette["CloseHoverForegroundBrush"], palette["CloseHoverBackgroundBrush"], Contrast.Text, "Schließen-Knopf");
        }

        [Theory]
        [InlineData("#FFFF00")]
        [InlineData("#0000FF")]
        [InlineData("#000000")]
        [InlineData("#FFFFFF")]
        [InlineData("#7F7F7F")]
        [InlineData("#F43F5E")]
        public void CustomAccent_StaysReadableInEveryPreset(string hex)
        {
            foreach (var preset in new[] { ThemePreset.SilverAnthracite, ThemePreset.MidnightOled, ThemePreset.TitaniumLight, ThemePreset.CobaltSlate })
            {
                var palette = ThemePalettes.For(preset);
                ThemeManager.SetAccent(palette, ThemeManager.ColorFromHex(hex));

                foreach (string background in new[] { "SurfaceBrush", "ToolbarBackgroundBrush", "WindowBackgroundBrush", "TabBarBackgroundBrush" })
                {
                    AssertContrast(palette["AccentSilverBrush"], palette[background], Contrast.Text, $"{preset} {hex} auf {background}");
                    AssertContrast(palette["OmniboxFocusBorderBrush"], palette[background], Contrast.Graphics, $"{preset} {hex} Fokus auf {background}");
                    AssertContrast(palette["AccentSilverDimBrush"], palette[background], Contrast.Graphics, $"{preset} {hex} gedämpft auf {background}");
                }
                AssertContrast(Contrast.TextOn(palette["AccentSilverBrush"]), palette["AccentSilverBrush"], Contrast.Text, $"{preset} {hex} Schrift auf Akzent");
                AssertContrast(Contrast.TextOn(palette["AccentSilverBrightBrush"]), palette["AccentSilverBrightBrush"], Contrast.Text, $"{preset} {hex} Schrift auf hellem Akzent");
            }
        }

        [Fact]
        public void GroupTitles_AreReadableOnEveryGroupColor()
        {
            Color text = ThemePalettes.For(ThemePreset.SilverAnthracite)["GroupForegroundBrush"];
            foreach (var color in System.Enum.GetValues<EchoBrowser.Models.TabGroupColor>())
            {
                var brush = (SolidColorBrush)new EchoBrowser.Models.TabGroup { Color = color }.ColorBrush;
                AssertContrast(text, brush.Color, Contrast.Text, color.ToString());
            }
        }

        [Theory]
        [InlineData("#C4C7CC", true)]
        [InlineData("c4c7cc", true)]
        [InlineData("#C4C7C", false)]
        [InlineData("#GGGGGG", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void TryParseHex_AcceptsOnlySixDigits(string? hex, bool valid) => Assert.Equal(valid, ThemeManager.TryParseHex(hex).HasValue);

        private static void AssertContrast(Color foreground, Color background, double minimum, string what)
        {
            double ratio = Contrast.Ratio(foreground, background);
            Assert.True(ratio >= minimum, $"{what}: {ratio:F2}:1 statt mindestens {minimum}:1");
        }
    }
}
