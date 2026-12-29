using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using EchoBrowser.Services;

namespace EchoBrowser
{
    /// <summary>
    /// Eigene Fensterleiste wie ein Windows-11-Fenster: Mica in der Tab-Leiste, Snap-Layouts beim Zeigen auf
    /// "Maximieren", Größe ändern an allen Kanten und kein abgeschnittener Inhalt im maximierten Zustand.
    /// </summary>
    public partial class MainWindow
    {
        private const int WmNcCalcSize = 0x0083;
        private const int WmNcHitTest = 0x0084;
        private const int WmNcMouseLeave = 0x02A2;
        private const int WmNcLButtonDown = 0x00A1;
        private const int WmNcLButtonUp = 0x00A2;
        private const int WmNcRButtonUp = 0x00A5;
        private const int WmSysCommand = 0x0112;
        private const int ScSize = 0xF000;
        private const int ScMove = 0xF010;
        private const int HtClient = 1;
        private const int HtCaption = 2;
        private const int HtMaxButton = 9;
        private const int HtLeft = 10, HtRight = 11, HtTop = 12, HtTopLeft = 13, HtTopRight = 14, HtBottom = 15, HtBottomLeft = 16, HtBottomRight = 17;

        private bool _isMaximizeButtonHot;

        private void InitializeWindowChrome()
        {
            SourceInitialized += (s, e) =>
            {
                ApplyWindowEffects();
                HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WindowChromeHook);
                RefreshWindowFrame(); // die Größe des Inhalts stand schon fest, bevor es den Hook gab
            };
        }

        /// <summary>Mica und Fensterrahmen passend zum Theme (wird auch bei Theme-Wechsel aufgerufen).</summary>
        private void ApplyWindowEffects()
        {
            if (!IsInitialized || new WindowInteropHelper(this).Handle == IntPtr.Zero) return;

            bool wantMica = AppSettingsService.Instance.Settings.UseMica && WindowEffects.IsMicaSupported && !_isFullscreen;
            if (WindowChrome.GetWindowChrome(this) is { } chrome)
            {
                // Mica braucht einen in den ganzen Client-Bereich erweiterten Rahmen; die System-Knöpfe zeichnen wir selbst.
                // Ohne Mica genügt ein Pixel: Bei 0 zeichnete Windows den Rahmen ums Fenster weiß statt unsichtbar
                chrome.UseAeroCaptionButtons = false;
                chrome.GlassFrameThickness = wantMica ? new Thickness(-1) : _isFullscreen ? new Thickness(0) : new Thickness(0, 0, 0, 1);
            }

            bool micaActive = WindowEffects.Apply(this, isDark: !ThemeManager.Instance.IsLight, useMica: wantMica);

            // Mit in den Client-Bereich erweitertem Rahmen zeichnet Windows sonst seine eigenen
            // Minimieren/Maximieren/Schließen-Knöpfe hinter unsere – ohne Systemmenü-Stil entfallen sie.
            SetSystemMenuStyle(enabled: !micaActive);

            if (micaActive)
            {
                Background = Brushes.Transparent;
                rootGrid.Background = Brushes.Transparent;
                gridTabStrip.Background = Brushes.Transparent;
            }
            else
            {
                SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
                rootGrid.SetResourceReference(Panel.BackgroundProperty, "WindowBackgroundBrush");
                gridTabStrip.SetResourceReference(Panel.BackgroundProperty, "TabBarBackgroundBrush");
            }
        }

        /// <summary>
        /// Links, rechts und unten behält das Fenster den unsichtbaren Rahmen von Windows, der Inhalt beginnt erst dahinter.
        /// Innerhalb des Inhalts ginge es nicht: Dort liegt die Webseite, ein eigenes Fenster, das die Maus für sich behält.
        /// Oben gibt es keinen Rahmen – die Tab-Leiste ist die Titelzeile. Im Vollbild füllt der Inhalt alles.
        /// </summary>
        private void CalculateContentArea(IntPtr hwnd, IntPtr wParam, IntPtr lParam)
        {
            if (_isFullscreen) return; // unverändert: Inhalt = ganzes Fenster

            // Das erste Rechteck ist hinein das Fenster, heraus der Inhalt
            var window = Marshal.PtrToStructure<NativeRect>(lParam);
            DefWindowProc(hwnd, WmNcCalcSize, wParam, lParam);
            var content = Marshal.PtrToStructure<NativeRect>(lParam);
            // Maximiert ragt das Fenster ringsum um die Rahmenbreite über den Bildschirm hinaus
            content.Top = window.Top + (IsZoomed(hwnd) ? FrameThickness(hwnd) : 0);
            Marshal.StructureToPtr(content, lParam, fDeleteOld: false);
        }

        /// <summary>Kante oder Ecke unter der Maus, an der sich die Größe ändern lässt, sonst 0.</summary>
        private int ResizeEdgeAt(IntPtr hwnd, IntPtr lParam)
        {
            if (_isFullscreen || WindowState != WindowState.Normal || ResizeMode is not (ResizeMode.CanResize or ResizeMode.CanResizeWithGrip) ||
                !GetWindowRect(hwnd, out var window)) return 0;

            var (x, y) = MousePosition(lParam);
            return ResizeEdge(x - window.Left, y - window.Top, window.Right - window.Left, window.Bottom - window.Top, FrameThickness(hwnd));
        }

        /// <summary>
        /// Kante zu einem Punkt im Fenster (Pixel ab der linken oberen Ecke). Links, rechts und unten zählt der unsichtbare
        /// Rahmen, oben ein schmaler Streifen der Tab-Leiste. Ecken sind doppelt so groß, damit man sie leicht trifft.
        /// </summary>
        internal static int ResizeEdge(int x, int y, int width, int height, int frame)
        {
            int corner = 2 * frame;
            bool left = x < frame, right = x >= width - frame, top = y < frame * 5 / 8, bottom = y >= height - frame;
            if (!left && !right && !top && !bottom) return 0;

            bool nearLeft = x < corner, nearRight = x >= width - corner, nearTop = y < corner, nearBottom = y >= height - corner;
            if (nearTop && nearLeft) return HtTopLeft;
            if (nearTop && nearRight) return HtTopRight;
            if (nearBottom && nearLeft) return HtBottomLeft;
            if (nearBottom && nearRight) return HtBottomRight;
            return left ? HtLeft : right ? HtRight : top ? HtTop : HtBottom;
        }

        /// <summary>Rahmenbreite in Pixeln (bei 100 % sind es 8).</summary>
        private static int FrameThickness(IntPtr hwnd)
        {
            uint dpi = GetDpiForWindow(hwnd);
            if (dpi == 0) dpi = 96;
            return GetSystemMetricsForDpi(SmCxSizeFrame, dpi) + GetSystemMetricsForDpi(SmCxPaddedBorder, dpi);
        }

        /// <summary>Abstand der linken oberen Ecke des Inhalts von der des Fensters (geräteunabhängige Pixel).</summary>
        private Vector ContentOffset
        {
            get
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var window)) return default;
                var content = PointToScreen(new Point(0, 0));
                return new Vector(content.X - window.Left, content.Y - window.Top) / DeviceScale;
            }
        }

        /// <summary>Windows den Inhaltsbereich neu berechnen lassen (nach dem Wechsel ins oder aus dem Vollbild).</summary>
        private void RefreshWindowFrame()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        }

        private static (int X, int Y) MousePosition(IntPtr lParam)
        {
            long value = lParam.ToInt64();
            return (unchecked((short)(value & 0xFFFF)), unchecked((short)((value >> 16) & 0xFFFF)));
        }

        private IntPtr WindowChromeHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            switch (msg)
            {
                case WmNcCalcSize when wParam != IntPtr.Zero:
                    CalculateContentArea(hwnd, wParam, lParam);
                    handled = true;
                    break;

                case WmNcHitTest:
                    // Die Kante zuerst: Sie gilt auch über den Knöpfen oben rechts
                    if (ResizeEdgeAt(hwnd, lParam) is var edge and not 0)
                    {
                        SetMaximizeButtonHot(false);
                        handled = true;
                        return new IntPtr(edge);
                    }
                    // Windows 11 zeigt die Snap-Layouts nur, wenn der Maximieren-Knopf als HTMAXBUTTON gemeldet wird
                    if (IsOverMaximizeButton(lParam))
                    {
                        SetMaximizeButtonHot(true);
                        handled = true;
                        return new IntPtr(HtMaxButton);
                    }
                    SetMaximizeButtonHot(false);
                    handled = true;
                    return new IntPtr(IsTitleBarAt(lParam) ? HtCaption : HtClient);

                case WmNcLButtonDown when wParam.ToInt32() == HtMaxButton:
                    handled = true;
                    break;

                case WmNcLButtonUp when wParam.ToInt32() == HtMaxButton:
                    handled = true;
                    SetMaximizeButtonHot(false);
                    BtnMaximize_Click(this, new RoutedEventArgs());
                    break;

                case WmNcRButtonUp when wParam.ToInt32() == HtCaption:
                    handled = true;
                    var (menuX, menuY) = MousePosition(lParam);
                    ShowSystemMenu(new Point(menuX, menuY));
                    break;

                case WmNcMouseLeave:
                    SetMaximizeButtonHot(false);
                    break;
            }
            return IntPtr.Zero;
        }

        /// <summary>
        /// Freie Stelle der Tab-Leiste, an der man das Fenster verschiebt? WindowChrome von WPF könnte das auch, rechnet aber
        /// mit einem Fenster ohne Rahmen: Um dessen Breite daneben wären die Knöpfe am rechten Rand tot – ausgerechnet
        /// »Schließen« in der Ecke des Bildschirms.
        /// </summary>
        private bool IsTitleBarAt(IntPtr lParam)
        {
            if (_isFullscreen || PresentationSource.FromVisual(rootGrid) == null) return false;
            var (x, y) = MousePosition(lParam);
            Point point = rootGrid.PointFromScreen(new Point(x, y));
            if (point.Y < 0 || point.Y >= TitleBarHeight) return false;
            return rootGrid.InputHitTest(point) is not DependencyObject element || !WindowChrome.GetIsHitTestVisibleInChrome((IInputElement)element);
        }

        private bool IsOverMaximizeButton(IntPtr lParam)
        {
            if (_isFullscreen || !btnMaximize.IsVisible || btnMaximize.ActualWidth <= 0) return false;

            var (x, y) = MousePosition(lParam);
            Point topLeft = btnMaximize.PointToScreen(new Point(0, 0));
            Point bottomRight = btnMaximize.PointToScreen(new Point(btnMaximize.ActualWidth, btnMaximize.ActualHeight));
            return x >= topLeft.X && x < bottomRight.X && y >= topLeft.Y && y < bottomRight.Y;
        }

        /// <summary>Hover-Optik selbst setzen: über HTMAXBUTTON bekommt WPF keine Mausereignisse für den Knopf.</summary>
        private void SetMaximizeButtonHot(bool hot)
        {
            if (hot == _isMaximizeButtonHot) return;
            _isMaximizeButtonHot = hot;

            if (hot)
            {
                btnMaximize.SetResourceReference(BackgroundProperty, "ButtonHoverBackgroundBrush");
                btnMaximize.SetResourceReference(ForegroundProperty, "AccentSilverBrightBrush");
            }
            else
            {
                btnMaximize.ClearValue(BackgroundProperty);
                btnMaximize.ClearValue(ForegroundProperty);
            }
        }

        /// <summary>
        /// Fenstermenü (Alt+Leertaste, Rechtsklick auf die Titelzeile). Ein eigenes, weil das von Windows mit Mica fehlt:
        /// Dafür ist der Systemmenü-Stil des Fensters abgeschaltet (<see cref="ApplyWindowEffects"/>).
        /// </summary>
        /// <param name="screenPx">Linke obere Ecke in Bildschirmpixeln.</param>
        private void ShowSystemMenu(Point screenPx)
        {
            if (_isFullscreen) return;
            bool maximized = WindowState == WindowState.Maximized;

            var menu = new ContextMenu
            {
                PlacementTarget = rootGrid,
                Placement = System.Windows.Controls.Primitives.PlacementMode.RelativePoint
            };
            Point inWindow = rootGrid.PointFromScreen(screenPx);
            menu.HorizontalOffset = inWindow.X;
            menu.VerticalOffset = inWindow.Y;

            menu.Items.Add(MenuEntry(Tr.Get("Window_Restore"), () => WindowState = WindowState.Normal, enabled: maximized));
            menu.Items.Add(MenuEntry(Tr.Get("Window_Move"), () => SendSystemCommand(ScMove), enabled: !maximized));
            menu.Items.Add(MenuEntry(Tr.Get("Window_Size"), () => SendSystemCommand(ScSize), enabled: !maximized));
            menu.Items.Add(MenuEntry(Tr.Get("Window_Minimize"), () => WindowState = WindowState.Minimized));
            menu.Items.Add(MenuEntry(Tr.Get("Window_Maximize"), () => WindowState = WindowState.Maximized, enabled: !maximized));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuEntry(Tr.Get("Common_Close"), Close, "Alt+F4"));
            menu.IsOpen = true;
        }

        /// <summary>Verschieben und Größe ändern mit den Pfeiltasten übernimmt Windows selbst.</summary>
        private void SendSystemCommand(int command) =>
            PostMessage(new WindowInteropHelper(this).Handle, WmSysCommand, new IntPtr(command), IntPtr.Zero);

        [DllImport("user32.dll", EntryPoint = "PostMessageW")]
        private static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        private void SetSystemMenuStyle(bool enabled)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            int style = GetWindowLong(hwnd, GwlStyle);
            int updated = enabled ? style | WsSysMenu : style & ~WsSysMenu;
            if (updated == style) return;

            SetWindowLong(hwnd, GwlStyle, updated);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpFrameChanged);
        }

        private const int GwlStyle = -16;
        private const int WsSysMenu = 0x00080000;
        private const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010, SwpFrameChanged = 0x0020;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        private const int SmCxSizeFrame = 32;
        private const int SmCxPaddedBorder = 92;

        [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
        private static extern IntPtr DefWindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsZoomed(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    }
}
