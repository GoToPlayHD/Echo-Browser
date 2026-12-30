using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using EchoBrowser.Models;
using EchoBrowser.Services;
using EchoBrowser.Views;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser
{
    /// <summary>Verwaltung der Erweiterungen auf echo://extensions: Stand für die Seite und ihre Nachrichten.</summary>
    public partial class MainWindow
    {
        /// <summary>Größere Symbole bremsen die Seite nur aus; dann zeigt sie das allgemeine Symbol.</summary>
        private const int MaxIconBytes = 256 * 1024;

        private void RegisterExtensionManagerMessages()
        {
            _webMessageRouter.Register("extensionSet", OnExtensionSetMessage);
            _webMessageRouter.Register("extensionAccess", OnExtensionAccessMessage);
            _webMessageRouter.Register("extensionAction", OnExtensionActionMessage);
        }

        /// <summary>Verwaltungsseite öffnen, bei Bedarf gleich an einer Erweiterung.</summary>
        private void OpenExtensionManager(string? extensionId = null)
        {
            popupExtensions.IsOpen = false;
            string url = extensionId == null ? ExtensionManagerPage.Url : ExtensionManagerPage.UrlFor(extensionId);
            var open = Tabs.FirstOrDefault(t => InternalPages.Is(t.Url, InternalPages.Extensions));
            if (open?.WebView?.CoreWebView2 is { } core)
            {
                SelectTab(open);
                NavigateTab(open, core, url);
            }
            else
            {
                AddNewTab(url, title: Tr.Get("Ext_Title"));
            }
        }

        private IReadOnlyList<CoreWebView2BrowserExtension> _knownExtensions = Array.Empty<CoreWebView2BrowserExtension>();

        private object DescribeExtensions()
        {
            var settings = AppSettingsService.Instance.Settings;
            return new
            {
                readOnly = _isIncognito,
                incognitoAllowed = settings.AllowExtensionsInIncognito,
                updateStatus = Views.Popups.ExtensionsPanel.UpdateText(ExtensionService.Instance.UpdateStatus),
                items = _knownExtensions.Select(ext =>
                {
                    var details = ExtensionService.Instance.GetDetails(ext.Id, ext.Name);
                    return new
                    {
                        id = ext.Id,
                        name = ExtensionPermissions.Clean(ext.Name),
                        version = details?.Version ?? "",
                        description = details == null ? "" : ExtensionPermissions.CleanText(details.Description, 400),
                        icon = IconDataUri(ext),
                        enabled = ext.IsEnabled,
                        pinned = settings.PinnedExtensionIds.Contains(ext.Id),
                        docked = IsDockedByDefault(ext.Id),
                        incognito = ExtensionService.IsAllowedInIncognito(ext.Id),
                        hasPopup = details?.HasPopup == true,
                        hasOptions = details?.OptionsPage != null,
                        requested = details?.RequestedSites ?? "none",
                        requestedSites = (details?.SiteList ?? Array.Empty<string>()).Select(s => ExtensionPermissions.Clean(s, keepEnd: true)),
                        permissions = details?.Permissions ?? Array.Empty<string>(),
                        access = ExtensionService.Instance.SiteAccessOf(ext.Id),
                        canChange = details?.CanChangeAccess == true,
                        wantsActiveTab = details?.WantsActiveTab == true,
                        inStore = details?.StoreId != null
                    };
                }).ToList()
            };
        }

        private static string? IconDataUri(CoreWebView2BrowserExtension ext)
        {
            try
            {
                string? path = ExtensionService.Instance.GetExtensionIconPath(ext.Id, ext.Name, preferLarge: true);
                if (path == null || new FileInfo(path).Length > MaxIconBytes) return null;
                string type = Path.GetExtension(path).ToLowerInvariant() switch { ".jpg" or ".jpeg" => "jpeg", ".webp" => "webp", ".gif" => "gif", _ => "png" };
                return $"data:image/{type};base64,{Convert.ToBase64String(File.ReadAllBytes(path))}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Offene Verwaltungsseiten aller Fenster auf den neuen Stand bringen.</summary>
        private static async Task RefreshExtensionManagersAsync()
        {
            foreach (var window in Application.Current.Windows.OfType<MainWindow>().ToList())
            {
                foreach (var tab in window.Tabs.Where(t => InternalPages.Is(t.Url, InternalPages.Extensions)).ToList())
                {
                    if (tab.WebView?.CoreWebView2 is not { IsSuspended: false } core || !InternalPages.Is(core.Source, InternalPages.Extensions)) continue;
                    await window.LoadKnownExtensionsAsync(core.Profile);
                    await core.ExecuteScriptAsync($"window.onExtensionsChanged && window.onExtensionsChanged({JsonSerializer.Serialize(window.DescribeExtensions())});");
                }
            }
        }

        private async Task LoadKnownExtensionsAsync(CoreWebView2Profile profile) =>
            _knownExtensions = await ExtensionService.Instance.GetInstalledExtensionsAsync(profile);

        private CoreWebView2BrowserExtension? KnownExtension(WebMessageContext ctx) =>
            ctx.GetString("id") is { } id ? _knownExtensions.FirstOrDefault(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) : null;

        private async Task OnExtensionSetMessage(WebMessageContext ctx)
        {
            if (KnownExtension(ctx) is not { } ext || !ctx.TryGet("value", out var value) || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return;
            if (_isIncognito) return;
            bool isOn = value.GetBoolean();
            switch (ctx.GetString("key"))
            {
                case "enabled":
                    await SetExtensionEnabledAsync(ext, isOn);
                    break;
                case "pinned":
                    if (AppSettingsService.Instance.Settings.PinnedExtensionIds.Contains(ext.Id) != isOn) TogglePinExtension(ext);
                    break;
                case "docked":
                    SetDockedByDefault(ext.Id, isOn);
                    break;
                case "incognito":
                    ExtensionService.RememberIncognito(ext.Id, isOn);
                    await ApplyToIncognitoWindowsAsync(profile => isOn
                        ? ExtensionService.Instance.EnableInTemporaryProfileAsync(profile, ext.Id, ext.IsEnabled)
                        : ExtensionService.Instance.RemoveFromTemporaryProfileAsync(profile, ext.Id));
                    break;
            }
            await RefreshExtensionManagersAsync();
        }

        private async Task OnExtensionAccessMessage(WebMessageContext ctx)
        {
            if (_isIncognito || KnownExtension(ctx) is not { } ext) return;
            var sites = ctx.TryGet("sites", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Take(200).Select(s => s.ValueKind == JsonValueKind.String ? s.GetString() : null).ToList()
                : new List<string?>();
            if (await ChangeSiteAccessAsync(ext.Id, ExtensionAccess.Normalize(ctx.GetString("mode"), sites))) await ctx.CallPageAsync("onExtensionAccessSaved");
        }

        private async Task OnExtensionActionMessage(WebMessageContext ctx)
        {
            switch (ctx.GetString("action"))
            {
                case "manage": OpenExtensionManager(); return;
                case "install": await InstallExtensionFromFileAsync(); return;
                case "openStore": AddNewTab("https://chromewebstore.google.com/"); return;
                case "incognitoSettings": OpenSettingsSection("section-privacy"); return;
                case "checkUpdates":
                    if (!CanManageExtensions()) return;
                    await CheckExtensionUpdatesAsync(interactive: true);
                    return;
            }

            if (KnownExtension(ctx) is not { } ext) return;
            var details = ExtensionService.Instance.GetDetails(ext.Id, ext.Name);
            switch (ctx.GetString("action"))
            {
                case "options" when details?.OptionsPage != null:
                    AddNewTab($"chrome-extension://{ext.Id}/{details.OptionsPage}");
                    break;
                case "store" when ExtensionService.IsValidExtensionId(details?.StoreId):
                    AddNewTab($"https://chromewebstore.google.com/detail/{details!.StoreId}");
                    break;
                case "remove":
                    await ConfirmAndRemoveExtensionAsync(ext);
                    break;
                case "reload" when CanManageExtensions():
                    CloseExtensionEverywhere(ext.Id);
                    await ExtensionService.Instance.ReloadAsync(ExtensionProfiles(), ext.Id);
                    await RefreshExtensionsListAsync();
                    break;
            }
        }

        /// <summary>Zugriff auf Websites ändern; offene Oberflächen der Erweiterung laden danach neu.</summary>
        private async Task<bool> ChangeSiteAccessAsync(string extensionId, ExtensionSiteAccess access)
        {
            bool isSaved = false;
            try
            {
                CloseExtensionEverywhere(extensionId);
                await ExtensionService.Instance.SetSiteAccessAsync(ExtensionProfiles(), extensionId, access);
                isSaved = true;
            }
            catch (Exception ex)
            {
                Log.Warn("Zugriff der Erweiterung konnte nicht geändert werden", ex);
                ThemedDialogWindow.ShowMessage(this, Tr.Get("Ext_Title"), Tr.Format("Ext_AccessError", ex.Message), MessageBoxImage.Warning);
            }
            await RefreshExtensionsListAsync();
            return isSaved;
        }

        /// <summary>Das normale Profil und das der offenen Inkognito-Fenster mit Erweiterungen.</summary>
        private static List<CoreWebView2Profile> ExtensionProfiles() =>
            Application.Current.Windows.OfType<MainWindow>()
                .Where(w => !w._isIncognito || w._incognitoWithExtensions)
                .GroupBy(w => w._isIncognito)
                .Select(g => g.SelectMany(w => w.Tabs).Select(t => t.WebView?.CoreWebView2).FirstOrDefault(c => c != null)?.Profile)
                .OfType<CoreWebView2Profile>().ToList();
    }
}
