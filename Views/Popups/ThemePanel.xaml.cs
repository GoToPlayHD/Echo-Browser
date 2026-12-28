using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using EchoBrowser.Services;

namespace EchoBrowser.Views.Popups
{
    /// <summary>Name eines Designs → zweifarbige Vorschau.</summary>
    internal sealed class PresetPreviewConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var (first, second) = ThemePalettes.Preview(Enum.Parse<ThemePreset>((string)value));
            var stops = new GradientStopCollection { new(first, 0.5), new(second, 0.5) };
            return new LinearGradientBrush(stops, new Point(0, 0), new Point(1, 1));
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>Inhalt des Theme-Popups: Preset und Akzentfarbe wählen.</summary>
    public partial class ThemePanel : UserControl
    {
        /// <summary>Ein Preset oder eine Farbe wurde gewählt – das Popup kann geschlossen werden.</summary>
        public event Action? SelectionMade;

        public ThemePanel()
        {
            InitializeComponent();
        }

        private void Panel_Loaded(object sender, RoutedEventArgs e)
        {
            ShowCurrentChoice();
            // Auch die Einstellungen und andere Fenster ändern das Design. Loaded kann mehrmals ohne Unloaded kommen
            ThemeManager.Instance.ThemeChanged -= OnThemeChanged;
            ThemeManager.Instance.ThemeChanged += OnThemeChanged;
        }

        private void Panel_Unloaded(object sender, RoutedEventArgs e) => ThemeManager.Instance.ThemeChanged -= OnThemeChanged;

        // Nicht sofort: Eine neue Akzentfarbe steht erst nach dem Ereignis in den Einstellungen
        private void OnThemeChanged(ThemePreset preset) => Dispatcher.BeginInvoke(new Action(ShowCurrentChoice));

        private bool _isShowingChoice;

        private void ShowCurrentChoice()
        {
            _isShowingChoice = true;
            string preset = ThemeManager.Instance.CurrentPreset.ToString();
            foreach (RadioButton choice in panelPresets.Children)
            {
                choice.IsChecked = (string)choice.Tag == preset;
            }

            // Ungültige Werte gelten wie im ThemeManager als Standardfarbe – das ist der erste Farbknopf
            var accents = panelAccents.Children.Cast<RadioButton>().ToList();
            string accent = ThemeManager.TryParseHex(AppSettingsService.Instance.Settings.AccentColor) is { } color
                ? ThemeManager.ToHex(color)
                : (string)accents[0].Content;
            if (accents.All(a => (string?)a.Content != accent))
            {
                // Bleibt danach stehen, damit die eigene Farbe nach einem Versuch mit einer anderen nicht verloren ist
                btnCustomAccent.Content = accent;
                btnCustomAccent.Foreground = new SolidColorBrush(Contrast.TextOn(ThemeManager.ColorFromHex(accent)));
                btnCustomAccent.Visibility = Visibility.Visible;
            }
            foreach (var choice in accents)
            {
                choice.IsChecked = (string?)choice.Content == accent;
            }
            _isShowingChoice = false;
        }

        // Checked statt Click: Screenreader wählen aus, ohne zu klicken
        private void Preset_Checked(object sender, RoutedEventArgs e)
        {
            if (!_isShowingChoice) ThemeManager.Instance.ApplyAndSavePreset((string)((RadioButton)e.OriginalSource).Tag);
        }

        private void Accent_Checked(object sender, RoutedEventArgs e)
        {
            if (!_isShowingChoice) ThemeManager.Instance.ApplyAndSaveAccentColor((string)((RadioButton)e.OriginalSource).Content);
        }

        private void Choice_Click(object sender, RoutedEventArgs e) => SelectionMade?.Invoke();
    }
}
