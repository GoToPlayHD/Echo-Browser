using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EchoBrowser.Models;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Vom Nutzer festgelegter Zugriff der Erweiterungen auf Websites. Er steht in Extensions\extension-access.json, bewusst in
    /// einer eigenen Datei: Aus settings.json verschwände er, wenn eine ältere Version von Echo sie speichert, und im Ordner
    /// der Erweiterung könnte ein Paket ihn selbst mitbringen. Wirksam wird er im Manifest von Echos Kopie
    /// (<see cref="ExtensionAccess"/>).
    /// </summary>
    public partial class ExtensionService
    {
        private sealed class SiteAccessData
        {
            /// <summary>Festlegung je Erweiterungs-ID; fehlt sie, gilt, was die Erweiterung verlangt.</summary>
            public Dictionary<string, ExtensionSiteAccess> Access { get; set; } = new();

            /// <summary>Ordner (ab dem Datenordner), in denen eine echo-manifest.json nur von Echo sein kann, siehe <see cref="CheckOnce"/>.</summary>
            public HashSet<string> Checked { get; set; } = new();
        }

        /// <summary>Beim Start arbeitet der Hintergrund damit, sonst das Fenster.</summary>
        private readonly object _siteAccessLock = new();
        private SiteAccessData? _siteAccess;
        private DataFile? _siteAccessFile;

        /// <summary>
        /// Die Datei war da, ließ sich aber nicht lesen: Dann ist unbekannt, wen der Nutzer eingeschränkt hat. Auch die Sicherung
        /// weiß das nur bis zum vorigen Start.
        /// </summary>
        private bool _isSiteAccessUnknown;

        private SiteAccessData SiteAccess
        {
            get
            {
                if (_siteAccess != null) return _siteAccess;
                _siteAccessFile = new DataFile(Path.Combine(_extensionsDirectory, "extension-access.json"), keepBackup: true);
                bool exists = File.Exists(_siteAccessFile.Path);
                var data = _siteAccessFile.LoadJson<SiteAccessData>() ?? new SiteAccessData();
                _isSiteAccessUnknown = exists && (!_siteAccessFile.WasLoaded || _siteAccessFile.WasRestored);
                data.Access = new((data.Access ?? new()).Where(e => e.Value != null), StringComparer.OrdinalIgnoreCase);
                data.Checked = new(data.Checked ?? new(), StringComparer.OrdinalIgnoreCase);
                return _siteAccess = data;
            }
        }

        private bool IsSiteAccessKnown()
        {
            lock (_siteAccessLock)
            {
                _ = SiteAccess;
                return !_isSiteAccessUnknown;
            }
        }

        private void SaveSiteAccess() => SaveJson(_siteAccessFile!, SiteAccess);

        public ExtensionSiteAccess SiteAccessOf(string extensionId) => FindSiteAccess(extensionId) ?? new ExtensionSiteAccess();

        private ExtensionSiteAccess? FindSiteAccess(string? extensionId)
        {
            lock (_siteAccessLock)
            {
                return extensionId != null && SiteAccess.Access.TryGetValue(extensionId, out var access) ? ExtensionAccess.Normalize(access.Mode, access.Sites) : null;
            }
        }

        private void ForgetSiteAccess(string extensionId)
        {
            lock (_siteAccessLock)
            {
                if (SiteAccess.Access.Remove(extensionId)) SaveSiteAccess();
            }
        }

        private void RenameSiteAccess(IReadOnlyDictionary<string, string> renamed)
        {
            lock (_siteAccessLock)
            {
                if (RenameSiteAccess(SiteAccess.Access, renamed)) SaveSiteAccess();
            }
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

        #region Mitgebrachte echo-manifest.json

        private static string CheckedName(string folder) => Path.GetRelativePath(AppPaths.DataFolder, Path.GetFullPath(folder));

        /// <summary>
        /// Neues Paket: Eine echo-manifest.json darin kann nicht von Echo sein. Bliebe sie, zeigte die Nachfrage die harmlosen
        /// Rechte aus manifest.json, und beim nächsten Start gälten die anderen. Wirft, wenn sie sich nicht entfernen lässt –
        /// dann lieber gar nicht installieren.
        /// </summary>
        private void RemoveForgedState(string manifestFolder)
        {
            File.Delete(Path.Combine(manifestFolder, ExtensionAccess.OriginalFileName));
            lock (_siteAccessLock)
            {
                if (SiteAccess.Checked.Add(CheckedName(manifestFolder))) SaveSiteAccess();
            }
        }

        /// <summary>
        /// Dasselbe für Ordner, die eine ältere Version von Echo angelegt hat, einmal je Ordner: Danach ist die Datei Echos
        /// eigene und die einzige Spur davon, was die Erweiterung ursprünglich verlangt.
        /// </summary>
        private void CheckOnce(string manifestFolder)
        {
            lock (_siteAccessLock)
            {
                if (SiteAccess.Checked.Contains(CheckedName(manifestFolder))) return;
                // Die Liste ist verloren gegangen, es gab sie aber: Dann war der Ordner sehr wahrscheinlich schon geprüft
                if (!_isSiteAccessUnknown) File.Delete(Path.Combine(manifestFolder, ExtensionAccess.OriginalFileName));
                SiteAccess.Checked.Add(CheckedName(manifestFolder));
                SaveSiteAccess();
            }
        }

        private void ForgetDeletedFolders()
        {
            lock (_siteAccessLock)
            {
                if (SiteAccess.Checked.RemoveWhere(name => !Directory.Exists(Path.Combine(AppPaths.DataFolder, name))) > 0) SaveSiteAccess();
            }
        }

        #endregion

        #region Anwenden

        /// <summary>Beim Start: Was auch immer mit einer einzelnen Erweiterung nicht stimmt, darf Echo nicht aufhalten.</summary>
        private void TryApplySiteAccess(string folder)
        {
            try
            {
                string? id = IdOfFolder(folder);
                if (id != null) RecoverSiteAccess(folder, id);
                ApplySiteAccess(folder, id);
            }
            catch (Exception ex)
            {
                Log.Warn($"Zugriff der Erweiterung konnte nicht geändert werden: {Path.GetFileName(folder)}", ex);
            }
        }

        /// <summary>
        /// Die Datei war beschädigt: Was zuletzt galt, steht noch im Manifest der Kopie. Ohne das hielte Echo die Einschränkung
        /// beim nächsten Start für aufgehoben, und ein Update bekäme alle Rechte.
        /// </summary>
        private void RecoverSiteAccess(string folder, string extensionId)
        {
            lock (_siteAccessLock)
            {
                if (IsSiteAccessKnown()) return;
                if (ExtensionAccess.Recover(folder, FindSiteAccess(extensionId)) is { } access) SiteAccess.Access[extensionId] = access;
                else SiteAccess.Access.Remove(extensionId);
                SaveSiteAccess();
            }
        }

        /// <summary>Festlegung für diese Erweiterung in ein Manifest eintragen, das WebView2 noch nicht geladen hat.</summary>
        private void ApplySiteAccess(string folder, string? extensionId)
        {
            Retry(() => CheckOnce(folder));
            if (FindSiteAccess(extensionId) is { } access) Retry(() => ExtensionAccess.Apply(folder, access));
        }

        private static bool IsLocked(Exception ex) => ex is IOException or UnauthorizedAccessException;

        /// <summary>Virenscanner halten Dateien oft nur für einen Augenblick fest – dann noch einmal versuchen.</summary>
        private static void Retry(Action action)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    action();
                    return;
                }
                catch (Exception ex) when (attempt < 4 && IsLocked(ex))
                {
                    Thread.Sleep(150 * attempt);
                }
            }
        }

        /// <returns>Muss die Erweiterung neu geladen werden?</returns>
        private static async Task<bool> ApplySiteAccessAsync(string folder, ExtensionSiteAccess access)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    // Ein gescheiterter Versuch kann das Manifest schon geändert haben
                    return ExtensionAccess.Apply(folder, access) || attempt > 1;
                }
                catch (Exception ex) when (attempt < 4 && IsLocked(ex))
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

        /// <summary>Manifest schon geändert, aber noch nicht neu geladen: Erst danach gilt der Zugriff.</summary>
        private readonly HashSet<string> _awaitingReload = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Zugriff auf Websites festlegen und sofort anwenden. <paramref name="profiles"/>: das normale Profil und, falls
        /// offen, das der Inkognito-Fenster.
        /// </summary>
        public async Task SetSiteAccessAsync(IReadOnlyList<CoreWebView2Profile> profiles, string extensionId, ExtensionSiteAccess access)
        {
            string? folder = FindExtensionFolder(extensionId);
            if (folder == null || !IsEchoCopy(folder)) return;

            var previous = SiteAccessOf(extensionId);
            var wanted = ExtensionAccess.Normalize(access.Mode, access.Sites);
            CheckOnce(folder);

            // Bis zum Neuladen vorgemerkt: Scheitert unterwegs etwas, holt es der nächste Versuch nach
            bool mustReload = !_awaitingReload.Add(extensionId);
            if (ExtensionAccess.WouldKeepGranted(folder, previous, wanted))
            {
                mustReload |= await ApplySiteAccessAsync(folder, new ExtensionSiteAccess { Mode = ExtensionSiteAccess.OnlySites, Sites = wanted.Sites });
                await ReloadAsync(profiles, extensionId);
            }

            // Erst anwenden, dann speichern: Klappt es nicht, soll die Einstellung nichts anderes behaupten
            mustReload |= await ApplySiteAccessAsync(folder, wanted);
            lock (_siteAccessLock)
            {
                if (wanted.Mode == ExtensionSiteAccess.Requested && wanted.Sites.Count == 0) SiteAccess.Access.Remove(extensionId);
                else SiteAccess.Access[extensionId] = wanted;
                SaveSiteAccess();
            }

            if (mustReload) await ReloadAsync(profiles, extensionId);
            _awaitingReload.Remove(extensionId);
        }

        #endregion

        /// <summary>Darf die Erweiterung ein Bild dieser Seite bekommen? (<see cref="ExtensionAccess.MayCapture"/>)</summary>
        public bool MayCapture(string extensionId, string? pageUrl) =>
            FindExtensionFolder(extensionId) is { } folder && ExtensionAccess.MayCapture(folder, pageUrl);

        /// <summary>Möchte die Erweiterung diese Seite lesen, darf es aber noch nicht? (siehe <see cref="ExtensionAccess"/>)</summary>
        public bool NeedsSiteConsent(string extensionId, string? pageUrl) =>
            FindExtensionFolder(extensionId) is { } folder && IsEchoCopy(folder) && ExtensionAccess.NeedsConsent(folder, pageUrl);

        /// <summary>Bisheriger Zugriff und zusätzlich diese eine Website; sonst ändert sich nichts.</summary>
        public ExtensionSiteAccess WithSite(string extensionId, string site)
        {
            var current = SiteAccessOf(extensionId);
            return ExtensionAccess.Normalize(current.Mode, current.Sites.Append(site));
        }
    }
}
