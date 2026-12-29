using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;
using EchoBrowser.Models;
using EchoBrowser.Services;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser
{
    /// <summary>
    /// Vollbild: F11 (ganzer Browser ohne Leisten) und Vollbild-Elemente von Webseiten (z.B. Videos).
    /// Das Fenster deckt dabei den ganzen Monitor ab, auch die Taskleiste.
    /// </summary>
    public partial class MainWindow
    {
        private bool _isFullscreen;
        private bool _fullscreenFromPage;
        private WindowState _stateBeforeFullscreen;
        private Rect _boundsBeforeFullscreen;
        private ResizeMode _resizeModeBeforeFullscreen;
        private DispatcherTimer? _toastTimer;

        private void AttachFullscreenEvents(BrowserTab tab, CoreWebView2 core)
        {
            Bind(tab, h => core.ContainsFullScreenElementChanged += h, h => core.ContainsFullScreenElementChanged -= h,
                new EventHandler<object>((s, e) =>
                {
                    if (tab == ActiveTab)
                    {
                        SetFullscreen(core.ContainsFullScreenElement, fromPage: true);
                    }
                }));
        }

        /// <summary>
        /// Hinweis beim Vollbild einer Seite – mit ihrem Namen, denn sie kann jetzt einen ganzen Desktop samt Browser mit
        /// falscher Adressleiste zeichnen.
        /// </summary>
        private string PageFullscreenHint() =>
            Tr.Format("Fullscreen_HintPage", ActiveTab != null ? UrlHelper.ShortHost(CommittedUrl(ActiveTab)) ?? ActiveTab.Title : "");

        private bool IsPageFullscreen =>
            (_isFullscreen && _fullscreenFromPage) || ActiveTab?.WebView?.CoreWebView2?.ContainsFullScreenElement == true;

        private void ToggleFullscreen() => SetFullscreen(!_isFullscreen, fromPage: false);

        private void MenuFullscreen_Click(object sender, RoutedEventArgs e)
        {
            popupMenu.IsOpen = false;
            ToggleFullscreen();
        }

        private void SetFullscreen(bool enable, bool fromPage)
        {
            if (enable && fromPage && _isFullscreen)
            {
                // Schon im F11-Vollbild: Der Browser ändert sich nicht, der Nutzer soll trotzdem wissen, wer das Bild füllt
                ShowToast(PageFullscreenHint(), seconds: 6);
                return;
            }
            if (enable == _isFullscreen) return;
            // Endet das Video-Vollbild, während F11 aktiv war, bleibt der Browser im Vollbild
            if (!enable && fromPage && !_fullscreenFromPage) return;

            _isFullscreen = enable;
            var chrome = WindowChrome.GetWindowChrome(this);

            if (enable)
            {
                _fullscreenFromPage = fromPage;
                _stateBeforeFullscreen = WindowState;
                _boundsBeforeFullscreen = WindowState == WindowState.Normal
                    ? new Rect(Left, Top, Width, Height)
                    : RestoreBounds;
                _resizeModeBeforeFullscreen = ResizeMode;

                rowTabStrip.Height = new GridLength(0);
                rowToolbar.Height = new GridLength(0);
                borderBookmarksBar.Visibility = Visibility.Collapsed;
                borderSidebar.Visibility = Visibility.Collapsed;
                borderVerticalTabs.Visibility = Visibility.Collapsed;
                UpdateExtensionPanelVisibility();
                CloseFindBar();
                ApplySplitLayout();
                if (chrome != null) chrome.CaptionHeight = 0;

                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Normal;
                var monitor = GetMonitorBounds();
                Left = monitor.Left;
                Top = monitor.Top;
                Width = monitor.Width;
                Height = monitor.Height;
                Topmost = true;
                Topmost = false;

                RefreshWindowFrame();
                ApplyWindowEffects();
                if (fromPage) ShowToast(PageFullscreenHint(), seconds: 6);
                else ShowToast(Tr.Get("Fullscreen_Hint"));
            }
            else
            {
                _fullscreenFromPage = false;
                rowTabStrip.Height = new GridLength(TitleBarHeight);
                rowToolbar.Height = new GridLength(46);
                borderBookmarksBar.Visibility = _isBookmarksBarVisible ? Visibility.Visible : Visibility.Collapsed;
                borderSidebar.Visibility = AppSettingsService.Instance.Settings.IsSidebarVisible ? Visibility.Visible : Visibility.Collapsed;
                if (chrome != null) chrome.CaptionHeight = TitleBarHeight;
                ApplyTabLayout();
                ApplySplitLayout();
                UpdateExtensionPanelVisibility();

                ResizeMode = _resizeModeBeforeFullscreen;
                Left = _boundsBeforeFullscreen.Left;
                Top = _boundsBeforeFullscreen.Top;
                Width = _boundsBeforeFullscreen.Width;
                Height = _boundsBeforeFullscreen.Height;
                WindowState = _stateBeforeFullscreen;
                RefreshWindowFrame();
                ApplyWindowEffects();

                // Verlässt der Nutzer F11 während ein Video im Vollbild läuft, das Video ebenfalls beenden
                _ = ActiveTab?.WebView?.CoreWebView2?.ExecuteScriptAsync("document.fullscreenElement && document.exitFullscreen()");
                HideToast();
            }
        }

        /// <summary>Bildschirm, auf dem das Fenster gerade liegt – in WPF-Einheiten (berücksichtigt die Skalierung).</summary>
        private Rect GetMonitorBounds()
        {
            var handle = new WindowInteropHelper(this).Handle;
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(MonitorFromWindow(handle, MonitorDefaultToNearest), ref info))
            {
                return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            }

            var deviceRect = new Rect(info.rcMonitor.Left, info.rcMonitor.Top,
                info.rcMonitor.Right - info.rcMonitor.Left, info.rcMonitor.Bottom - info.rcMonitor.Top);
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget == null) return deviceRect;

            var toDip = source.CompositionTarget.TransformFromDevice;
            return new Rect(toDip.Transform(deviceRect.TopLeft), toDip.Transform(deviceRect.BottomRight));
        }

        #region Hinweis-Toast

        /// <summary>Kurzer Hinweis oben in der Mitte des Fensters, verschwindet nach einigen Sekunden.</summary>
        private void ShowToast(string message, double seconds = 3.5) => ShowToast(message, null, null, seconds);

        /// <summary>Hinweis mit einer Aktion (z.B. »Rückgängig«) – per Maus oder mit F6 erreichbar, bleibt länger stehen.</summary>
        private void ShowToast(string message, string? actionText, Action? action, double seconds = 10)
        {
            txtToast.Text = message;
            btnToastAction.Content = actionText;
            btnToastAction.Visibility = action != null ? Visibility.Visible : Visibility.Collapsed;
            _toastAction = action;
            popupToast.HorizontalOffset = 0;
            popupToast.IsOpen = true;
            _newNotice = popupToast; // auch wenn noch ein älterer Hinweis zu sehen war
            Announce(action != null ? Tr.Format("Toast_WithAction", message, actionText) : message);

            if (_toastTimer == null)
            {
                _toastTimer = new DispatcherTimer();
                _toastTimer.Tick += ToastTimer_Tick;
            }
            _toastTimer.Stop();
            _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
            _toastTimer.Start();
        }

        private Action? _toastAction;

        private void ToastTimer_Tick(object? sender, EventArgs e)
        {
            // Wer den Hinweis gerade liest oder bedient, behält ihn
            if (popupToast.Child is { } content && (content.IsMouseOver || content.IsKeyboardFocusWithin)) return;
            HideToast();
        }

        private void BtnToastAction_Click(object sender, RoutedEventArgs e)
        {
            var action = _toastAction;
            bool fromKeyboard = btnToastAction.IsKeyboardFocused;
            HideToast();
            action?.Invoke();
            if (fromKeyboard && !IsAnyFlyoutOpen) ActiveTab?.WebView?.Focus();
        }

        private void HideToast()
        {
            _toastTimer?.Stop();
            _toastAction = null;
            popupToast.IsOpen = false;
        }

        /// <summary>Screenreader sprechen den Text, ohne dass der Fokus wandert.</summary>
        private void Announce(string text) =>
            System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseNotificationEvent(
                System.Windows.Automation.AutomationNotificationKind.Other,
                System.Windows.Automation.AutomationNotificationProcessing.MostRecent, text, "echo");

        #endregion

        #region Win32

        private const uint MonitorDefaultToNearest = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int cbSize;
            public NativeRect rcMonitor;
            public NativeRect rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo info);

        #endregion
    }
}
