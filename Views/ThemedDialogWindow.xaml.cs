using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using EchoBrowser.Services;

namespace EchoBrowser.Views
{
    /// <summary>Antwort auf die Frage, welche Websites eine Erweiterung lesen darf.</summary>
    public enum SiteAccessAnswer { Closed, NotNow, ThisSite, AllSites }

    /// <summary>
    /// Alle Fragen und Meldungen von Echo. Esc bricht ab (bzw. schließt eine Meldung), Enter löst den vorgewählten Knopf
    /// aus – bei unwiderruflichen Aktionen und neuen Berechtigungen ist das »Abbrechen«.
    /// </summary>
    public partial class ThemedDialogWindow : Window
    {
        /// <param name="cancelText">null: Meldung mit nur einem Knopf.</param>
        /// <param name="cancelIsDefault">Enter und Startfokus auf dem Abbrechen-Knopf.</param>
        private ThemedDialogWindow(Window? owner, string headline, string message, string confirmText,
            string? cancelText = null, bool cancelIsDefault = false)
        {
            InitializeComponent();
            AttachTo(owner ?? Application.Current.MainWindow);

            Title = txtHeadline.Text = headline;
            txtMessage.Text = message;
            AutomationProperties.SetHelpText(this, message); // Screenreader lesen es beim Öffnen mit dem Titel vor
            btnPrimary.Content = confirmText;
            btnSecondary.Content = cancelText;
            if (cancelText == null)
            {
                btnSecondary.Visibility = Visibility.Collapsed;
                btnSecondary.IsCancel = false;
                btnPrimary.IsCancel = true;
            }

            var initial = cancelIsDefault ? btnSecondary : btnPrimary;
            initial.IsDefault = true;
            Loaded += (s, e) => initial.Focus();
        }

        /// <summary>Über dem Fenster öffnen, nie höher als der Arbeitsbereich des Monitors, auf dem es liegt.</summary>
        private void AttachTo(Window? owner)
        {
            // Gibt es kein anderes Fenster, macht WPF diesen Dialog selbst zum MainWindow; geschlossene Fenster lehnt es ab
            if (owner != null && owner != this && PresentationSource.FromVisual(owner) != null)
            {
                Owner = owner;
                var (workArea, scale) = NativeScreen.MonitorAt(owner.PointToScreen(new Point(owner.ActualWidth / 2, owner.ActualHeight / 2)));
                MaxHeight = workArea.Height / scale;
            }
            else
            {
                MaxHeight = SystemParameters.WorkArea.Height;
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                ShowInTaskbar = true;
            }
        }

        private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void BtnPrimary_Click(object sender, RoutedEventArgs e) => DialogResult = true;

        private bool _isAlternativeChosen;

        private void BtnAlternative_Click(object sender, RoutedEventArgs e)
        {
            _isAlternativeChosen = true;
            DialogResult = true;
        }

        private bool _isSecondaryChosen;

        // Auch Esc kommt hier an (IsCancel); das Kreuz und Alt+F4 dagegen sind keine Antwort
        private void BtnSecondary_Click(object sender, RoutedEventArgs e) => _isSecondaryChosen = true;

        private void BtnClose_Click(object sender, RoutedEventArgs e) => DialogResult = false;

        /// <summary>Strg+C kopiert den ganzen Text wie bei Windows-Meldungen, z.B. um einen Fehler weiterzugeben.</summary>
        private void Copy_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            string text = $"{Title}\n\n{txtMessage.Text}";
            if (borderDetails.IsVisible) text += $"\n\n{txtDetailsLabel.Text}\n{txtDetailsContent.Text}";
            try
            {
                Clipboard.SetText(text.ReplaceLineEndings());
            }
            catch (ExternalException ex)
            {
                // Eine andere App hält die Zwischenablage gerade offen
                Log.Warn("Dialogtext konnte nicht kopiert werden", ex);
            }
        }

        private void SetIcon(string iconKey, string brushKey)
        {
            pathStatusIcon.Data = (Geometry)FindResource(iconKey);
            pathStatusIcon.SetResourceReference(Shape.FillProperty, brushKey);
        }

        private void ShowDetails(string? label, string content)
        {
            borderDetails.Visibility = Visibility.Visible;
            txtDetailsLabel.Text = label;
            txtDetailsLabel.Visibility = label == null ? Visibility.Collapsed : Visibility.Visible;
            txtDetailsContent.Text = content;
            AutomationProperties.SetHelpText(this, string.Join('\n', txtMessage.Text, label, content));
        }

        /// <summary>
        /// Nachfrage vor der Installation mit den Berechtigungen aus dem Manifest (wie Chrome: »Diese Erweiterung kann …«).
        /// </summary>
        /// <param name="source">Herkunft für die letzte Zeile, z.B. »Erweiterungs-ID: …« oder der Dateipfad.</param>
        /// <param name="takenOver">Name der installierten Erweiterung, an deren Stelle diese träte (<see cref="ExtensionService.FindTakenOver"/>).</param>
        public static bool ShowExtensionInstallPrompt(Window? owner, PreparedExtension extension, string? source = null, string? takenOver = null)
        {
            string warning = Tr.Get(extension.Origin switch
            {
                CrxOrigin.WebStore => "Ext_InstallWarning",
                CrxOrigin.Developer => "Ext_WarningNotFromStore",
                _ => "Ext_WarningUnsigned"
            });
            if (takenOver != null) warning += "\n\n" + Tr.Format("Ext_WarningReplaces", ExtensionPermissions.Clean(takenOver));

            var dlg = new ThemedDialogWindow(owner,
                Tr.Format("Ext_InstallHeadline", ExtensionPermissions.Clean(extension.Name)), warning,
                Tr.Get("Ext_AddButton"), Tr.Get("Dialog_Cancel"), cancelIsDefault: true);

            // Gelb, wenn die Erweiterung alle Websites lesen und ändern darf oder nicht aus dem Web Store kommt
            bool needsCare = extension.Permissions.AllSites || extension.Origin != CrxOrigin.WebStore || takenOver != null;
            dlg.SetIcon("IconExtension", needsCare ? "StatusWarningBrush" : "AccentSilverBrush");
            dlg.ShowPermissionDetails(extension, source);
            return dlg.ShowDialog() == true;
        }

        /// <summary>
        /// Update einer Erweiterung verlangt neue Berechtigungen: erst nach Zustimmung einspielen (wie Chrome).
        /// Abgelehnt bleibt die bisherige Version installiert.
        /// </summary>
        public static bool ShowExtensionUpdatePrompt(Window? owner, PreparedExtension update)
        {
            var dlg = new ThemedDialogWindow(owner,
                Tr.Format("Ext_UpdateConsentHeadline", ExtensionPermissions.Clean(update.Name)),
                Tr.Format("Ext_UpdateConsentMessage", ExtensionPermissions.Clean(update.Version ?? "?")),
                Tr.Get("Ext_UpdateAllow"), Tr.Get("Ext_UpdateLater"), cancelIsDefault: true);

            dlg.SetIcon("IconWarning", "StatusWarningBrush");
            dlg.ShowPermissionDetails(update, update.StoreId != null ? Tr.Format("Ext_IdLabel", update.StoreId) : null);
            return dlg.ShowDialog() == true;
        }

        /// <summary>»Diese Erweiterung kann:« mit der Liste aus dem Manifest, darunter Version und Herkunft.</summary>
        private void ShowPermissionDetails(PreparedExtension extension, string? source)
        {
            var details = new System.Text.StringBuilder(ExtensionPermissions.Format(extension.Permissions));
            details.Append("\n\n");
            if (!string.IsNullOrWhiteSpace(extension.Version)) details.Append(Tr.Format("Ext_VersionLabel", ExtensionPermissions.Clean(extension.Version))).Append('\n');
            if (!string.IsNullOrWhiteSpace(source)) details.Append(source);
            ShowDetails(Tr.Get("Ext_Perm_Header"), details.ToString().TrimEnd());
        }

        public static void ShowExtensionInstalledSuccess(Window? owner, string extensionName, string? extensionId = null)
        {
            var dlg = new ThemedDialogWindow(owner,
                Tr.Get("Ext_AddedHeadline"), Tr.Format("Ext_AddedMessage", ExtensionPermissions.Clean(extensionName)), Tr.Get("Common_Done"));

            dlg.SetIcon("IconCheck", "StatusSuccessBrush");
            if (!string.IsNullOrWhiteSpace(extensionId)) dlg.ShowDetails(null, Tr.Format("Ext_IdLabel", extensionId));
            dlg.ShowDialog();
        }

        /// <summary>
        /// Darf die Erweiterung die geöffnete Seite lesen? Vorgewählt ist die kleinste Freigabe, die für den Klick genügt.
        /// </summary>
        public static SiteAccessAnswer ShowSiteAccessPrompt(Window? owner, string extensionName, string site)
        {
            var dlg = new ThemedDialogWindow(owner,
                Tr.Format("Ext_AccessHeadline", ExtensionPermissions.Clean(extensionName), ExtensionPermissions.Clean(site, keepEnd: true)),
                Tr.Get("Ext_AccessMessage"), Tr.Get("Ext_AccessThisSite"), Tr.Get("Ext_AccessNotNow"));
            dlg.SetIcon("IconExtension", "AccentSilverBrush");
            dlg.btnAlternative.Content = Tr.Get("Ext_AccessAllSites");
            dlg.btnAlternative.Visibility = Visibility.Visible;

            if (dlg.ShowDialog() == true) return dlg._isAlternativeChosen ? SiteAccessAnswer.AllSites : SiteAccessAnswer.ThisSite;
            return dlg._isSecondaryChosen ? SiteAccessAnswer.NotNow : SiteAccessAnswer.Closed;
        }

        public static bool ShowExtensionRemovePrompt(Window? owner, string extensionName)
        {
            var dlg = new ThemedDialogWindow(owner,
                Tr.Format("Ext_RemoveHeadline", ExtensionPermissions.Clean(extensionName)), Tr.Get("Ext_RemoveWarning"),
                Tr.Get("Common_Remove"), Tr.Get("Dialog_Cancel"), cancelIsDefault: true);

            dlg.SetIcon("IconDelete", "StatusDangerBrush");
            dlg.btnPrimary.SetResourceReference(StyleProperty, "DangerButtonStyle");
            return dlg.ShowDialog() == true;
        }

        /// <param name="isDestructive">Lässt sich nicht zurücknehmen: roter Knopf, und Enter bricht ab.</param>
        public static bool ShowConfirm(Window? owner, string title, string message, string? confirmText = null, string? cancelText = null,
            bool isDestructive = false)
        {
            var dlg = new ThemedDialogWindow(owner, title, message,
                confirmText ?? Tr.Get("Common_OK"), cancelText ?? Tr.Get("Dialog_Cancel"), cancelIsDefault: isDestructive);

            dlg.SetIcon(isDestructive ? "IconWarning" : "IconInfo", isDestructive ? "StatusWarningBrush" : "AccentSilverBrush");
            if (isDestructive) dlg.btnPrimary.SetResourceReference(StyleProperty, "DangerButtonStyle");
            return dlg.ShowDialog() == true;
        }

        public static void ShowMessage(Window? owner, string title, string message, MessageBoxImage image = MessageBoxImage.Information)
        {
            var dlg = new ThemedDialogWindow(owner, title, message, Tr.Get("Common_OK"));
            var (icon, brush) = image switch
            {
                MessageBoxImage.Error => ("IconError", "StatusDangerBrush"),
                MessageBoxImage.Warning => ("IconWarning", "StatusWarningBrush"),
                _ => ("IconInfo", "AccentSilverBrush")
            };
            dlg.SetIcon(icon, brush);
            dlg.ShowDialog();
        }
    }
}
