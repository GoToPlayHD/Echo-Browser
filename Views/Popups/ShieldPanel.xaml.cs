using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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

    /// <summary>Inhalt des Echo-Shield-Popups: Status, Schalter, Filterliste, Websitedaten.</summary>
    public partial class ShieldPanel : UserControl
    {
        private bool _isUpdating;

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
                txtShieldHost.Text = string.IsNullOrWhiteSpace(state.Host) ? "Echo" : state.Host;

                if (state.CertificateError is { } certificateError)
                {
                    txtShieldStatus.Text = Tr.Format("Security_CertificateError", Tr.Get(CertificateErrorTracker.ReasonKey(certificateError)));
                    txtShieldStatus.Foreground = ThemeBrush("StatusDangerBrush");
                }
                else
                {
                    (string text, string brush) = state.Connection switch
                    {
                        ConnectionKind.Encrypted => ("Security_Secure", "StatusSuccessBrush"),
                        ConnectionKind.NotEncrypted => ("Security_NotEncrypted", "StatusWarningBrush"),
                        ConnectionKind.Internal => ("Security_InternalPage", "TextMutedBrush"),
                        _ => ("Security_SpecialUrl", "TextMutedBrush")
                    };
                    txtShieldStatus.Text = Tr.Get(text);
                    txtShieldStatus.Foreground = ThemeBrush(brush);
                }

                chkGlobalShield.IsChecked = state.GlobalOn;
                chkTrackingProtection.IsChecked = state.SiteOn;
                chkJavaScript.IsChecked = state.JavaScriptOn;
                chkPopups.IsChecked = state.PopupsBlocked;

                bool isProtectionActive = state.GlobalOn && state.SiteOn;
                var statusBrush = ThemeBrush(isProtectionActive ? "StatusSuccessBrush" : "StatusWarningBrush");
                txtShieldActiveState.Text = Tr.Get(isProtectionActive ? "Shield_ActiveStateOn" : "Shield_ActiveStateOff");
                txtShieldActiveState.Foreground = statusBrush;
                pathShieldPopupIcon.Fill = statusBrush;

                txtTrackersBlocked.Text = Tr.Format("Shield_TrackersBlockedFormat", state.BlockedCount);
                txtFilterRuleCount.Text = Tr.Format("Shield_FilterRuleCountFormat", AdBlockerService.Instance.BlockedDomainsCount);
            }
            finally
            {
                _isUpdating = false;
            }
        }

        private Brush ThemeBrush(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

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
            btnUpdateFilterList.IsEnabled = false;
            btnUpdateFilterList.Content = Tr.Get("Shield_LoadingFilters");

            try
            {
                string url = AppSettingsService.Instance.Settings.AdBlockerFilterUrl;
                await AdBlockerService.Instance.DownloadAndCacheBlocklistAsync(url, force: true);
                txtFilterRuleCount.Text = Tr.Format("Shield_FilterRuleCountFormat", AdBlockerService.Instance.BlockedDomainsCount);
                btnUpdateFilterList.Content = Tr.Get("Shield_Updated");
                await Task.Delay(1800);
            }
            catch (Exception ex)
            {
                ThemedDialogWindow.ShowMessage(Window.GetWindow(this), "Echo Shield", Tr.Format("Shield_UpdateFailed", ex.Message), MessageBoxImage.Warning);
            }
            finally
            {
                btnUpdateFilterList.Content = Tr.Get("Shield_UpdateFilters");
                btnUpdateFilterList.IsEnabled = true;
            }
        }

        private void BtnClearSiteData_Click(object sender, RoutedEventArgs e) => ClearSiteDataRequested?.Invoke();

        /// <summary>Gespeicherte Berechtigungen der aktuellen Website anzeigen.</summary>
        public void ShowPermissions(System.Collections.Generic.IReadOnlyList<SitePermission> permissions)
        {
            listSitePermissions.ItemsSource = permissions;
            txtNoPermissions.Visibility = permissions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
