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

        #region Zugriff auf Websites

        public static ExtensionSiteAccess SiteAccessOf(string extensionId) =>
            AppSettingsService.Instance.Settings.ExtensionSiteAccess.TryGetValue(extensionId, out var access) && access != null
                ? ExtensionAccess.Normalize(access.Mode, access.Sites)
                : new ExtensionSiteAccess();

        /// <summary>Beim Start: Was auch immer mit einer einzelnen Erweiterung nicht stimmt, darf Echo nicht aufhalten.</summary>
        private void TryApplySiteAccess(string folder)
        {
            try
            {
                if (IdOfFolder(folder) is not { } id) return;
                RestoreForgottenChoice(folder, id);
                var access = SiteAccessOf(id);
                ExtensionAccess.Apply(folder, access);
                // Nach einem Update der Erweiterung ist der Ordner neu
                if (File.Exists(Path.Combine(folder, ExtensionAccess.OriginalFileName))) WriteChoice(folder, access);
            }
            catch (Exception ex)
            {
                Log.Warn($"Zugriff der Erweiterung konnte nicht geändert werden: {Path.GetFileName(folder)}", ex);
            }
        }

        private const string ChoiceFileName = "echo-access.json";

        private static void WriteChoice(string folder, ExtensionSiteAccess access)
        {
            string path = Path.Combine(folder, ChoiceFileName), json = JsonSerializer.Serialize(access);
            if (!File.Exists(path) || File.ReadAllText(path) != json) AtomicFile.WriteAllText(path, json);
        }

        /// <summary>
        /// Eine ältere Version von Echo kennt die Einstellung nicht und wirft sie beim Speichern weg. Dann gilt, was neben dem
        /// Manifest steht – sonst bekäme die Erweiterung unbemerkt wieder vollen Zugriff.
        /// </summary>
        private static void RestoreForgottenChoice(string folder, string extensionId)
        {
            string path = Path.Combine(folder, ChoiceFileName);
            var saved = AppSettingsService.Instance.Settings.ExtensionSiteAccess;
            if (saved.ContainsKey(extensionId) || !File.Exists(path) || !File.Exists(Path.Combine(folder, ExtensionAccess.OriginalFileName))) return;
            if (JsonSerializer.Deserialize<ExtensionSiteAccess>(File.ReadAllText(path)) is not { } choice) return;
            saved[extensionId] = ExtensionAccess.Normalize(choice.Mode, choice.Sites);
            AppSettingsService.Instance.Save();
        }

        /// <summary>Virenscanner halten Dateien oft nur für einen Augenblick fest – dann noch einmal versuchen.</summary>
        private static async Task<bool> ApplySiteAccessAsync(string folder, ExtensionSiteAccess access)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return ExtensionAccess.Apply(folder, access);
                }
                catch (IOException) when (attempt < 4)
                {
                    await Task.Delay(150 * attempt);
                }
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

            var wanted = ExtensionAccess.Normalize(access.Mode, access.Sites);
            bool isDefault = wanted.Mode == ExtensionSiteAccess.Requested && wanted.Sites.Count == 0;

            // Erst anwenden, dann speichern: Klappt es nicht, soll die Einstellung nichts anderes behaupten
            bool changed = await ApplySiteAccessAsync(folder, wanted);
            var saved = AppSettingsService.Instance.Settings.ExtensionSiteAccess;
            if (isDefault) saved.Remove(extensionId);
            else saved[extensionId] = wanted;
            AppSettingsService.Instance.Save();
            if (isDefault) File.Delete(Path.Combine(folder, ChoiceFileName));
            else WriteChoice(folder, wanted);

            if (changed) await ReloadAsync(profiles, extensionId);
        }

        /// <summary>Darf die Erweiterung ein Bild dieser Seite bekommen? (<see cref="ExtensionAccess.MayCapture"/>)</summary>
        public bool MayCapture(string extensionId, string? pageUrl) =>
            FindExtensionFolder(extensionId) is { } folder && ExtensionAccess.MayCapture(folder, pageUrl);

        /// <summary>Möchte die Erweiterung diese Seite lesen, darf es aber noch nicht? (siehe <see cref="ExtensionAccess"/>)</summary>
        public bool NeedsSiteConsent(string extensionId, string? pageUrl) =>
            FindExtensionFolder(extensionId) is { } folder && IsEchoCopy(folder) && ExtensionAccess.NeedsConsent(folder, pageUrl);

        /// <summary>Bisheriger Zugriff und zusätzlich diese eine Website; sonst ändert sich nichts.</summary>
        public static ExtensionSiteAccess WithSite(string extensionId, string site)
        {
            var current = SiteAccessOf(extensionId);
            return ExtensionAccess.Normalize(current.Mode, current.Sites.Append(site));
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
                IsEchoCopy(folder),
                ExtensionPermissions.HasPermission(root, "activeTab"));
        }
    }
}
