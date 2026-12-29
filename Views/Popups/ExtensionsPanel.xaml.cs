using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using EchoBrowser.Services;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser.Views.Popups
{
    /// <summary>
    /// Zeile im Erweiterungen-Flyout. Ihr Zustand ändert sich, ohne dass die Liste neu entsteht – sonst verlöre der
    /// gerade betätigte Schalter den Tastaturfokus.
    /// </summary>
    internal sealed class ExtensionRow : INotifyPropertyChanged
    {
        private bool _isEnabled;
        private bool _isPinned;

        public ExtensionRow(CoreWebView2BrowserExtension extension)
        {
            Id = extension.Id;
            Name = string.IsNullOrWhiteSpace(extension.Name) ? extension.Id : extension.Name;
            Icon = LoadIcon(extension);
            Extension = extension;
            Refresh(extension);
        }

        public CoreWebView2BrowserExtension Extension { get; private set; }
        public string Id { get; }
        public string Name { get; }
        public string Details => $"{Name}\n{Id}";

        /// <summary>Name des Eintrags für Screenreader – Listen lesen sonst den Typnamen vor.</summary>
        public override string ToString() => Name;
        public ImageSource? Icon { get; }

        public bool IsEnabled
        {
            get => _isEnabled;
            set => Set(ref _isEnabled, value);
        }

        public bool IsPinned
        {
            get => _isPinned;
            private set => Set(ref _isPinned, value);
        }

        /// <summary>Tatsächlichen Zustand übernehmen (auch wenn sich der Schalter nicht umlegen ließ).</summary>
        public void Refresh(CoreWebView2BrowserExtension extension)
        {
            Extension = extension;
            IsEnabled = extension.IsEnabled;
            RefreshPinned();
        }

        public void RefreshPinned() => IsPinned = AppSettingsService.Instance.Settings.PinnedExtensionIds.Contains(Id);

        private static ImageSource? LoadIcon(CoreWebView2BrowserExtension extension)
        {
            try
            {
                return ExtensionService.Instance.GetExtensionIconPath(extension.Id, extension.Name) is { } path ? ImageFiles.Load(path) : null;
            }
            catch (Exception ex)
            {
                Log.Warn($"Symbol der Erweiterung {extension.Id} konnte nicht geladen werden", ex);
                return null;
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set(ref bool storage, bool value, [CallerMemberName] string? property = null)
        {
            if (storage == value) return;
            storage = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }
    }

    /// <summary>
    /// Inhalt des Erweiterungen-Flyouts: Liste installierter Erweiterungen mit Aktionen.
    /// Die Aktionen selbst (Installieren, Entfernen, Popup öffnen …) erledigt das Hauptfenster,
    /// weil sie das Browser-Profil und die Symbolleiste brauchen.
    /// </summary>
    public partial class ExtensionsPanel : UserControl
    {
        /// <summary>Kleiner wird das Panel nie, auch wenn das Fenster fast am unteren Bildschirmrand steht.</summary>
        private const double MinPanelHeight = 280;

        private List<ExtensionRow> _rows = new();

        public event Action<CoreWebView2BrowserExtension>? PinToggleRequested;

        /// <summary>Popup der Erweiterung öffnen.</summary>
        public event Action<CoreWebView2BrowserExtension>? OpenPopupRequested;

        public event Action<CoreWebView2BrowserExtension>? OpenSettingsRequested;
        public event Action<CoreWebView2BrowserExtension, bool>? EnableRequested;
        public event Action<CoreWebView2BrowserExtension>? RemoveRequested;
        public event Action? ManageAllRequested;
        public event Action? OpenWebStoreRequested;
        public event Action? CheckUpdatesRequested;

        public ExtensionsPanel()
        {
            InitializeComponent();
            ShowExtensions(null);
        }

        /// <summary>Liste anzeigen; null = das Browser-Profil ist noch nicht bereit und die Liste unbekannt.</summary>
        public void ShowExtensions(IReadOnlyList<CoreWebView2BrowserExtension>? extensions)
        {
            var list = extensions ?? Array.Empty<CoreWebView2BrowserExtension>();
            if (_rows.Select(r => r.Id).SequenceEqual(list.Select(e => e.Id)))
            {
                for (int i = 0; i < list.Count; i++) _rows[i].Refresh(list[i]);
            }
            else
            {
                _rows = list.Select(e => new ExtensionRow(e)).ToList();
                icExtensionsList.ItemsSource = _rows;
            }

            bool isEmpty = list.Count == 0;
            pnlEmpty.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
            pnlUpdates.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
            txtEmptyExtensions.Text = Tr.Get(extensions == null ? "Ext_ProfileNotReady" : "Ext_Empty");
            txtEmptyHint.Visibility = extensions == null ? Visibility.Collapsed : Visibility.Visible;
            btnWebStore.SetResourceReference(StyleProperty, isEmpty ? "PrimaryButtonStyle" : "FlyoutActionButtonStyle");
        }

        /// <summary>Stand der Updates als Text, wie ihn auch die Seite echo://extensions zeigt.</summary>
        public static string UpdateText(ExtensionUpdateStatus status)
        {
            string error = UpdateError(status);
            return error.Length > 0 ? error : string.Join(" ", UpdateLines(status));
        }

        private static string UpdateError(ExtensionUpdateStatus status) =>
            !status.IsChecking && status.Error != null ? Tr.Format("Ext_UpdateFailed", status.Error) : "";

        private static List<string> UpdateLines(ExtensionUpdateStatus status)
        {
            var lines = new List<string>();
            if (status.IsChecking) lines.Add(Tr.Get("Ext_UpdateChecking"));
            if (status.PendingCount > 0) lines.Add(Tr.Format("Ext_UpdatePending", status.PendingCount));
            if (status.AwaitingConsentCount > 0) lines.Add(Tr.Format("Ext_UpdateNeedsConsent", status.AwaitingConsentCount));
            if (lines.Count == 0 && UpdateError(status).Length == 0)
            {
                lines.Add(status.LastCheckUtc is { } checkedAt
                    ? Tr.Format("Ext_UpdateUpToDate", checkedAt.ToLocalTime().ToString("t"))
                    : Tr.Get("Ext_UpdateAuto"));
            }
            return lines;
        }

        /// <summary>Stand der Erweiterungs-Updates unter der Liste.</summary>
        public void ShowUpdateStatus(ExtensionUpdateStatus status)
        {
            // Hier muss der Nutzer etwas tun: nicht als Nebentext zeigen
            txtExtensionUpdates.SetResourceReference(StyleProperty, status.AwaitingConsentCount > 0 ? "BodyTextStyle" : "CaptionTextStyle");
            ShowText(txtExtensionUpdates, string.Join("\n", UpdateLines(status)));
            ShowText(txtUpdateError, UpdateError(status));
        }

        /// <summary>Leerer Text blendet die Zeile aus. Vorgelesen wird, was sich bei offenem Panel ändert.</summary>
        private static void ShowText(TextBlock target, string text)
        {
            if (target.Text == text) return;
            target.Text = text;
            target.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (target.IsVisible) UIElementAutomationPeer.CreatePeerForElement(target)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        /// <summary>Auf niedrigen Bildschirmen höchstens so hoch wie der Platz unter dem Knopf; die Liste scrollt dann.</summary>
        private void Panel_Loaded(object sender, RoutedEventArgs e)
        {
            if (Parent is not Popup { PlacementTarget: FrameworkElement button } || PresentationSource.FromVisual(button) == null) return;

            Point bottom = button.PointToScreen(new Point(0, button.ActualHeight));
            var (workArea, scale) = NativeScreen.MonitorAt(bottom);
            MaxHeight = Math.Max(MinPanelHeight, (workArea.Bottom - bottom.Y) / scale);
        }

        // Der Knopf bleibt während der Prüfung bedienbar, damit er den Fokus behält; eine zweite Prüfung startet der Dienst nicht
        private void BtnCheckExtensionUpdates_Click(object sender, RoutedEventArgs e) => CheckUpdatesRequested?.Invoke();

        private static ExtensionRow? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as ExtensionRow;

        private void BtnTogglePinExtension_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is not { } row) return;
            PinToggleRequested?.Invoke(row.Extension);
            row.RefreshPinned();
        }

        private void BtnOpenExtensionPopup_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is { } row) OpenPopupRequested?.Invoke(row.Extension);
        }

        private void BtnOpenExtensionSettings_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is { } row) OpenSettingsRequested?.Invoke(row.Extension);
        }

        // Nicht Click: Screenreader schalten um, ohne zu klicken. Zeigt der Schalter nur den Stand der Liste, ist nichts zu tun
        private void ChkExtension_Changed(object sender, RoutedEventArgs e)
        {
            bool isOn = ((CheckBox)sender).IsChecked == true;
            if (RowOf(sender) is { } row && row.Extension.IsEnabled != isOn) EnableRequested?.Invoke(row.Extension, isOn);
        }

        private void BtnRemoveExtension_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is { } row) RemoveRequested?.Invoke(row.Extension);
        }

        private void BtnManageExtensions_Click(object sender, RoutedEventArgs e) => ManageAllRequested?.Invoke();

        private void BtnOpenChromeWebStore_Click(object sender, RoutedEventArgs e) => OpenWebStoreRequested?.Invoke();
    }
}
