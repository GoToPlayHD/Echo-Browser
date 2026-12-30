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
using System.Windows.Threading;
using EchoBrowser.Models;
using EchoBrowser.Services;
using EchoBrowser.Views;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace EchoBrowser
{
    /// <summary>Browser-Erweiterungen: Flyout, angeheftete Erweiterungen, Installation & Verwaltung.</summary>
    public partial class MainWindow
    {
        private async void BtnExtensions_Click(object sender, RoutedEventArgs e)
        {
            if (ClosedByThisClick(popupExtensions)) return;
            await RefreshExtensionsListAsync();
            popupExtensions.IsOpen = true;
        }

        private async Task RefreshExtensionsListAsync()
        {
            try
            {
                var profile = ActiveTab?.WebView?.CoreWebView2?.Profile;
                if (profile == null)
                {
                    extensionsPanel.ShowExtensions(null);
                    return;
                }

                extensionsPanel.ShowExtensions(await ExtensionService.Instance.GetInstalledExtensionsAsync(profile));
                extensionsPanel.ShowUpdateStatus(ExtensionService.Instance.UpdateStatus);

                UpdatePinnedExtensionsToolbar();
                await RefreshExtensionManagersAsync();
            }
            catch (Exception ex)
            {
                Log.Warn("Failed to refresh extensions", ex);
            }
        }

        private async void UpdatePinnedExtensionsToolbar()
        {
            try
            {
                int version = ++_pinnedToolbarVersion;
                var profile = (ActiveTab?.WebView?.CoreWebView2 ?? Tabs.Select(t => t.WebView?.CoreWebView2).FirstOrDefault(c => c != null))?.Profile;
                if (profile == null)
                {
                    pnlPinnedExtensions.Children.Clear();
                    return;
                }

                var pinnedIds = AppSettingsService.Instance.Settings.PinnedExtensionIds;
                var extensions = pinnedIds == null || pinnedIds.Count == 0
                    ? Array.Empty<CoreWebView2BrowserExtension>()
                    : await ExtensionService.Instance.GetInstalledExtensionsAsync(profile);

                // Erst nach dem Warten leeren: Ein späterer Aufruf hat die Leiste inzwischen schon aufgebaut
                if (version != _pinnedToolbarVersion) return;
                pnlPinnedExtensions.Children.Clear();
                if (pinnedIds == null || pinnedIds.Count == 0) return;

                foreach (var extId in pinnedIds.ToList())
                {
                    var ext = extensions.FirstOrDefault(e => e.Id.Equals(extId, StringComparison.OrdinalIgnoreCase));
                    if (ext == null) continue;

                    var btn = new Button
                    {
                        Style = (Style)FindResource("IconButtonStyle"),
                        ToolTip = ext.Name,
                        Tag = ext,
                        Width = 28,
                        Height = 28,
                        Margin = new Thickness(0, 0, 2, 0)
                    };

                    string? iconPath = ExtensionService.Instance.GetExtensionIconPath(ext.Id, ext.Name);
                    if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
                    {
                        try
                        {
                            var img = new Image
                            {
                                Source = ImageFiles.Load(iconPath),
                                Width = 15,
                                Height = 15,
                                Stretch = Stretch.Uniform
                            };
                            btn.Content = img;
                        }
                        catch
                        {
                            btn.Content = CreateDefaultExtensionIcon();
                        }
                    }
                    else
                    {
                        btn.Content = CreateDefaultExtensionIcon();
                    }

                    // Left click opens extension popup GUI (or options if no popup)
                    btn.Click += (s, e) =>
                    {
                        OpenExtensionPopup(ext, btn);
                    };

                    // Context Menu for pinned icon
                    var ctx = new ContextMenu();

                    var miTitle = new MenuItem
                    {
                        Header = ext.Name,
                        FontWeight = FontWeights.Bold,
                        IsEnabled = false
                    };
                    ctx.Items.Add(miTitle);
                    ctx.Items.Add(new Separator());

                    if (ExtensionService.Instance.HasPopup(ext.Id, ext.Name))
                    {
                        var miPopup = new MenuItem { Header = Tr.Get("Ext_MenuOpenPopup") };
                        miPopup.Click += (s, e) => OpenExtensionPopup(ext, btn);
                        ctx.Items.Add(miPopup);
                    }

                    if (ExtensionService.Instance.GetDetails(ext.Id, ext.Name)?.OptionsPage is { } optionsPage)
                    {
                        var miOptions = new MenuItem { Header = Tr.Get("Ext_MenuOptions") };
                        miOptions.Click += (s, e) => AddNewTab($"chrome-extension://{ext.Id}/{optionsPage}");
                        ctx.Items.Add(miOptions);
                    }

                    var miManage = new MenuItem { Header = Tr.Get("Ext_MenuManage") };
                    miManage.Click += (s, e) => OpenExtensionManager(ext.Id);
                    ctx.Items.Add(miManage);

                    var miUnpin = new MenuItem { Header = Tr.Get("Ext_MenuUnpin") };
                    miUnpin.Click += (s, e) =>
                    {
                        AppSettingsService.Instance.Settings.PinnedExtensionIds.Remove(ext.Id);
                        AppSettingsService.Instance.Save();
                        UpdatePinnedExtensionsToolbar();
                    };
                    ctx.Items.Add(miUnpin);

                    ctx.Items.Add(new Separator());

                    var miRemove = new MenuItem { Header = Tr.Get("Ext_MenuRemove") };
                    miRemove.Click += async (s, e) => await ConfirmAndRemoveExtensionAsync(ext);
                    ctx.Items.Add(miRemove);

                    btn.ContextMenu = ctx;
                    pnlPinnedExtensions.Children.Add(btn);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Failed to update pinned extensions toolbar", ex);
            }
        }

        /// <summary>Erweiterung entfernen, vom Anheften lösen und die entpackte Kopie aufräumen.</summary>
        private async Task RemoveExtensionAsync(CoreWebView2BrowserExtension ext)
        {
            string id = ext.Id;
            CloseExtensionEverywhere(id);
            await ext.RemoveAsync();
            await ApplyToIncognitoWindowsAsync(profile => ExtensionService.Instance.RemoveFromTemporaryProfileAsync(profile, id));
            AppSettingsService.Instance.Settings.PinnedExtensionIds.Remove(id);
            AppSettingsService.Instance.Save();
            ExtensionService.Instance.ForgetExtension(id);
            await RefreshExtensionsListAsync();
        }

        /// <summary>Berechtigungen zeigen und nach Zustimmung installieren – für alle Wege, auf denen ein Paket zu Echo kommt.</summary>
        /// <param name="source">Herkunft für die Nachfrage (ID oder Dateipfad).</param>
        private async Task<(bool IsAccepted, CoreWebView2BrowserExtension? Extension)> ConfirmAndInstallAsync(
            CoreWebView2Profile profile, PreparedExtension prepared, string source)
        {
            var service = ExtensionService.Instance;
            try
            {
                string? takenOverId = service.FindTakenOver(prepared);
                var takenOver = takenOverId == null ? null
                    : (await profile.GetBrowserExtensionsAsync()).FirstOrDefault(e => e.Id.Equals(takenOverId, StringComparison.OrdinalIgnoreCase));
                if (!ThemedDialogWindow.ShowExtensionInstallPrompt(this, prepared, source, takenOver?.Name))
                {
                    service.DiscardPrepared(prepared);
                    return (false, null);
                }

                if (takenOver != null)
                {
                    await service.TryOutAsync(profile, prepared); // sonst stünde der Nutzer am Ende ganz ohne da
                    await RemoveExtensionAsync(takenOver);
                }
                else if (takenOverId != null) service.ForgetExtension(takenOverId);
            }
            catch
            {
                service.DiscardPrepared(prepared);
                throw;
            }
            return (true, await service.InstallPreparedAsync(profile, prepared,
                id => ApplyToIncognitoWindowsAsync(incognito => service.ReloadAsync(new[] { incognito }, id))));
        }

        private FrameworkElement CreateDefaultExtensionIcon()
        {
            var icon = new System.Windows.Shapes.Path { Width = 13, Height = 13, Stretch = Stretch.Uniform };
            icon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, "IconExtension");
            icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentSilverBrush");
            return icon;
        }

        private void TogglePinExtension(CoreWebView2BrowserExtension ext)
        {
            var pinned = AppSettingsService.Instance.Settings.PinnedExtensionIds;
            if (!pinned.Remove(ext.Id))
            {
                pinned.Add(ext.Id);
            }
            AppSettingsService.Instance.Save();
            UpdatePinnedExtensionsToolbar();
            _ = RefreshExtensionManagersAsync();
        }

        private void InitializeExtensionsPanel()
        {
            extensionsPanel.PinToggleRequested += TogglePinExtension;
            extensionsPanel.OpenSettingsRequested += ext => OpenExtensionManager(ext.Id);
            extensionsPanel.OpenPopupRequested += ext =>
            {
                // Unter dem Knopf der Symbolleiste: Die Zeile im Flyout gibt es gleich nicht mehr
                popupExtensions.IsOpen = false;
                OpenExtensionPopup(ext, btnExtensions);
            };
            extensionsPanel.EnableRequested += async (ext, enable) => await SetExtensionEnabledAsync(ext, enable);
            extensionsPanel.RemoveRequested += async ext => await ConfirmAndRemoveExtensionAsync(ext);
            extensionsPanel.ManageAllRequested += () => OpenExtensionManager();
            extensionsPanel.OpenWebStoreRequested += () =>
            {
                popupExtensions.IsOpen = false;
                AddNewTab("https://chromewebstore.google.com/");
            };
            extensionsPanel.CheckUpdatesRequested += async () =>
            {
                if (CanManageExtensions()) await CheckExtensionUpdatesAsync(interactive: true);
            };
        }

        // Für alle Fenster gemeinsam: Erweiterungs-Updates kurz nach dem Start, danach alle 24 Stunden
        private static DispatcherTimer? _extensionUpdateTimer;

        private void StartExtensionUpdateChecks()
        {
            if (_isIncognito || _extensionUpdateTimer != null) return;

            _extensionUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
            _extensionUpdateTimer.Tick += async (s, e) =>
            {
                _extensionUpdateTimer.Interval = TimeSpan.FromHours(24);
                var window = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(w => !w.IsIncognito && w.IsLoaded);
                if (window != null)
                {
                    // Automatisch nie mit Dialog: Updates mit neuen Rechten warten auf »Nach Updates suchen«
                    await window.CheckExtensionUpdatesAsync(interactive: false);
                }
            };
            _extensionUpdateTimer.Start();
        }

        /// <summary>
        /// Neue Versionen suchen und für den nächsten Start vormerken (Services/ExtensionService.Updates.cs).
        /// Interaktiv fragt bei neuen Berechtigungen nach, sonst zählen solche Updates nur als »wartet auf Zustimmung«.
        /// </summary>
        private async Task CheckExtensionUpdatesAsync(bool interactive)
        {
            var profile = (ActiveTab?.WebView?.CoreWebView2 ?? Tabs.Select(t => t.WebView?.CoreWebView2).FirstOrDefault(c => c != null))?.Profile;
            if (profile == null) return;

            var service = ExtensionService.Instance;
            var check = service.CheckForUpdatesAsync(profile,
                interactive ? update => ThemedDialogWindow.ShowExtensionUpdatePrompt(this, update) : null);
            extensionsPanel.ShowUpdateStatus(service.UpdateStatus);
            await RefreshExtensionManagersAsync();
            await check;
            extensionsPanel.ShowUpdateStatus(service.UpdateStatus);
            await RefreshExtensionManagersAsync();
        }

        private async Task InstallExtensionFromFileAsync()
        {
            if (!CanManageExtensions()) return;
            var profile = ActiveTab?.WebView?.CoreWebView2?.Profile;
            if (profile == null)
            {
                ThemedDialogWindow.ShowMessage(this, Tr.Get("Ext_Title"), Tr.Get("Ext_ProfileNotReady"), MessageBoxImage.Warning);
                return;
            }

            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = Tr.Get("Ext_SelectCrxFile"),
                Filter = $"{Tr.Get("Ext_CrxFileFilter")} (*.crx)|*.crx|{Tr.Get("Common_AllFiles")} (*.*)|*.*"
            };

            if (dlg.ShowDialog() == true)
            {
                try
                {
                    // Erst entpacken: Die Nachfrage zeigt die Berechtigungen aus dem Manifest
                    var prepared = await Task.Run(() => ExtensionService.Instance.PrepareFromCrx(dlg.FileName));
                    var (isAccepted, ext) = await ConfirmAndInstallAsync(profile, prepared, dlg.FileName);
                    if (!isAccepted) return;
                    ThemedDialogWindow.ShowExtensionInstalledSuccess(this, ext?.Name ?? prepared.Name, ext?.Id);
                    await RefreshExtensionsListAsync();
                }
                catch (Exception ex)
                {
                    ThemedDialogWindow.ShowMessage(this, Tr.Get("Ext_InstallFailedTitle"), Tr.Format("Ext_InstallError", ex.Message), MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// Installieren, Entfernen und Ein-/Ausschalten nur in normalen Fenstern: Im Inkognito-Fenster würde es nur
        /// das temporäre bzw. InPrivate-Profil betreffen – und Entfernen löschte die Dateien auch für normale Fenster.
        /// </summary>
        private bool CanManageExtensions()
        {
            if (!_isIncognito) return true;
            ThemedDialogWindow.ShowMessage(this, Tr.Get("Ext_Title"), Tr.Get("Ext_ManageInNormalWindow"));
            return false;
        }

        /// <summary>
        /// Offene Inkognito-Fenster teilen sich ein eigenes Profil mit eigenen Kopien der Erweiterungen. Verwalten lassen sie
        /// sich nur im normalen Fenster – also gilt, was dort geschieht, auch für sie.
        /// </summary>
        private static async Task ApplyToIncognitoWindowsAsync(Func<CoreWebView2Profile, Task> change)
        {
            var windows = Application.Current.Windows.OfType<MainWindow>().Where(w => w._incognitoWithExtensions).ToList();
            var profile = windows.SelectMany(w => w.Tabs).Select(t => t.WebView?.CoreWebView2).FirstOrDefault(c => c != null)?.Profile;
            if (profile == null) return;
            try
            {
                await change(profile);
                foreach (var window in windows) window.UpdatePinnedExtensionsToolbar();
            }
            catch (Exception ex)
            {
                Log.Warn("Erweiterung konnte im Inkognito-Profil nicht geändert werden", ex);
            }
        }

        private async Task ConfirmAndRemoveExtensionAsync(CoreWebView2BrowserExtension ext)
        {
            if (!CanManageExtensions()) return;
            if (!ThemedDialogWindow.ShowExtensionRemovePrompt(this, ext.Name)) return;

            try
            {
                await RemoveExtensionAsync(ext);
            }
            catch (Exception ex)
            {
                ThemedDialogWindow.ShowMessage(this, Tr.Get("Ext_Title"), Tr.Format("Ext_RemoveError", ex.Message), MessageBoxImage.Error);
            }
        }

        private async Task SetExtensionEnabledAsync(CoreWebView2BrowserExtension ext, bool enable)
        {
            try
            {
                if (CanManageExtensions())
                {
                    if (!enable) CloseExtensionEverywhere(ext.Id);
                    await ext.EnableAsync(enable);
                    ExtensionService.Instance.RememberEnabled(ext.Id, enable);
                    await ApplyToIncognitoWindowsAsync(profile => ExtensionService.Instance.EnableInTemporaryProfileAsync(profile, ext.Id, enable));
                }
            }
            catch (Exception ex)
            {
                ThemedDialogWindow.ShowMessage(this, Tr.Get("Ext_Title"), Tr.Format("Ext_ToggleError", ex.Message), MessageBoxImage.Warning);
            }
            // Auch wenn es nicht geklappt hat: Der Schalter soll den wirklichen Stand zeigen
            await RefreshExtensionsListAsync();
        }

    }
}
