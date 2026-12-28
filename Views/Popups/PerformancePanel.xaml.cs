using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using EchoBrowser.Models;
using EchoBrowser.Services;

namespace EchoBrowser.Views.Popups
{
    /// <summary>Messergebnis für das Leistungs-Panel.</summary>
    public sealed record PerformanceSnapshot(long TotalBytes, long SharedBytes, int SleepingTabs, int TabCount);

    /// <summary>Leistung: Speicher gesamt und pro Tab, Tab-Schlaf einstellen und sofort auslösen.</summary>
    public partial class PerformancePanel : UserControl
    {
        private readonly ObservableCollection<BrowserTab> _tabs = new();
        private bool _isUpdating;

        public event Action? SleepNowRequested;
        public event Action<int>? SleepMinutesChanged;
        public event Action<BrowserTab>? TabChosen;

        public PerformancePanel()
        {
            InitializeComponent();
            listTabs.ItemsSource = _tabs;

            // Einmal anlegen, danach nur umschalten: Ein Neuaufbau nähme der gewählten Zeit den Tastaturfokus
            foreach (int minutes in TabSleepPolicy.Choices)
            {
                var choice = new RadioButton { Tag = minutes };
                choice.Checked += (s, e) =>
                {
                    if (!_isUpdating) SleepMinutesChanged?.Invoke(minutes);
                };
                panelSleepChoices.Children.Add(choice);
            }
        }

        /// <summary>"30 Min.", "2 Std.", "Nie" – auch für die Einstellungsseite.</summary>
        public static string SleepChoiceLabel(int minutes) =>
            minutes <= 0 ? Tr.Get("Perf_Never")
            : minutes >= 60 ? Tr.Format("Perf_HoursShort", minutes / 60)
            : Tr.Format("Perf_MinutesShort", minutes);

        /// <summary>Gespeicherte Zeit anzeigen, ohne dabei SleepMinutesChanged auszulösen.</summary>
        public void ShowSleepSetting(int minutes)
        {
            _isUpdating = true;
            foreach (RadioButton choice in panelSleepChoices.Children)
            {
                int value = (int)choice.Tag;
                choice.Content = SleepChoiceLabel(value);
                choice.IsChecked = value == minutes;
            }
            _isUpdating = false;
        }

        /// <summary>
        /// Tabs nach Speicher sortiert; die Zeilen aktualisieren sich über die Bindungen selbst. Nach jeder Messung nur
        /// umsortieren statt neu aufbauen, damit Tastaturfokus und Bildlauf bleiben.
        /// </summary>
        public void ShowTabs(IEnumerable<BrowserTab> tabs)
        {
            var sorted = tabs
                .OrderByDescending(t => t.MemoryBytes ?? -1)
                .ThenBy(t => t.IsDiscarded)
                .ToList();

            var focused = listTabs.IsKeyboardFocusWithin ? (Keyboard.FocusedElement as FrameworkElement)?.DataContext as BrowserTab : null;
            foreach (var closed in _tabs.Except(sorted).ToList()) _tabs.Remove(closed);
            for (int i = 0; i < sorted.Count; i++)
            {
                int current = _tabs.IndexOf(sorted[i]);
                if (current < 0) _tabs.Insert(i, sorted[i]);
                else if (current != i) _tabs.Move(current, i);
            }

            // Eine verschobene Zeile verliert den Fokus: ihr nachgehen
            if (focused == null || _tabs.Count == 0) return;
            listTabs.UpdateLayout();
            int row = Math.Max(0, _tabs.IndexOf(focused));
            (listTabs.ItemContainerGenerator.ContainerFromIndex(row) as ListBoxItem)?.Focus();
        }

        public void ShowSnapshot(PerformanceSnapshot? snapshot)
        {
            txtTotal.Text = snapshot == null ? "–" : MemoryFormat.Format(snapshot.TotalBytes);
            txtShared.Text = snapshot == null ? "" : Tr.Format("Perf_Shared", MemoryFormat.Format(snapshot.SharedBytes));
            txtShared.Visibility = snapshot == null ? Visibility.Collapsed : Visibility.Visible;

            string summary = snapshot == null ? Tr.Get("Perf_Measuring") : Tr.Format("Perf_Summary", snapshot.SleepingTabs, snapshot.TabCount);
            if (txtSummary.Text == summary) return;
            // Ansagen, wenn die Messung fertig ist oder Tabs eingeschlafen sind; der Speicherwert ändert sich ständig
            txtSummary.Text = summary;
            UIElementAutomationPeer.CreatePeerForElement(txtSummary)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        private void BtnSleepNow_Click(object sender, RoutedEventArgs e) => SleepNowRequested?.Invoke();

        private void TabRow_Click(object sender, RoutedEventArgs e) => ChooseTab(sender);

        private void TabRow_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            ChooseTab(sender);
            e.Handled = true;
        }

        private void ChooseTab(object row)
        {
            if ((row as FrameworkElement)?.DataContext is BrowserTab tab) TabChosen?.Invoke(tab);
        }
    }
}
