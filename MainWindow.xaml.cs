using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using EchoBrowser.Models;
using EchoBrowser.Services;
using EchoBrowser.Views;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace EchoBrowser
{
    public partial class MainWindow : Window
    {
        // Gemeinsame Daten aller Fenster
        private readonly BookmarkService _bookmarkService = BookmarkService.Instance;
        private readonly HistoryService _historyService = HistoryService.Instance;
        private CoreWebView2Environment? _webViewEnvironment;
        private BrowserTab? _activeTab;
        private bool _isBookmarksBarVisible = true;
        private bool _isSyncingSearchEngine;
        private bool _shieldBadgeUpdatePending;
        private ExtensionPopupWindow? _activeExtensionPopup;
        /// <summary>Inkognito-Fenster mit Erweiterungen (temporäres Profil statt InPrivate) – beim Öffnen des Fensters festgelegt.</summary>
        private bool _incognitoWithExtensions;
        /// <summary>Angeheftete Erweiterungen werden gezeigt, sobald das Profil des ersten Tabs bereit ist.</summary>
        private bool _pinnedExtensionsShown;
        /// <summary>Zähler gegen doppelte Knöpfe, wenn die Leiste mehrmals kurz hintereinander neu aufgebaut wird.</summary>
        private int _pinnedToolbarVersion;
        private string? _lastClosedExtensionPopupId;
        private DateTime _lastClosedExtensionPopupAt;

        // Drag & Drop State for Bookmarks (Tabs: MainWindow.TabDrag.cs)
        private Point _bmDragStartPoint;
        private Bookmark? _draggedBookmark;
        private Bookmark? _activeGroupForPopup;

        // Add Favorite State

        public ObservableCollection<BrowserTab> Tabs { get; } = new();
        public ObservableCollection<Bookmark> Bookmarks => _bookmarkService.Bookmarks;

        public BrowserTab? ActiveTab
        {
            get => _activeTab;
            set
            {
                if (_activeTab != value)
                {
                    var previous = _activeTab;
                    _activeTab = value;
                    OnActiveTabChanged(previous);
                }
            }
        }

        private readonly bool _isIncognito;

        public bool IsIncognito => _isIncognito;

        /// <summary>Nur das erste Fenster der App führt das Startverhalten aus (Startseite, Sitzung, eigene URL).</summary>
        public bool IsInitialWindow { get; init; }

        /// <summary>Adressen, die zusätzlich als Tabs geöffnet werden (Kommandozeile, Link aus einer anderen App).</summary>
        public IReadOnlyList<string> StartupUrls { get; init; } = Array.Empty<string>();

        /// <summary>Beim Wiederherstellen einer Sitzung mit mehreren Fenstern: die Tabs dieses Fensters.</summary>
        public SessionWindow? WindowToRestore { get; init; }

        /// <summary>Das zuletzt aktive Fenster – Ziel für Adressen, die von außen kommen.</summary>
        public static MainWindow? LastActive { get; private set; }

        public MainWindow() : this(false)
        {
        }

        public MainWindow(bool isIncognito)
        {
            _isIncognito = isIncognito;
            _incognitoWithExtensions = isIncognito && AppSettingsService.Instance.Settings.AllowExtensionsInIncognito;
            // Sprache vor InitializeComponent setzen, damit die XAML-Texte direkt richtig erscheinen
            LocalizationService.Instance.SetLanguage(AppSettingsService.Instance.Settings.Language);

            // WebView2 so früh wie möglich starten: läuft parallel zu Layout und erstem Zeichnen des Fensters
            // (vorher erst in Window_Loaded). Send-Priorität = sobald der Dispatcher läuft, vor dem Layout.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, () =>
                // Fehler (z.B. fehlende WebView2 Runtime) meldet Window_Loaded beim zweiten Versuch mit Dialog
                BrowserEnvironment.GetAsync().ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted));

            InitializeComponent();
            InitializeToolbarContextMenus();
            InitializeHistoryPanel();
            InitializeDownloadsPanel();
            themePanel.SelectionMade += () => popupTheme.IsOpen = false;
            InitializeAddFavoritePanel();
            InitializeBookmarkFormPanels();
            InitializeShieldPanel();
            InitializeExtensionsPanel();
            InitializeFindBar();
            InitializeOmnibox();
            InitializePermissions();
            InitializePageNotice();
            InitializeCommandPalette();
            InitializeTabSleep();
            InitializeTabGroups();
            InitializeVerticalTabs();
            InitializeWindowChrome();
            InitializeThemeSync();
            InitializeFlyouts();

            // Flyouts der rechten Symbolleiste rechtsbündig unter ihrem Knopf (wie Chrome), statt über den Fensterrand zu ragen
            foreach (var popup in new[] { popupExtensions, popupDownloads, popupMenu, popupTheme, popupHistory, popupPerformance })
            {
                AlignPopupRightEdge(popup);
            }
            popupToast.CustomPopupPlacementCallback = (popupSize, targetSize, offset) => new[]
            {
                new System.Windows.Controls.Primitives.CustomPopupPlacement(
                    new Point((targetSize.Width - popupSize.Width) / 2, 18),
                    System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal)
            };
            DataContext = this;
            StateChanged += MainWindow_StateChanged;
            PreviewKeyDown += MainWindow_PreviewKeyDown;
            PreviewMouseUp += MainWindow_PreviewMouseUp;
            InitializeNetworkRecovery();
            Closing += MainWindow_Closing;
            BrowsingDataService.HistoryCleared += _closedTabs.Clear;
            Activated += (s, e) =>
            {
                LastActive = this;
                // Erst danach: Gerade schließt sich vielleicht der Dialog, der das Fenster noch sperrt
                if (NativeScreen.IsBlocked(this)) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, ReturnFocusToDialog);
            };
            RegisterWebMessageHandlers();
            LocalizationService.Instance.LanguageChanged += ApplyLocalizationToUi;

            if (!_isIncognito)
            {
                SessionService.Instance.Resume();
                Tabs.CollectionChanged += (s, e) => ScheduleSessionSave();
            }

            if (_isIncognito)
            {
                Title = Tr.Get("Window_TitleIncognito");
                badgeIncognito.Visibility = Visibility.Visible;
            }

            // Restore saved settings
            RestoreSavedSettings();
            AttachSettingsSync();
        }

        private void RestoreSavedSettings()
        {
            var settings = AppSettingsService.Instance.Settings;

            ApplyBookmarksBarVisibility();
            ApplySidebarVisibility();

            // Restore Toolbar button visibilities
            ApplyToolbarButtonVisibilities();

            // Restore Search Engine selector
            SyncSearchEngineComboBox();
        }

        private void SyncSearchEngineComboBox()
        {
            _isSyncingSearchEngine = true;
            try
            {
                string engine = AppSettingsService.Instance.Settings.SearchEngine ?? "duckduckgo";
                foreach (ComboBoxItem item in cmbSearchEngine.Items)
                {
                    if (item.Tag is string tag && tag.Equals(engine, StringComparison.OrdinalIgnoreCase))
                    {
                        cmbSearchEngine.SelectedItem = item;
                        break;
                    }
                }
            }
            finally
            {
                _isSyncingSearchEngine = false;
            }
        }

        private void CmbSearchEngine_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingSearchEngine) return;

            if (cmbSearchEngine.SelectedItem is ComboBoxItem item && item.Tag is string engineKey)
            {
                AppSettingsService.Instance.SetSearchEngine(engineKey);

                // If active tab is on the startpage, reload it to reflect the new default engine
                if (ActiveTab?.Url == StartPageService.StartPageUrl)
                {
                    ActiveTab.WebView?.CoreWebView2?.Reload();
                }
            }
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (!await InitializeBrowserEnvironmentAsync())
            {
                Close();
                return;
            }

            // Beim ersten Start vor dem ersten Tab: Suchmaschine, Schutz und Startverhalten gelten so schon für ihn
            if (NeedsSetup && !ShowSetup()) return;

            ApplyLocalizationToUi();

            // Startseite, Sitzung oder übergebene Adressen öffnen -> MainWindow.Session.cs
            OpenInitialTabs();

            // Velopack Update-Infrastruktur initialisieren & Hintergrund-Timer starten
            UpdateService.Instance.StatusChanged += OnUpdateStatusChanged;
            // Lesezeichen können in einem anderen Fenster oder über die Seitenleiste geändert werden – Stern aktuell halten
            _bookmarkService.Changed += CheckBookmarkStatus;
            UpdateService.Instance.StartAutoCheckTimer();
            UpdateUiForUpdateStatus(UpdateService.Instance.Status, UpdateService.Instance.StatusMessage, UpdateService.Instance.DownloadProgress, UpdateService.Instance.AvailableVersion);
            if (IsInitialWindow) _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, ReportUnreadableFiles);
        }

        /// <summary>
        /// Lesezeichen, Verlauf oder Einstellungen waren gesperrt oder nicht lesbar: Echo startet dann ohne sie und
        /// überschreibt sie nicht. Das muss der Nutzer wissen, sonst wirken die Daten wie gelöscht.
        /// </summary>
        private void ReportUnreadableFiles()
        {
            var files = DataFile.BlockedFiles;
            if (files.Count > 0)
            {
                ThemedDialogWindow.ShowMessage(this, Tr.Get("Data_UnreadableTitle"), Tr.Format("Data_UnreadableMessage", string.Join(", ", files)));
            }

            var damaged = DataFile.DamagedFiles;
            if (damaged.Count == 0) return;
            var lines = new[] { (Key: "Data_DamagedRestored", WasRestored: true), (Key: "Data_DamagedLost", WasRestored: false) }
                .Select(group => (group.Key, Names: string.Join(", ", damaged.Where(f => f.WasRestored == group.WasRestored).Select(f => f.Name).Distinct())))
                .Where(group => group.Names != "")
                .Select(group => Tr.Format(group.Key, group.Names))
                .Append(Tr.Format("Data_DamagedKept", Path.GetDirectoryName(damaged[0].Path)));
            ThemedDialogWindow.ShowMessage(this, Tr.Get("Data_DamagedTitle"), string.Join("\n\n", lines));
        }

        /// <summary>
        /// Aktualisiert Texte, die per Code gesetzt werden. XAML-Texte ({loc:Loc ...}) aktualisieren sich selbst.
        /// Wird beim Start und bei jedem Sprachwechsel aufgerufen.
        /// </summary>
        private void ApplyLocalizationToUi()
        {
            try
            {
                if (_isIncognito)
                {
                    Title = Tr.Get("Window_TitleIncognito");
                }

                UpdateNavigationControls();
                CheckBookmarkStatus();
                UpdateShieldUi();
                var update = UpdateService.Instance;
                UpdateUiForUpdateStatus(update.Status, update.StatusMessage, update.DownloadProgress, update.AvailableVersion);
                MainWindow_StateChanged(this, EventArgs.Empty); // Name des Maximieren-Knopfs
                if (ActiveTab != null)
                {
                    UpdateSecurityChip(ActiveTab);   // Tooltip wird im Code gesetzt
                }

                // Interne Seiten neu aufbauen, damit sie in der neuen Sprache erscheinen
                foreach (var tab in Tabs.ToList())
                {
                    RefreshInternalPage(tab);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Failed to apply localization", ex);
            }
        }

        /// <summary>
        /// Holt die gemeinsame WebView2-Umgebung (alle Fenster, auch Inkognito über ein InPrivate-Profil).
        /// Gibt false zurück, wenn der Browser nicht starten kann – das Fenster schließt sich dann.
        /// </summary>
        private async Task<bool> InitializeBrowserEnvironmentAsync()
        {
            try
            {
                _webViewEnvironment = await BrowserEnvironment.GetAsync();
                _ = AdBlockerService.Instance.InitializeAsync();
                borderSplash.Visibility = Visibility.Collapsed;
                return true;
            }
            catch (WebView2RuntimeNotFoundException ex)
            {
                Log.Error("WebView2 Runtime nicht gefunden", ex);
                bool download = ThemedDialogWindow.ShowConfirm(
                    this,
                    Tr.Get("Error_WebViewInitTitle"),
                    Tr.Get("Error_WebViewMissing"),
                    Tr.Get("Error_WebViewDownload"),
                    Tr.Get("Common_Close"));
                if (download)
                {
                    Process.Start(new ProcessStartInfo { FileName = WebView2RuntimeDownloadUrl, UseShellExecute = true });
                }
                return false;
            }
            catch (Exception ex)
            {
                Log.Error("WebView2-Umgebung konnte nicht erzeugt werden", ex);
                ThemedDialogWindow.ShowMessage(
                    this,
                    Tr.Get("Error_WebViewInitTitle"),
                    Tr.Format("Error_WebViewInit", ex.Message),
                    MessageBoxImage.Error);
                return false;
            }
        }

        private const string WebView2RuntimeDownloadUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

        /// <summary>Fenster nach vorne holen, auch wenn es minimiert ist.</summary>
        public void BringToFront()
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            Activate();
            Topmost = true;  // Windows verweigert sonst manchmal das Fokussieren aus dem Hintergrund
            Topmost = false;
            Focus();
        }

        /// <summary>
        /// Ein Dialog sperrt die Fenster dahinter nur für die Maus. Wird eines trotzdem aktiv, weil ein Link aus einer anderen
        /// App es nach vorne holt oder weil es minimiert war, bediente die Tastatur unbemerkt das gesperrte Fenster.
        /// </summary>
        private void ReturnFocusToDialog()
        {
            if (!IsActive || !NativeScreen.IsBlocked(this)) return;

            // WPF sperrt für einen Dialog alle anderen Fenster: Das freie ist er
            var dialog = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => w is not MainWindow && w.IsVisible && !NativeScreen.IsBlocked(w));
            if (dialog != null) NativeScreen.ActivateOwnWindow(dialog);
        }

        #region TitleBar Window Movement & System Buttons

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // If user clicked inside a Tab, Button, ComboBox, or ScrollBar, do NOT move the window!
            if (e.OriginalSource is DependencyObject dep)
            {
                if (FindVisualParent<Button>(dep) != null) return;
                if (FindVisualParent<ComboBox>(dep) != null) return;
                if (FindVisualParent<ScrollBar>(dep) != null) return;
                if (FindVisualParent<Views.Controls.TabStripItem>(dep) != null) return;
            }

            if (e.ClickCount == 2)
            {
                BtnMaximize_Click(sender, e);
            }
            else if (e.LeftButton == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void MainWindow_StateChanged(object? sender, EventArgs e)
        {
            UpdateMaximizedMargin();
            bool maximized = WindowState == WindowState.Maximized;
            pathMaximizeIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, maximized ? "IconRestore" : "IconMaximize");
            SetToolTipAndName(btnMaximize, Tr.Get(maximized ? "Window_Restore" : "Window_Maximize"));
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void BtnMaximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = (WindowState == WindowState.Maximized)
                ? WindowState.Normal
                : WindowState.Maximized;
        }

        private void BtnCloseWindow_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        #endregion

#region Toolbar Buttons, Menus & Flyouts

private void BtnMenu_Click(object sender, RoutedEventArgs e)
        {
            if (ClosedByThisClick(popupMenu)) return;
            UpdateZoomIndicator();
            popupMenu.IsOpen = true;
        }

        private void MenuNewTab_Click(object sender, RoutedEventArgs e)
        {
            popupMenu.IsOpen = false;
            AddNewTab(StartPageService.StartPageUrl);
        }

        private void MenuNewWindow_Click(object sender, RoutedEventArgs e)
        {
            popupMenu.IsOpen = false;
            var win = new MainWindow();
            win.Show();
        }

        private void MenuNewIncognitoWindow_Click(object sender, RoutedEventArgs e)
        {
            popupMenu.IsOpen = false;
            OpenNewIncognitoWindow();
        }

        private void OpenNewIncognitoWindow()
        {
            var win = new MainWindow(isIncognito: true);
            win.Show();
        }

        // Haken im Menü: nicht Click, denn Screenreader schalten um, ohne zu klicken. Beim bloßen Anzeigen des Stands
        // (MainWindow.SettingsSync.cs) stimmt er schon überein
        private void MenuChkBookmarksBar_Changed(object sender, RoutedEventArgs e)
        {
            if (menuChkBookmarksBar.IsChecked != _isBookmarksBarVisible) MenuToggleBookmarksBar_Click(sender, e);
        }

        private void MenuChkSidebar_Changed(object sender, RoutedEventArgs e)
        {
            if (menuChkSidebar.IsChecked != AppSettingsService.Instance.Settings.IsSidebarVisible) MenuToggleSidebar_Click(sender, e);
        }

        private void MenuToggleBookmarksBar_Click(object sender, RoutedEventArgs e)
        {
            // Gilt für alle Fenster (MainWindow.SettingsSync.cs)
            AppSettingsService.Instance.Settings.IsBookmarksBarVisible = !_isBookmarksBarVisible;
            AppSettingsService.Instance.Changed(nameof(AppSettings.IsBookmarksBarVisible));

            popupMenu.IsOpen = false;
        }

        private void MenuOpenThemePicker_Click(object sender, RoutedEventArgs e)
        {
            popupMenu.IsOpen = false;
            popupTheme.IsOpen = true;
        }

        private void MenuDownloads_Click(object sender, RoutedEventArgs e)
        {
            popupMenu.IsOpen = false;
            BtnDownloads_Click(sender, e);
        }

        private void MenuToggleSidebar_Click(object sender, RoutedEventArgs e)
        {
            popupMenu.IsOpen = false;
            BtnToggleSidebar_Click(sender, e);
        }

        private void MenuDevTools_Click(object sender, RoutedEventArgs e)
        {
            popupMenu.IsOpen = false;
            ActiveTab?.WebView?.CoreWebView2?.OpenDevToolsWindow();
        }

        private void MenuSettings_Click(object sender, RoutedEventArgs e)
        {
            popupMenu.IsOpen = false;
            OpenSettingsTab();
        }

        private async void MenuUpdate_Click(object sender, RoutedEventArgs e)
        {
            popupMenu.IsOpen = false;

            if (UpdateService.Instance.IsUpdateReadyToRestart)
            {
                bool confirmed = ThemedDialogWindow.ShowConfirm(
                    this,
                    Tr.Get("Update_PromptHeadline"),
                    Tr.Format("Update_PromptMessage", UpdateService.Instance.AvailableVersion ?? ""),
                    Tr.Get("Update_RestartNow"),
                    Tr.Get("Update_Later")
                );

                if (confirmed)
                {
                    await RestartForUpdateAsync();
                }
                return;
            }

            if (UpdateService.Instance.Status == UpdateStatus.Downloading)
            {
                ThemedDialogWindow.ShowMessage(
                    this,
                    Tr.Get("Update_Title"),
                    Tr.Format("Update_DownloadingPercent", UpdateService.Instance.AvailableVersion ?? "", UpdateService.Instance.DownloadProgress),
                    MessageBoxImage.Information
                );
                return;
            }

            if (UpdateService.Instance.Status == UpdateStatus.Checking)
            {
                ThemedDialogWindow.ShowMessage(
                    this,
                    Tr.Get("Update_Title"),
                    Tr.Get("Update_Checking"),
                    MessageBoxImage.Information
                );
                return;
            }

            // Manuelle Prüfung anstoßen
            var result = await UpdateService.Instance.CheckForUpdatesAsync(isManualCheck: true);

            if (result.Status == UpdateStatus.ReadyToRestart)
            {
                bool confirmed = ThemedDialogWindow.ShowConfirm(
                    this,
                    Tr.Get("Update_PromptHeadline"),
                    Tr.Format("Update_PromptMessage", result.AvailableVersion ?? ""),
                    Tr.Get("Update_RestartNow"),
                    Tr.Get("Update_Later")
                );

                if (confirmed)
                {
                    await RestartForUpdateAsync();
                }
            }
            else if (result.Status == UpdateStatus.UpToDate)
            {
                ThemedDialogWindow.ShowMessage(this, Tr.Get("Update_Title"), result.Message, MessageBoxImage.Information);
            }
            else if (result.Status == UpdateStatus.NotInstalled)
            {
                ThemedDialogWindow.ShowMessage(this, Tr.Get("Update_Title"), result.Message, MessageBoxImage.Information);
            }
            else if (result.Status == UpdateStatus.Error)
            {
                ThemedDialogWindow.ShowMessage(this, Tr.Get("Update_Title"), result.Message, MessageBoxImage.Warning);
            }
        }

        private void OnUpdateStatusChanged(object? sender, UpdateStatusEventArgs e)
        {
            Dispatcher.InvokeAsync(() =>
            {
                UpdateUiForUpdateStatus(e.Status, e.Message, e.Progress, e.AvailableVersion);

                // Geöffnete Einstellungsseiten in Tabs synchronisieren
                string statusJson = JsonSerializer.Serialize(new
                {
                    status = e.Status.ToString(),
                    message = e.Message,
                    progress = e.Progress,
                    version = e.AvailableVersion
                });

                foreach (var tab in Tabs)
                {
                    // Nach der wirklich geladenen Seite gehen – tab.Url kann schon das Ziel einer Navigation sein
                    if (InternalPages.Is(tab.WebView?.CoreWebView2?.Source, InternalPages.Settings))
                    {
                        tab.WebView?.CoreWebView2?.ExecuteScriptAsync($"window.onUpdateStatusChanged && window.onUpdateStatusChanged({statusJson});");
                    }
                }
            });
        }

        private void UpdateUiForUpdateStatus(UpdateStatus status, string message, int progress, string? version)
        {
            switch (status)
            {
                case UpdateStatus.ReadyToRestart:
                    menuUpdateBadge.Visibility = Visibility.Visible;
                    menuFlyoutUpdateBadge.Visibility = Visibility.Visible;
                    menuItemUpdate.Header = Tr.Get("Menu_UpdateReadyRestart");
                    pathMenuUpdateIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "ShieldActiveBrush");
                    break;

                case UpdateStatus.Downloading:
                    menuUpdateBadge.Visibility = Visibility.Collapsed;
                    menuFlyoutUpdateBadge.Visibility = Visibility.Visible;
                    menuItemUpdate.Header = Tr.Format("Menu_DownloadingUpdate", progress);
                    pathMenuUpdateIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentSilverBrush");
                    break;

                case UpdateStatus.Checking:
                    menuUpdateBadge.Visibility = Visibility.Collapsed;
                    menuFlyoutUpdateBadge.Visibility = Visibility.Collapsed;
                    menuItemUpdate.Header = Tr.Get("Menu_CheckingForUpdates");
                    pathMenuUpdateIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentSilverBrush");
                    break;

                default:
                    menuUpdateBadge.Visibility = Visibility.Collapsed;
                    menuFlyoutUpdateBadge.Visibility = Visibility.Collapsed;
                    menuItemUpdate.Header = Tr.Get("Menu_CheckForUpdates");
                    pathMenuUpdateIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentSilverBrush");
                    break;
            }
        }

#endregion

#region Visual Helpers

        private static void AlignPopupRightEdge(Popup popup)
        {
            popup.Placement = PlacementMode.Custom;
            popup.CustomPopupPlacementCallback = (popupSize, targetSize, offset) => new[]
            {
                new CustomPopupPlacement(new Point(targetSize.Width - popupSize.Width + 4, targetSize.Height), PopupPrimaryAxis.Horizontal)
            };
        }

        private static T? FindVisualParent<T>(DependencyObject? child, Func<T, bool>? predicate = null) where T : DependencyObject
        {
            while (child != null)
            {
                if (child is T parent && (predicate == null || predicate(parent)))
                {
                    return parent;
                }
                child = VisualTreeHelper.GetParent(child);
            }
            return null;
        }

        private static T? FindVisualChild<T>(DependencyObject? parent, Func<T, bool>? predicate = null) where T : DependencyObject
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typed && (predicate == null || predicate(typed)))
                {
                    return typed;
                }
                var desc = FindVisualChild<T>(child, predicate);
                if (desc != null) return desc;
            }
            return null;
        }

        #endregion

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            LocalizationService.Instance.LanguageChanged -= ApplyLocalizationToUi;
            UpdateService.Instance.StatusChanged -= OnUpdateStatusChanged;
            _bookmarkService.Changed -= CheckBookmarkStatus;
            BrowsingDataService.HistoryCleared -= _closedTabs.Clear;

            // Ausstehende (verzögerte) Verlaufsänderungen sofort schreiben
            if (!_isIncognito)
            {
                _historyService.SaveHistory();
            }

            // Ein laufendes Ziehen und ein nie übernommener Tab hinterlassen nichts
            if (_tabDrag != null) EndTabDrag(cancel: true);
            DisposeUnadoptedTab();

            // Downloads dieses Fensters enden mit seinen WebViews (der Nutzer hat »Trotzdem schließen« gewählt).
            // Auch nur für Downloads aufbewahrte Tabs freigeben – sonst bleiben ihre WebViews bis zum App-Ende.
            var ownTabs = new HashSet<BrowserTab>(Tabs.Concat(_tabsKeptForDownloads));
            AbandonDownloadsOf(ownTabs.Contains);

            // Inkognito-Daten liegen im InPrivate-Profil und verschwinden mit der letzten Inkognito-WebView
            foreach (var tab in ownTabs)
            {
                tab.Dispose();
            }
            Tabs.Clear();
            _tabsKeptForDownloads.Clear();

            // Mit dem Profil enden auch dessen Zertifikats-Ausnahmen (»Trotzdem fortfahren«)
            if (_isIncognito && !Application.Current.Windows.OfType<MainWindow>().Any(w => w != this && w.IsIncognito))
            {
                CertificateErrorTracker.ForProfile(incognito: true).Clear();
                SiteExceptions.ForProfile(incognito: true).ClearTemporary();

                // Privatsphäre: Inkognito-Downloads nicht weiter in der Liste normaler Fenster zeigen
                foreach (var download in DownloadService.Instance.Items.Where(d => d.IsIncognito && !d.IsInProgress).ToList())
                {
                    DownloadService.Instance.Items.Remove(download);
                }
            }

            if (LastActive == this)
            {
                LastActive = null;
            }
        }
    }
}