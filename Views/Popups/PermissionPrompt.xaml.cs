using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using EchoBrowser.Services;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser.Views.Popups
{
    /// <summary>Abfrage einer Website-Berechtigung. Die Entscheidung verarbeitet MainWindow.Permissions.cs.</summary>
    public partial class PermissionPrompt : UserControl
    {
        /// <summary>
        /// So lange nach dem Erscheinen zählen Klicks nicht. Eine Seite könnte sonst zu einem Doppelklick an genau dieser
        /// Stelle verleiten: Der erste löst die Abfrage aus, der zweite träfe schon »Zulassen«.
        /// </summary>
        private static readonly TimeSpan ActivationDelay = TimeSpan.FromMilliseconds(500);
        private long _shownAt;

        public event Action? Allowed;
        public event Action? AllowedOnce;
        public event Action? Blocked;
        public event Action? Dismissed;

        public PermissionPrompt()
        {
            InitializeComponent();
        }

        /// <param name="embeddedIn">Sichtbare Website, wenn ein eingebetteter Inhalt einer anderen fragt.</param>
        public void Show(string origin, CoreWebView2PermissionKind kind, string? embeddedIn = null)
        {
            _shownAt = Environment.TickCount64;
            txtTitle.Text = Tr.Format("Perm_Title", origin);
            txtEmbedded.Text = embeddedIn != null ? Tr.Format("Perm_EmbeddedIn", embeddedIn) : "";
            txtEmbedded.Visibility = embeddedIn != null ? Visibility.Visible : Visibility.Collapsed;
            btnAllow.Visibility = SitePermissionTexts.CanAllowPermanently(kind) ? Visibility.Visible : Visibility.Collapsed;
            txtRequest.Text = SitePermissionTexts.Request(kind);
            pathIcon.Data = Geometry.Parse(SitePermissionTexts.IconPath(kind));

            // Der Name wird angesagt, wenn die Abfrage erscheint – sie nimmt der Seite den Fokus ja nicht weg
            string question = $"{txtTitle.Text} {txtRequest.Text}.";
            if (embeddedIn != null) question += $" {txtEmbedded.Text}.";
            AutomationProperties.SetName(this, $"{question} {Tr.Get("Notice_KeyboardHint")}");
            AnnounceSoon();
        }

        /// <summary>Das Popup öffnet erst nach Show, und Screenreader brauchen einen Moment, bis sie sein Fenster kennen.</summary>
        private async void AnnounceSoon()
        {
            await Task.Delay(300);
            if (IsVisible) UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        private bool IsActivated => Environment.TickCount64 - _shownAt >= ActivationDelay.TotalMilliseconds;

        private void BtnAllow_Click(object sender, RoutedEventArgs e)
        {
            if (IsActivated) Allowed?.Invoke();
        }

        private void BtnAllowOnce_Click(object sender, RoutedEventArgs e)
        {
            if (IsActivated) AllowedOnce?.Invoke();
        }

        private void BtnBlock_Click(object sender, RoutedEventArgs e)
        {
            if (IsActivated) Blocked?.Invoke();
        }

        private void BtnDismiss_Click(object sender, RoutedEventArgs e) => Dismissed?.Invoke();
    }
}
