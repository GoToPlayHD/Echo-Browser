using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using EchoBrowser.Services;

namespace EchoBrowser.Views.Popups
{
    /// <summary>Nicht modaler Hinweis zur aktuellen Seite (z.B. »Seite reagiert nicht«) mit zwei Antworten.</summary>
    public partial class PageNotice : UserControl
    {
        public event Action? PrimaryChosen;
        public event Action? SecondaryChosen;

        public PageNotice()
        {
            InitializeComponent();
        }

        public void Show(string title, string message, string primary, string secondary)
        {
            txtTitle.Text = title;
            txtMessage.Text = message;
            btnPrimary.Content = primary;
            btnSecondary.Content = secondary;
            AutomationProperties.SetName(this, $"{title}. {message} {Tr.Get("Notice_KeyboardHint")}");
        }

        /// <summary>
        /// Bei jedem Erscheinen ansagen: Der Hinweis nimmt den Fokus nicht an sich. Screenreader brauchen einen Moment,
        /// bis sie das Fenster des Popups kennen.
        /// </summary>
        private async void Notice_Loaded(object sender, RoutedEventArgs e)
        {
            await Task.Delay(300);
            if (IsVisible) UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        private void BtnPrimary_Click(object sender, RoutedEventArgs e) => PrimaryChosen?.Invoke();

        private void BtnSecondary_Click(object sender, RoutedEventArgs e) => SecondaryChosen?.Invoke();
    }
}
