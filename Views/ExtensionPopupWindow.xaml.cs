using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using EchoBrowser.Services;

namespace EchoBrowser.Views
{
    /// <summary>Popup einer Erweiterung unter ihrem Knopf. Es schließt sich, sobald man woanders hinklickt (wie in Chrome).</summary>
    public partial class ExtensionPopupWindow : Window
    {
        // Grenzen wie in Chrome (Inhalt ohne Kopfzeile)
        private const double MinContentWidth = 160, MinContentHeight = 60, MaxContentWidth = 800, MaxContentHeight = 600;

        /// <summary>Kopfzeile, Rahmen und Schattenrand um den Inhalt (siehe XAML: Margin 10, Rahmen 1, Kopf 38, unten 10).</summary>
        private const double FrameWidth = 22, FrameHeight = 22 + 38 + 10;

        private readonly Func<FrameworkElement> _anchor;

        /// <param name="anchor">Knopf, unter dem das Popup hängt – jedes Mal neu erfragt, denn die Symbolleiste baut ihre Knöpfe neu.</param>
        public ExtensionPopupWindow(ExtensionView view, Func<FrameworkElement> anchor)
        {
            InitializeComponent();
            View = view;
            _anchor = anchor;
            view.ContentOverflow += GrowBy;
            host.Child = view;
            Title = view.Target.Name; // so melden Screenreader das Fenster

            Closed += (s, e) =>
            {
                IsClosed = true;
                view.ContentOverflow -= GrowBy;
                if (host.Child != null) view.Dispose();
            };
            // Nach dem Ereignis: Erst dann steht fest, welches Fenster den Fokus bekommen hat
            Deactivated += (s, e) => Dispatcher.BeginInvoke(DispatcherPriority.Background, CloseIfLeft);
            PreviewKeyDown += (s, e) =>
            {
                // Gilt auch, wenn der Fokus in der Seite steht: WebView2 meldet Esc als Tastenkürzel
                if (e.Key != Key.Escape) return;
                e.Handled = true;
                Close();
            };
        }

        public ExtensionView View { get; }
        public bool IsClosed { get; private set; }

        /// <summary>
        /// Ansicht herausnehmen, um sie anzudocken. Das Fenster danach nur ausblenden: WebView2 beendet die Seite, sobald das
        /// Fenster verschwindet, in dem sie entstanden ist – auch wenn sie längst woanders steckt. Es schließt sich mit ihr.
        /// </summary>
        public void ReleaseView()
        {
            _closing?.Stop();
            _closing = null;
            host.Child = null;
            View.ContentOverflow -= GrowBy;
            View.Disposed += Close;
        }

        /// <summary>
        /// Ein Dialog, den das Popup selbst geöffnet hat, zählt nicht als »woanders«: Chromiums Frage nach weiteren Rechten
        /// oder eine Dateiauswahl. Schlösse sich das Popup, verschwände die Frage, bevor man antworten kann.
        /// </summary>
        private void CloseIfLeft()
        {
            if (IsClosed || IsActive || host.Child == null || IsLeaving) return;
            IntPtr own = new WindowInteropHelper(this).Handle;
            IntPtr window = GetForegroundWindow();
            for (int depth = 0; window != IntPtr.Zero && depth < 16; depth++)
            {
                if (window == own) return;
                window = GetWindow(window, OwnerWindow);
            }
            Close();
        }

        /// <summary>
        /// Gleich verschwinden, aber erst enden, wenn die Erweiterung eine Weile nichts mehr öffnet. Sonst bliebe es bei »Alle
        /// öffnen« beim ersten Tab, und ihr Hintergrund könnte Echo um keinen mehr bitten.
        /// </summary>
        public void CloseSoon()
        {
            if (IsClosed || host.Child == null) return;
            if (_closing == null)
            {
                // Eine Seite, die nicht zu sehen ist, bekommt ihre Wartezeiten nur im Sekundentakt
                _closing = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                _closing.Tick += (s, e) => Close();
                Closed += (s, e) => _closing?.Stop();
                if (IsActive) Owner?.Activate(); // die neue Seite bekommt die Tastatur
                Hide();
            }
            _closing.Stop();
            _closing.Start();
        }

        private DispatcherTimer? _closing;

        /// <summary>Schon ausgeblendet, die Seite macht nur noch fertig (<see cref="CloseSoon"/>).</summary>
        public bool IsLeaving => _closing != null;

        /// <summary>Wie Chrome: klein anfangen und auf die Größe des Inhalts wachsen (höchstens 800 × 600).</summary>
        public void StartSmall() => SetContentSize(MinContentWidth, MinContentHeight);

        /// <summary>Größe des Inhalts, wie sie vor dem Andocken war.</summary>
        public void StartWith(Size content) => SetContentSize(content.Width, content.Height);

        private void GrowBy(Size missing) => SetContentSize(Width - FrameWidth + missing.Width, Height - FrameHeight + missing.Height);

        private void SetContentSize(double width, double height)
        {
            Width = Math.Clamp(width, MinContentWidth, MaxContentWidth) + FrameWidth;
            Height = Math.Clamp(height, MinContentHeight, MaxContentHeight) + FrameHeight;
            PositionUnderneath();
        }

        private void PositionUnderneath()
        {
            try
            {
                var anchorElement = _anchor();
                anchorElement.UpdateLayout(); // eben erst entstanden hat er noch keinen Platz
                // PointToScreen liefert Bildschirmpixel, Left/Top sind geräteunabhängig (DIP). Maßgeblich ist der Monitor unter
                // dem Knopf, nicht der Hauptbildschirm
                Point screenPoint = anchorElement.PointToScreen(new Point(0, anchorElement.ActualHeight + 4));
                var workArea = NativeScreen.MonitorAt(screenPoint).WorkArea;
                if (PresentationSource.FromVisual(anchorElement)?.CompositionTarget is { } target)
                {
                    screenPoint = target.TransformFromDevice.Transform(screenPoint);
                    workArea = new Rect(target.TransformFromDevice.Transform(workArea.TopLeft), target.TransformFromDevice.Transform(workArea.BottomRight));
                }
                double left = Math.Max(workArea.Left, Math.Min(screenPoint.X - 10, workArea.Right - Width));
                double top = screenPoint.Y;
                if (top + Height > workArea.Bottom)
                {
                    top = Math.Max(workArea.Top, screenPoint.Y - Height - anchorElement.ActualHeight - 8);
                }

                Left = left;
                Top = top;
            }
            catch (Exception ex)
            {
                Log.Warn("Error positioning extension popup", ex);
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
        }

        private const uint OwnerWindow = 4;

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hwnd, uint relation);
    }
}
