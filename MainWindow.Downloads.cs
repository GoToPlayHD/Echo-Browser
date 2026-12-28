using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using EchoBrowser.Models;
using EchoBrowser.Services;
using EchoBrowser.Views;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser
{
    /// <summary>Downloads-Flyout, Fortschrittsring am Download-Knopf und der eigene Download-Ablauf.</summary>
    public partial class MainWindow
    {
        /// <summary>Umfang des Fortschrittsrings in Einheiten der Strichstärke (π · (22 − 2) / 2).</summary>
        private const double ProgressRingLength = 31.4;

        private bool _isDownloadRingSpinning;

        private void BtnDownloads_Click(object sender, RoutedEventArgs e)
        {
            if (ClosedByThisClick(popupDownloads)) return;
            downloadsPanel.Refresh();
            popupDownloads.IsOpen = true;
        }

        private void InitializeDownloadsPanel()
        {
            downloadsPanel.IsIncognito = _isIncognito;
            downloadsPanel.InstallExtensionRequested += crxPath =>
            {
                var profile = ActiveTab?.WebView?.CoreWebView2?.Profile;
                if (profile != null)
                {
                    _ = InstallCrxWithPromptAsync(profile, crxPath);
                }
            };
            downloadsPanel.RetryRequested += url =>
            {
                popupDownloads.IsOpen = false;
                if (NavigationPolicy.MayOpenFromWebContent(url)) AddNewTab(url, activateTab: false);
            };

            DownloadService.Instance.ProgressChanged += UpdateDownloadProgressRing;
            Closed += (s, e) => DownloadService.Instance.ProgressChanged -= UpdateDownloadProgressRing;
            UpdateDownloadProgressRing();
        }

        /// <summary>Ring um den Download-Knopf: Fortschritt aller laufenden Downloads (drehend bei unbekannter Größe).</summary>
        private void UpdateDownloadProgressRing()
        {
            double? progress = DownloadService.Instance.OverallProgress(_isIncognito);
            var rotation = (RotateTransform)ellipseDownloadProgress.RenderTransform;

            if (progress == null)
            {
                gridDownloadRing.Visibility = Visibility.Collapsed;
                rotation.BeginAnimation(RotateTransform.AngleProperty, null);
                _isDownloadRingSpinning = false;
                return;
            }

            gridDownloadRing.Visibility = Visibility.Visible;
            if (progress < 0)
            {
                ellipseDownloadProgress.StrokeDashArray = new DoubleCollection { ProgressRingLength * 0.25, 100 };
                if (!_isDownloadRingSpinning)
                {
                    rotation.BeginAnimation(RotateTransform.AngleProperty,
                        new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever });
                    _isDownloadRingSpinning = true;
                }
            }
            else
            {
                if (_isDownloadRingSpinning)
                {
                    rotation.BeginAnimation(RotateTransform.AngleProperty, null);
                    _isDownloadRingSpinning = false;
                }
                rotation.Angle = -90; // Fortschritt beginnt oben
                ellipseDownloadProgress.StrokeDashArray = new DoubleCollection { Math.Max(0.01, progress.Value * ProgressRingLength), 100 };
            }
        }

        /// <summary>Geschlossene Tabs, deren WebView für laufende Downloads weiterlebt (MainWindow.Tabs.cs CloseTab).</summary>
        private readonly List<BrowserTab> _tabsKeptForDownloads = new();

        /// <summary>Downloads in Tabs dieses Fensters, auch in geschlossenen, die nur noch für den Download weiterleben.</summary>
        private int ActiveDownloadCount => Tabs.Concat(_tabsKeptForDownloads).Sum(t => t.ActiveDownloads);

        private void OnTabDownloadFinished(BrowserTab tab)
        {
            // Der Tab kann inzwischen in ein anderes Fenster gewechselt sein – dort wird er aufbewahrt
            if (tab.Host is MainWindow host && host != this && !_tabsKeptForDownloads.Contains(tab))
            {
                host.OnTabDownloadFinished(tab);
                return;
            }

            tab.ActiveDownloads = Math.Max(0, tab.ActiveDownloads - 1);
            if (tab.ActiveDownloads > 0 || !_tabsKeptForDownloads.Remove(tab)) return;

            if (tab.WebView != null)
            {
                WebViewContainer.Children.Remove(tab.WebView);
            }
            tab.Dispose();
        }

        /// <summary>Immer nur ein Speichern-Dialog: Startet eine Seite viele Downloads, warten die übrigen.</summary>
        private static readonly SemaphoreSlim SaveDialogGate = new(1, 1);

        /// <summary>
        /// Eigener Download-Ablauf: Zielordner bestimmen, optional nachfragen, in der gemeinsamen Liste anzeigen
        /// und heruntergeladene .crx-Erweiterungen zur Installation anbieten.
        /// </summary>
        private async void HandleDownloadStarting(BrowserTab tab, CoreWebView2 core, CoreWebView2DownloadStartingEventArgs args)
        {
            if (RestartedDownload(tab, args.DownloadOperation) is { } restarted)
            {
                args.ResultFilePath = restarted.FilePath;
                args.Handled = true;
                FollowDownload(restarted, tab, core, args.DownloadOperation);
                return;
            }

            string fileName = Path.GetFileName(args.ResultFilePath);
            string folder = AppSettingsService.Instance.Settings.DownloadPath;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                // Eingestellter Ordner fehlt (z.B. USB-Laufwerk abgezogen): in den Downloads-Ordner von Windows
                folder = AppSettings.GetDefaultDownloadPath();
            }

            if (!AppSettingsService.Instance.Settings.AskDownloadLocation)
            {
                if (Directory.Exists(folder)) args.ResultFilePath = DownloadPaths.Unique(folder, fileName, IsDownloadPathTaken);
                args.Handled = true;
                tab.ActiveDownloads++;
                TrackDownload(tab, core, args.DownloadOperation, args.ResultFilePath);
                return;
            }

            // Speicherort erfragen: Der Dialog darf nicht im Ereignis selbst laufen – solange liefert WebView2 keine
            // Ereignisse mehr aus, und alle Tabs stünden still. Der Download wartet mit dem Deferral.
            args.Handled = true;
            var deferral = args.GetDeferral();
            // Schon jetzt mitzählen: Schließt sich der Tab, während der Dialog offen ist, muss seine WebView weiterleben
            tab.ActiveDownloads++;
            bool isTracked = false;
            try
            {
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Normal);
                await SaveDialogGate.WaitAsync();
                try
                {
                    var saveDialog = new Microsoft.Win32.SaveFileDialog
                    {
                        FileName = Path.GetFileName(DownloadPaths.Unique(folder, fileName, IsDownloadPathTaken)),
                        InitialDirectory = folder,
                        // Inkognito: nicht in die Liste zuletzt verwendeter Dateien von Windows
                        AddToRecent = !_isIncognito
                    };
                    if (_isClosingForGood || saveDialog.ShowDialog(this) != true)
                    {
                        args.Cancel = true;
                        return;
                    }
                    args.ResultFilePath = saveDialog.FileName;
                    TrackDownload(tab, core, args.DownloadOperation, saveDialog.FileName);
                    isTracked = true;
                }
                finally
                {
                    SaveDialogGate.Release();
                }
            }
            catch (Exception ex)
            {
                // z.B. Fenster geschlossen, während der Dialog offen war
                Log.Warn("Speicherort konnte nicht erfragt werden", ex);
                if (!_isClosingForGood) ShowToast(Tr.Get("Downloads_FailFile"));
            }
            finally
            {
                deferral.Complete();
                if (!isTracked) OnTabDownloadFinished(tab);
            }
        }

        /// <summary>
        /// Reißt die Verbindung ab, beginnt Chromium einen Download, den der Server nicht fortsetzen kann, bis zu fünfmal von
        /// vorn – und WebView2 meldet ihn jedes Mal wie einen neuen, mit neuem Objekt. Zu erkennen ist das am Grund der
        /// Unterbrechung, den ein neuer Download nicht hat. Gibt den Eintrag zurück, der dann weiterläuft.
        /// </summary>
        private static DownloadItem? RestartedDownload(BrowserTab tab, CoreWebView2DownloadOperation operation)
        {
            if (operation.InterruptReason == CoreWebView2DownloadInterruptReason.None) return null;
            string source = DownloadItem.StorableSource(operation.Uri);
            return DownloadService.Instance.Items.FirstOrDefault(i =>
                i.IsInProgress && i.OwnerTab == tab && i.Operation != null && i.SourceUrl == source &&
                i.Operation.InterruptReason != CoreWebView2DownloadInterruptReason.None);
        }

        private static bool IsDownloadPathTaken(string path) =>
            File.Exists(path) || Directory.Exists(path) ||
            DownloadService.Instance.Items.Any(i => i.IsInProgress && i.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Download in die gemeinsame Liste aufnehmen und seinen Zustand verfolgen. Der Tab zählt ihn schon mit
        /// (<see cref="BrowserTab.ActiveDownloads"/>): Er braucht die WebView bis zum Ende.
        /// </summary>
        private void TrackDownload(BrowserTab tab, CoreWebView2 core, CoreWebView2DownloadOperation operation, string filePath)
        {
            var download = new DownloadItem
            {
                FileName = Path.GetFileName(filePath),
                FilePath = filePath,
                SourceUrl = DownloadItem.StorableSource(operation.Uri),
                InitiatedBy = UrlHelper.HostOf(core.Source) ?? "",
                IsIncognito = _isIncognito,
                TotalBytes = operation.TotalBytesToReceive.HasValue ? (long)operation.TotalBytesToReceive.Value : 0,
                // Bestimmt, ob eine Erweiterung sofort angeboten wird
                IsFromWebStorePage = InternalPageSecurity.IsWebStorePage(core.Source),
                OwnerTab = tab
            };

            DownloadService.Instance.Add(download);

            FollowDownload(download, tab, core, operation);

            // Tab nur für den Download geöffnet ("Erneut versuchen", Link mit target=_blank): kein leerer Tab zurück
            if ((string.IsNullOrEmpty(core.Source) || core.Source == "about:blank") && !core.CanGoBack && Tabs.Contains(tab) && Tabs.Count > 1)
            {
                Dispatcher.BeginInvoke(() => CloseTab(tab, rememberForReopen: false));
            }

            // Wie in Chrome: das Flyout zeigt den neuen Download sofort
            if (IsActive)
            {
                downloadsPanel.Refresh();
                OpenWithoutTakingFocus(popupDownloads);
            }
        }

        private void FollowDownload(DownloadItem download, BrowserTab tab, CoreWebView2 core, CoreWebView2DownloadOperation operation)
        {
            download.Operation = operation;
            download.IsPaused = false;

            operation.BytesReceivedChanged += (s, e) =>
            {
                if (download.Operation != operation) return;
                download.BytesReceived = (long)operation.BytesReceived;
                if (download.TotalBytes == 0 && operation.TotalBytesToReceive is ulong total)
                {
                    download.TotalBytes = (long)total;
                }
            };

            operation.StateChanged += (s, e) =>
            {
                // Beendet, aufgegeben oder neu begonnen: Dieses Objekt steht nicht mehr für den Eintrag
                if (download.Operation != operation) return;
                switch (operation.State)
                {
                    case CoreWebView2DownloadState.Completed:
                        download.IsPaused = false;
                        download.BytesReceived = (long)operation.BytesReceived;
                        download.IsCompleted = true;
                        download.Operation = null;
                        download.OwnerTab = null;

                        // Erweiterung sofort zur Installation anbieten – nur wenn der Nutzer selbst im Chrome Web Store ist.
                        // Von Googles Server kann jede Seite laden lassen und so den Dialog über ihrem eigenen Text
                        // aufgehen lassen; solche .crx lassen sich über "Installieren" im Download-Flyout installieren.
                        // Profil vorher holen: OnTabDownloadFinished gibt einen nur für den Download aufbewahrten Tab samt Core frei.
                        if (download.IsCrx && File.Exists(download.FilePath) && download.IsFromWebStorePage &&
                            DownloadService.IsTrustedCrxSource(operation.Uri))
                        {
                            _ = OfferCrxInstallAsync(TryGetProfile(core), download.FilePath);
                        }
                        OnTabDownloadFinished(tab);
                        break;

                    case CoreWebView2DownloadState.Interrupted:
                        // Pausieren meldet WebView2 ebenfalls als "unterbrochen" – das merken wir uns selbst
                        // Netzabbruch o.ä., den WebView2 fortsetzen kann: als pausiert zeigen ("Fortsetzen") statt abgebrochen
                        if (download.IsPaused || operation.InterruptReason == CoreWebView2DownloadInterruptReason.UserPaused ||
                            (operation.CanResume && operation.InterruptReason != CoreWebView2DownloadInterruptReason.UserCanceled))
                        {
                            download.IsPaused = true;
                        }
                        else
                        {
                            download.FailureKey = DownloadItem.FailureKeyOf(operation.InterruptReason);
                            download.IsCancelled = true;
                            download.Operation = null;
                            download.OwnerTab = null;
                            OnTabDownloadFinished(tab);
                        }
                        break;

                    case CoreWebView2DownloadState.InProgress:
                        download.IsPaused = false;
                        break;
                }
            };
        }

        private static CoreWebView2Profile? TryGetProfile(CoreWebView2 core)
        {
            try
            {
                return core.Profile;
            }
            catch (Exception)
            {
                return null; // Core bereits freigegeben
            }
        }

        /// <summary>
        /// Downloads, deren WebView gestorben ist (Fenster geschlossen, Browser-Absturz), als abgebrochen markieren –
        /// WebView2 meldet für sie kein StateChanged mehr, sonst »laufen« sie bis zum Neustart.
        /// </summary>
        private static void AbandonDownloadsOf(Func<BrowserTab, bool> isAffected)
        {
            foreach (var download in DownloadService.Instance.Items.Where(d => d.IsInProgress && d.OwnerTab is { } t && isAffected(t)).ToList())
            {
                download.MarkAbandoned();
            }
        }

        private async Task OfferCrxInstallAsync(CoreWebView2Profile? profile, string crxPath)
        {
            await Task.Delay(250);
            try
            {
                // Tab inzwischen geschlossen: das aktive Tab dieses Fensters nutzt dasselbe Profil
                profile ??= ActiveTab?.WebView?.CoreWebView2?.Profile;
                if (profile != null)
                {
                    await InstallCrxWithPromptAsync(profile, crxPath);
                }
            }
            catch (Exception ex)
            {
                // z.B. wenn der Tab inzwischen geschlossen wurde
                Log.Warn("Erweiterungsinstallation nach Download nicht möglich", ex);
            }
        }

        /// <summary>Nachfrage anzeigen und eine .crx-Erweiterung installieren (nach Download oder per Klick im Flyout).</summary>
        private async Task InstallCrxWithPromptAsync(CoreWebView2Profile profile, string crxPath)
        {
            if (!CanManageExtensions()) return;
            try
            {
                // Erst entpacken: Die Nachfrage zeigt die Berechtigungen aus dem Manifest
                // Prüfen und Entpacken im Hintergrund: große Pakete würden sonst alle Fenster einfrieren
                var prepared = await Task.Run(() => ExtensionService.Instance.PrepareFromCrx(crxPath));
                if (!ThemedDialogWindow.ShowExtensionInstallPrompt(this, prepared, crxPath))
                {
                    ExtensionService.Instance.DiscardPrepared(prepared);
                    return;
                }

                var ext = await ExtensionService.Instance.InstallPreparedAsync(profile, prepared);
                ThemedDialogWindow.ShowExtensionInstalledSuccess(this, ext?.Name ?? prepared.Name, ext?.Id);
                await RefreshExtensionsListAsync();
            }
            catch (Exception ex)
            {
                ThemedDialogWindow.ShowMessage(this, Tr.Get("Ext_DialogTitle"), Tr.Format("Ext_InstallError", ex.Message), MessageBoxImage.Error);
            }
        }
    }
}
