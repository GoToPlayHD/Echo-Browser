using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using EchoBrowser.Models;
using EchoBrowser.Services;
using EchoBrowser.Views;

namespace EchoBrowser
{
    /// <summary>
    /// Tabs und Fenster schließen, ohne Eingaben oder Downloads zu verlieren; Neustart für ein Update; Abmelden von Windows.
    /// </summary>
    public partial class MainWindow
    {
        #region Tabs schließen

        /// <summary>
        /// Tab auf Wunsch des Nutzers schließen (Klick, Strg+W, Menü): fragt nach, wenn die Seite ungespeicherte Änderungen
        /// meldet. <see cref="CloseTab"/> schließt ohne Nachfrage.
        /// </summary>
        private void RequestCloseTab(BrowserTab tab) => RequestCloseTabs(new[] { tab });

        /// <param name="keep">Dieser Tab wird vorher aktiv, damit nicht jeder geschlossene Tab seinen Nachbarn aufweckt.</param>
        private async void RequestCloseTabs(IReadOnlyCollection<BrowserTab> tabs, BrowserTab? keep = null) => await CloseTabsAsync(tabs, keep);

        private async Task CloseTabsAsync(IReadOnlyCollection<BrowserTab> tabs, BrowserTab? keep = null)
        {
            // Schon gefragt (zweites Strg+W, während die Seite noch antwortet)
            var open = tabs.Where(t => !t.IsCloseRequested).ToList();
            foreach (var tab in open) tab.IsCloseRequested = true;
            try
            {
                if (!await MayLeaveAsync(open)) return;
                if (keep != null && Tabs.Contains(keep)) SelectTab(keep);
                foreach (var tab in open)
                {
                    // Schließt sich mit dem letzten Tab das Fenster, fragt es nicht noch einmal
                    tab.IsLeavingConfirmed = true;
                    CloseTab(tab);
                }
            }
            finally
            {
                foreach (var tab in open) tab.IsCloseRequested = false;
            }
        }

        /// <summary>true, wenn keine der Seiten ungespeicherte Änderungen meldet oder der Nutzer sie trotzdem verlassen will.</summary>
        private async Task<bool> MayLeaveAsync(IEnumerable<BrowserTab> tabs)
        {
            var asking = new List<BrowserTab>();
            var candidates = tabs.Where(MayHaveUnsavedChanges).ToList();
            var results = await Task.WhenAll(candidates.Select(UnsavedChangesOfAsync));
            for (int i = 0; i < candidates.Count; i++)
            {
                if (results[i].AsksBeforeLeaving) asking.Add(candidates[i]);
            }
            if (asking.Count == 0) return true;

            // Zeigen, worum es geht
            if (Tabs.Contains(asking[0])) SelectTab(asking[0]);
            return ThemedDialogWindow.ShowConfirm(this, Tr.Get("Leave_Title"),
                asking.Count == 1
                    ? Tr.Format("Leave_MessageOne", asking[0].Title)
                    : Tr.Format("Leave_MessageMany", asking.Count, asking[0].Title),
                Tr.Get("Leave_Confirm"), Tr.Get("Leave_Stay"), isDestructive: true);
        }

        private static bool MayHaveUnsavedChanges(BrowserTab tab) =>
            !tab.IsLeavingConfirmed && tab.WebView?.CoreWebView2 != null && !InternalPages.IsInternalUrl(tab.Url);

        /// <summary>
        /// Schlafende Seiten können nicht antworten: Hat der Nutzer sie benutzt, werden sie dafür kurz aufgeweckt. Unbenutzte
        /// dürfen ohnehin nicht nachfragen und schlafen weiter.
        /// </summary>
        private async Task<UnsavedChanges> UnsavedChangesOfAsync(BrowserTab tab)
        {
            if (tab.IsSleeping)
            {
                if (tab.IsDiscarded || !tab.UnsavedBeforeSleep.WasUsed) return default;
                WakeTab(tab);
            }
            return await UnsavedChanges.ProbeAsync(tab.WebView?.CoreWebView2, ask: true);
        }

        /// <summary>
        /// Geschlossener Tab, dessen WebView nur noch für einen Download weiterlebt: Die Seite selbst soll weg sein – kein
        /// Ton, keine Skripte, keine Nachfragen.
        /// </summary>
        private static void StopPageKeptForDownload(BrowserTab tab)
        {
            try
            {
                if (tab.WebView?.CoreWebView2 is not { } core) return;
                core.IsMuted = true;
                // »Seite verlassen?« ohne sichtbaren Tab beantwortet Echo selbst
                core.Settings.AreDefaultScriptDialogsEnabled = false;
                core.ScriptDialogOpening += (s, e) =>
                {
                    if (e.Kind == Microsoft.Web.WebView2.Core.CoreWebView2ScriptDialogKind.Beforeunload) e.Accept();
                };
                core.Navigate(BlankUrl);
            }
            catch (Exception ex)
            {
                Log.Warn("Seite eines geschlossenen Tabs konnte nicht angehalten werden", ex);
            }
        }

        #endregion

        #region Fenster schließen

        /// <summary>Alle Nachfragen zum Schließen sind beantwortet.</summary>
        private bool _closeApproved;
        private bool _isCheckingClose;

        /// <summary>Windows fährt herunter oder meldet ab: keine Nachfragen, nur noch sichern.</summary>
        public static bool IsSessionEnding { get; private set; }

        private void MainWindow_Closing(object? sender, CancelEventArgs e)
        {
            if (!_closeApproved && !IsSessionEnding)
            {
                if (_isCheckingClose)
                {
                    e.Cancel = true;
                    return;
                }
                if (!ConfirmClosing())
                {
                    e.Cancel = true;
                    ForgetLeavingAnswers();
                    // Schließen kam vom Herausziehen des letzten Tabs: kein leeres Fenster ohne Tab zurücklassen
                    if (Tabs.Count == 0) AddNewTab(StartPageService.StartPageUrl);
                    return;
                }
                if (Tabs.Any(MayHaveUnsavedChanges) || ClearsDataOnClose)
                {
                    // Die Seiten antworten erst später – bis dahin offen lassen
                    e.Cancel = true;
                    _ = FinishClosingAsync();
                    return;
                }
            }
            CompleteClosing();
        }

        /// <summary>Das Fenster bleibt doch offen: beim nächsten Schließen wieder fragen.</summary>
        private void ForgetLeavingAnswers()
        {
            foreach (var tab in Tabs) tab.IsLeavingConfirmed = false;
        }

        /// <summary>Laufende Downloads und mehrere Tabs: Nachfragen, die ohne die Seiten auskommen.</summary>
        private bool ConfirmClosing()
        {
            // Downloads hängen an den WebViews dieses Fensters und würden mit ihm abbrechen
            if (ActiveDownloadCount is int downloads and > 0 &&
                !ThemedDialogWindow.ShowConfirm(this, Tr.Get("Dialog_CloseBrowserTitle"),
                    Tr.Format("Dialog_DownloadsRunningMessage", downloads),
                    Tr.Get("Dialog_CloseAnyway"), Tr.Get("Dialog_Cancel"), isDestructive: true))
            {
                return false;
            }

            return _isIncognito || Tabs.Count <= 1 || !AppSettingsService.Instance.Settings.WarnOnClosingMultipleTabs ||
                ThemedDialogWindow.ShowConfirm(this, Tr.Get("Dialog_CloseBrowserTitle"),
                    Tr.Format("Dialog_CloseMultipleTabsMessage", Tabs.Count),
                    Tr.Get("Dialog_CloseAllTabs"), Tr.Get("Dialog_Cancel"));
        }

        private async Task FinishClosingAsync()
        {
            _isCheckingClose = true;
            try
            {
                await System.Windows.Threading.Dispatcher.Yield(); // erst das laufende Closing-Ereignis beenden
                if (!await MayLeaveAsync(Tabs))
                {
                    ForgetLeavingAnswers();
                    return;
                }

                if (ClearsDataOnClose)
                {
                    // Sitzung vorher sichern: Das Fenster ist gleich unsichtbar und zählt dann nicht mehr dazu
                    CompleteClosing();
                    ForgetSessionUnlessRestored();
                    Hide();
                    _reopenRequests = new List<string>();
                    _isReopenRequested = false;
                    try
                    {
                        await BrowsingDataService.ClearOnExitAsync(ReleasePages, TimeSpan.FromSeconds(8));
                    }
                    finally
                    {
                        var urls = _reopenRequests;
                        _reopenRequests = null;
                        // Vor dem Schließen: Mit dem letzten Fenster endet Echo
                        if (_isReopenRequested) new MainWindow { IsInitialWindow = true, StartupUrls = urls }.Show();
                    }
                }
                _closeApproved = true;
            }
            catch (Exception ex)
            {
                // Ein Fehler darf das Fenster nicht unschließbar machen
                Log.Error("Fehler beim Schließen eines Fensters", ex);
                _closeApproved = true;
            }
            finally
            {
                _isCheckingClose = false;
            }
            Close();
        }

        /// <summary>Seiten und Downloads dieses Fensters beenden; die Tabs selbst räumt OnClosed ab.</summary>
        private void ReleasePages()
        {
            var ownTabs = Tabs.Concat(_tabsKeptForDownloads).ToHashSet();
            AbandonDownloadsOf(ownTabs.Contains);
            foreach (var tab in ownTabs) tab.ReleaseWebView();
        }

        /// <summary>Nicht null, solange das letzte Fenster schon unsichtbar ist und noch Browserdaten löscht.</summary>
        private static List<string>? _reopenRequests;
        private static bool _isReopenRequested;

        /// <summary>
        /// Echo wurde neu gestartet, während es noch löscht: danach wie bei einem frischen Start öffnen (Sitzung, Startseite).
        /// Gibt false zurück, wenn gerade nichts gelöscht wird.
        /// </summary>
        public static bool ReopenAfterClearing(IEnumerable<string> urls)
        {
            if (_reopenRequests == null) return false;
            _reopenRequests.AddRange(urls);
            _isReopenRequested = true;
            return true;
        }

        /// <summary>Kein anderes normales Fenster mehr offen – mit diesem endet die Sitzung.</summary>
        private bool IsLastNormalWindow => !_isIncognito &&
            !Application.Current.Windows.OfType<MainWindow>().Any(w => w != this && w.IsPartOfSession);

        private bool ClearsDataOnClose =>
            AppSettingsService.Instance.Settings.ClearDataOnExit && _webViewEnvironment != null && IsLastNormalWindow;

        /// <summary>»Beim Beenden löschen«: Die offenen Tabs bleiben nur gespeichert, wenn der nächste Start sie öffnen soll.</summary>
        private static void ForgetSessionUnlessRestored()
        {
            if (AppSettingsService.Instance.Settings.StartupBehavior != "restore_session") SessionService.Instance.DeleteSaved();
        }

        /// <summary>Das Fenster schließt sicher: Sitzung sichern.</summary>
        private void CompleteClosing()
        {
            if (_isClosingForGood) return;

            // Konnte der Browser gar nicht starten (keine WebView2-Umgebung), gibt es nichts zu sichern –
            // die gespeicherte Sitzung darf dann nicht mit einer leeren überschrieben werden
            if (_isIncognito || _webViewEnvironment == null)
            {
                _isClosingForGood = true;
                DeleteIncognitoProfileIfLastWindow();
                return;
            }

            // Wie bei Chrome: Schließt man das letzte Fenster, bleibt es in der Sitzung (Neustart stellt es wieder her).
            // Schließt man eines von mehreren Fenstern, verschwindet es aus der Sitzung.
            if (IsLastNormalWindow)
            {
                SessionService.Instance.SaveNow();
                SessionService.Instance.Freeze();
                _isClosingForGood = true;
            }
            else
            {
                _isClosingForGood = true;
                SessionService.Instance.SaveNow();
            }
        }

        #endregion

        #region Abmelden & Update-Neustart

        /// <summary>
        /// Windows fährt herunter: sofort alles sichern. WPF schließt danach die Fenster selbst; Dialoge würden dabei nicht
        /// mehr erscheinen, und für Browserdaten bleibt keine Zeit – die löscht der nächste Start.
        /// </summary>
        public static void OnSessionEnding()
        {
            IsSessionEnding = true;
            SessionService.Instance.SaveNow();
            SessionService.Instance.Freeze();
            HistoryService.Instance.SaveHistory();
            if (AppSettingsService.Instance.Settings.ClearDataOnExit)
            {
                BrowsingDataService.MarkPending();
                ForgetSessionUnlessRestored();
            }
            BackgroundFileWriter.Flush(TimeSpan.FromSeconds(3));
            SessionService.Instance.MarkCleanExit();
        }

        /// <summary>
        /// Neustart, um ein Update einzuspielen: vorher nach Downloads und ungespeicherten Änderungen in allen Fenstern
        /// fragen und die Sitzung sichern. Scheitert der Neustart, läuft Echo unverändert weiter.
        /// </summary>
        private async Task RestartForUpdateAsync()
        {
            var windows = Application.Current.Windows.OfType<MainWindow>().ToList();
            int downloads = windows.Sum(w => w.ActiveDownloadCount);
            if (downloads > 0 && !ThemedDialogWindow.ShowConfirm(this, Tr.Get("Update_PromptHeadline"),
                    Tr.Format("Update_DownloadsRunning", downloads), Tr.Get("Update_RestartNow"), Tr.Get("Update_Later"), isDestructive: true))
            {
                return;
            }
            foreach (var window in windows)
            {
                if (!await window.MayLeaveAsync(window.Tabs)) return;
            }

            SessionService.Instance.SaveNow();
            SessionService.Instance.Freeze();
            _historyService.SaveHistory();
            if (AppSettingsService.Instance.Settings.ClearDataOnExit) BrowsingDataService.MarkPending();
            BackgroundFileWriter.Flush(); // Velopack beendet den Prozess sofort
            SessionService.Instance.MarkCleanExit();

            // Kehrt nur zurück, wenn der Neustart nicht geklappt hat
            UpdateService.Instance.RestartAndApplyUpdate();
            BrowsingDataService.ClearPending();
            SessionService.Instance.Resume();
            SessionService.Instance.MarkRunning();
        }

        #endregion
    }
}
