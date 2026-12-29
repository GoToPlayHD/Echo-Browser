using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using EchoBrowser.Services;

namespace EchoBrowser.Views.Controls
{
    /// <summary>
    /// Echo im Kleinen, für Vorschaukarten und Bilder: zeigt ein bestimmtes Design oder folgt ohne <see cref="Preset"/>
    /// der Oberfläche. Reine Zeichnung – was sie zeigt, sagt immer auch ein Text daneben.
    /// </summary>
    public partial class BrowserPreview : UserControl
    {
        public static readonly DependencyProperty PresetProperty = DependencyProperty.Register(
            nameof(Preset), typeof(ThemePreset?), typeof(BrowserPreview), new PropertyMetadata(null));

        /// <summary>Design der Vorschau; null folgt dem gewählten Design.</summary>
        public ThemePreset? Preset
        {
            get => (ThemePreset?)GetValue(PresetProperty);
            set => SetValue(PresetProperty, value);
        }

        public static readonly DependencyProperty VerticalTabsProperty = DependencyProperty.Register(
            nameof(VerticalTabs), typeof(bool), typeof(BrowserPreview), new PropertyMetadata(false));

        /// <summary>Tabs links statt oben.</summary>
        public bool VerticalTabs
        {
            get => (bool)GetValue(VerticalTabsProperty);
            set => SetValue(VerticalTabsProperty, value);
        }

        public static readonly DependencyProperty ShowsSessionProperty = DependencyProperty.Register(
            nameof(ShowsSession), typeof(bool), typeof(BrowserPreview), new PropertyMetadata(false));

        /// <summary>Mehrere Tabs mit einer Website statt der Startseite.</summary>
        public bool ShowsSession
        {
            get => (bool)GetValue(ShowsSessionProperty);
            set => SetValue(ShowsSessionProperty, value);
        }

        public static readonly DependencyProperty HasImportProperty = DependencyProperty.Register(
            nameof(HasImport), typeof(bool), typeof(BrowserPreview), new PropertyMetadata(false));

        /// <summary>In der Lesezeichenleiste steht eine übernommene Gruppe.</summary>
        public bool HasImport
        {
            get => (bool)GetValue(HasImportProperty);
            set => SetValue(HasImportProperty, value);
        }

        public BrowserPreview()
        {
            InitializeComponent();
        }

        /// <summary>Für Screenreader unsichtbar.</summary>
        protected override AutomationPeer? OnCreateAutomationPeer() => null;

        private void Preview_Loaded(object sender, RoutedEventArgs e)
        {
            if (Preset == null) return;
            ShowPreset(ThemeManager.Instance.CurrentPreset);
            // Die Akzentfarbe gilt für alle Designs. Loaded kann mehrmals ohne Unloaded kommen
            ThemeManager.Instance.ThemeChanged -= ShowPreset;
            ThemeManager.Instance.ThemeChanged += ShowPreset;
        }

        private void Preview_Unloaded(object sender, RoutedEventArgs e) => ThemeManager.Instance.ThemeChanged -= ShowPreset;

        private void ShowPreset(ThemePreset current)
        {
            bool isSystem = Preset == ThemePreset.System;
            Paint(first, isSystem ? ThemePreset.SilverAnthracite : Preset!.Value);
            second.Visibility = isSystem ? Visibility.Visible : Visibility.Collapsed;
            if (isSystem) Paint(second, ThemePreset.TitaniumLight);
        }

        /// <summary>Farben eines Designs an die Zeichnung hängen; dort findet WPF sie vor denen der App.</summary>
        private static void Paint(FrameworkElement drawing, ThemePreset preset)
        {
            var colors = new ResourceDictionary();
            foreach (var (key, color) in ThemeManager.Instance.PaletteOf(preset))
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                colors[key] = brush;
            }
            drawing.Resources = colors;
        }
    }
}
