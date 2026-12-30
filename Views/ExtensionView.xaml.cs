using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using EchoBrowser.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace EchoBrowser.Views
{
    /// <summary>Welche Erweiterung mit welchen Seiten gezeigt wird.</summary>
    /// <param name="PopupPage">Popup aus dem Manifest; ein zur Laufzeit gesetztes (chrome.action.setPopup) geht vor.</param>
    /// <param name="SidePanelPage">Seite für die Seitenleiste aus dem Manifest, falls es kein Popup gibt.</param>
    public sealed record ExtensionTarget(string Id, string Name, string? PopupPage, string? SidePanelPage, string? OptionsPage, string? IconPath);

    /// <summary>
    /// Oberfläche einer Erweiterung: Kopfzeile und ihre Seite. Dasselbe Element steckt im Popup unter der Symbolleiste
    /// (<see cref="ExtensionPopupWindow"/>) und angedockt rechts im Fenster (MainWindow.ExtensionPanel.cs) – beim Wechsel
    /// zieht es samt WebView um, die Seite behält ihren Zustand.
    /// </summary>
    public partial class ExtensionView : UserControl, IDisposable
    {
        private string _origin = "";
        private string? _tabScriptId;
        private bool _isDocked;

        public ExtensionView() => InitializeComponent();

        public ExtensionTarget Target { get; private set; } = new("", "", null, null, null, null);
        public WebView2 WebView => webView;
        public bool IsDisposed { get; private set; }

        /// <summary>Zeigt die Seitenleiste der Erweiterung, kein Popup: Solche Seiten haben keine eigene Höhe.</summary>
        public bool IsSidePanel { get; private set; }

        /// <summary>Was beim Klick auf die Erweiterung passiert ist.</summary>
        public enum ActionResult { PopupShown, SidePanelShown, ClickDispatched, NoAction }

        /// <summary>Andocken (true) oder lösen (false).</summary>
        public event Action<bool>? DockRequested;
        public event Action? CloseRequested;

        /// <summary>
        /// window.close(). Die Seite ist dann beendet, die Ansicht vermittelt nur noch zwischen dem Hintergrund der Erweiterung
        /// und Echo (extension-compat.js): Er will vielleicht noch etwas öffnen.
        /// </summary>
        public event Action? PageClosed;
        public bool IsPageClosed { get; private set; }

        /// <summary>Der Hintergrund öffnet selbst ein Fenster. WebView2 gibt es an die zuletzt benutzte Ansicht, auch an eine unsichtbare.</summary>
        public event Action<CoreWebView2NewWindowRequestedEventArgs>? WindowRequestedByBackground;
        public event Action? Disposed;
        public event Action? ManageRequested;

        /// <summary>Die Erweiterung will eine andere Seite öffnen (Link, window.open) – sie gehört in einen Tab.</summary>
        public event Action<string>? OpenInTabRequested;

        /// <summary>Um so viel ist der Inhalt breiter bzw. höher als der Platz.</summary>
        public event Action<Size>? ContentOverflow;

        public bool IsDocked
        {
            get => _isDocked;
            set
            {
                _isDocked = value;
                btnDock.IsChecked = value;
                // Gebunden statt gesetzt: So folgt der Text auch einem Sprachwechsel
                btnDock.SetBinding(ToolTipProperty, new Binding(value ? "[ExtPopup_Undock]" : "[ExtPopup_Dock]") { Source = LocalizationService.Instance });
            }
        }

        public void Show(ExtensionTarget target)
        {
            Target = target;
            _origin = $"chrome-extension://{target.Id}/";
            txtTitle.Text = target.Name;
            imgIcon.Source = null;
            if (!string.IsNullOrEmpty(target.IconPath) && File.Exists(target.IconPath))
            {
                try { imgIcon.Source = ImageFiles.Load(target.IconPath); }
                catch (Exception ex) { Log.Warn("Symbol der Erweiterung konnte nicht geladen werden", ex); }
            }
            pathDefaultIcon.Visibility = imgIcon.Source == null ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// Klick auf die Erweiterung wie in Chrome: zuerst ein zur Laufzeit gesetztes Popup, sonst das aus dem Manifest, sonst
        /// ihre Seitenleiste; ohne alles bekommt sie das Klick-Ereignis (chrome.action.onClicked). Das Element muss dafür
        /// schon in einem angezeigten Fenster stecken.
        /// </summary>
        /// <param name="tabState">Echos Tabs aus Sicht der Erweiterung (MainWindow.ExtensionTabs.cs).</param>
        public async Task<ActionResult> LoadAsync(CoreWebView2Environment env, CoreWebView2ControllerOptions? controllerOptions, Func<Task<string>> tabState)
        {
            try
            {
                // Dasselbe Profil wie das Fenster (Inkognito: temporäres Profil mit Erweiterungen)
                await webView.EnsureCoreWebView2Async(env, controllerOptions);
                PageClosing.KeepWindowOpen(webView);
                var core = webView.CoreWebView2;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = true;
                core.Settings.AreDevToolsEnabled = true;
                core.Settings.AreHostObjectsAllowed = false;
                core.WebMessageReceived += OnWebMessage;
                KeepInsideExtension(core);
                await SetTabStateAsync(await tabState());

                // Eine Seite der Erweiterung laden, damit chrome.action verfügbar ist (manifest.json hat keine Nebenwirkungen)
                bool isReady = await NavigateAndWaitAsync(core, LoaderPage);
                string? popup = isReady ? await ExtensionActions.GetDynamicPopupAsync(core) : null;
                popup ??= Target.PopupPage;
                if (!string.IsNullOrWhiteSpace(popup))
                {
                    await ShowPageAsync(core, popup);
                    return ActionResult.PopupShown;
                }

                string? panel = isReady && Target.SidePanelPage != null ? await ExtensionActions.GetSidePanelAsync(core) ?? Target.SidePanelPage : Target.SidePanelPage;
                if (!string.IsNullOrWhiteSpace(panel))
                {
                    IsSidePanel = true;
                    await ShowPageAsync(core, panel);
                    return ActionResult.SidePanelShown;
                }

                return await ExtensionActions.DispatchActionClickAsync(core, Target.Id) ? ActionResult.ClickDispatched : ActionResult.NoAction;
            }
            catch (Exception ex)
            {
                if (!IsDisposed) Log.Warn("Erweiterung konnte nicht geöffnet werden", ex);
                return ActionResult.NoAction;
            }
        }

        private string LoaderPage => _origin + "manifest.json";

        private async Task ShowPageAsync(CoreWebView2 core, string page)
        {
            await NavigateAndWaitAsync(core, page.StartsWith(_origin, StringComparison.OrdinalIgnoreCase) ? page : _origin + page.TrimStart('/'));
            await FitToContentAsync();
            _ = KeepFittingAsync();
        }

        /// <summary>
        /// Kompatibilitätsschicht samt Stand der Tabs vor jede Seite der Erweiterung setzen und der offenen Seite den neuen
        /// Stand melden (InternalPages/extension-compat.js).
        /// </summary>
        public async Task SetTabStateAsync(string state)
        {
            if (IsDisposed || webView.CoreWebView2 is not { } core) return;
            try
            {
                string set = $"if (location.protocol === 'chrome-extension:') self.__echoTabs = {state};";
                string? previous = _tabScriptId;
                _tabScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(set + "\n" + ExtensionCompat.CompatScript);
                if (previous != null)
                {
                    core.RemoveScriptToExecuteOnDocumentCreated(previous);
                    await core.ExecuteScriptAsync(set + " self.__echoTabsChanged && self.__echoTabsChanged();");
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed) Log.Warn("Stand der Tabs konnte der Erweiterung nicht gemeldet werden", ex);
            }
        }

        /// <summary>Liefert ein Bild des Tabs mit dieser Nummer als data:-Adresse, oder null, wenn die Erweiterung das nicht darf.</summary>
        public Func<CoreWebView2CapturePreviewImageFormat, int?, Task<string?>>? CaptureTab { get; set; }

        /// <summary>
        /// Öffnet einen Tab für chrome.tabs.create(): Adresse (null = Startseite), ob er nach vorne kommt und in welchem Fenster
        /// (null = dieses). Liefert die Nummer, unter der Erweiterungen den Tab finden (<see cref="ExtensionPopupWindow"/>
        /// bleibt so lange bestehen).
        /// </summary>
        public Func<string?, bool, int?, Task<int?>>? CreateTab { get; set; }

        /// <summary>
        /// Nachrichten der Kompatibilitätsschicht (extension-compat.js), die einzigen, die eine Erweiterung an Echo schicken
        /// kann: »Öffne einen Tab« und »Mach ein Bild der Seite«. Ob sie das Bild haben darf, prüft das Hauptfenster.
        /// </summary>
        private async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                if (!e.Source.StartsWith(_origin, StringComparison.OrdinalIgnoreCase) || e.WebMessageAsJson.Length > 64 * 1024) return;
                using var message = JsonDocument.Parse(e.WebMessageAsJson);
                var root = message.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var id) || !id.TryGetInt32(out int number)) return;

                object? answer;
                switch (Text(root, "type"))
                {
                    case "create" when CreateTab != null:
                        string? url = Text(root, "url");
                        bool isActive = !root.TryGetProperty("active", out var active) || active.ValueKind != JsonValueKind.False;
                        int? window = Number(root, "window");
                        // Erst das WebView2-Ereignis verlassen, bevor ein neuer Tab entsteht
                        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Normal);
                        answer = url == null || MayOpen(url) ? await CreateTab(url, isActive, window) : false;
                        break;
                    case "capture" when CaptureTab != null:
                        var format = Text(root, "format") == "png" ? CoreWebView2CapturePreviewImageFormat.Png : CoreWebView2CapturePreviewImageFormat.Jpeg;
                        answer = await CaptureTab(format, Number(root, "tab"));
                        break;
                    default:
                        return;
                }
                if (IsDisposed || webView.CoreWebView2 is not { } core) return;
                await core.ExecuteScriptAsync($"self.__echoAnswer && self.__echoAnswer({number}, {JsonSerializer.Serialize(answer)});");
            }
            catch (Exception ex)
            {
                if (!IsDisposed) Log.Warn("Nachricht der Erweiterung konnte nicht verarbeitet werden", ex);
            }

            static string? Text(JsonElement root, string name) =>
                root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

            static int? Number(JsonElement root, string name) =>
                root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;
        }

        private bool MayOpen(string url) => NavigationPolicy.IsWebUrl(url) || url.StartsWith(_origin, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Hier gibt es keine Adressleiste: Zu sehen sind nur Seiten der Erweiterung selbst. Alles andere öffnet das
        /// Hauptfenster in einem Tab.
        /// </summary>
        private void KeepInsideExtension(CoreWebView2 core)
        {
            core.NavigationStarting += (s, e) =>
            {
                if (e.Uri.StartsWith(_origin, StringComparison.OrdinalIgnoreCase) || e.Uri == "about:blank") return;
                e.Cancel = true;
                RequestTab(e.Uri);
            };
            core.NewWindowRequested += (s, e) =>
            {
                e.Handled = true;
                if (IsPageClosed || core.Source == LoaderPage) WindowRequestedByBackground?.Invoke(e); // hier läuft kein Skript mehr
                else RequestTab(e.Uri);
            };
            core.WindowCloseRequested += (s, e) =>
            {
                if (IsPageClosed) return;
                IsPageClosed = true;
                Dispatcher.BeginInvoke(() =>
                {
                    if (IsDisposed) return;
                    // In Chrome endet die Seite hier. Liefe sie weiter, öffnete ein vergessener Zeitgeber immer neue Tabs
                    core.Navigate(LoaderPage);
                    PageClosed?.Invoke();
                });
            };
            core.ProcessFailed += (s, e) =>
            {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.BrowserProcessExited)
                {
                    Dispatcher.BeginInvoke(() => CloseRequested?.Invoke());
                }
            };
        }

        private void RequestTab(string url)
        {
            if (!MayOpen(url)) return;
            // Erst nach dem Ereignis: Das Popup schließt sich dabei
            Dispatcher.BeginInvoke(() => OpenInTabRequested?.Invoke(url));
        }

        private static async Task<bool> NavigateAndWaitAsync(CoreWebView2 core, string url)
        {
            var done = new TaskCompletionSource<bool>();
            void OnCompleted(object? s, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult(e.IsSuccess);
            core.NavigationCompleted += OnCompleted;
            try
            {
                core.Navigate(url);
                return await Task.WhenAny(done.Task, Task.Delay(5000)) == done.Task && done.Task.Result;
            }
            finally
            {
                core.NavigationCompleted -= OnCompleted;
            }
        }

        #region Größe des Inhalts

        // Bis der Inhalt ganz hineinpasst (ohne Scrollbalken): Breite = natürliche Breite (max-content), auch bei Popups ohne
        // feste Breite; Höhe erst danach, weil sich der Umbruch mit der Breite ändert. Verglichen wird mit dem tatsächlichen
        // Sichtbereich der Seite (innerWidth/innerHeight).
        private const string MeasureScript =
            "(() => { const d = document.documentElement, b = document.body, old = d.style.width; d.style.width = 'max-content'; " +
            "const natural = Math.max(d.scrollWidth, b ? b.scrollWidth : 0); d.style.width = old; " +
            "return [Math.ceil(Math.max(natural, d.scrollWidth)), Math.ceil(Math.max(d.scrollHeight, b ? b.scrollHeight : 0)), " +
            "innerWidth, innerHeight, innerWidth - d.clientWidth, innerHeight - d.clientHeight]; })()";

        /// <summary>Dem Fenster melden, wie viel Platz dem Inhalt fehlt (nur wachsen, damit nichts springt).</summary>
        public async Task FitToContentAsync()
        {
            try
            {
                for (int round = 0; round < 4; round++)
                {
                    if (IsDisposed || webView.CoreWebView2 is not { } core) return;
                    if (JsonSerializer.Deserialize<double[]>(await core.ExecuteScriptAsync(MeasureScript)) is not { Length: 6 } m) return;
                    // scrollWidth/-Height runden ab: Ragt der Inhalt nur um Bruchteile eines Pixels hinaus, zeigt die Seite
                    // trotzdem Scrollbalken (m[4]/m[5] > 0) – dann ein paar Pixel zugeben
                    double missingWidth = Math.Max(m[0] - m[2], m[5] > 0 ? 2 : 0);
                    double missingHeight = Math.Max(m[1] - m[3], m[4] > 0 ? 2 : 0);
                    if (missingWidth <= 0 && missingHeight <= 0) return;

                    ContentOverflow?.Invoke(new Size(Math.Max(0, missingWidth), Math.Max(0, missingHeight)));
                    await Task.Delay(60); // neu umbrechen lassen, dann erneut messen
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed) Log.Warn("Größe des Erweiterungs-Popups konnte nicht ermittelt werden", ex);
            }
        }

        /// <summary>Viele Popups bauen ihren Inhalt erst nach dem Laden auf – kurz danach noch einmal anpassen.</summary>
        private async Task KeepFittingAsync()
        {
            foreach (int delay in new[] { 300, 700, 1500 })
            {
                await Task.Delay(delay);
                if (IsDisposed) return;
                await FitToContentAsync();
            }
        }

        #endregion

        // Nicht Click: Screenreader schalten um, ohne zu klicken
        private void BtnDock_Changed(object sender, RoutedEventArgs e)
        {
            if (btnDock.IsChecked != _isDocked) DockRequested?.Invoke(!_isDocked);
        }

        /// <summary>Eigene Optionen der Erweiterung und das, was Echo für sie regelt, an einer Stelle.</summary>
        private void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(Target.OptionsPage))
            {
                ManageRequested?.Invoke();
                return;
            }
            var options = new MenuItem { Header = Tr.Get("Ext_MenuOptions") };
            options.Click += (_, _) => OpenInTabRequested?.Invoke(_origin + Target.OptionsPage);
            var manage = new MenuItem { Header = Tr.Get("Ext_MenuManage") };
            manage.Click += (_, _) => ManageRequested?.Invoke();
            new ContextMenu { PlacementTarget = btnSettings, Placement = PlacementMode.Bottom, Items = { options, manage } }.IsOpen = true;
        }

        private void BtnReload_Click(object sender, RoutedEventArgs e) => Reload();

        public void Reload()
        {
            try { webView.CoreWebView2?.Reload(); }
            catch (Exception ex) { Log.Warn("Erweiterung konnte nicht neu geladen werden", ex); }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

        public void Dispose()
        {
            if (IsDisposed) return;
            IsDisposed = true;
            webView.Dispose(); // sonst läuft der Renderer weiter
            Disposed?.Invoke();
        }
    }
}
