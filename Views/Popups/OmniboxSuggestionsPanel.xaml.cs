using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EchoBrowser.Services;

namespace EchoBrowser.Views.Popups
{
    /// <summary>
    /// Vorschlagsliste unter der Adressleiste. Die Auswahl steuert das Hauptfenster per Pfeiltasten;
    /// ein Klick wählt direkt (schon beim Drücken, bevor die Adressleiste den Fokus verliert).
    /// </summary>
    public partial class OmniboxSuggestionsPanel : UserControl
    {
        /// <summary>Vorschlag per Maus gewählt.</summary>
        public event Action<OmniboxSuggestion>? SuggestionChosen;

        public OmniboxSuggestionsPanel()
        {
            InitializeComponent();
            // Beim nächsten Öffnen soll derselbe Vorschlag wieder angesagt werden
            Unloaded += (s, e) => txtAnnouncement.Text = "";
        }

        public int Count => list.Items.Count;

        public OmniboxSuggestion? Selected => list.SelectedItem as OmniboxSuggestion;

        public IReadOnlyList<OmniboxSuggestion> Items
        {
            get
            {
                var items = new List<OmniboxSuggestion>();
                foreach (var item in list.Items) items.Add((OmniboxSuggestion)item);
                return items;
            }
        }

        public void SetItems(IReadOnlyList<OmniboxSuggestion> suggestions, int selectedIndex = 0)
        {
            list.ItemsSource = suggestions;
            list.SelectedIndex = suggestions.Count == 0 ? -1 : Math.Clamp(selectedIndex, 0, suggestions.Count - 1);
            // Eine vervollständigte Adresse öffnet etwas anderes als das Getippte; dass danach gesucht wird, ist dagegen erwartet
            if (Selected is { IsSearch: false }) AnnounceSelection();
            else txtAnnouncement.Text = "";
        }

        /// <summary>Auswahl um einen Eintrag verschieben (am Ende wieder oben).</summary>
        public OmniboxSuggestion? MoveSelection(int delta)
        {
            if (list.Items.Count == 0) return null;
            int index = (list.SelectedIndex + delta + list.Items.Count) % list.Items.Count;
            list.SelectedIndex = index;
            AnnounceSelection();
            return Selected;
        }

        private void AnnounceSelection()
        {
            string text = Selected is { } suggestion ? SuggestionNameConverter.NameOf(suggestion) : "";
            if (text == txtAnnouncement.Text) return;

            txtAnnouncement.Text = text;
            // Verzögert, weil die Vorschläge schon vor dem Öffnen gesetzt werden: Screenreader kennen das Element erst danach
            Dispatcher.BeginInvoke(DispatcherPriority.Background, RaiseAnnouncement);
        }

        private void RaiseAnnouncement() =>
            UIElementAutomationPeer.CreatePeerForElement(txtAnnouncement)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

        private void List_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ItemAt(e.OriginalSource) is { } suggestion)
            {
                SuggestionChosen?.Invoke(suggestion);
                e.Handled = true;
            }
        }

        /// <summary>Wie in Chrome: die Maus markiert den Eintrag unter dem Zeiger.</summary>
        private void List_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (ItemAt(e.OriginalSource) is { } suggestion && !ReferenceEquals(list.SelectedItem, suggestion))
            {
                list.SelectedItem = suggestion;
            }
        }

        private static OmniboxSuggestion? ItemAt(object source)
        {
            var element = source as DependencyObject;
            while (element != null && element is not ListBoxItem)
            {
                element = element is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(element)
                    : LogicalTreeHelper.GetParent(element);
            }
            return (element as ListBoxItem)?.DataContext as OmniboxSuggestion;
        }
    }

    /// <summary>
    /// Vorschlag als Text für Screenreader: Titel, Adresse und Art. Was sonst nur Symbole zeigen, steht hier in Worten.
    /// </summary>
    public sealed class SuggestionNameConverter : IValueConverter
    {
        public static string NameOf(OmniboxSuggestion suggestion)
        {
            if (suggestion.IsSearch) return Tr.Format("Palette_SearchFor", suggestion.Title);

            string kind = suggestion.Kind switch
            {
                SuggestionKind.SwitchToTab => Tr.Get("Omnibox_SwitchToTab"),
                SuggestionKind.Bookmark => Tr.Get("Palette_Bookmark"),
                SuggestionKind.History => Tr.Get("Palette_History"),
                _ => ""
            };
            // Ohne Titel (oder bei einer getippten Adresse) wären Titel und Adresse dasselbe
            return string.Join(", ", new[] { suggestion.Title, suggestion.DisplayUrl, kind }.Where(part => !string.IsNullOrWhiteSpace(part)).Distinct());
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is OmniboxSuggestion suggestion ? NameOf(suggestion) : "";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
