using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using EchoBrowser.Models;
using EchoBrowser.Services;
using EchoBrowser.Views;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser
{
    /// <summary>Einstellungsseite öffnen, Start-Tabs, Sitzung speichern/wiederherstellen, Zoom & Tracking-Prävention, Schließen-Logik.</summary>
    public partial class MainWindow
    {
        /// <summary>Wird gesetzt, sobald das Fenster endgültig geschlossen wird – es gehört dann nicht mehr zur Sitzung.</summary>
        private bool _isClosingForGood;

        /// <summary>Normale Fenster, die nicht gerade geschlossen werden, landen in der gespeicherten Sitzung.</summary>
        public bool IsPartOfSession => !_isIncognito && !_isClosingForGood && IsLoaded;

        #region Settings & Session Management

        /// <summary>Startseite bzw. Einstellungsseite eines Tabs neu erzeugen (z.B. nach Sprachwechsel).</summary>
        private void RefreshInternalPage(BrowserTab tab)
        {
            if (tab.WebView?.CoreWebView2 == null || !InternalPages.IsInternalUrl(tab.Url)) return;

            if (IsStartPage(tab.Url))
            {
                tab.Title = Tr.Get(_isIncognito ? "Tab_NewTabIncognito" : "Tab_NewTab");
            }
            else if (InternalPages.Is(tab.Url, InternalPages.Settings)) // auch an einem Bereich geöffnet (echo://settings#…)
            {
                tab.Title = Tr.Get("Tab_Settings");
            }

            // Die Seite wird beim Neuladen frisch erzeugt (MainWindow.InternalPages.cs)
            tab.WebView.CoreWebView2.Reload();
        }

        /// <summary>
        /// Einstellungen öffnen, optional an einem Bereich (echo://settings#section-…): vorhandenen Einstellungs-Tab
        /// nutzen, sonst eine leere Startseite, sonst einen neuen Tab.
        /// </summary>
        public void OpenSettingsTab(string? section = null)
        {
            string url = section == null ? SettingsPageService.SettingsPageUrl : $"{SettingsPageService.SettingsPageUrl}#{section}";

            var open = Tabs.FirstOrDefault(t => InternalPages.Is(t.Url, InternalPages.Settings));
            if (open != null)
            {
                SelectTab(open);
                if (section != null && open.WebView?.CoreWebView2 is { } openCore)
                {
                    NavigateTab(open, openCore, url);
                }
            }
            else if (ActiveTab?.WebView?.CoreWebView2 is { } core && IsStartPage(ActiveTab.Url))
            {
                ActiveTab.Title = Tr.Get("Tab_Settings");
                NavigateTab(ActiveTab, core, url);
            }
            else
            {
                AddNewTab(url, title: Tr.Get("Tab_Settings"));
            }
        }

        private bool _initialTabsOpened;
        private readonly List<string> _urlsBeforeStart = new();

        /// <summary>Kann dieses Fenster Links von außen annehmen (kein Inkognito, nicht im Schließen)?</summary>
        public bool AcceptsExternalUrls => !_isIncognito && IsLoaded && !_isClosingForGood;

        /// <summary>
        /// Links aus anderen Apps öffnen. Startet das Fenster noch (WebView2 braucht beim ersten Mal Sekunden, oder die
        /// Ersteinrichtung ist offen), warten sie – sonst gingen sie verloren.
        /// </summary>
        public void OpenExternalUrls(IEnumerable<string> urls)
        {
            foreach (string url in urls)
            {
                if (_initialTabsOpened) AddNewTab(url);
                else _urlsBeforeStart.Add(url);
            }
        }

        /// <summary>
        /// Die ersten Tabs eines Fensters: wiederhergestellte Sitzung, Startverhalten aus den Einstellungen
        /// (nur im ersten Fenster der App) und Adressen aus der Kommandozeile.
        /// </summary>
        private void OpenInitialTabs()
        {
            // Herausgezogener Tab (MainWindow.TabTransfer.cs): nur er, keine Startseite
            if (TryAdoptInitialTab())
            {
                _initialTabsOpened = true;
                return;
            }

            if (WindowToRestore != null)
            {
                RestoreWindowTabs(WindowToRestore);
            }
            else if (IsInitialWindow && !_isIncognito)
            {
                RunStartupBehavior();
            }

            _initialTabsOpened = true;
            foreach (string url in StartupUrls.Concat(_urlsBeforeStart).ToList())
            {
                AddNewTab(url);
            }
            _urlsBeforeStart.Clear();

            if (Tabs.Count == 0)
            {
                AddNewTab(StartPageService.StartPageUrl);
            }
        }

        private void RunStartupBehavior()
        {
            var settings = AppSettingsService.Instance.Settings;
            var session = SessionService.Instance.Load();
            bool hasSession = session.Windows.Count > 0;

            bool restore = hasSession && (settings.StartupBehavior == "restore_session" || SessionService.Instance.IsRestoredAfterUpdate || OfferRestoreAfterCrash());
            if (restore)
            {
                RestoreSession(session);
            }
            else if (StartupUrls.Count == 0 && settings.StartupBehavior == "custom_url" && !string.IsNullOrWhiteSpace(settings.CustomStartupUrl))
            {
                AddNewTab(UrlHelper.NormalizeStartupUrl(settings.CustomStartupUrl));
            }
        }

        /// <summary>Nach einem Absturz fragen, ob die zuletzt offenen Tabs zurückkommen sollen (wie bei Chrome).</summary>
        private bool OfferRestoreAfterCrash()
        {
            if (!SessionService.Instance.PreviousRunCrashed) return false;

            return ThemedDialogWindow.ShowConfirm(
                this,
                Tr.Get("Session_RestoreTitle"),
                Tr.Get("Session_RestoreMessage"),
                Tr.Get("Session_Restore"),
                Tr.Get("Session_StartFresh"));
        }

        /// <summary>Erstes gespeichertes Fenster in dieses Fenster, alle weiteren in neue Fenster.</summary>
        private void RestoreSession(SessionSnapshot session)
        {
            RestoreWindowTabs(session.Windows[0]);

            foreach (var windowState in session.Windows.Skip(1))
            {
                new MainWindow { WindowToRestore = windowState }.Show();
            }
        }

        private void RestoreWindowTabs(SessionWindow windowState)
        {
            var groups = windowState.Groups.ToDictionary(g => g.Id, g => new TabGroup
            {
                Id = g.Id,
                Name = g.Name,
                Color = Enum.TryParse<TabGroupColor>(g.Color, out var color) ? color : TabGroupColor.Grey,
                IsCollapsed = g.IsCollapsed
            });

            int active = Math.Clamp(windowState.ActiveIndex, 0, Math.Max(0, windowState.Tabs.Count - 1));
            for (int i = 0; i < windowState.Tabs.Count; i++)
            {
                var saved = windowState.Tabs[i];
                // Nur der aktive Tab lädt sofort, die übrigen beim ersten Anklicken – das macht den Start schnell
                var tab = AddNewTab(saved.Url, activateTab: false, title: saved.Title, deferLoad: i != active);
                if (tab == null) continue;

                tab.IsPinned = saved.IsPinned;
                tab.Group = !saved.IsPinned && saved.GroupId != null ? groups.GetValueOrDefault(saved.GroupId) : null;
                if (i == active) SelectTab(tab);
            }
            NormalizeTabs();
        }

        /// <summary>Zustand dieses Fensters für die gespeicherte Sitzung.</summary>
        public SessionWindow CaptureSession()
        {
            var tabs = Tabs.Where(t => SessionSerializer.IsRestorableUrl(t.Url)).ToList();

            // Ist der aktive Tab nicht speicherbar (z.B. die Startseite), wird der nächstgelegene gespeicherte Tab aktiv
            var active = ActiveTab;
            if (active != null && !tabs.Contains(active) && tabs.Count > 0)
            {
                int position = Tabs.IndexOf(active);
                active = tabs.OrderBy(t => Math.Abs(Tabs.IndexOf(t) - position)).First();
            }

            return new SessionWindow
            {
                Tabs = tabs.Select(t => new SessionTab { Url = t.Url, Title = t.Title, IsPinned = t.IsPinned, GroupId = t.Group?.Id }).ToList(),
                ActiveIndex = active != null ? Math.Max(0, tabs.IndexOf(active)) : 0,
                Groups = tabs.Select(t => t.Group).OfType<TabGroup>().Distinct()
                    .Select(g => new SessionGroup { Id = g.Id, Name = g.Name, Color = g.Color.ToString(), IsCollapsed = g.IsCollapsed })
                    .ToList()
            };
        }

        private void ScheduleSessionSave()
        {
            if (IsPartOfSession)
            {
                SessionService.Instance.ScheduleSave();
            }
        }

        private void ApplyTrackingPrevention(string level)
        {
            var preventionLevel = ToTrackingPreventionLevel(level);

            foreach (var tab in Tabs)
            {
                try
                {
                    if (tab.WebView?.CoreWebView2?.Profile != null)
                    {
                        tab.WebView.CoreWebView2.Profile.PreferredTrackingPreventionLevel = preventionLevel;
                    }
                }
                catch { }
            }
        }

        /// <summary>Neuer Standard-Zoom: alle Tabs ohne eigenen Website-Zoom übernehmen ihn sofort.</summary>
        private void ApplyDefaultZoom()
        {
            foreach (var tab in Tabs)
            {
                ApplySiteZoom(tab);
            }
            UpdateZoomIndicator();
        }

        /// <summary>
        /// Letztes Inkognito-Fenster mit Erweiterungen: das temporäre Profil samt Cookies und Websitedaten löschen.
        /// (Bleiben Reste, weil der Browser-Prozess die Dateien noch hält, räumt der nächste Start sie weg.)
        /// </summary>
        private void DeleteIncognitoProfileIfLastWindow()
        {
            if (!_incognitoWithExtensions) return;
            bool othersOpen = Application.Current.Windows.OfType<MainWindow>().Any(w => w != this && w._incognitoWithExtensions);
            if (othersOpen) return;

            try
            {
                var profile = Tabs.Select(t => t.WebView?.CoreWebView2).FirstOrDefault(c => c != null)?.Profile;
                if (profile == null) return;
                // Der Ordner verschwindet erst mit dem Browser-Prozess – Cookies und Websitedaten deshalb sofort leeren
                _ = profile.ClearBrowsingDataAsync();
                profile.Delete();
                BrowserEnvironment.RenewIncognitoProfile();
            }
            catch (Exception ex)
            {
                Log.Warn("Temporäres Inkognito-Profil konnte nicht gelöscht werden", ex);
            }
        }

        #endregion
    }
}
