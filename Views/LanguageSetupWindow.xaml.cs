using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EchoBrowser.Services;

namespace EchoBrowser.Views
{
    /// <summary>
    /// Sprachauswahl beim ersten Start, vorbelegt mit der Sprache von Windows. Eine Auswahl gilt sofort für die ganze
    /// Oberfläche; gespeichert wird sie beim Schließen, egal ob über »Fortfahren«, Esc oder den Schließen-Knopf.
    /// </summary>
    public partial class LanguageSetupWindow : Window
    {
        public string SelectedLanguage { get; private set; }

        public LanguageSetupWindow()
        {
            InitializeComponent();
            MaxHeight = SystemParameters.WorkArea.Height;

            var languages = LocalizationService.Instance.AvailableLanguages;
            SelectedLanguage = LocalizationService.PreferredLanguage(CultureInfo.CurrentUICulture, languages);
            LocalizationService.Instance.SetLanguage(SelectedLanguage);

            foreach (string code in languages)
            {
                var card = new RadioButton { Content = NativeName(code), Tag = code, IsChecked = code == SelectedLanguage };
                if (code == SelectedLanguage) Loaded += (s, e) => card.Focus();
                panelLanguages.Children.Add(card);
            }
        }

        /// <summary>Name der Sprache in der Sprache selbst, damit sie jeder findet: »Français« statt »Französisch«.</summary>
        private static string NativeName(string code)
        {
            var culture = CultureInfo.GetCultureInfo(code);
            return culture.TextInfo.ToTitleCase(culture.NativeName);
        }

        private void Language_Checked(object sender, RoutedEventArgs e)
        {
            SelectedLanguage = (string)((RadioButton)e.OriginalSource).Tag;
            LocalizationService.Instance.SetLanguage(SelectedLanguage);
        }

        /// <summary>WPF verschiebt mit den Pfeiltasten nur den Fokus – die Auswahl soll wie in Windows folgen.</summary>
        private void Language_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (e.NewFocus is RadioButton card) card.IsChecked = true;
        }

        private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void BtnContinue_Click(object sender, RoutedEventArgs e) => DialogResult = true;

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            AppSettingsService.Instance.Settings.Language = SelectedLanguage;
            AppSettingsService.Instance.Settings.HasCompletedFirstRunLanguageSetup = true;
            AppSettingsService.Instance.Save();
        }
    }
}
