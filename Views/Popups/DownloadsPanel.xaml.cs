using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Threading;
using EchoBrowser.Models;
using EchoBrowser.Services;

namespace EchoBrowser.Views.Popups
{
    /// <summary>
    /// Downloads-Flyout: gemeinsame Liste aller Fenster (DownloadService) mit Fortschritt, Pause/Fortsetzen,
    /// Abbrechen, Öffnen, "Im Ordner anzeigen", Erneut versuchen und Entfernen.
    /// </summary>
    public partial class DownloadsPanel : UserControl
    {
        /// <summary>Für eine heruntergeladene .crx-Datei wurde "Installieren" angeklickt.</summary>
        public event Action<string>? InstallExtensionRequested;

        /// <summary>Abgebrochener Download soll neu gestartet werden (Adresse in neuem Tab laden).</summary>
        public event Action<string>? RetryRequested;

        public DownloadsPanel()
        {
            InitializeComponent();
            // Die Liste gehört allen Fenstern: nur abonnieren, solange das Panel lebt – sonst hält sie geschlossene Fenster fest
            Loaded += (s, e) =>
            {
                if (_view != null) return;
                _view = new ListCollectionView(DownloadService.Instance.Items) { Filter = i => i is DownloadItem item && item.IsIncognito == IsIncognito };
                listDownloads.ItemsSource = _view;
                DownloadService.Instance.Items.CollectionChanged += OnItemsChanged;
                UpdateEmptyState();
                _lastTick = Environment.TickCount64;
                _clock.Start();
                // Gleich nach dem Aufbau der Zeilen, damit das Tempo schon nach einer Sekunde dasteht
                Dispatcher.BeginInvoke(DispatcherPriority.Background, FollowDownloads);
            };
            Unloaded += (s, e) =>
            {
                _clock.Stop();
                _samples.Clear();
                DownloadService.Instance.Items.CollectionChanged -= OnItemsChanged;
                listDownloads.ItemsSource = null;
                _view?.DetachFromSourceCollection();
                _view = null;
            };
            _clock.Tick += (s, e) => FollowDownloads();
            UpdateEmptyState();
        }

        private ListCollectionView? _view;

        /// <summary>Stand eines Downloads beim letzten Takt: Daraus ergeben sich Tempo und Zustandswechsel.</summary>
        private sealed record Sample(long Bytes, double BytesPerSecond, bool IsInProgress, bool IsPaused);

        private readonly Dictionary<DownloadItem, Sample> _samples = new();
        private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
        private long _lastTick;

        /// <summary>
        /// Zu welcher Fensterart das Panel gehört: Normale Fenster zeigen keine Inkognito-Downloads – »Erneut versuchen«
        /// würde deren Adresse sonst im normalen Profil öffnen und dauerhaft speichern.
        /// </summary>
        public bool IsIncognito { get; set; }

        /// <summary>Vor dem Öffnen: prüfen, ob fertige Dateien inzwischen gelöscht wurden.</summary>
        public void Refresh()
        {
            foreach (var item in DownloadService.Instance.Items)
            {
                item.RefreshFileState();
            }
            UpdateEmptyState();
        }

        private void OnItemsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateEmptyState();

        private void UpdateEmptyState()
        {
            var items = DownloadService.Instance.Items.Where(i => i.IsIncognito == IsIncognito).ToList();
            txtEmptyDownloads.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            btnClearFinished.Visibility = items.Any(i => !i.IsInProgress) ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// Jede Sekunde, solange das Flyout offen ist: Tempo zeigen, neue Downloads und Zustandswechsel ansagen. Den
        /// Fortschritt meldet der Balken – jeden Zwischenstand vorzulesen, würde alles andere übertönen.
        /// </summary>
        private void FollowDownloads()
        {
            if (_view == null) return;
            long now = Environment.TickCount64;
            double seconds = Math.Max(0.1, (now - _lastTick) / 1000.0);
            _lastTick = now;

            foreach (DownloadItem item in _view)
            {
                var last = _samples.GetValueOrDefault(item);
                bool isRunning = item.IsInProgress && !item.IsPaused;
                bool wasRunning = last is { IsInProgress: true, IsPaused: false };

                double speed = 0;
                if (isRunning && wasRunning)
                {
                    // Geglättet: WebView2 meldet den Stand in unregelmäßigen Schüben
                    speed = Math.Max(0, item.BytesReceived - last!.Bytes) / seconds;
                    if (last.BytesPerSecond > 0) speed = (speed + last.BytesPerSecond) / 2;
                }
                if ((isRunning || wasRunning) && PartOf<Run>(item, "runSpeed") is { } speedText)
                {
                    speedText.Text = isRunning && wasRunning ? $" · {DownloadItem.FormatBytes((long)speed)}/s" : "";
                }

                if (last == null ? item.IsInProgress : (last.IsInProgress, last.IsPaused) != (item.IsInProgress, item.IsPaused))
                {
                    AnnounceStatus(item);
                    UpdateEmptyState();
                }
                _samples[item] = new Sample(item.BytesReceived, speed, item.IsInProgress, item.IsPaused);
            }
        }

        /// <summary>Benanntes Element in der Zeile eines Downloads.</summary>
        private T? PartOf<T>(DownloadItem item, string name) where T : class
        {
            if (listDownloads.ItemContainerGenerator.ContainerFromItem(item) is not ContentPresenter row) return null;
            row.ApplyTemplate();
            return listDownloads.ItemTemplate.FindName(name, row) as T;
        }

        private void AnnounceStatus(DownloadItem item)
        {
            if (PartOf<TextBlock>(item, "txtStatus") is { } status) Announce(status);
        }

        private static void Announce(UIElement element) =>
            UIElementAutomationPeer.CreatePeerForElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

        /// <summary>
        /// Fokus in die Zeile, wenn der gedrückte Knopf verschwunden ist – auf einen Knopf, bei dem ein zweites Enter nichts
        /// verdirbt (Entfernen löscht nur den Eintrag, nicht die Datei).
        /// </summary>
        private void FocusRow(DownloadItem item)
        {
            if (PartOf<Button>(item, "btnRemove") is not { } remove || !remove.Focus()) PartOf<Button>(item, "btnPause")?.Focus();
        }

        private static DownloadItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as DownloadItem;

        /// <summary>Ist die Datei inzwischen weg, sagt das die Statuszeile, statt dass der Klick einfach nichts tut.</summary>
        private bool IsFileThere(DownloadItem item)
        {
            if (File.Exists(item.FilePath)) return true;
            item.RefreshFileState();
            AnnounceStatus(item);
            return false;
        }

        private void BtnOpenDownloadsFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string downloadsPath = AppSettingsService.Instance.Settings.DownloadPath;
                if (string.IsNullOrWhiteSpace(downloadsPath) || !Directory.Exists(downloadsPath))
                {
                    downloadsPath = AppSettings.GetDefaultDownloadPath();
                }
                Process.Start(new ProcessStartInfo { FileName = downloadsPath, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Warn("Downloads-Ordner konnte nicht geöffnet werden", ex);
            }
        }

        private void BtnClearFinished_Click(object sender, RoutedEventArgs e)
        {
            // Der Knopf verschwindet mit den Einträgen
            btnOpenFolder.Focus();
            DownloadService.Instance.ClearFinished(IsIncognito);
            if (txtEmptyDownloads.IsVisible) Announce(txtEmptyDownloads);
        }

        private void BtnOpen_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is not { IsCompleted: true } item || !IsFileThere(item)) return;

            if (item.IsCrx)
            {
                InstallExtensionRequested?.Invoke(item.FilePath);
                return;
            }

            OpenFile(item);
        }

        /// <summary>
        /// Datei öffnen. Programme, Skripte und Datenträgerabbilder erst nach Rückfrage: Eine Website kann den Download
        /// ohne Klick starten, das Flyout geht dann von selbst auf, und ein »Rechnung.pdf.js« sieht harmlos aus.
        /// </summary>
        private void OpenFile(DownloadItem item)
        {
            if (DownloadPaths.IsRisky(item.FilePath) && !ConfirmRiskyFile(item)) return;
            try
            {
                Process.Start(new ProcessStartInfo { FileName = item.FilePath, UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                // In der Windows-Rückfrage abgebrochen
            }
            catch (Exception ex)
            {
                Log.Warn("Heruntergeladene Datei konnte nicht geöffnet werden", ex);
            }
        }

        private bool ConfirmRiskyFile(DownloadItem item)
        {
            string source = item.InitiatedBy.Length > 0 ? item.InitiatedBy : UrlHelper.HostOf(item.SourceUrl) ?? Tr.Get("Downloads_UnknownSource");
            return ThemedDialogWindow.ShowConfirm(Window.GetWindow(this)!, Tr.Get("Downloads_RiskyTitle"),
                Tr.Format("Downloads_RiskyMessage", item.FileName, Path.GetExtension(item.FileName), source),
                Tr.Get("Downloads_RiskyOpen"), Tr.Get("Dialog_Cancel"), isDestructive: true);
        }

        private void BtnShowInFolder_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is not { } item || !IsFileThere(item)) return;
            try
            {
                Process.Start("explorer.exe", $"/select,\"{item.FilePath}\"");
            }
            catch (Exception ex)
            {
                Log.Warn("Datei konnte im Explorer nicht angezeigt werden", ex);
            }
        }

        private void BtnInstall_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is { } item && IsFileThere(item))
            {
                InstallExtensionRequested?.Invoke(item.FilePath);
            }
        }

        private void BtnPauseResume_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is not { Operation: { } operation } item) return;
            try
            {
                if (item.IsPaused)
                {
                    operation.Resume();
                    item.IsPaused = false;
                }
                else
                {
                    operation.Pause();
                    item.IsPaused = true;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Download konnte nicht pausiert/fortgesetzt werden", ex);
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is not { } item) return;
            try
            {
                item.Operation?.Cancel();
            }
            catch (Exception ex)
            {
                Log.Warn("Download konnte nicht abgebrochen werden", ex);
            }
            item.IsPaused = false;
            item.IsCancelled = true;
            FocusRow(item);
        }

        private void BtnRetry_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is not { CanRetry: true } item) return;
            DownloadService.Instance.Remove(item);
            RetryRequested?.Invoke(item.SourceUrl);
        }

        private void BtnRemove_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is not { } item || _view == null) return;

            int index = _view.IndexOf(item);
            DownloadService.Instance.Remove(item);
            if (_view.Count > 0)
            {
                FocusRow((DownloadItem)_view.GetItemAt(Math.Min(index, _view.Count - 1)));
            }
            else
            {
                btnOpenFolder.Focus();
                Announce(txtEmptyDownloads);
            }
        }
    }
}
