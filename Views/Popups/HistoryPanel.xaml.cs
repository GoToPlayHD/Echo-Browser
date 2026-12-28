using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using EchoBrowser.Models;
using EchoBrowser.Services;

namespace EchoBrowser.Views.Popups
{
    /// <summary>Zeile der Verlaufsliste. Der erste Eintrag eines Tages trägt zugleich dessen Überschrift.</summary>
    public sealed record HistoryRow(HistoryItem Entry, string? Day)
    {
        /// <summary>Name für Screenreader – so gilt er auch für Zeilen außerhalb des sichtbaren Bereichs, die kein Element haben.</summary>
        public override string ToString() => $"{Entry.Title}, {Entry.DisplayDomain}, {Entry.DisplayDate}, {Entry.DisplayTime}";
    }

    /// <summary>
    /// Inhalt des Verlauf-Popups: Suche, Liste nach Tagen, einzelne Einträge öffnen und löschen, Verlauf leeren.
    /// Tastatur: Pfeil nach unten oder Enter führt aus dem Suchfeld in die Liste, dort öffnet Enter (mit Strg in einem neuen
    /// Tab), Entf löscht, die Menütaste zeigt beides an.
    /// </summary>
    public partial class HistoryPanel : UserControl
    {
        private HistoryService? _historyService;
        private bool _isIncognito;
        private ObservableCollection<HistoryRow> _rows = new();

        /// <summary>Erst suchen, wenn eine Tipppause entsteht – nicht bei jedem Buchstaben tausende Einträge.</summary>
        private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };

        /// <summary>Ein Verlaufseintrag soll im aktuellen Tab geöffnet werden.</summary>
        public event Action<string>? NavigateRequested;

        /// <summary>Ein Verlaufseintrag soll in einem neuen Tab im Hintergrund geöffnet werden (Strg+Klick, Mittelklick, Menü).</summary>
        public event Action<string>? NewTabRequested;

        public HistoryPanel()
        {
            InitializeComponent();
            _searchTimer.Tick += (s, e) =>
            {
                Refresh();
                Announce(_rows.Count == 0 ? txtEmptyHistory : txtResultCount);
            };
        }

        public void Initialize(HistoryService historyService, bool isIncognito)
        {
            _historyService = historyService;
            _isIncognito = isIncognito;
            bannerIncognitoHistory.Visibility = isIncognito ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Vor dem Öffnen: Suche leeren und Liste neu aufbauen.</summary>
        public void Prepare()
        {
            txtSearchHistory.Text = "";
            Refresh();
        }

        /// <summary>Suchfeld – das Hauptfenster setzt den Fokus darauf (siehe FocusWpfInput).</summary>
        public TextBox SearchBox => txtSearchHistory;

        /// <summary>Liste anhand des aktuellen Suchtexts neu aufbauen.</summary>
        public void Refresh()
        {
            _searchTimer.Stop();
            if (_historyService == null) return;

            string query = txtSearchHistory.Text.Trim();
            var rows = new ObservableCollection<HistoryRow>();
            DateTime? day = null;
            foreach (var entry in _historyService.Entries)
            {
                if (query.Length > 0 &&
                    !entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !entry.Url.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                rows.Add(new HistoryRow(entry, entry.VisitedAt.Date == day ? null : DayHeading(entry)));
                day = entry.VisitedAt.Date;
            }

            listHistory.ItemsSource = _rows = rows;
            ShowCounts();
            if (rows.Count > 0) listHistory.ScrollIntoView(rows[0]);
        }

        /// <summary>»Heute«, »Gestern«, danach das ausgeschriebene Datum: »Montag, 21. Dezember 2026«.</summary>
        private static string DayHeading(HistoryItem first) =>
            (DateTime.Today - first.VisitedAt.Date).Days is 0 or 1
                ? first.DisplayDate
                : first.VisitedAt.ToString("D", new CultureInfo(LocalizationService.Instance.CurrentLanguage));

        /// <summary>Trefferzahl, Leerzustand und »Verlauf leeren« passend zur Liste.</summary>
        private void ShowCounts()
        {
            bool isSearch = txtSearchHistory.Text.Trim().Length > 0;
            bool isEmpty = _rows.Count == 0;

            txtResultCount.Text = isSearch && !isEmpty ? Tr.Format("History_ResultCount", _rows.Count) : "";
            txtEmptyHistory.Text = isSearch ? Tr.Get("History_NoResults")
                : _isIncognito ? Tr.Get("History_Empty")
                : $"{Tr.Get("History_Empty")}\n{Tr.Get("History_EmptyHint")}";
            txtEmptyHistory.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
            listHistory.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
            btnClearHistory.Visibility = _historyService?.Entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void TxtSearchHistory_TextChanged(object sender, TextChangedEventArgs e)
        {
            _searchTimer.Stop();
            _searchTimer.Start();
        }

        private void TxtSearchHistory_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key is not (Key.Down or Key.Enter)) return;
            if (_searchTimer.IsEnabled) Refresh();
            FocusRow(0);
            e.Handled = true;
        }

        private void Row_KeyDown(object sender, KeyEventArgs e)
        {
            if (RowOf(sender) is not { } row) return;

            if (e.Key is Key.Enter or Key.Space) Open(row, inNewTab: Keyboard.Modifiers == ModifierKeys.Control);
            else if (e.Key == Key.Delete && !e.IsRepeat) Remove(row);
            else return;
            e.Handled = true;
        }

        private void Row_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is { } row) Open(row, inNewTab: Keyboard.Modifiers == ModifierKeys.Control);
        }

        private void Row_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Middle || RowOf(sender) is not { } row) return;
            Open(row, inNewTab: true);
            e.Handled = true;
        }

        private void BtnRemove_Click(object sender, RoutedEventArgs e)
        {
            // Der Knopf sitzt in der Zeile, die selbst ein Knopf ist: Sein Klick würde sie sonst auch öffnen
            e.Handled = true;
            if (RowOf(sender) is { } row) Remove(row);
        }

        private void MenuOpenInNewTab_Click(object sender, RoutedEventArgs e)
        {
            if (RowOfMenu(sender) is { } row) Open(row, inNewTab: true);
        }

        private void MenuRemove_Click(object sender, RoutedEventArgs e)
        {
            if (RowOfMenu(sender) is { } row) Remove(row);
        }

        private static HistoryRow? RowOf(object? element) => (element as FrameworkElement)?.DataContext as HistoryRow;

        private static HistoryRow? RowOfMenu(object menuItem) => RowOf(((menuItem as MenuItem)?.Parent as ContextMenu)?.PlacementTarget);

        private void Open(HistoryRow row, bool inNewTab) =>
            (inNewTab ? NewTabRequested : NavigateRequested)?.Invoke(row.Entry.Url);

        private void Remove(HistoryRow row)
        {
            int index = _rows.IndexOf(row);
            if (index < 0) return;

            _historyService?.RemoveEntry(row.Entry);
            _rows.RemoveAt(index);
            // War es der erste Eintrag des Tages, übernimmt der nächste die Überschrift
            if (row.Day != null && index < _rows.Count && _rows[index].Day == null)
            {
                _rows[index] = _rows[index] with { Day = row.Day };
            }
            ShowCounts();

            // Wer mit der Maus löscht, während der Fokus im Suchfeld steht, tippt dort weiter
            if (!txtSearchHistory.IsKeyboardFocused) FocusRow(Math.Min(index, _rows.Count - 1));
        }

        /// <summary>Tastaturfokus auf eine Zeile – ohne Zeilen ins Suchfeld.</summary>
        private void FocusRow(int index)
        {
            if (_rows.Count == 0)
            {
                txtSearchHistory.Focus();
                return;
            }
            // Außerhalb des sichtbaren Bereichs entsteht das Element der Zeile erst durch das Hinrollen
            listHistory.ScrollIntoView(_rows[index]);
            listHistory.UpdateLayout();
            (listHistory.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem)?.Focus();
        }

        private static void Announce(UIElement element) =>
            UIElementAutomationPeer.CreatePeerForElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

        private void BtnClearHistory_Click(object sender, RoutedEventArgs e)
        {
            bool confirmed = ThemedDialogWindow.ShowConfirm(
                Window.GetWindow(this),
                Tr.Get("History_Clear"),
                Tr.Get("History_ClearConfirm"),
                Tr.Get("History_Clear"),
                Tr.Get("Dialog_Cancel"),
                isDestructive: true);

            if (confirmed)
            {
                // Der Knopf verschwindet mit den Einträgen
                txtSearchHistory.Focus();
                _historyService?.ClearHistory();
                Refresh();
                Announce(txtEmptyHistory);
            }
        }
    }
}
