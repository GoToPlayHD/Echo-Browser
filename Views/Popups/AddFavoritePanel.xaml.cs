using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EchoBrowser.Models;
using EchoBrowser.Services;
using EchoBrowser.Views.Controls;

namespace EchoBrowser.Views.Popups
{
    /// <summary>Formular "Favorit hinzufügen" für die Seitenleiste.</summary>
    public partial class AddFavoritePanel : UserControl
    {
        /// <summary>
        /// Wählbare Symbole: Key (Zeichnung in Models/SidebarFavorite.cs), Name und Farbe. Das erste ist vorausgewählt;
        /// "globe" steht für das eigene Symbol der Website.
        /// </summary>
        private static readonly (string Key, string? Name, string Color)[] Icons =
        {
            ("globe", null, "#C4C7CC"),
            ("google", "Google", "#4285F4"),
            ("youtube", "YouTube", "#FF4444"),
            ("github", "GitHub", "#C4C7CC"),
            ("chatgpt", "ChatGPT", "#34D399"),
            ("reddit", "Reddit", "#FF6633"),
            ("wikipedia", "Wikipedia", "#C4C7CC")
        };

        /// <summary>Gültige Eingabe bestätigt: Titel, URL, Icon-Key, Icon-Farbe.</summary>
        public event Action<string, string, string, string>? FavoriteCreated;

        /// <summary>Abbrechen wurde geklickt.</summary>
        public event Action? Cancelled;

        public AddFavoritePanel()
        {
            InitializeComponent();
        }

        /// <summary>Erstes Eingabefeld – das Hauptfenster setzt den Fokus darauf (siehe FocusWpfInput).</summary>
        public TextBox InitialFocusTarget => txtAddFavTitle;

        /// <summary>Formular zurücksetzen.</summary>
        public void Prepare()
        {
            txtAddFavTitle.Text = "";
            txtAddFavUrl.Text = "https://";
            SetError(false);

            // Bei jedem Öffnen neu: Namen und Farben passen dann zu Sprache und Design
            panelIcons.Children.Clear();
            for (int i = 0; i < Icons.Length; i++)
            {
                var (key, name, color) = Icons[i];
                panelIcons.Children.Add(new RadioButton
                {
                    Tag = i,
                    IsChecked = i == 0,
                    ToolTip = name ?? Tr.Get("Sidebar_IconWebsite"),
                    Content = new System.Windows.Shapes.Path
                    {
                        Data = Geometry.Parse(SidebarFavorite.GetSvgPathForIconKey(key)),
                        Fill = new SolidColorBrush(ThemeManager.ColorFromHex(ThemeManager.Instance.ReadableOnBackground(color))),
                        Width = 16,
                        Height = 16,
                        Stretch = Stretch.Uniform
                    }
                });
            }
        }

        private void Submit()
        {
            // Ein leeres Feld wird zu "https://" – auch das ist keine gültige Adresse
            string url = UrlHelper.NormalizeUserUrl(txtAddFavUrl.Text);
            if (!Uri.TryCreate(url, UriKind.Absolute, out _))
            {
                ShowError();
                return;
            }

            string title = txtAddFavTitle.Text.Trim();
            if (title.Length == 0)
            {
                title = UrlHelper.HostForDisplay(url);
            }

            var chosen = panelIcons.Children.OfType<RadioButton>().First(r => r.IsChecked == true);
            var (iconKey, _, iconColor) = Icons[(int)chosen.Tag];
            FavoriteCreated?.Invoke(title, url, iconKey, iconColor);
        }

        private void ShowError()
        {
            SetError(true);
            txtAddFavUrl.Focus();
            txtAddFavUrl.CaretIndex = txtAddFavUrl.Text.Length;
            UIElementAutomationPeer.CreatePeerForElement(txtError)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        /// <summary>Fehler am Feld; als Hilfetext hört ihn auch, wer später zum Feld zurückkehrt.</summary>
        private void SetError(bool hasError)
        {
            Look.SetHasError(txtAddFavUrl, hasError);
            AutomationProperties.SetHelpText(txtAddFavUrl, hasError ? txtError.Text : "");
        }

        private void TxtAddFavUrl_TextChanged(object sender, TextChangedEventArgs e) => SetError(false);

        /// <summary>Enter bestätigt aus jedem Feld (IsDefault wirkt in einem Popup nicht zuverlässig); Knöpfe behandeln es selbst.</summary>
        private void Form_KeyDown(object sender, KeyEventArgs e)
        {
            // Wiederholung: Das Enter, das dieses Formular geöffnet hat, ist noch gedrückt
            if (e.Key != Key.Enter || e.IsRepeat) return;
            // Enter auf einem Symbol meint dieses Symbol, auch wenn es noch nicht mit der Leertaste gewählt ist
            if (e.OriginalSource is RadioButton icon) icon.IsChecked = true;
            Submit();
            e.Handled = true;
        }

        private void BtnSaveAddFavorite_Click(object sender, RoutedEventArgs e) => Submit();

        private void BtnCancelAddFavorite_Click(object sender, RoutedEventArgs e) => Cancelled?.Invoke();
    }
}
