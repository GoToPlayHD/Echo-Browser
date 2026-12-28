using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using EchoBrowser.Services;

namespace EchoBrowser.Views.Popups
{
    /// <summary>Suchleiste "Auf Seite suchen" (Strg+F). Die eigentliche Suche steuert MainWindow.Find.cs.</summary>
    public partial class FindBar : UserControl
    {
        /// <summary>Suchbegriff oder Groß-/Kleinschreibung geändert: (Begriff, Groß-/Kleinschreibung beachten).</summary>
        public event Action<string, bool>? SearchChanged;
        public event Action? NextRequested;
        public event Action? PreviousRequested;
        public event Action? CloseRequested;

        /// <summary>
        /// Beim Tippen und auf langen Seiten ändert sich die Anzeige mehrmals kurz hintereinander, auch über »Keine
        /// Treffer« hinweg. Ein Screenreader soll nur das Ergebnis vorlesen.
        /// </summary>
        private readonly DispatcherTimer _announceTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

        public FindBar()
        {
            InitializeComponent();
            _announceTimer.Tick += (s, e) =>
            {
                _announceTimer.Stop();
                if (IsVisible) UIElementAutomationPeer.CreatePeerForElement(txtResult)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            };
        }

        public string SearchText => txtFind.Text;

        public bool MatchCase => btnMatchCase.IsChecked == true;

        /// <summary>Eingabefeld – das Hauptfenster fokussiert es (siehe MainWindow.FocusWpfInput).</summary>
        public TextBox InputBox => txtFind;

        /// <summary>Trefferanzeige: "3/12", "Keine Treffer" oder leer (kein Suchbegriff).</summary>
        public void ShowResult(int activeIndex, int count)
        {
            _announceTimer.Stop();
            if (string.IsNullOrEmpty(txtFind.Text))
            {
                txtResult.Text = "";
                return;
            }

            int active = Math.Max(activeIndex, 1);
            bool hasHits = count > 0;
            txtResult.Text = hasHits ? $"{active}/{count}" : Tr.Get("Find_NoResults");
            txtResult.SetResourceReference(TextBlock.ForegroundProperty, hasHits ? "TextMutedBrush" : "StatusDangerBrush");
            // »3/12« klänge vorgelesen wie ein Bruch oder ein Datum
            AutomationProperties.SetName(txtResult, hasHits ? Tr.Format("Find_ResultFormat", active, count) : txtResult.Text);
            _announceTimer.Start();
        }

        private void TxtFind_TextChanged(object sender, TextChangedEventArgs e) =>
            SearchChanged?.Invoke(txtFind.Text, MatchCase);

        private void BtnMatchCase_Changed(object sender, RoutedEventArgs e) =>
            SearchChanged?.Invoke(txtFind.Text, MatchCase);

        /// <summary>Esc schließt von überall in der Leiste; Enter sucht nur im Eingabefeld weiter, sonst löst es den Knopf aus.</summary>
        private void Bar_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CloseRequested?.Invoke();
            }
            else if (e.Key == Key.Enter && txtFind.IsKeyboardFocused)
            {
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) PreviousRequested?.Invoke();
                else NextRequested?.Invoke();
            }
            else
            {
                return;
            }
            e.Handled = true;
        }

        private void BtnPrevious_Click(object sender, RoutedEventArgs e) => PreviousRequested?.Invoke();

        private void BtnNext_Click(object sender, RoutedEventArgs e) => NextRequested?.Invoke();

        private void BtnClose_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
    }
}
