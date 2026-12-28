using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using EchoBrowser.Services;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser.Views.Popups
{
    /// <summary>Art der Verbindung, die das Shield-Popup beschreibt.</summary>
    public enum ConnectionKind
    {
        /// <summary>https mit gültigem Zertifikat.</summary>
        Encrypted,
        /// <summary>http.</summary>
        NotEncrypted,
        /// <summary>Echos eigene Seiten (echo://).</summary>
        Internal,
        /// <summary>about:blank, Dateien, Erweiterungen – keine Verbindung zu einer Website.</summary>
        NoWebsite
    }

    /// <summary>Was das Shield-Popup für den aktiven Tab anzeigen soll.</summary>
    public sealed record ShieldViewState(
        string Host,
        ConnectionKind Connection,
        bool GlobalOn,
        bool SiteOn,
        bool JavaScriptOn,
        bool PopupsBlocked,
        int BlockedCount,
        CoreWebView2WebErrorStatus? CertificateError = null);

    /// <summary>Die Schalter im Shield-Popup nach einer Änderung durch den Nutzer.</summary>
    public sealed record ShieldOptions(bool GlobalOn, bool SiteOn, bool JavaScriptOn, bool PopupsBlocked);

    /// <summary>Informationen zur Website: Verbindung, Schutz mit Zähler und Filterliste, Berechtigungen, Websitedaten.</summary>
    public partial class ShieldPanel : UserControl
    {
        /// <summary>Kleiner wird das Panel nie, auch wenn das Fenster fast am unteren Bildschirmrand steht.</summary>
        private const double MinScrollHeight = 240;

        private bool _isUpdating;
        private bool _isLoadingFilters;
        private string? _shownPermissions;

        /// <summary>Der Nutzer hat einen der Schalter umgelegt.</summary>
        public event Action<ShieldOptions>? OptionsChanged;

        /// <summary>"Cookies &amp; Websitedaten leeren" wurde geklickt.</summary>
        public event Action? ClearSiteDataRequested;

        /// <summary>Eine gespeicherte Website-Berechtigung soll zurückgesetzt werden (wieder nachfragen).</summary>
        public event Action<SitePermission>? ResetPermissionRequested;

        public ShieldPanel()
        {
            InitializeComponent();
        }

        /// <summary>Anzeige aktualisieren, ohne dabei OptionsChanged auszulösen.</summary>
        public void ShowState(ShieldViewState state)
        {
            _isUpdating = true;
            try
            {
                ShowConnection(state);

                chkGlobalShield.IsChecked = state.GlobalOn;
                chkTrackingProtection.IsChecked = state.SiteOn;
                chkJavaScript.IsChecked = state.JavaScriptOn;
                chkPopups.IsChecked = state.PopupsBlocked;

                bool isProtectionActive = state.GlobalOn && state.SiteOn;
                txtShieldActiveState.Text = Tr.Get(isProtectionActive ? "Shield_ActiveStateOn" : "Shield_ActiveStateOff");
                txtTrackersBlocked.Text = isProtectionActive
                    ? Tr.Format("Shield_TrackersBlockedFormat", state.BlockedCount)
                    : Tr.Get("Shield_SubtitleOff");
                ShowIcon(pathShieldState,
                    isProtectionActive ? "IconShieldCheck" : "IconShield",
                    isProtectionActive ? "ShieldActiveBrush" : "StatusWarningBrush");

                if (!_isLoadingFilters) ShowFilterRuleCount();
            }
            finally
            {
                _isUpdating = false;
            }
        }

        private void ShowConnection(ShieldViewState state)
        {
            (string icon, string brush, string status, string detail) = state switch
            {
                { CertificateError: { } error } => ("IconWarning", "StatusDangerBrush",
                    Tr.Format("Security_CertificateError", Tr.Get(CertificateErrorTracker.ReasonKey(error))),
                    Tr.Get("Security_CertificateErrorTooltip")),
                { Connection: ConnectionKind.Encrypted } => ("IconLock", "StatusSuccessBrush", Tr.Get("Security_Secure"), ""),
                { Connection: ConnectionKind.NotEncrypted } => ("IconWarning", "StatusWarningBrush",
                    Tr.Get("Security_NotSecure"), Tr.Get("Security_NotSecureTooltip")),
                { Connection: ConnectionKind.Internal } => ("IconInfo", "TextSecondaryBrush", Tr.Get("Security_InternalPage"), ""),
                _ => ("IconInfo", "TextSecondaryBrush", Tr.Get("Security_SpecialUrl"), "")
            };

            txtShieldHost.Text = string.IsNullOrWhiteSpace(state.Host) ? "Echo" : state.Host;
            txtShieldStatus.Text = status;
            txtShieldStatus.SetResourceReference(TextBlock.ForegroundProperty, brush);
            txtConnectionDetail.Text = detail;
            txtConnectionDetail.Visibility = detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowIcon(pathConnection, icon, brush);

            // Der Fokus steht beim Öffnen auf dem ersten Schalter – Screenreader nennen den Verbindungszustand über das Panel
            AutomationProperties.SetName(this, $"{txtShieldHost.Text}: {status}");
        }

        /// <summary>Verweise statt fester Werte: Die Farbe folgt einem Designwechsel, während das Panel offen ist.</summary>
        private static void ShowIcon(Path path, string icon, string brush)
        {
            path.SetResourceReference(Path.DataProperty, icon);
            path.SetResourceReference(Shape.FillProperty, brush);
        }

        /// <summary>Auf niedrigen Bildschirmen höchstens so hoch wie der Platz unter dem Shield-Knopf; der Inhalt scrollt dann.</summary>
        private void Panel_Loaded(object sender, RoutedEventArgs e)
        {
            if (Parent is not Popup { PlacementTarget: FrameworkElement button } || PresentationSource.FromVisual(button) == null) return;

            Point bottom = button.PointToScreen(new Point(0, button.ActualHeight));
            var (workArea, scale) = NativeScreen.MonitorAt(bottom);
            MaxHeight = Math.Max(MinScrollHeight, (workArea.Bottom - bottom.Y) / scale);
        }

        private void ShieldOption_Changed(object sender, RoutedEventArgs e)
        {
            if (_isUpdating) return;

            OptionsChanged?.Invoke(new ShieldOptions(
                GlobalOn: chkGlobalShield.IsChecked ?? true,
                SiteOn: chkTrackingProtection.IsChecked ?? true,
                JavaScriptOn: chkJavaScript.IsChecked ?? true,
                PopupsBlocked: chkPopups.IsChecked ?? true));
        }

        private async void BtnUpdateFilterList_Click(object sender, RoutedEventArgs e)
        {
            // Den Knopf nicht sperren: Er verlöre dabei den Tastaturfokus
            if (_isLoadingFilters) return;

            _isLoadingFilters = true;
            txtFilterError.Visibility = Visibility.Collapsed;
            txtFilterStatus.Text = Tr.Get("Shield_LoadingFilters");
            Announce(txtFilterStatus);

            try
            {
                string url = AppSettingsService.Instance.Settings.AdBlockerFilterUrl;
                await AdBlockerService.Instance.DownloadAndCacheBlocklistAsync(url, force: true);
                txtFilterStatus.Text = Tr.Get("Shield_Updated");
                Announce(txtFilterStatus);
                await Task.Delay(1800);
            }
            catch (Exception ex)
            {
                txtFilterError.Text = Tr.Format("Shield_UpdateFailed", ex.Message);
                txtFilterError.Visibility = Visibility.Visible;
                Announce(txtFilterError);
            }
            finally
            {
                _isLoadingFilters = false;
                ShowFilterRuleCount();
            }
        }

        private void ShowFilterRuleCount() =>
            txtFilterStatus.Text = Tr.Format("Shield_FilterRuleCountFormat", AdBlockerService.Instance.BlockedDomainsCount);

        private static void Announce(UIElement element) =>
            UIElementAutomationPeer.CreatePeerForElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

        private void BtnClearSiteData_Click(object sender, RoutedEventArgs e) => ClearSiteDataRequested?.Invoke();

        /// <summary>Gespeicherte Berechtigungen der aktuellen Website anzeigen.</summary>
        public void ShowPermissions(IReadOnlyList<SitePermission> permissions)
        {
            // Wird auch bei jedem blockierten Tracker aufgerufen: Zeilen nur neu aufbauen, wenn sich etwas geändert hat –
            // sonst verlöre ein fokussierter oder gerade gedrückter Knopf seinen Zustand
            string content = string.Join("\n", permissions.Select(p => $"{p.Kind} {p.Origin} {p.StateText}"));
            if (content == _shownPermissions) return;
            _shownPermissions = content;

            bool hadFocus = listSitePermissions.IsKeyboardFocusWithin;
            listSitePermissions.ItemsSource = permissions;
            txtNoPermissions.Visibility = permissions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            // »Zurücksetzen« ist mit seiner Zeile verschwunden: Fokus auf den Schalter direkt darüber
            if (hadFocus) chkPopups.Focus();
        }

        private void BtnResetPermission_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: SitePermission permission })
            {
                ResetPermissionRequested?.Invoke(permission);
            }
        }
    }
}
