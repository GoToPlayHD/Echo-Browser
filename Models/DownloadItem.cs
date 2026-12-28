using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using EchoBrowser.Services;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser.Models
{
    /// <summary>Ein Download – laufend (mit WebView2-Operation) oder aus der gespeicherten Liste.</summary>
    public class DownloadItem : INotifyPropertyChanged
    {
        /// <summary>Name des Eintrags für Screenreader – Listen lesen sonst den Typnamen vor.</summary>
        public override string ToString() => FileName;

        private long _bytesReceived;
        private long _totalBytes;
        private bool _isCompleted;
        private bool _isCancelled;
        private bool _isPaused;

        public string Id { get; init; } = Guid.NewGuid().ToString();
        public string FileName { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;
        public string SourceUrl { get; set; } = string.Empty;
        public DateTime StartTime { get; set; } = DateTime.Now;

        /// <summary>Website, die den Download ausgelöst hat (für die Rückfrage vor dem Öffnen).</summary>
        public string InitiatedBy { get; set; } = string.Empty;

        /// <summary>
        /// Quelladresse zum Speichern: nur Webadressen üblicher Länge. data:-Adressen enthalten die ganze Datei, und
        /// andere Schemata darf »Erneut versuchen« ohnehin nicht öffnen.
        /// </summary>
        public static string StorableSource(string? url) =>
            NavigationPolicy.IsWebUrl(url) && url!.Length <= 4096 ? AddressDisplay.WithoutCredentials(url) : "";

        /// <summary>Text zum Grund, wenn der Download fehlgeschlagen ist – leer, wenn der Nutzer ihn abgebrochen hat.</summary>
        public string FailureKey { get; set; } = string.Empty;

        internal static string FailureKeyOf(CoreWebView2DownloadInterruptReason reason) => reason switch
        {
            CoreWebView2DownloadInterruptReason.None or CoreWebView2DownloadInterruptReason.UserCanceled
                or CoreWebView2DownloadInterruptReason.UserPaused or CoreWebView2DownloadInterruptReason.UserShutdown
                or CoreWebView2DownloadInterruptReason.DownloadProcessCrashed => "",
            CoreWebView2DownloadInterruptReason.FileNoSpace => "Downloads_FailNoSpace",
            CoreWebView2DownloadInterruptReason.FileMalicious or CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed
                or CoreWebView2DownloadInterruptReason.FileBlockedByPolicy => "Downloads_FailBlocked",
            CoreWebView2DownloadInterruptReason.FileFailed or CoreWebView2DownloadInterruptReason.FileAccessDenied
                or CoreWebView2DownloadInterruptReason.FileNameTooLong or CoreWebView2DownloadInterruptReason.FileTooLarge
                or CoreWebView2DownloadInterruptReason.FileTransientError => "Downloads_FailFile",
            CoreWebView2DownloadInterruptReason.NetworkFailed or CoreWebView2DownloadInterruptReason.NetworkTimeout
                or CoreWebView2DownloadInterruptReason.NetworkDisconnected => "Downloads_FailNetwork",
            CoreWebView2DownloadInterruptReason.ServerUnauthorized or CoreWebView2DownloadInterruptReason.ServerForbidden => "Downloads_FailForbidden",
            _ => "Downloads_FailServer"
        };

        /// <summary>»Erneut versuchen« ist nur möglich, wenn die Quelle eine Webadresse ist.</summary>
        [JsonIgnore]
        public bool CanRetry => _isCancelled && NavigationPolicy.MayOpenFromWebContent(SourceUrl);

        /// <summary>Laufende WebView2-Operation (nur während der Sitzung, nicht gespeichert).</summary>
        [JsonIgnore]
        public CoreWebView2DownloadOperation? Operation { get; set; }

        /// <summary>
        /// Tab, an dessen WebView der Download hängt (nur während der Sitzung). Stirbt die WebView (Fenster geschlossen,
        /// Browser-Absturz), meldet WebView2 kein StateChanged mehr – darüber werden solche Downloads aufgeräumt.
        /// </summary>
        [JsonIgnore]
        public BrowserTab? OwnerTab { get; set; }

        /// <summary>Die WebView ist weg: Download endgültig als abgebrochen markieren (sonst »läuft« er bis zum Neustart).</summary>
        public void MarkAbandoned()
        {
            if (!IsInProgress) return;
            IsPaused = false;
            Operation = null;
            OwnerTab = null;
            IsCancelled = true;
        }

        /// <summary>Aus einem Inkognito-Fenster: wird nie in downloads.json gespeichert.</summary>
        [JsonIgnore]
        public bool IsIncognito { get; init; }

        /// <summary>Im Chrome Web Store angeklickt: Nur dann bietet Echo eine Erweiterung sofort zur Installation an.</summary>
        [JsonIgnore]
        public bool IsFromWebStorePage { get; init; }

        [JsonIgnore]
        public bool IsCrx => FileName.EndsWith(".crx", StringComparison.OrdinalIgnoreCase);

        /// <summary>Dateityp für das Symbol, z.B. "PDF" oder "ZIP".</summary>
        [JsonIgnore]
        public string Extension
        {
            get
            {
                string ext = Path.GetExtension(FileName).TrimStart('.').ToUpperInvariant();
                return ext.Length == 0 ? "?" : ext.Length > 4 ? ext[..4] : ext;
            }
        }

        public long BytesReceived
        {
            get => _bytesReceived;
            set
            {
                if (_bytesReceived != value)
                {
                    _bytesReceived = value;
                    OnPropertyChanged();
                    OnStatusChanged();
                }
            }
        }

        public long TotalBytes
        {
            get => _totalBytes;
            set
            {
                if (_totalBytes != value)
                {
                    _totalBytes = value;
                    OnPropertyChanged();
                    OnStatusChanged();
                }
            }
        }

        public bool IsCompleted
        {
            get => _isCompleted;
            set
            {
                if (_isCompleted != value)
                {
                    _isCompleted = value;
                    OnPropertyChanged();
                    OnStatusChanged();
                }
            }
        }

        public bool IsCancelled
        {
            get => _isCancelled;
            set
            {
                if (_isCancelled != value)
                {
                    _isCancelled = value;
                    OnPropertyChanged();
                    OnStatusChanged();
                }
            }
        }

        [JsonIgnore]
        public bool IsPaused
        {
            get => _isPaused;
            set
            {
                if (_isPaused != value)
                {
                    _isPaused = value;
                    OnPropertyChanged();
                    OnStatusChanged();
                }
            }
        }

        [JsonIgnore]
        public bool IsInProgress => !_isCompleted && !_isCancelled;

        [JsonIgnore]
        public bool HasKnownSize => _totalBytes > 0;

        /// <summary>Fertig, aber die Datei wurde inzwischen gelöscht oder verschoben.</summary>
        [JsonIgnore]
        public bool IsFileMissing => _isCompleted && !File.Exists(FilePath);

        [JsonIgnore]
        public double ProgressPercentage => _totalBytes > 0
            ? Math.Clamp((double)_bytesReceived / _totalBytes * 100.0, 0, 100)
            : 0;

        /// <summary>Statuszeile im Downloads-Flyout.</summary>
        [JsonIgnore]
        public string ProgressText
        {
            get
            {
                if (IsCompleted) return IsFileMissing ? Tr.Get("Downloads_FileMissing") : $"{FormatBytes(Math.Max(_bytesReceived, _totalBytes))} · {Tr.Get("Downloads_Completed")}";
                if (IsCancelled) return Tr.Get(FailureKey.Length > 0 ? FailureKey : "Downloads_Cancelled");

                string progress = _totalBytes > 0
                    ? $"{FormatBytes(_bytesReceived)} / {FormatBytes(_totalBytes)}"
                    : Tr.Format("Downloads_BytesDownloaded", FormatBytes(_bytesReceived));
                return IsPaused ? $"{Tr.Get("Downloads_Paused")} · {progress}" : progress;
            }
        }

        /// <summary>Die Datei liegt wieder vor (z.B. nach dem Laden der Liste) – Anzeige aktualisieren.</summary>
        public void RefreshFileState() => OnStatusChanged();

        private void OnStatusChanged()
        {
            OnPropertyChanged(nameof(ProgressPercentage));
            OnPropertyChanged(nameof(ProgressText));
            OnPropertyChanged(nameof(IsInProgress));
            OnPropertyChanged(nameof(CanRetry));
            OnPropertyChanged(nameof(HasKnownSize));
            OnPropertyChanged(nameof(IsFileMissing));
        }

        public static string FormatBytes(long bytes)
        {
            string[] suffixes = { "B", "KB", "MB", "GB", "TB" };
            int counter = 0;
            decimal number = bytes;
            while (Math.Round(number / 1024) >= 1 && counter < suffixes.Length - 1)
            {
                number /= 1024;
                counter++;
            }
            return counter == 0 ? $"{number:n0} {suffixes[counter]}" : $"{number:n1} {suffixes[counter]}";
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
