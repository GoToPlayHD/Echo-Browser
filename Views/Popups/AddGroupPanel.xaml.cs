using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using EchoBrowser.Views.Controls;

namespace EchoBrowser.Views.Popups
{
    /// <summary>Formular "Neue Lesezeichen-Gruppe erstellen".</summary>
    public partial class AddGroupPanel : UserControl
    {
        /// <summary>Ein nicht leerer Gruppenname wurde bestätigt.</summary>
        public event Action<string>? GroupCreated;

        /// <summary>Abbrechen wurde geklickt.</summary>
        public event Action? Cancelled;

        public AddGroupPanel()
        {
            InitializeComponent();
        }

        /// <summary>Erstes Eingabefeld – das Hauptfenster setzt den Fokus darauf (siehe FocusWpfInput).</summary>
        public TextBox InitialFocusTarget => txtAddGroupName;

        /// <summary>Formular zurücksetzen.</summary>
        public void Prepare()
        {
            txtAddGroupName.Text = "";
            SetError(false);
        }

        private void Submit()
        {
            string name = txtAddGroupName.Text.Trim();
            if (name.Length > 0)
            {
                GroupCreated?.Invoke(name);
            }
            else
            {
                ShowError();
            }
        }

        private void ShowError()
        {
            SetError(true);
            txtAddGroupName.Focus();
            UIElementAutomationPeer.CreatePeerForElement(txtError)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        /// <summary>Fehler am Feld; als Hilfetext hört ihn auch, wer später zum Feld zurückkehrt.</summary>
        private void SetError(bool hasError)
        {
            Look.SetHasError(txtAddGroupName, hasError);
            AutomationProperties.SetHelpText(txtAddGroupName, hasError ? txtError.Text : "");
        }

        private void TxtAddGroupName_TextChanged(object sender, TextChangedEventArgs e) => SetError(false);

        /// <summary>Enter bestätigt (IsDefault wirkt in einem Popup nicht zuverlässig); Knöpfe behandeln es selbst.</summary>
        private void Form_KeyDown(object sender, KeyEventArgs e)
        {
            // Wiederholung: Das Enter, das dieses Formular geöffnet hat, ist noch gedrückt
            if (e.Key != Key.Enter || e.IsRepeat) return;
            Submit();
            e.Handled = true;
        }

        private void BtnSaveAddGroup_Click(object sender, RoutedEventArgs e) => Submit();

        private void BtnCancelAddGroup_Click(object sender, RoutedEventArgs e) => Cancelled?.Invoke();
    }
}
