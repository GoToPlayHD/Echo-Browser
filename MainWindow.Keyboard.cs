using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using EchoBrowser.Services;

namespace EchoBrowser
{
    /// <summary>Tastenkürzel (wie in Chrome/Edge).</summary>
    public partial class MainWindow
    {
        #region Keyboard Shortcuts

        /// <summary>
        /// Alle Tastenkürzel des Fensters. Läuft in der Preview-Phase, damit Kürzel auch greifen,
        /// wenn ein Steuerelement (z.B. die Adressleiste) die Taste sonst selbst verarbeiten würde.
        /// WebView2 leitet Tasten aus der Webseite ebenfalls hierher weiter; was hier behandelt wird,
        /// führt WebView2 nicht zusätzlich selbst aus.
        /// Die Hauptkürzel stehen im <see cref="CommandCatalog"/> (gemeinsam mit der Befehlspalette),
        /// hier folgen nur zusätzliche Varianten wie F5 oder Strg+Tab.
        /// </summary>
        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Esc während ein Tab gezogen wird: Ziehen abbrechen (MainWindow.TabDrag.cs)
            if (TryCancelTabDragByKey(e.Key))
            {
                e.Handled = true;
                return;
            }

            // Esc beendet das Vollbild einer Seite immer – auch während sie lädt. Nicht als behandelt markieren: Auch
            // Chromium soll sein Vollbild verlassen. (Sonst könnte sich eine Seite, die ständig neu lädt, festsetzen.)
            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && IsPageFullscreen)
            {
                SetFullscreen(false, fromPage: true);
                return;
            }

            // Bei gedrückter Alt-Taste meldet WPF Key.System, die eigentliche Taste steht in SystemKey
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            ModifierKeys modifiers = Keyboard.Modifiers;
            const ModifierKeys Ctrl = ModifierKeys.Control;
            const ModifierKeys CtrlShift = ModifierKeys.Control | ModifierKeys.Shift;
            const ModifierKeys Alt = ModifierKeys.Alt;
            const ModifierKeys None = ModifierKeys.None;

            var command = CommandCatalog.All.FirstOrDefault(c => c.Matches(key, modifiers));
            if (command != null && LeaveToPage(command.Id)) return;

            Action? action = command != null ? () => ExecuteCommand(command.Id) : (key, modifiers) switch
            {
                // Tabs
                (Key.F4, Ctrl) => () => ExecuteCommand("closeTab"),
                (Key.Tab, Ctrl) or (Key.PageDown, Ctrl) => () => SelectAdjacentTab(+1),
                (Key.Tab, CtrlShift) or (Key.PageUp, Ctrl) => () => SelectAdjacentTab(-1),
                (Key.PageDown, CtrlShift) => () => MoveActiveTab(+1),
                (Key.PageUp, CtrlShift) => () => MoveActiveTab(-1),
                (Key.W, CtrlShift) => Close,
                (>= Key.D1 and <= Key.D9, Ctrl) => () => SelectTabByNumber(key - Key.D1 + 1),
                (>= Key.NumPad1 and <= Key.NumPad9, Ctrl) => () => SelectTabByNumber(key - Key.NumPad1 + 1),

                // Navigation & Adressleiste
                (Key.D, Alt) => FocusAddressBar,
                (Key.F6, None) => () => CycleFocusPane(+1),
                (Key.F6, ModifierKeys.Shift) => () => CycleFocusPane(-1),
                (Key.F5, None) => () => ExecuteCommand("reload"),
                (Key.F5, Ctrl) or (Key.R, CtrlShift) => HardReloadActiveTab,
                // Esc in Adressleiste, Befehlspalette und Flyouts gehört diesen selbst – dort nicht abfangen
                (Key.Escape, None) when ActiveTab?.IsLoading == true && !txtUrl.IsKeyboardFocusWithin && !IsFindBarOpen && !IsAnyFlyoutOpen
                    => () => ActiveTab?.WebView?.Stop(),

                // Seite
                (Key.F3, None) or (Key.G, Ctrl) => () => FindNextOrOpen(forward: true),
                (Key.F3, ModifierKeys.Shift) or (Key.G, CtrlShift) => () => FindNextOrOpen(forward: false),
                (Key.Add, Ctrl) or (Key.OemPlus, CtrlShift) => () => ExecuteCommand("zoomIn"),
                (Key.Subtract, Ctrl) => () => ExecuteCommand("zoomOut"),
                (Key.NumPad0, Ctrl) => () => ExecuteCommand("zoomReset"),
                (Key.I, CtrlShift) => () => ExecuteCommand("devTools"),

                // Fenster
                (Key.F10, None) => () => ExecuteCommand("mainMenu"),
                (Key.Space, Alt) => () => ShowSystemMenu(PointToScreen(new Point(0, TitleBarHeight))),
                _ => null
            };

            if (action == null) return;

            // Ein Kürzel aus der offenen Palette oder einem Flyout heraus schließt es (außer dessen eigenes, das schaltet um)
            if (popupPalette.IsOpen && command?.Id != "commandPalette")
            {
                CloseCommandPalette(focusPage: false);
            }
            CloseFlyoutsForCommand(command?.Id);
            action();
            e.Handled = true;
        }

        private void CloseFlyoutsForCommand(string? commandId)
        {
            if (commandId is "zoomIn" or "zoomOut" or "zoomReset") return; // Zoom-Zeile im Hauptmenü
            var own = commandId switch
            {
                "mainMenu" => popupMenu,
                "downloads" => popupDownloads,
                "history" => popupHistory,
                _ => null
            };
            foreach (var flyout in _flyouts)
            {
                if (flyout.Popup != own) flyout.Popup.IsOpen = false;
            }
        }

        /// <summary>
        /// Drucken, Speichern und Quelltext gehören zuerst der Webseite, wenn sie den Fokus hat: Strg+P und Strg+S bekommt
        /// sie vor dem Browser (Büro-Programme im Web), danach druckt bzw. speichert Chromium selbst. Strg+U unterstreicht
        /// in Texteditoren – der Quelltext öffnet nur, wenn gerade kein Textfeld den Fokus hat.
        /// </summary>
        private bool LeaveToPage(string commandId)
        {
            if (ActiveTab?.WebView is not { IsKeyboardFocusWithin: true, CoreWebView2: { } core } || !NavigationPolicy.IsWebUrl(core.Source)) return false;
            if (commandId is "print" or "savePage") return true;
            if (commandId != "viewSource") return false;

            _ = ViewSourceUnlessEditingAsync(core);
            return true;
        }

        private async Task ViewSourceUnlessEditingAsync(Microsoft.Web.WebView2.Core.CoreWebView2 core)
        {
            // In einem eingebetteten Rahmen ist nicht zu erkennen, ob dort geschrieben wird – dann lieber nichts öffnen
            const string Script = "(() => { const e = document.activeElement; return !!e && (e.isContentEditable || /^(INPUT|TEXTAREA|SELECT|IFRAME|FRAME)$/.test(e.tagName)); })()";
            try
            {
                if (await core.ExecuteScriptAsync(Script) == "false" && ActiveTab?.WebView?.CoreWebView2 == core) ViewPageSource();
            }
            catch (Exception ex)
            {
                Log.Warn("Quelltext konnte nicht geöffnet werden", ex);
            }
        }

        private void FocusAddressBar() => FocusWpfInput(txtUrl);

        /// <summary>Strg+F5 / Strg+Umschalt+R: ohne Cache neu laden. Fehler (Tab geschlossen) nicht unbeobachtet lassen.</summary>
        private async void HardReloadActiveTab()
        {
            var core = ActiveTab?.WebView?.CoreWebView2;
            if (core == null) return;
            try
            {
                await core.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}");
            }
            catch (Exception ex)
            {
                Log.Warn("Neu laden ohne Cache fehlgeschlagen", ex);
            }
        }

        /// <summary>
        /// Maus-Seitentasten (Zurück/Vor) auch über Tab-Leiste, Symbolleiste und Seitenleiste – in der Webseite
        /// selbst übernimmt das WebView2.
        /// </summary>
        private void MainWindow_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.XButton1) ExecuteCommand("back");
            else if (e.ChangedButton == MouseButton.XButton2) ExecuteCommand("forward");
            else return;
            e.Handled = true;
        }

        /// <summary>
        /// Tastaturfokus in ein WPF-Eingabefeld holen – auch wenn er gerade in der Webseite liegt.
        /// Kommt das Tastenkürzel aus der WebView, behält diese sonst den Win32-Fokus und das Feld bekommt
        /// keine Eingaben. Deshalb erst nach Abschluss des Tastenereignisses und mit SetFocus aufs Fenster.
        /// </summary>
        private void FocusWpfInput(System.Windows.Controls.TextBox input)
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
            {
                SetFocus(InputWindowHandle(input));
                input.Focus();
                Keyboard.Focus(input);
                input.SelectAll();
            });
        }

        /// <summary>
        /// Formular-Popups aktivieren sich nicht selbst: Liegt der Win32-Fokus noch in der Webseite, kommen Tastatur-
        /// eingaben trotz Klick ins Textfeld nicht an. Ein Klick ins Popup holt den Fokus deshalb ins Hauptfenster.
        /// </summary>
        private void KeepKeyboardInPopup(System.Windows.Controls.Primitives.Popup popup)
        {
            popup.PreviewMouseDown += (s, e) =>
            {
                if (popup.Child != null) SetFocus(InputWindowHandle(popup.Child));
            };
        }

        /// <summary>
        /// Win32-Fenster, das die Tastatur für dieses Element bekommen muss: bei Popups deren eigenes Fenster.
        /// Das Hauptfenster würde den Fokus an das zuletzt fokussierte Element weitergeben – die WebView.
        /// </summary>
        private IntPtr InputWindowHandle(System.Windows.Media.Visual element) =>
            System.Windows.PresentationSource.FromVisual(element) is System.Windows.Interop.HwndSource source
                ? source.Handle
                : new System.Windows.Interop.WindowInteropHelper(this).Handle;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        private void ToggleHistoryPopup(RoutedEventArgs e)
        {
            if (popupHistory.IsOpen)
            {
                popupHistory.IsOpen = false;
            }
            else
            {
                MenuHistory_Click(this, e);
            }
        }

        private void PrintActivePage()
        {
            popupMenu.IsOpen = false;
            // Im Druckdialog der Seite weiterarbeiten können: Der Fokus liegt nach dem Menü noch auf dessen Knopf
            ActiveTab?.WebView?.Focus();
            ActiveTab?.WebView?.CoreWebView2?.ShowPrintUI(Microsoft.Web.WebView2.Core.CoreWebView2PrintDialogKind.Browser);
        }

        private async void SaveActivePage()
        {
            popupMenu.IsOpen = false;
            var core = ActiveTab?.WebView?.CoreWebView2;
            if (core == null || InternalPages.IsInternalUrl(ActiveTab!.Url)) return;
            try
            {
                await core.ShowSaveAsUIAsync();
            }
            catch (Exception ex)
            {
                Log.Warn("Seite speichern fehlgeschlagen", ex);
            }
        }

        /// <summary>Strg+U: Quelltext der Seite in einem neuen Tab neben dem aktuellen.</summary>
        private void ViewPageSource()
        {
            if (ActiveTab == null) return;
            string url = ActiveTab.Url;
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
            AddNewTabAt(Tabs.IndexOf(ActiveTab) + 1, "view-source:" + url);
        }

        private void MenuFind_Click(object sender, RoutedEventArgs e)
        {
            popupMenu.IsOpen = false;
            OpenFindBar();
        }

        private void MenuPrint_Click(object sender, RoutedEventArgs e) => PrintActivePage();

        private void MenuSavePage_Click(object sender, RoutedEventArgs e) => SaveActivePage();

        #endregion
    }
}
