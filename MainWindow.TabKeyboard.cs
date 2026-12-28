using System;
using System.Windows.Interop;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using EchoBrowser.Models;
using EchoBrowser.Services;
using EchoBrowser.Views.Controls;

namespace EchoBrowser
{
    /// <summary>
    /// Tab-Leiste per Tastatur: Die Tabulatortaste (oder F6) springt auf den aktiven Tab, Pfeiltasten, Pos1 und Ende gehen
    /// durch Tabs und Gruppenköpfe, Eingabe- oder Leertaste wählt aus bzw. klappt auf und zu, Entf schließt, die Menütaste
    /// oder Umschalt+F10 öffnet das Menü. Pfeiltasten wählen bewusst nicht aus – sonst würde jede Seite unterwegs geladen.
    /// </summary>
    public partial class MainWindow
    {
        private void StripItem_KeyDown(object sender, KeyEventArgs e)
        {
            // Knöpfe im Tab (Schließen, Ton) behandeln ihre Tasten selbst
            if (sender is not TabStripItem { IsKeyboardFocused: true } element) return;

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            Key back = IsVerticalTabs ? Key.Up : Key.Left;
            Key forward = IsVerticalTabs ? Key.Down : Key.Right;
            bool plain = Keyboard.Modifiers == ModifierKeys.None;

            if (plain && key == back) MoveStripFocus(element, -1);
            else if (plain && key == forward) MoveStripFocus(element, +1);
            else if (plain && key == Key.Home) VisibleTabItems.VisibleItems.FirstOrDefault()?.Focus();
            else if (plain && key == Key.End) VisibleTabItems.VisibleItems.LastOrDefault()?.Focus();
            else if (plain && key is Key.Enter or Key.Space) element.Invoke();
            else if (plain && key == Key.Delete && element.DataContext is BrowserTab tab) CloseTabFromKeyboard(element, tab);
            else return;
            e.Handled = true;
        }

        private void MoveStripFocus(TabStripItem from, int direction)
        {
            var items = VisibleTabItems.VisibleItems.ToList();
            int target = items.IndexOf(from) + direction;
            if (target >= 0 && target < items.Count) items[target].Focus();
        }

        /// <summary>Tab auswählen bzw. Gruppe auf- oder zuklappen – per Tastatur oder Screenreader.</summary>
        private void StripItem_Invoked(object? sender, EventArgs e)
        {
            switch ((sender as TabStripItem)?.DataContext)
            {
                case BrowserTab tab: SelectTab(tab); break;
                case TabGroup group: ToggleGroupCollapsed(group); break;
            }
        }

        private async void CloseTabFromKeyboard(TabStripItem element, BrowserTab tab)
        {
            var items = VisibleTabItems.VisibleItems.ToList();
            int index = items.IndexOf(element);
            object? neighbour = (items.ElementAtOrDefault(index + 1) ?? items.ElementAtOrDefault(index - 1))?.DataContext;

            // Erst wenn der Tab wirklich weg ist (die Seite darf nach ungespeicherten Eingaben fragen)
            void OnChanged(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
            {
                if (Tabs.Contains(tab)) return;
                if (neighbour != null) FocusStripItem(neighbour);
            }
            Tabs.CollectionChanged += OnChanged;
            try
            {
                await CloseTabsAsync(new[] { tab });
            }
            finally
            {
                Tabs.CollectionChanged -= OnChanged; // der Nutzer ist geblieben
            }
        }

        /// <summary>
        /// Menütaste oder Umschalt+F10. Nicht im KeyDown: WPF verarbeitet die Menütaste beim Loslassen und schlösse ein
        /// schon offenes Menü wieder. Für die Maus gelten Tab_MouseUp und GroupHeader_MouseRightButtonUp.
        /// </summary>
        private void StripItem_ContextMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
        {
            if (sender is not TabStripItem element || e.CursorLeft >= 0) return;
            e.Handled = true;
            if (element.DataContext is BrowserTab tab) ShowTabContextMenu(tab, element, PlacementMode.Bottom);
            else if (element.DataContext is TabGroup group) OpenGroupEditor(group, focusName: false, element);
        }

        /// <summary>Tastaturfokus auf einen Tab oder Gruppenkopf (ohne ihn auszuwählen).</summary>
        private void FocusStripItem(object item) =>
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (VisibleTabItems.ItemFor(item) is not { IsVisible: true } element) return;
                SetFocus(InputWindowHandle(this));
                element.Focus();
            });

        /// <summary>
        /// Der Tastaturfokus folgt dem Tab: in die Seite, bei einem neuen Tab in die Adressleiste (wie Chrome). Wer die
        /// Tab-Leiste gerade per Tastatur bedient, bleibt dort.
        /// </summary>
        private void MoveFocusToActiveTab()
        {
            // Geteilte Ansicht: Der Klick in die andere Seite hat den Tab gewechselt – der Fokus ist schon richtig. Jetzt
            // nachsehen, denn beim Wechsel per Tastatur setzt ihn ApplySplitLayout gleich selbst in die Seite.
            if (ActiveTab?.WebView?.IsKeyboardFocusWithin == true) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (ActiveTab == null || !IsThisWindowInUse || Keyboard.FocusedElement is TabStripItem || IsAnyFlyoutOpen) return;
                if (IsStartPage(ActiveTab.Url))
                {
                    FocusAddressBar();
                    return;
                }
                if (!IsActive) SetFocus(new WindowInteropHelper(this).Handle);
                ActiveTab.WebView?.Focus();
            });
        }
    }
}
