using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using EchoBrowser.Models;
using EchoBrowser.Services;
using EchoBrowser.Views.Controls;

namespace EchoBrowser.Views.Popups
{
    /// <summary>
    /// Formular für ein Lesezeichen mit Auswahl der Zielgruppe: ein neues hinzufügen (<see cref="Prepare"/>) oder ein
    /// vorhandenes bearbeiten (<see cref="PrepareEdit"/>).
    /// </summary>
    public partial class AddBookmarkPanel : UserControl
    {
        /// <summary>Lesezeichen, das gerade bearbeitet wird; null = ein neues hinzufügen.</summary>
        private Bookmark? _editing;

        /// <summary>Gültige Eingabe bestätigt: Titel, URL, Zielgruppe (null = Hauptleiste).</summary>
        public event Action<string, string, Bookmark?>? BookmarkCreated;

        /// <summary>Die Änderungen am bearbeiteten Lesezeichen sind gespeichert.</summary>
        public event Action? EditSaved;

        /// <summary>Das bearbeitete Lesezeichen soll entfernt werden.</summary>
        public event Action<Bookmark>? RemoveRequested;

        /// <summary>Abbrechen wurde geklickt.</summary>
        public event Action? Cancelled;

        public AddBookmarkPanel()
        {
            InitializeComponent();
        }

        /// <summary>Erstes Eingabefeld – das Hauptfenster setzt den Fokus darauf (siehe FocusWpfInput).</summary>
        public TextBox InitialFocusTarget => txtAddBmTitle;

        /// <summary>Formular für ein neues Lesezeichen füllen.</summary>
        /// <param name="title">Vorschlag für den Namen (z.B. Titel des aktuellen Tabs).</param>
        /// <param name="url">Vorschlag für die Adresse, leer = "https://".</param>
        /// <param name="groups">Verfügbare Lesezeichen-Gruppen.</param>
        /// <param name="preselectedGroup">Vorausgewählte Gruppe, null = Hauptleiste.</param>
        public void Prepare(string title, string url, IEnumerable<Bookmark> groups, Bookmark? preselectedGroup)
        {
            SetMode(null);
            Fill(title, url, groups, preselectedGroup);
        }

        /// <summary>Formular mit einem vorhandenen Lesezeichen füllen.</summary>
        public void PrepareEdit(Bookmark bookmark)
        {
            var groups = BookmarkService.Instance.Bookmarks.Where(b => b.IsGroup).ToList();
            SetMode(bookmark);
            Fill(bookmark.Title, bookmark.Url, groups, groups.Find(g => g.Children.Contains(bookmark)));
        }

        private void SetMode(Bookmark? editing)
        {
            _editing = editing;
            txtHeading.Text = Tr.Get(editing != null ? "Bookmark_EditTitle" : "Bookmark_AddTitle");
            btnSave.Content = Tr.Get(editing != null ? "Common_Done" : "Common_Add");
            btnRemove.Visibility = editing != null ? Visibility.Visible : Visibility.Collapsed;
            // Der Fokus beginnt im ersten Feld – Screenreader nennen die Überschrift über den Namen des Panels
            AutomationProperties.SetName(this, txtHeading.Text);
        }

        private void Fill(string title, string url, IEnumerable<Bookmark> groups, Bookmark? selectedGroup)
        {
            txtAddBmTitle.Text = title;
            txtAddBmUrl.Text = string.IsNullOrWhiteSpace(url) ? "https://" : url;
            SetError(false);

            cmbAddBmGroup.Items.Clear();
            var mainItem = new ComboBoxItem { Content = Tr.Get("Bookmark_MainBar"), Tag = null };
            cmbAddBmGroup.Items.Add(mainItem);
            cmbAddBmGroup.SelectedItem = mainItem;

            foreach (var group in groups)
            {
                var item = new ComboBoxItem { Content = group.Title, Tag = group };
                cmbAddBmGroup.Items.Add(item);
                if (selectedGroup == group)
                {
                    cmbAddBmGroup.SelectedItem = item;
                }
            }
        }

        private void Submit()
        {
            if (!TryGetUrl(out string url))
            {
                ShowError();
                return;
            }

            string title = txtAddBmTitle.Text.Trim();
            if (title.Length == 0)
            {
                title = UrlHelper.HostForDisplay(url);
            }

            var targetGroup = (cmbAddBmGroup.SelectedItem as ComboBoxItem)?.Tag as Bookmark;
            if (_editing != null)
            {
                BookmarkService.Instance.UpdateBookmark(_editing, title, url, targetGroup);
                EditSaved?.Invoke();
            }
            else
            {
                BookmarkCreated?.Invoke(title, url, targetGroup);
            }
        }

        /// <summary>Adresse zum Speichern; false, wenn das Feld leer ist oder keine Adresse enthält.</summary>
        private bool TryGetUrl(out string url)
        {
            // Unverändert ist immer gültig: Eine ungewöhnliche importierte Adresse darf das Umbenennen nicht verhindern
            url = txtAddBmUrl.Text;
            if (url == _editing?.Url) return true;

            // Ein leeres Feld wird zu "https://" – auch das ist keine gültige Adresse
            url = UrlHelper.NormalizeUserUrl(url);
            return Uri.TryCreate(url, UriKind.Absolute, out _);
        }

        private void ShowError()
        {
            SetError(true);
            txtAddBmUrl.Focus();
            txtAddBmUrl.CaretIndex = txtAddBmUrl.Text.Length;
            UIElementAutomationPeer.CreatePeerForElement(txtError)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        /// <summary>Fehler am Feld; als Hilfetext hört ihn auch, wer später zum Feld zurückkehrt.</summary>
        private void SetError(bool hasError)
        {
            Look.SetHasError(txtAddBmUrl, hasError);
            AutomationProperties.SetHelpText(txtAddBmUrl, hasError ? txtError.Text : "");
        }

        private void TxtAddBmUrl_TextChanged(object sender, TextChangedEventArgs e) => SetError(false);

        /// <summary>Enter bestätigt aus jedem Feld (IsDefault wirkt in einem Popup nicht zuverlässig); Knöpfe behandeln es selbst.</summary>
        private void Form_KeyDown(object sender, KeyEventArgs e)
        {
            // Wiederholung: Das Enter, das dieses Formular geöffnet hat, ist noch gedrückt
            if (e.Key != Key.Enter || e.IsRepeat) return;
            Submit();
            e.Handled = true;
        }

        private void BtnSaveAddBm_Click(object sender, RoutedEventArgs e) => Submit();

        private void BtnCancelAddBm_Click(object sender, RoutedEventArgs e) => Cancelled?.Invoke();

        private void BtnRemove_Click(object sender, RoutedEventArgs e)
        {
            if (_editing != null) RemoveRequested?.Invoke(_editing);
        }
    }
}
