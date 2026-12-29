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
        bool CanChangeAccess);

    /// <summary>
    /// Einstellungen je Erweiterung: Zugriff auf Websites, Inkognito, Neuladen. Alles gilt für Echos eigene Kopie der
    /// Erweiterung; vom Nutzer selbst geladene Ordner werden nie verändert.
    /// </summary>
    public partial class ExtensionService
    {
        /// <summary>Hat Echo diese Kopie selbst angelegt (Extensions\)? Nur dann darf es Dateien darin ändern.</summary>
        internal bool IsEchoCopy(string folder) => IsInside(_extensionsDirectory, Path.GetFullPath(folder));

        #region Zugriff auf Websites

        public static ExtensionSiteAccess SiteAccessOf(string extensionId) =>
            AppSettingsService.Instance.Settings.ExtensionSiteAccess.TryGetValue(extensionId, out var access) && access != null
                ? ExtensionAccess.Normalize(access.Mode, access.Sites)
                : new ExtensionSiteAccess();

        private static bool TryApplySiteAccess(string folder, string? extensionId = null)
        {
            try
            {
                extensionId ??= Instance.IdOfFolder(folder);
                return ExtensionAccess.Apply(folder, extensionId == null ? null : SiteAccessOf(extensionId));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Zugriff der Erweiterung konnte nicht geändert werden: {Path.GetFileName(folder)}", ex);
                return false;
            }
        }

        private string? IdOfFolder(string folder)
        {
            lock (_indexLock)
            {
                return FolderIndex.FirstOrDefault(e => e.Value.Equals(folder, StringComparison.OrdinalIgnoreCase)).Key;
            }
        }

        /// <summary>
        /// Zugriff auf Websites festlegen und sofort anwenden. <paramref name="profiles"/>: das normale Profil und, falls
        /// offen, das der Inkognito-Fenster.
        /// </summary>
        public async Task SetSiteAccessAsync(IReadOnlyList<CoreWebView2Profile> profiles, string extensionId, ExtensionSiteAccess access)
        {
            string? folder = FindExtensionFolder(extensionId);
            if (folder == null || !IsEchoCopy(folder)) return;

            var saved = AppSettingsService.Instance.Settings.ExtensionSiteAccess;
            var wanted = ExtensionAccess.Normalize(access.Mode, access.Sites);
            if (wanted.Mode == ExtensionSiteAccess.Requested) saved.Remove(extensionId);
            else saved[extensionId] = wanted;
            AppSettingsService.Instance.Save();

            if (TryApplySiteAccess(folder, extensionId)) await ReloadAsync(profiles, extensionId);
        }

        /// <summary>Möchte die Erweiterung diese Seite lesen, darf es aber noch nicht? (siehe <see cref="ExtensionAccess"/>)</summary>
        public bool NeedsSiteConsent(string extensionId, string? pageUrl) =>
            FindExtensionFolder(extensionId) is { } folder && IsEchoCopy(folder) && ExtensionAccess.NeedsConsent(folder, pageUrl);

        /// <summary>Bisheriger Zugriff und zusätzlich diese Website – was die Erweiterung schon darf, bleibt erhalten.</summary>
        public ExtensionSiteAccess WithSite(string extensionId, string site)
        {
            var current = SiteAccessOf(extensionId);
            IEnumerable<string> sites = current.Mode == ExtensionSiteAccess.Requested
                ? GetDetails(extensionId)?.SiteList ?? Array.Empty<string>()
                : current.Sites;
            return ExtensionAccess.Normalize(ExtensionSiteAccess.OnlySites, sites.Append(site));
        }

        internal static bool RenameSiteAccess(Dictionary<string, ExtensionSiteAccess> access, IReadOnlyDictionary<string, string> renamed)
        {
            bool changed = false;
            foreach (var (oldId, newId) in renamed)
            {
                if (!access.Remove(oldId, out var value)) continue;
                access[newId] = value;
                changed = true;
            }
            return changed;
        }

        #endregion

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
        private static void ForgetPreferences(string extensionId)
        {
            var settings = AppSettingsService.Instance.Settings;
            bool changed = settings.ExtensionSiteAccess.Remove(extensionId);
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
                IsEchoCopy(folder));
        }
    }
}
