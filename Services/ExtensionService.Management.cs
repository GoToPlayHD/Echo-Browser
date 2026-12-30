using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using EchoBrowser.Models;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser.Services
{
    /// <summary>Angaben zu einer Erweiterung für die Seite echo://extensions (aus dem unveränderten Manifest).</summary>
    public sealed record ExtensionDetails(
        string Description,
        string Version,
        bool HasPopup,
        bool HasSidePanel,
        string? OptionsPage,
        string RequestedSites,
        IReadOnlyList<string> SiteList,
        IReadOnlyList<string> Permissions,
        string? StoreId,
        bool CanChangeAccess,
        bool WantsActiveTab);

    /// <summary>
    /// Einstellungen je Erweiterung: Zugriff auf Websites, Inkognito, Neuladen. Alles gilt für Echos eigene Kopie der
    /// Erweiterung; vom Nutzer selbst geladene Ordner werden nie verändert.
    /// </summary>
    public partial class ExtensionService
    {
        /// <summary>Hat Echo diese Kopie selbst angelegt (Extensions\)? Nur dann darf es Dateien darin ändern.</summary>
        internal bool IsEchoCopy(string folder) => IsInside(_extensionsDirectory, Path.GetFullPath(folder));

        /// <summary>
        /// Erweiterung neu laden: WebView2 liest Manifest und Dateien erneut, gespeicherte Daten bleiben. Der Ordner und
        /// damit die ID ändern sich nicht.
        /// </summary>
        public async Task ReloadAsync(IReadOnlyList<CoreWebView2Profile> profiles, string extensionId)
        {
            string? folder = FindExtensionFolder(extensionId);
            if (folder == null) return;

            bool isDisabled = AppSettingsService.Instance.Settings.DisabledExtensionIds.Contains(extensionId);
            foreach (var profile in profiles)
            {
                bool isPresent = (await profile.GetBrowserExtensionsAsync()).Any(e => e.Id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));
                if (!isPresent) continue;
                var ext = await profile.AddBrowserExtensionAsync(folder);
                if (isDisabled) await ext.EnableAsync(false);
            }
            ExtensionCompat.MarkServiceWorkerRegistered(folder);
        }

        public static bool IsAllowedInIncognito(string extensionId) =>
            !AppSettingsService.Instance.Settings.ExtensionsBlockedInIncognito.Contains(extensionId, StringComparer.OrdinalIgnoreCase);

        public static void RememberIncognito(string extensionId, bool isAllowed)
        {
            var blocked = AppSettingsService.Instance.Settings.ExtensionsBlockedInIncognito;
            blocked.RemoveAll(id => id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));
            if (!isAllowed) blocked.Add(extensionId);
            AppSettingsService.Instance.Save();
        }

        /// <summary>Erweiterung entfernt: was der Nutzer für sie eingestellt hatte, gilt nicht für eine spätere Neuinstallation.</summary>
        private void ForgetPreferences(string extensionId)
        {
            ForgetSiteAccess(extensionId);

            var settings = AppSettingsService.Instance.Settings;
            bool changed = false;
            foreach (var list in new[] { settings.ExtensionsBlockedInIncognito, settings.KeepOpenExtensionPopupIds })
            {
                changed |= list.RemoveAll(id => id.Equals(extensionId, StringComparison.OrdinalIgnoreCase)) > 0;
            }
            if (changed) AppSettingsService.Instance.Save();
        }

        /// <summary>Seite für die Seitenleiste (Manifest »side_panel«), falls die Erweiterung eine mitbringt.</summary>
        public string? GetSidePanelPage(string extensionId, string? extensionName = null)
        {
            string? folder = FindExtensionFolder(extensionId, extensionName);
            if (folder == null) return null;
            using var manifest = ParseManifest(folder);
            return manifest == null ? null : GetNestedString(manifest.RootElement, "side_panel", "default_path");
        }

        public ExtensionDetails? GetDetails(string extensionId, string? extensionName = null)
        {
            string? folder = FindExtensionFolder(extensionId, extensionName);
            if (folder == null) return null;
            using var manifest = ParseOriginalManifest(folder);
            if (manifest == null) return null;

            var root = manifest.RootElement;
            var summary = ExtensionPermissions.Describe(root);
            string? popup = GetPopupFromManifest(root);
            string? options = GetExtensionOptionsPage(extensionId, extensionName);
            return new ExtensionDetails(
                ResolveText(folder, root, "description") ?? "",
                root.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String ? version.GetString()! : "",
                popup != null,
                GetNestedString(root, "side_panel", "default_path") != null,
                options != popup ? options : null, // ohne eigene Optionsseite ist es nur wieder das Popup
                ExtensionAccess.RequestedKind(root),
                summary.Sites,
                ExtensionPermissions.Lines(summary with { AllSites = false, Sites = Array.Empty<string>() }),
                GetStoreId(folder),
                IsEchoCopy(folder),
                ExtensionPermissions.HasPermission(root, "activeTab"));
        }
    }
}
