using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using EchoBrowser.Services;
using EchoBrowser.Views.Controls;

namespace EchoBrowser
{
    /// <summary>
    /// Gemeinsames Verhalten aller Flyouts: Beim Öffnen wandert der Tastaturfokus hinein, die Tabulatortaste bleibt darin,
    /// Esc schließt, danach steht der Fokus wieder dort, wo er vorher war. Dazu F6 (durch die Bereiche des Fensters) und
    /// Hinweise, die der Tastatur nichts wegnehmen dürfen (Berechtigungsabfrage, »Seite reagiert nicht«, Toast).
    /// </summary>
    public partial class MainWindow
    {
        #region Flyouts

        private sealed class Flyout
        {
            public required Popup Popup { get; init; }
            /// <summary>Element, das vor dem Öffnen den Tastaturfokus hatte (Knopf, Adressleiste oder die Webseite).</summary>
            public IInputElement? ReturnFocus { get; set; }
            public long OpenedAt { get; set; }
            public bool OpenWithoutFocus { get; set; }
            public bool ClosedByPressOnOpener { get; set; }
        }

        private readonly List<Flyout> _flyouts = new();

        /// <summary>Hinweise, die von selbst erscheinen: Sie nehmen der Tastatur nichts weg und sind mit F6 erreichbar.</summary>
        private Popup[] Notices => new[] { popupPermission, popupPageNotice, popupToast };

        /// <summary>Ein Flyout ist offen oder ein Hinweis hat den Tastaturfokus – Tasten wie Esc gehören dann ihm.</summary>
        private bool IsAnyFlyoutOpen =>
            popupPalette.IsOpen || _flyouts.Any(f => f.Popup.IsOpen) || Notices.Any(p => p.IsOpen && p.Child?.IsKeyboardFocusWithin == true);

        private void InitializeFlyouts()
        {
            foreach (var popup in new[]
                     {
                         popupShield, popupExtensions, popupDownloads, popupMenu, popupTheme, popupHistory, popupPerformance,
                         popupAddFavorite, popupAddBookmark, popupAddGroup, popupBookmarkGroup, popupGroupEditor
                     })
            {
                RegisterFlyout(popup);
            }
            menuItems.PreviewKeyDown += MainMenu_PreviewKeyDown;
            PreviewMouseLeftButtonUp += (s, e) => Dispatcher.BeginInvoke(DispatcherPriority.Background, ForgetPressOnOpener);

            // Hinweise nehmen den Fokus nicht an sich; mit F6 erreicht, bleibt die Tabulatortaste auch dort im Hinweis
            foreach (var popup in Notices)
            {
                KeepKeyboardInPopup(popup);
                popup.Opened += (s, e) => _newNotice = popup;
                if (popup.Child is not { } child) continue;
                KeyboardNavigation.SetTabNavigation(child, KeyboardNavigationMode.Cycle);
                child.KeyDown += (s, e) =>
                {
                    if (e.Key != Key.Escape || e.Handled) return;
                    if (popup == popupPageNotice) SnoozeUnresponsiveNotice();
                    else if (popup == popupToast) HideToast();
                    else popup.IsOpen = false; // Berechtigung: dieses Mal nicht
                    ActiveTab?.WebView?.Focus();
                    e.Handled = true;
                };
            }

            // Mit StaysOpen offene Popups liegen über allen Fenstern und bleiben beim Verschieben stehen
            LocationChanged += (s, e) => RepositionNotices();
            SizeChanged += (s, e) => RepositionNotices();
            Deactivated += (s, e) => Dispatcher.BeginInvoke(HideNoticesInBackground, DispatcherPriority.Background);
            Activated += (s, e) =>
            {
                if (_unresponsiveTab != null && _unresponsiveTab == ActiveTab) popupPageNotice.IsOpen = true;
            };
        }

        private void RegisterFlyout(Popup popup)
        {
            var flyout = new Flyout { Popup = popup };
            _flyouts.Add(flyout);

            popup.Opened += (s, e) =>
            {
                flyout.OpenedAt = Environment.TickCount64;
                flyout.ReturnFocus = Keyboard.FocusedElement;
                bool takeFocus = !flyout.OpenWithoutFocus;
                flyout.OpenWithoutFocus = false;
                if (takeFocus) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => FocusInto(popup));
            };
            popup.Closed += (s, e) => ReturnFocusFrom(flyout);

            // Nicht erst in Closed: Das kommt nach dem Ausblenden, ein normaler Klick ist dann schon vorbei
            var isOpen = DependencyPropertyDescriptor.FromProperty(Popup.IsOpenProperty, typeof(Popup));
            void OnIsOpenChanged(object? s, EventArgs e) =>
                flyout.ClosedByPressOnOpener = !popup.IsOpen && Mouse.LeftButton == MouseButtonState.Pressed && popup.PlacementTarget is { } opener &&
                    new Rect(opener.RenderSize).Contains(Mouse.GetPosition(opener));
            isOpen.AddValueChanged(popup, OnIsOpenChanged);
            Closed += (s, e) => isOpen.RemoveValueChanged(popup, OnIsOpenChanged); // hielte das Fenster sonst für immer im Speicher
            KeepKeyboardInPopup(popup);

            if (popup.Child is not FrameworkElement root) return;
            KeyboardNavigation.SetTabNavigation(root, KeyboardNavigationMode.Cycle);
            // Bubbling: Ein Panel kann Esc zuerst selbst verwenden (z.B. um eine Rückfrage zurückzunehmen)
            root.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape || e.Handled) return;
                popup.IsOpen = false;
                e.Handled = true;
            };
        }

        /// <summary>
        /// Zweiter Klick auf den Knopf eines offenen Flyouts: WPF hat es schon beim Drücken geschlossen, der Klick darf es
        /// nicht gleich wieder öffnen.
        /// </summary>
        private bool ClosedByThisClick(Popup popup) => _flyouts.Any(f => f.Popup == popup && f.ClosedByPressOnOpener);

        /// <summary>Nach dem Ziehen eines Knopfs: Das Loslassen kommt nicht im Fenster an, der nächste Klick ist ein neuer.</summary>
        private void ForgetPressOnOpener() => _flyouts.ForEach(f => f.ClosedByPressOnOpener = false);

        /// <summary>Flyout, das von selbst erscheint (Download beginnt): Wer gerade tippt, tippt weiter.</summary>
        private void OpenWithoutTakingFocus(Popup popup)
        {
            if (popup.IsOpen) return;
            if (_flyouts.Find(f => f.Popup == popup) is { } flyout) flyout.OpenWithoutFocus = true;
            popup.IsOpen = true;
        }

        /// <summary>Tastaturfokus in ein Popup setzen: auf das markierte Element (Look.InitialFocus), sonst auf das erste bedienbare.</summary>
        private void FocusInto(Popup popup)
        {
            if (!popup.IsOpen || popup.Child is not FrameworkElement root || root.IsKeyboardFocusWithin) return;

            SetFocus(InputWindowHandle(root));
            var target = FindVisualChild<FrameworkElement>(root, f => Look.GetInitialFocus(f) && f.IsVisible && f.IsEnabled && f.Focusable);
            if (target == null)
            {
                root.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                return;
            }
            target.Focus();
            if (target is TextBox input) input.SelectAll();
        }

        /// <summary>Nach dem Schließen den Fokus zurückgeben – außer der Nutzer hat inzwischen etwas anderes angeklickt.</summary>
        private void ReturnFocusFrom(Flyout flyout)
        {
            var target = flyout.ReturnFocus;
            flyout.ReturnFocus = null;
            if (Tabs.Any(t => PageHasFocus(t.WebView))) return; // in die Webseite geklickt

            var focused = Keyboard.FocusedElement as Visual;
            bool isLost = focused == null || focused == this || (flyout.Popup.Child is { } root && (root == focused || root.IsAncestorOf(focused)));
            if (!isLost) return;
            // Der Eintrag hat inzwischen ein eigenes Fenster geöffnet (Dialog, Erweiterungs-Popup): Der Fokus gehört dorthin
            if (Application.Current.Windows.OfType<Window>().Any(w => w != this && w.IsActive)) return;

            SetFocus(new WindowInteropHelper(this).Handle);
            if (target is not UIElement { IsVisible: true, IsEnabled: true } element || !element.Focus())
            {
                ActiveTab?.WebView?.Focus();
            }
        }

        /// <summary>
        /// Ein Klick in die Webseite (eigenes Fenster-Handle) schließt WPF-Popups nicht von selbst. Kurz nach dem Öffnen
        /// kann die Meldung noch vom vorigen Fokuswechsel stammen und zählt dann nicht.
        /// </summary>
        private void CloseFlyoutsAfterPageClick()
        {
            foreach (var flyout in _flyouts)
            {
                if (flyout.Popup.IsOpen && Environment.TickCount64 - flyout.OpenedAt > 400) flyout.Popup.IsOpen = false;
            }
        }

        #endregion

        #region Hauptmenü

        /// <summary>F10 oder Alt+F, wie in Chrome und Edge.</summary>
        private void ToggleMainMenu()
        {
            if (popupMenu.IsOpen) popupMenu.IsOpen = false;
            else BtnMenu_Click(this, new RoutedEventArgs());
        }

        // Preview: Menüeinträge außerhalb eines echten Menüs verbrauchen Esc und Pfeiltasten sonst wirkungslos
        private void MainMenu_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            if (e.Key == Key.Escape)
            {
                popupMenu.IsOpen = false;
                e.Handled = true;
                return;
            }
            var direction = e.Key switch
            {
                Key.Down => FocusNavigationDirection.Next,
                Key.Up => FocusNavigationDirection.Previous,
                Key.Home => FocusNavigationDirection.First,
                Key.End => FocusNavigationDirection.Last,
                _ => (FocusNavigationDirection?)null
            };
            if (direction == null) return;

            // First und Last gelten für den Inhalt des Elements, Next und Previous gehen vom fokussierten aus
            var origin = e.Key is Key.Home or Key.End ? menuItems : Keyboard.FocusedElement as FrameworkElement;
            origin?.MoveFocus(new TraversalRequest(direction.Value));
            e.Handled = true;
        }

        #endregion

        #region Bereiche des Fensters (F6)

        /// <summary>Hinweis, der erschienen ist und in dem die Tastatur noch nicht war.</summary>
        private Popup? _newNotice;

        private bool CanTakeFocus(Popup notice) => notice != popupToast || btnToastAction.IsVisible;

        private sealed record FocusPane(Func<bool> HasFocus, Action Focus);

        /// <summary>
        /// F6 und Umschalt+F6: offener Hinweis, Adressleiste, Lesezeichen, Seitenleiste, Tabs, Suchleiste, Webseite. Aus der
        /// Webseite führt F6 damit – wie bisher – in die Adressleiste, außer eine Abfrage wartet auf Antwort.
        /// </summary>
        private void CycleFocusPane(int direction)
        {
            // Ein neuer Hinweis kommt zuerst dran: »Rückgängig« ist nur kurz zu sehen. Danach geht es normal im Kreis weiter
            if (_newNotice is { IsOpen: true } notice && CanTakeFocus(notice))
            {
                _newNotice = null;
                FocusInto(notice);
                return;
            }

            var panes = new List<FocusPane>();
            foreach (var popup in Notices)
            {
                if (popup.IsOpen && CanTakeFocus(popup))
                {
                    panes.Add(new(() => popup.Child.IsKeyboardFocusWithin, () => FocusInto(popup)));
                }
            }
            if (!_isFullscreen) panes.Add(new(() => borderToolbar.IsKeyboardFocusWithin, FocusAddressBar));
            if (borderBookmarksBar.IsVisible && Bookmarks.Count > 0) panes.Add(PaneOf(borderBookmarksBar));
            if (borderSidebar.IsVisible) panes.Add(PaneOf(borderSidebar));
            if (ActiveTab != null && !_isFullscreen)
            {
                panes.Add(new(() => VisibleTabItems.IsKeyboardFocusWithin, () => { if (ActiveTab != null) FocusStripItem(ActiveTab); }));
            }
            if (IsFindBarOpen) panes.Add(new(() => findBar.IsKeyboardFocusWithin, () => FocusWpfInput(findBar.InputBox)));
            foreach (var tab in IsSplitShown ? new[] { _splitLeft, _splitRight } : new[] { ActiveTab })
            {
                if (tab?.WebView is { } webView) panes.Add(new(() => PageHasFocus(webView), () => webView.Focus()));
            }
            if (borderExtensionPanel.IsVisible && _dockedExtension is { } extension)
            {
                panes.Add(new(() => extension.IsKeyboardFocusWithin || PageHasFocus(extension.WebView), () => extension.WebView.Focus()));
            }

            if (panes.Count == 0) return;
            int current = panes.FindIndex(p => p.HasFocus());
            panes[current < 0 ? 0 : (current + direction + panes.Count) % panes.Count].Focus();
        }

        private FocusPane PaneOf(FrameworkElement area) => new(
            () => area.IsKeyboardFocusWithin,
            () => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                SetFocus(InputWindowHandle(this));
                area.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }));

        #endregion

        #region Hinweise neben der Seite

        private void RepositionNotices()
        {
            foreach (var popup in Notices)
            {
                if (!popup.IsOpen) continue;
                // WPF berechnet die Lage eines offenen Popups nur neu, wenn sich eine seiner Eigenschaften ändert
                double offset = popup.HorizontalOffset;
                popup.HorizontalOffset = offset + 1;
                popup.HorizontalOffset = offset;
            }
        }

        /// <summary>Ein anderes Fenster ist vorne: Hinweise würden sonst darüber schweben.</summary>
        private void HideNoticesInBackground()
        {
            // Das eigene Popup (F6 in den Hinweis) gehört zu diesem Fenster und zählt nicht als Wechsel
            if (GetAncestor(GetActiveWindow(), RootOwner) == new WindowInteropHelper(this).Handle) return;
            popupPageNotice.IsOpen = false;
            HideToast();
        }

        /// <summary>
        /// Dieses Fenster oder eines seiner Popups ist aktiv. Ein Flyout bleibt es beim Ausblenden noch kurz; ein Dialog
        /// oder Erweiterungs-Popup darüber zählt nicht.
        /// </summary>
        private bool IsThisWindowInUse => IsActive ||
            (GetAncestor(GetActiveWindow(), RootOwner) == new WindowInteropHelper(this).Handle &&
             !Application.Current.Windows.OfType<Window>().Any(w => w != this && w.IsActive));

        private const uint RootOwner = 3;

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        #endregion
    }
}
