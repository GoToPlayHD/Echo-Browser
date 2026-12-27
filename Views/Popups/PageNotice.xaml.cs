using System;
using System.Windows;
using System.Windows.Controls;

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
        }

        private void BtnPrimary_Click(object sender, RoutedEventArgs e) => PrimaryChosen?.Invoke();

        private void BtnSecondary_Click(object sender, RoutedEventArgs e) => SecondaryChosen?.Invoke();
    }
}
