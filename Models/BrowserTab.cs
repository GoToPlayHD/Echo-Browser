using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using EchoBrowser.Services;

namespace EchoBrowser.Models
{
    public class BrowserTab : INotifyPropertyChanged, IDisposable
    {
        private string _title = Tr.Get("Tab_NewTab");
        private string _url = "about:blank";
        private bool _isLoading;
        private bool _canGoBack;
        private bool _canGoForward;
        private bool _isSecure;
        private string _securityStatus = Tr.Get("Security_Unchecked");
        private CoreWebView2WebErrorStatus? _certificateError;
        private bool _trackingProtectionEnabled = true;
        private bool _javaScriptEnabled = true;
        private bool _popupsBlocked = true;
        private int _blockedTrackersCount;
        private bool _isActive;
        private bool _isDisposed;
        private ImageSource? _favicon;
        private bool _isAudible;
        private bool _isMuted;
        private bool _isSleeping;
        private bool _isDiscarded;
        private long? _memoryBytes;
        private bool _isPinned;
        private TabGroup? _group;
        private bool _isHiddenByGroup;
        private bool _isSplitVisible;

        public string Id { get; } = Guid.NewGuid().ToString();

        public WebView2? WebView { get; set; }

        /// <summary>Tab, dessen Seite diesen geöffnet hat, z.B. für eine Anmeldung. Hält ihn nicht am Leben.</summary>
        public WeakReference<BrowserTab>? Opener { get; set; }

        /// <summary>Umgebung, mit der die WebView angelegt wurde (für Handler, die nach einem Fensterwechsel neu gebunden werden).</summary>
        public CoreWebView2Environment? Environment { get; set; }

        /// <summary>
        /// Das Fenster, zu dessen Tab-Leiste der Tab gerade gehört. Ein Tab kann per Drag &amp; Drop in ein anderes
        /// Fenster wechseln (MainWindow.TabTransfer.cs) – seine WebView läuft dabei weiter.
        /// </summary>
        public System.Windows.Window? Host { get; set; }

        /// <summary>Die WebView ist fertig eingerichtet (Core bereit, Einstellungen gesetzt) – ihre Handler lassen sich binden.</summary>
        public bool IsWebViewSetUp { get; set; }

        /// <summary>
        /// Abmeldungen der Ereignis-Handler, die an <see cref="Host"/> gebunden sind. Beim Wechsel in ein anderes
        /// Fenster werden sie gelöst und vom neuen Fenster neu angemeldet.
        /// </summary>
        private readonly List<(Action Unbind, bool WebViewBound)> _hostBindings = new();
        public string? CosmeticScriptId { get; set; }
        public bool IsAdBlockFilterRegistered { get; set; }
        public string? PrivacySignalsScriptId { get; set; }

        /// <summary>Popups, die die aktuelle Seite ohne Klick öffnen wollte (werden in der Adressleiste angeboten).</summary>
        public BlockedPopupList BlockedPopups { get; } = new();

        public string Title
        {
            get => _title;
            set
            {
                if (_title != value)
                {
                    _title = string.IsNullOrWhiteSpace(value) ? Tr.Get("Tab_NewTab") : value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(DisplayTitle));
                }
            }
        }

        public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Tr.Get("Tab_NewTab") : Title;

        /// <summary>Website für die Infokarte des Tabs ("github.com"), bei internen Seiten die Adresse.</summary>
        public string DisplayHost => Uri.TryCreate(_url, UriKind.Absolute, out var uri) && uri.Host.Length > 0
            ? (uri.Host.StartsWith("www.", StringComparison.Ordinal) ? uri.Host[4..] : uri.Host)
            : _url;

        public string Url
        {
            get => _url;
            set
            {
                if (_url != value)
                {
                    _url = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(DisplayHost));
                    UpdateSecurityStatus();
                }
            }
        }

        public bool IsLoading
        {
            get => _isLoading;
            set
            {
                if (_isLoading != value)
                {
                    _isLoading = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsLoaded));
                }
            }
        }

        public bool IsLoaded => !_isLoading;

        public bool CanGoBack
        {
            get => _canGoBack;
            set
            {
                if (_canGoBack != value)
                {
                    _canGoBack = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool CanGoForward
        {
            get => _canGoForward;
            set
            {
                if (_canGoForward != value)
                {
                    _canGoForward = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsSecure
        {
            get => _isSecure;
            set
            {
                if (_isSecure != value)
                {
                    _isSecure = value;
                    OnPropertyChanged();
                }
            }
        }

        public string SecurityStatus
        {
            get => _securityStatus;
            set
            {
                if (_securityStatus != value)
                {
                    _securityStatus = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>Zertifikatsfehler des Profils, in dem der Tab läuft (normal oder Inkognito).</summary>
        public CertificateErrorTracker? CertificateErrors { get; set; }

        /// <summary>Zertifikatsfehler der aktuellen https-Seite (z. B. nach »Trotzdem fortfahren«), sonst null.</summary>
        public CoreWebView2WebErrorStatus? CertificateError
        {
            get => _certificateError;
            private set
            {
                if (_certificateError != value)
                {
                    _certificateError = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool TrackingProtectionEnabled
        {
            get => _trackingProtectionEnabled;
            set
            {
                if (_trackingProtectionEnabled != value)
                {
                    _trackingProtectionEnabled = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool JavaScriptEnabled
        {
            get => _javaScriptEnabled;
            set
            {
                if (_javaScriptEnabled != value)
                {
                    _javaScriptEnabled = value;
                    OnPropertyChanged();
                    ApplyScriptSetting();
                }
            }
        }

        public bool PopupsBlocked
        {
            get => _popupsBlocked;
            set
            {
                if (_popupsBlocked != value)
                {
                    _popupsBlocked = value;
                    OnPropertyChanged();
                }
            }
        }

        public int BlockedTrackersCount
        {
            get => _blockedTrackersCount;
            set
            {
                if (_blockedTrackersCount != value)
                {
                    _blockedTrackersCount = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsActive
        {
            get => _isActive;
            set
            {
                if (_isActive != value)
                {
                    _isActive = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>Symbol der Website (null = Standard-Globus).</summary>
        public ImageSource? Favicon
        {
            get => _favicon;
            set
            {
                if (_favicon != value)
                {
                    _favicon = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(HasFavicon));
                }
            }
        }

        public bool HasFavicon => _favicon != null;

        /// <summary>Die Seite spielt gerade Ton ab.</summary>
        public bool IsAudible
        {
            get => _isAudible;
            set
            {
                if (_isAudible != value)
                {
                    _isAudible = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(ShowAudioIndicator));
                }
            }
        }

        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (_isMuted != value)
                {
                    _isMuted = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(ShowAudioIndicator));
                }
            }
        }

        /// <summary>Lautsprecher-Symbol im Tab: wenn Ton läuft oder der Tab stummgeschaltet ist.</summary>
        public bool ShowAudioIndicator => _isAudible || _isMuted;

        /// <summary>Angeheftet: steht vorne, nur als Symbol, ohne Schließen-Kreuz.</summary>
        public bool IsPinned
        {
            get => _isPinned;
            set
            {
                if (_isPinned != value)
                {
                    _isPinned = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>Tab-Gruppe oder null. Angeheftete Tabs gehören nie zu einer Gruppe.</summary>
        public TabGroup? Group
        {
            get => _group;
            set
            {
                if (_group != value)
                {
                    _group = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsGrouped));
                }
            }
        }

        public bool IsGrouped => _group != null;

        /// <summary>Gehört zu einer eingeklappten Gruppe und ist deshalb in der Tab-Leiste ausgeblendet.</summary>
        public bool IsHiddenByGroup
        {
            get => _isHiddenByGroup;
            set
            {
                if (_isHiddenByGroup != value)
                {
                    _isHiddenByGroup = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>Gerade in der geteilten Ansicht zu sehen – die Tab-Leiste hebt beide Tabs hervor.</summary>
        public bool IsSplitVisible
        {
            get => _isSplitVisible;
            set
            {
                if (_isSplitVisible != value)
                {
                    _isSplitVisible = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>Tab schläft (eingefroren oder verworfen) – wird in der Tab-Leiste abgeblendet.</summary>
        public bool IsSleeping
        {
            get => _isSleeping;
            set
            {
                if (_isSleeping != value)
                {
                    _isSleeping = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CardStatus));
                }
            }
        }

        /// <summary>
        /// Der Tab hat (noch) keine WebView: verworfen oder bei der Wiederherstellung der Sitzung nicht geladen.
        /// Adresse, Titel und Symbol bleiben, die Seite lädt beim Aktivieren.
        /// </summary>
        public bool IsDiscarded
        {
            get => _isDiscarded;
            set
            {
                if (_isDiscarded != value)
                {
                    _isDiscarded = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>Adresse der laufenden Hauptseiten-Navigation (auch nach Weiterleitungen) – für den Shield-Netzwerkfilter.</summary>
        public string? MainFrameNavigationUri { get; set; }

        /// <summary>
        /// ID der zuletzt gestarteten Hauptseiten-Navigation. Ein verspätetes NavigationCompleted einer abgelösten
        /// Navigation darf Ladezustand und Adresse der neuen nicht überschreiben.
        /// </summary>
        public ulong CurrentNavigationId { get; set; }

        /// <summary>
        /// Adresse, zu der Echo den Tab gerade selbst schickt (Adressleiste, Lesezeichen, erste Seite eines Tabs). Nur
        /// für sie zeigt die Adressleiste das Ziel schon während des Ladens – von der Seite ausgelöste Navigationen erst
        /// nach dem Laden (sonst könnte eine Seite eine fremde Adresse anzeigen lassen, die nie lädt).
        /// Setzen über MainWindow.NavigateTab.
        /// </summary>
        public string? ExpectedNavigationUrl { get; set; }

        /// <summary>
        /// Gehört diese Navigation zu der, die Echo gestartet hat? Verbraucht die Erwartung nur bei passendem Ziel
        /// (<see cref="NavigationPolicy.IsExpectedTarget"/>).
        /// </summary>
        public bool TakeExpectedNavigation(string url)
        {
            if (!NavigationPolicy.IsExpectedTarget(ExpectedNavigationUrl, url)) return false;
            ExpectedNavigationUrl = null;
            return true;
        }

        /// <summary>Der Nutzer will den Tab schließen, die Seite wird gerade nach ungespeicherten Änderungen gefragt.</summary>
        public bool IsCloseRequested { get; set; }

        /// <summary>»Seite verlassen?« ist beantwortet – beim Schließen des Fensters nicht noch einmal fragen.</summary>
        public bool IsLeavingConfirmed { get; set; }

        /// <summary>Stand kurz vor dem Einfrieren – danach kann die Seite nicht mehr antworten.</summary>
        public UnsavedChanges UnsavedBeforeSleep { get; set; }

        private bool _startFailed;
        /// <summary>Die WebView ließ sich nicht starten; statt der Seite steht ein Hinweis mit »Erneut versuchen«.</summary>
        public bool StartFailed
        {
            get => _startFailed;
            set { _startFailed = value; OnPropertyChanged(); }
        }

        /// <summary>Verlaufseintrag der aktuellen Seite (Titel- und Adressänderungen der Seite gehören zu ihm).</summary>
        public HistoryItem? HistoryEntry { get; set; }

        /// <summary>Wann die Seite zuletzt selbst einen Verlaufseintrag ausgelöst hat (pushState), in UTC.</summary>
        public DateTime ScriptedHistoryEntryAt { get; set; }

        /// <summary>Abstürze des Renderers dieses Tabs (erkennt Seiten, die sofort wieder abstürzen).</summary>
        public CrashLoopGuard RendererCrashes { get; } = new();

        /// <summary>Der Nutzer will auf die hängende Seite warten: bis dahin nicht erneut fragen (UTC).</summary>
        public DateTime UnresponsiveSnoozedUntil { get; set; }

        /// <summary>Die letzte Navigation ist fehlgeschlagen (Fehlerseite) – kein Verlaufseintrag für diese Adresse.</summary>
        public bool LoadFailed { get; set; }

        /// <summary>
        /// Ziel, das eingegeben wurde, solange die WebView noch initialisiert (Strg+T, sofort tippen und Enter).
        /// Ersetzt die erste Navigation, statt die Eingabe stillschweigend zu verwerfen.
        /// </summary>
        public string? PendingNavigationUrl { get; set; }

        /// <summary>
        /// Laufende oder pausierte Downloads dieses Tabs. WebView2 bricht Downloads ab, sobald ihre WebView
        /// freigegeben wird – solche Tabs werden nicht verworfen, und beim Schließen lebt die WebView unsichtbar weiter.
        /// </summary>
        public int ActiveDownloads { get; set; }

        /// <summary>Zuletzt gezeigte eigene Fehlerseite (Adresse, Art, Status) – siehe MainWindow.ShowNetErrorPageAsync.</summary>
        public (string Url, Services.NetErrorPageService.ErrorKind Kind, Microsoft.Web.WebView2.Core.CoreWebView2WebErrorStatus Status)? LastNetError { get; set; }

        /// <summary>Zuletzt sichtbar – Grundlage für den Tab-Schlaf.</summary>
        public DateTime LastActiveAt { get; set; } = DateTime.Now;

        /// <summary>Die Seite hat das Einfrieren abgelehnt (z.B. laufende Kamera); bis zur nächsten Aktivierung nicht erneut versuchen.</summary>
        public bool SleepRefused { get; set; }

        /// <summary>Arbeitsspeicher der Renderer-Prozesse dieses Tabs (anteilig), null = unbekannt.</summary>
        public long? MemoryBytes
        {
            get => _memoryBytes;
            set
            {
                if (_memoryBytes != value)
                {
                    _memoryBytes = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(MemoryDisplay));
                    OnPropertyChanged(nameof(CardStatus));
                }
            }
        }

        public string MemoryDisplay => _memoryBytes is long bytes && !_isDiscarded ? MemoryFormat.Format(bytes) : "";

        /// <summary>Zusatzzeile der Infokarte: "Schläft – spart Speicher" bzw. "Speicher: 85 MB".</summary>
        public string CardStatus =>
            _isSleeping ? Tr.Get("Tab_Sleeping")
            : MemoryDisplay.Length > 0 ? Tr.Format("Tab_MemoryUsage", MemoryDisplay)
            : "";

        /// <summary>Merkt sich, wie ein an das Fenster gebundener Handler wieder abgemeldet wird.</summary>
        /// <param name="webViewBound">Hängt an der WebView (entfällt mit ihr) statt am Tab selbst.</param>
        public void AddHostBinding(Action unbind, bool webViewBound = true) => _hostBindings.Add((unbind, webViewBound));

        /// <summary>Alle an das bisherige Fenster gebundenen Handler abmelden (vor dem Wechsel in ein anderes Fenster).</summary>
        public void ReleaseHostBindings()
        {
            foreach (var (unbind, _) in _hostBindings)
            {
                try
                {
                    unbind();
                }
                catch (Exception ex)
                {
                    Log.Warn("Handler eines Tabs ließ sich nicht abmelden", ex);
                }
            }
            _hostBindings.Clear();
        }

        /// <summary>
        /// WebView freigeben (Tab verwerfen oder nach einem Absturz neu aufbauen). Der Zustand, der an der
        /// alten CoreWebView2 hing, wird zurückgesetzt.
        /// </summary>
        public void ReleaseWebView()
        {
            var webView = WebView;
            WebView = null;
            // Handler der alten WebView verschwinden mit ihr – nur die am Tab selbst bleiben
            _hostBindings.RemoveAll(b => b.WebViewBound);
            IsWebViewSetUp = false;
            try
            {
                webView?.Dispose();
            }
            catch (Exception ex)
            {
                Log.Warn("WebView eines Tabs ließ sich nicht freigeben", ex);
            }

            ExpectedNavigationUrl = null;
            CosmeticScriptId = null;
            PrivacySignalsScriptId = null;
            IsAdBlockFilterRegistered = false;
            IsLoading = false;
            IsAudible = false;
            MemoryBytes = null;
        }

        /// <summary>
        /// »Sicher« nur für https ohne gemeldeten Zertifikatsfehler. Nach einer neuen Meldung
        /// (MainWindow, ServerCertificateErrorDetected) erneut aufrufen – die Adresse ändert sich dabei nicht.
        /// </summary>
        public void UpdateSecurityStatus()
        {
            CertificateError = CertificateErrors?.Find(_url);

            if (string.IsNullOrWhiteSpace(_url) || _url.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            {
                IsSecure = false;
                SecurityStatus = Tr.Get("Security_LocalPage");
                return;
            }

            if (_certificateError is { } certificateError)
            {
                IsSecure = false;
                SecurityStatus = Tr.Format("Security_CertificateError", Tr.Get(CertificateErrorTracker.ReasonKey(certificateError)));
            }
            else if (_url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                IsSecure = true;
                SecurityStatus = Tr.Get("Security_Secure");
            }
            else if (_url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                IsSecure = false;
                SecurityStatus = Tr.Get("Security_InsecureHttp");
            }
            else
            {
                IsSecure = false;
                SecurityStatus = Tr.Get("Security_SpecialUrl");
            }
        }

        public void ApplyScriptSetting()
        {
            if (WebView?.CoreWebView2?.Settings != null)
            {
                try
                {
                    WebView.CoreWebView2.Settings.IsScriptEnabled = JavaScriptEnabled;
                }
                catch
                {
                    // Ignore if WebView is not ready or disposed
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            Host = null;
            // Zuerst die Verweise lösen, dann freigeben: Eine noch laufende Initialisierung (MainWindow.Tabs.cs
            // AttachWebViewEvents) erkennt daran, dass der Tab geschlossen ist. Ohne das liefe die Seite unsichtbar weiter.
            ReleaseWebView();
            _hostBindings.Clear();
        }
    }
}
