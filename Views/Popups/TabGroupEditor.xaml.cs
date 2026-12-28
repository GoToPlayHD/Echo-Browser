using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EchoBrowser.Models;
using EchoBrowser.Services;

namespace EchoBrowser.Views.Popups
{
    /// <summary>Bearbeitet eine Tab-Gruppe direkt (Name, Farbe) und meldet Aktionen an das Hauptfenster.</summary>
    public partial class TabGroupEditor : UserControl
    {
        private TabGroup? _group;

        /// <summary>Name oder Farbe geändert – die Sitzung sollte gesichert werden.</summary>
        public event Action? Changed;
        public event Action? NewTabRequested;
        public event Action? UngroupRequested;
        public event Action? CloseGroupRequested;
        /// <summary>Enter im Namensfeld oder auf einer Farbe.</summary>
        public event Action? Done;

        public TabGroupEditor()
        {
            InitializeComponent();

            // Einmal anlegen, danach nur umschalten: Ein Neuaufbau nähme der gewählten Farbe den Tastaturfokus
            foreach (var color in TabGroupPalette.All)
            {
                var swatch = new RadioButton { Tag = color, Background = TabGroupPalette.BrushFor(color) };
                swatch.Checked += (s, e) =>
                {
                    if (_group == null) return;
                    _group.Color = color;
                    Changed?.Invoke();
                };
                panelColors.Children.Add(swatch);
            }
        }

        public TextBox NameBox => txtName;

        public void Show(TabGroup group)
        {
            _group = null; // das Befüllen nicht als Änderung werten
            txtName.Text = group.Name;
            foreach (RadioButton swatch in panelColors.Children)
            {
                var color = (TabGroupColor)swatch.Tag;
                swatch.ToolTip = Tr.Get("Group_Color_" + color);
                swatch.IsChecked = color == group.Color;
            }
            _group = group;
        }

        private void TxtName_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_group == null) return;
            _group.Name = txtName.Text;
            Changed?.Invoke();
        }

        /// <summary>Enter schließt den Editor, die Änderungen gelten schon; Knöpfe behandeln Enter selbst.</summary>
        private void Form_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || e.IsRepeat) return;
            // Enter auf einer Farbe meint diese Farbe, auch wenn sie noch nicht mit der Leertaste gewählt ist
            if (e.OriginalSource is RadioButton swatch) swatch.IsChecked = true;
            Done?.Invoke();
            e.Handled = true;
        }

        private void BtnNewTab_Click(object sender, RoutedEventArgs e) => NewTabRequested?.Invoke();
        private void BtnUngroup_Click(object sender, RoutedEventArgs e) => UngroupRequested?.Invoke();
        private void BtnCloseGroup_Click(object sender, RoutedEventArgs e) => CloseGroupRequested?.Invoke();
    }
}
