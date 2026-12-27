using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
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
            };
            Unloaded += (s, e) =>
            {
                DownloadService.Instance.Items.CollectionChanged -= OnItemsChanged;
                listDownloads.ItemsSource = null;
                _view?.DetachFromSourceCollection();
                _view = null;
            };
            UpdateEmptyState();
        }

        private ListCollectionView? _view;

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
            bool empty = !DownloadService.Instance.Items.Any(i => i.IsIncognito == IsIncognito);
            txtEmptyDownloads.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            btnClearFinished.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private static DownloadItem? ItemOf(object sender) => (sender as FrameworkElement)?.Tag as DownloadItem;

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

        private void BtnClearFinished_Click(object sender, RoutedEventArgs e) => DownloadService.Instance.ClearFinished(IsIncognito);

        private void FileName_Click(object sender, MouseButtonEventArgs e)
        {
            if (ItemOf(sender) is not { IsCompleted: true } item || !File.Exists(item.FilePath)) return;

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
                Tr.Get("Downloads_RiskyOpen"), Tr.Get("Dialog_Cancel"));
        }

        private void BtnShowInFolder_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is not { } item || !File.Exists(item.FilePath)) return;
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
            if (ItemOf(sender) is { } item && File.Exists(item.FilePath))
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
        }

        private void BtnRetry_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is not { CanRetry: true } item) return;
            DownloadService.Instance.Remove(item);
            RetryRequested?.Invoke(item.SourceUrl);
        }

        private void BtnRemove_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is { } item)
            {
                DownloadService.Instance.Remove(item);
            }
        }
    }
}
