using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace EchoBrowser.Services
{
    /// <summary>Entpackte, noch nicht installierte Erweiterung (siehe <see cref="ExtensionService.PrepareFromCrx"/>).</summary>
    /// <param name="RootFolder">Von Echo angelegter Ordner unter Extensions\ (wird bei Abbruch gelöscht).</param>
    /// <param name="ManifestFolder">Ordner mit der manifest.json, darin oder eine Ebene tiefer.</param>
    /// <param name="StoreId">Durch die Signatur belegte Erweiterungs-ID (für Updates), null bei unsignierten Paketen.</param>
    /// <param name="Origin">Ergebnis der Signaturprüfung (siehe <see cref="CrxPackage"/>).</param>
    /// <param name="KeyId">ID, die WebView2 wegen »key« im Manifest vergibt; den kann jeder abschreiben. Null: neue ID aus dem Ordner.</param>
    public sealed record PreparedExtension(
        string RootFolder,
        string ManifestFolder,
        string Name,
        string? Version,
        ExtensionPermissionSummary Permissions,
        string? StoreId = null,
        CrxOrigin Origin = CrxOrigin.Unsigned,
        string? KeyId = null);

    public partial class ExtensionService
    {
        private static ExtensionService? _instance;
        public static ExtensionService Instance => _instance ??= new ExtensionService();

        private readonly string _extensionsDirectory;

        private ExtensionService()
        {
            _extensionsDirectory = Path.Combine(AppPaths.DataFolder, "Extensions");
            Directory.CreateDirectory(_extensionsDirectory);
        }

        /// <summary>
        /// .crx entpacken und das Manifest lesen, aber noch nicht installieren: Der Nutzer soll vorher sehen,
        /// worauf die Erweiterung zugreifen darf. Danach <see cref="InstallPreparedAsync"/> oder <see cref="DiscardPrepared"/>.
        /// </summary>
        /// <param name="parentDirectory">Wohin entpacken; Standard Extensions\, für Updates der Zwischenordner.</param>
        public PreparedExtension PrepareFromCrx(string crxPath, string? parentDirectory = null)
        {
            if (!File.Exists(crxPath))
                throw new FileNotFoundException(Tr.Get("Ext_ErrorCrxNotFound"), crxPath);

            string extName = Path.GetFileNameWithoutExtension(crxPath);
            string targetFolder = Path.Combine(parentDirectory ?? _extensionsDirectory, $"{extName}_{Guid.NewGuid():N}");
            try
            {
                var package = ExtractCrx(crxPath, targetFolder);

                string manifestFolder = FindManifestDirectory(targetFolder)
                    ?? throw new InvalidOperationException(Tr.Get("Ext_ErrorManifestMissingUnpacked"));

                // Chromium lehnt entpackte Erweiterungen mit "_"-Ordnern ab (z.B. _metadata aus dem Web Store)
                SanitizeUnpackedExtension(manifestFolder);
                RemoveForgedState(manifestFolder);

                string manifestPath = Path.Combine(manifestFolder, "manifest.json");
                ExtensionManifest.Normalize(manifestPath);
                using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
                var root = manifest.RootElement;
                var prepared = new PreparedExtension(
                    targetFolder,
                    manifestFolder,
                    ResolveDisplayName(manifestFolder, root) ?? extName,
                    root.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String ? version.GetString() : null,
                    ExtensionPermissions.Describe(root),
                    package.ExtensionId,
                    package.Origin,
                    ExtensionManifest.IdFromKey(root));

                // Ändert nur den Service Worker, nicht die Berechtigungen
                ExtensionCompat.Apply(manifestFolder);
                return prepared;
            }
            catch
            {
                DeleteExtractedFolder(targetFolder);
                throw;
            }
        }

        /// <summary>
        /// ID der installierten Erweiterung, an deren Stelle dieses Paket träte, ohne dass seine Signatur es dazu berechtigt.
        /// WebView2 gäbe ihm deren gespeicherte Daten und Rechte – vorher muss sie also weg.
        /// </summary>
        public string? FindTakenOver(PreparedExtension prepared)
        {
            if (prepared.KeyId == null || prepared.KeyId == prepared.StoreId) return null;
            lock (_indexLock) return FolderIndex.ContainsKey(prepared.KeyId) ? prepared.KeyId : null;
        }

        /// <summary>
        /// Wirft, wenn WebView2 das Paket ablehnt – zu prüfen, bevor eine andere Erweiterung ihm weicht. Die Probe läuft ohne
        /// »key«, also unter eigener ID und ohne fremde Daten, und mit leerem Hintergrund: Er finge sonst schon an zu arbeiten.
        /// </summary>
        public async Task TryOutAsync(CoreWebView2Profile profile, PreparedExtension prepared)
        {
            string path = Path.Combine(prepared.ManifestFolder, "manifest.json");
            string text = File.ReadAllText(path);
            var empty = new[] { ExtensionManifest.EmptyScript, ExtensionManifest.EmptyPage }.Select(name => Path.Combine(prepared.ManifestFolder, name)).ToList();
            AtomicFile.WriteAllText(path, ExtensionManifest.ForTryOut(prepared.ManifestFolder));
            try
            {
                foreach (string file in empty) File.WriteAllText(file, "");
                await (await profile.AddBrowserExtensionAsync(prepared.ManifestFolder)).RemoveAsync();
            }
            finally
            {
                AtomicFile.WriteAllText(path, text);
                foreach (string file in empty) File.Delete(file);
            }
        }

        /// <summary>Nach Zustimmung des Nutzers: vorbereitete Erweiterung ins Profil laden.</summary>
        /// <param name="reloadElsewhere">Lädt eine Erweiterung in den anderen Profilen neu, in denen sie gerade läuft.</param>
        public async Task<CoreWebView2BrowserExtension?> InstallPreparedAsync(CoreWebView2Profile profile, PreparedExtension prepared, Func<string, Task> reloadElsewhere)
        {
            try
            {
                // Neue Kopie einer Erweiterung, die schon da ist: Was der Nutzer für sie festgelegt hat, gilt von Anfang an
                string? replaced = null;
                if (prepared.KeyId != null)
                {
                    await Task.Run(() => ApplySiteAccess(prepared.ManifestFolder, prepared.KeyId));
                    lock (_indexLock) replaced = FolderIndex.GetValueOrDefault(prepared.KeyId);
                }

                var ext = await profile.AddBrowserExtensionAsync(prepared.ManifestFolder);
                RememberExtensionFolder(ext, prepared.ManifestFolder);
                if (replaced != null && ext != null && ext.Id == prepared.KeyId)
                {
                    ForgetUpdateData(replaced);
                    await reloadElsewhere(ext.Id); // Inkognito-Fenster arbeiten sonst noch mit den Dateien der alten Kopie
                    DeleteCopy(replaced);
                }
                if (prepared.StoreId != null) RememberStoreId(prepared.ManifestFolder, prepared.StoreId);
                return ext;
            }
            catch
            {
                DiscardPrepared(prepared);
                throw;
            }
        }

        /// <summary>Installation abgelehnt oder fehlgeschlagen: entpackte Dateien wieder löschen.</summary>
        public void DiscardPrepared(PreparedExtension prepared) => DeleteExtractedFolder(prepared.RootFolder);

        /// <summary>Löscht nur Ordner, die Echo selbst angelegt hat (Extensions\ und der Zwischenordner für Updates).</summary>
        private void DeleteExtractedFolder(string folder)
        {
            try
            {
                string full = Path.GetFullPath(folder);
                if ((IsInside(_extensionsDirectory, full) || IsInside(UpdateStagingDirectory, full)) && Directory.Exists(full))
                {
                    Directory.Delete(full, recursive: true);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Entpackte Erweiterung konnte nicht gelöscht werden", ex);
            }
        }

        private static readonly Regex LocaleName = new("^[A-Za-z0-9_-]{1,20}$", RegexOptions.Compiled);

        /// <summary>
        /// Anzeigename aus dem Manifest. "__MSG_name__" wird in der Sprache von Echo aufgelöst, sonst in der
        /// Standardsprache der Erweiterung, sonst in irgendeiner vorhandenen.
        /// </summary>
        private static string? ResolveDisplayName(string folder, JsonElement manifest) =>
            ResolveText(folder, manifest, "name") ??
            GetManifestNames(folder).FirstOrDefault(n => !n.StartsWith("__MSG_", StringComparison.Ordinal));

        /// <summary>Text aus dem Manifest; "__MSG_name__" in der Sprache von Echo, sonst in der Standardsprache der Erweiterung.</summary>
        private static string? ResolveText(string folder, JsonElement manifest, string property)
        {
            if (!manifest.TryGetProperty(property, out var element) || element.ValueKind != JsonValueKind.String) return null;
            string text = element.GetString() ?? "";

            var msg = Regex.Match(text, @"^__MSG_(\w+)__$");
            if (!msg.Success) return string.IsNullOrWhiteSpace(text) ? null : text;

            string? defaultLocale = manifest.TryGetProperty("default_locale", out var dl) && dl.ValueKind == JsonValueKind.String ? dl.GetString() : null;
            foreach (string? locale in new[] { LocalizationService.Instance.CurrentLanguage, defaultLocale })
            {
                // Der Wert kommt ungeprüft aus dem Manifest: "\\server\share" würde sonst schon beim Prüfen des Pakets eine
                // Netzwerkverbindung zum Angreifer öffnen
                if (locale == null || !LocaleName.IsMatch(locale)) continue;
                string file = Path.Combine(folder, "_locales", locale, "messages.json");
                if (File.Exists(file) && ReadLocaleMessage(file, msg.Groups[1].Value) is { Length: > 0 } resolved) return resolved;
            }
            return null;
        }

        public async Task<CoreWebView2BrowserExtension?> InstallExtensionFromFolderAsync(CoreWebView2Profile profile, string folderPath)
        {
            if (!Directory.Exists(folderPath))
                throw new DirectoryNotFoundException(Tr.Format("Ext_ErrorFolderNotFound", folderPath));

            string? manifestFolder = FindManifestDirectory(folderPath);
            if (manifestFolder == null)
            {
                throw new InvalidOperationException(Tr.Get("Ext_ErrorManifestMissingFolder"));
            }

            // Den Ordner des Nutzers nie verändern: Enthält er Namen, die Chromium ablehnt (z.B. "_metadata"),
            // wird eine Kopie unter Extensions\ installiert und nur diese bereinigt.
            if (HasReservedEntries(manifestFolder))
            {
                string copy = Path.Combine(_extensionsDirectory, $"{Path.GetFileName(manifestFolder)}_{Guid.NewGuid():N}");
                CopyDirectory(manifestFolder, copy);
                manifestFolder = copy;
                SanitizeUnpackedExtension(manifestFolder);
                RemoveForgedState(manifestFolder);
                ExtensionCompat.Apply(manifestFolder);
            }

            var ext = await profile.AddBrowserExtensionAsync(manifestFolder);
            RememberExtensionFolder(ext, manifestFolder);
            return ext;
        }

        /// <summary>Erweiterung aus dem Chrome Web Store laden und vorbereiten (noch nicht installieren).</summary>
        public async Task<PreparedExtension> DownloadAndPrepareAsync(string extensionId)
        {
            // Die ID kommt von einer Webseite und landet in URL und Dateiname: nur echte Store-IDs zulassen
            if (!IsValidExtensionId(extensionId))
                throw new ArgumentException(Tr.Get("Ext_ErrorInvalidId"), nameof(extensionId));

            // Google liefert nur Erweiterungen aus, deren minimum_chrome_version zur gemeldeten Version passt
            // (1Password verlangt z.B. Chrome 140) – deshalb die tatsächliche Chromium-Version von WebView2 melden
            string browserVersion = GetBrowserVersion();
            // Der Name "download_<id>_…" bleibt: ältere Installationen werden daran als Web-Store-Erweiterung erkannt
            string tempCrxPath = Path.Combine(_extensionsDirectory, $"download_{extensionId}_{Guid.NewGuid():N}.crx");

            try
            {
                await DownloadCrxAsync(BuildWebStoreDownloadUrl(extensionId, browserVersion), tempCrxPath, browserVersion, expectedSha256: null);
                var prepared = await Task.Run(() => PrepareFromCrx(tempCrxPath));

                // Das Paket muss die angeforderte Erweiterung sein und vom Web Store unterschrieben
                if (prepared.StoreId != extensionId || prepared.Origin != CrxOrigin.WebStore)
                {
                    DiscardPrepared(prepared);
                    throw new InvalidDataException(Tr.Get("Ext_ErrorIdMismatch"));
                }
                return prepared;
            }
            finally
            {
                try
                {
                    if (File.Exists(tempCrxPath))
                        File.Delete(tempCrxPath);
                }
                catch { }
            }
        }

        private static readonly HashSet<string> SystemExtensionNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Microsoft Clipboard extension",
            "Microsoft Edge PDF Viewer"
        };

        public static bool IsSystemExtension(CoreWebView2BrowserExtension? ext)
        {
            if (ext == null) return false;
            string name = ext.Name ?? "";
            if (SystemExtensionNames.Contains(name)) return true;
            if (name.Contains("Microsoft Clipboard", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Edge PDF Viewer", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return false;
        }

        public async Task<IReadOnlyList<CoreWebView2BrowserExtension>> GetInstalledExtensionsAsync(CoreWebView2Profile profile, bool includeSystem = false)
        {
            try
            {
                var list = await profile.GetBrowserExtensionsAsync();
                if (list == null) return Array.Empty<CoreWebView2BrowserExtension>();
                if (includeSystem) return list;
                lock (_indexLock)
                {
                    // Den Namen bestimmt die Erweiterung selbst: Was über Echo installiert wurde, wird immer angezeigt
                    return list.Where(e => FolderIndex.ContainsKey(e.Id) || !IsSystemExtension(e)).ToList();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Failed to get extensions", ex);
                return Array.Empty<CoreWebView2BrowserExtension>();
            }
        }

        #region Manifest-Zuordnung (WebView2-ID -> entpackter Ordner)

        // WebView2 vergibt entpackten Erweiterungen eine eigene, aus dem Pfad berechnete ID. Sie stimmt
        // nicht mit der Chrome-Web-Store-ID im Ordnernamen überein, und viele Manifeste enthalten statt
        // des Namens nur "__MSG_extName__". Deshalb merken wir uns bei der Installation, welcher Ordner
        // zu welcher ID gehört (extensions-index.json), und lösen ältere Installationen über den
        // lokalisierten Namen auf.

        private Dictionary<string, string>? _folderIndex;
        private readonly object _indexLock = new();

        private string IndexFilePath => Path.Combine(_extensionsDirectory, "extensions-index.json");

        private Dictionary<string, string> FolderIndex
        {
            get
            {
                if (_folderIndex != null) return _folderIndex;
                _indexFile = new DataFile(IndexFilePath, keepBackup: true);
                _folderIndex = new Dictionary<string, string>(_indexFile.LoadJson<Dictionary<string, string>>() ?? new(), StringComparer.OrdinalIgnoreCase);
                return _folderIndex;
            }
        }

        private DataFile? _indexFile;

        private void SaveFolderIndex()
        {
            string json = JsonSerializer.Serialize(FolderIndex, new JsonSerializerOptions { WriteIndented = true });
            _indexFile?.SaveNow(json);
        }

        /// <summary>
        /// Merken, ob der Nutzer die Erweiterung ausgeschaltet hat. WebView2 weiß das nur im normalen Profil: Ein
        /// Inkognito-Profil bekommt alle Erweiterungen frisch und damit eingeschaltet (<see cref="InstallAllIntoProfileAsync"/>).
        /// </summary>
        public void RememberEnabled(string extensionId, bool isEnabled)
        {
            var disabled = AppSettingsService.Instance.Settings.DisabledExtensionIds;
            if (isEnabled == !disabled.Contains(extensionId)) return;
            if (isEnabled) disabled.Remove(extensionId);
            else disabled.Add(extensionId);
            AppSettingsService.Instance.Save();
        }

        private void RememberExtensionFolder(CoreWebView2BrowserExtension? ext, string manifestFolder)
        {
            if (ext == null || string.IsNullOrWhiteSpace(ext.Id)) return;
            lock (_indexLock)
            {
                FolderIndex[ext.Id] = manifestFolder;
                SaveFolderIndex();
            }
            RememberEnabled(ext.Id, ext.IsEnabled);
            // Frisch hinzugefügt: WebView2 hat den aktuellen Service Worker registriert
            ExtensionCompat.MarkServiceWorkerRegistered(manifestFolder);
        }

        /// <summary>
        /// Nach dem Entfernen einer Erweiterung: Zuordnung vergessen und die von Echo entpackte Kopie löschen.
        /// Ordner außerhalb von %LOCALAPPDATA%\EchoBrowserData\Extensions (manuell geladene) werden nie gelöscht.
        /// </summary>
        public void ForgetExtension(string extensionId)
        {
            string? folder;
            lock (_indexLock)
            {
                if (!FolderIndex.TryGetValue(extensionId, out folder)) return;
                FolderIndex.Remove(extensionId);
                SaveFolderIndex();
            }
            RememberEnabled(extensionId, isEnabled: true);
            ForgetPreferences(extensionId);
            ForgetUpdateData(folder);
            DeleteCopy(folder);
        }

        private void DeleteCopy(string folder)
        {
            try
            {
                string root = Path.GetFullPath(_extensionsDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(folder);
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return;

                // Den obersten Ordner unterhalb von Extensions löschen (die Erweiterung kann eine Ebene tiefer liegen)
                string relative = full.Substring(root.Length);
                string topLevel = Path.Combine(root, relative.Split(Path.DirectorySeparatorChar)[0]);
                if (Directory.Exists(topLevel))
                {
                    Directory.Delete(topLevel, recursive: true);
                }
            }
            catch (Exception ex)
            {
                // Dateien können kurz nach dem Entfernen noch gesperrt sein – dann bleibt der Ordner liegen
                Log.Warn("Erweiterungsordner konnte nicht gelöscht werden", ex);
            }
        }

        /// <summary>Ordner mit der manifest.json der Erweiterung, oder null.</summary>
        public string? FindExtensionFolder(string extensionId, string? extensionName = null)
        {
            lock (_indexLock)
            {
                if (FolderIndex.TryGetValue(extensionId, out var known) && File.Exists(Path.Combine(known, "manifest.json")))
                {
                    return known;
                }
            }

            if (!Directory.Exists(_extensionsDirectory)) return null;

            foreach (var topDir in Directory.GetDirectories(_extensionsDirectory))
            {
                string? folder = FindManifestDirectory(topDir);
                if (folder == null) continue;

                bool isMatch = folder.Contains(extensionId, StringComparison.OrdinalIgnoreCase) ||
                               (!string.IsNullOrWhiteSpace(extensionName) &&
                                GetManifestNames(folder).Contains(extensionName, StringComparer.OrdinalIgnoreCase));
                if (!isMatch) continue;

                lock (_indexLock)
                {
                    FolderIndex[extensionId] = folder;
                    SaveFolderIndex();
                }
                return folder;
            }

            return null;
        }

        /// <summary>Alle möglichen Anzeigenamen aus dem Manifest, inkl. aufgelöster "__MSG_...__"-Platzhalter aller Sprachen.</summary>
        private static IEnumerable<string> GetManifestNames(string folder)
        {
            var names = new List<string>();
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
                foreach (var prop in new[] { "name", "short_name" })
                {
                    if (!doc.RootElement.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.String) continue;
                    string value = el.GetString() ?? "";

                    var msg = Regex.Match(value, @"^__MSG_(\w+)__$");
                    if (!msg.Success)
                    {
                        names.Add(value);
                        continue;
                    }

                    string localesDir = Path.Combine(folder, "_locales");
                    if (!Directory.Exists(localesDir)) continue;
                    foreach (var messagesFile in Directory.GetFiles(localesDir, "messages.json", SearchOption.AllDirectories))
                    {
                        string? resolved = ReadLocaleMessage(messagesFile, msg.Groups[1].Value);
                        if (!string.IsNullOrWhiteSpace(resolved)) names.Add(resolved);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Manifest-Name in '{folder}' nicht lesbar", ex);
            }
            return names;
        }

        private static string? ReadLocaleMessage(string messagesFile, string key)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(messagesFile));
                foreach (var entry in doc.RootElement.EnumerateObject())
                {
                    // Schlüssel in messages.json sind laut Spezifikation unabhängig von Groß-/Kleinschreibung
                    if (entry.Name.Equals(key, StringComparison.OrdinalIgnoreCase) &&
                        entry.Value.TryGetProperty("message", out var message))
                    {
                        return message.GetString();
                    }
                }
            }
            catch { /* einzelne kaputte Sprachdatei ignorieren */ }
            return null;
        }

        private static JsonDocument? ReadManifest(string folder)
        {
            try
            {
                return JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
            }
            catch (Exception ex)
            {
                Log.Warn($"manifest.json in '{folder}' nicht lesbar", ex);
                return null;
            }
        }

        private static string? GetNestedString(JsonElement root, string obj, string prop) =>
            root.TryGetProperty(obj, out var o) && o.ValueKind == JsonValueKind.Object &&
            o.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(p.GetString())
                ? p.GetString()!.TrimStart('/')
                : null;

        /// <summary>Popup-Seite aus action (MV3), browser_action oder page_action (MV2).</summary>
        private static string? GetPopupFromManifest(JsonElement root) =>
            GetNestedString(root, "action", "default_popup") ??
            GetNestedString(root, "browser_action", "default_popup") ??
            GetNestedString(root, "page_action", "default_popup");

        public string? GetExtensionPopupPage(string extensionId, string? extensionName = null)
        {
            string? folder = FindExtensionFolder(extensionId, extensionName);
            if (folder == null) return null;

            using var doc = ReadManifest(folder);
            return doc == null ? null : GetPopupFromManifest(doc.RootElement);
        }

        public bool HasPopup(string extensionId, string? extensionName = null)
        {
            return !string.IsNullOrWhiteSpace(GetExtensionPopupPage(extensionId, extensionName));
        }

        public string? GetExtensionOptionsPage(string extensionId, string? extensionName = null)
        {
            string? folder = FindExtensionFolder(extensionId, extensionName);
            if (folder == null) return null;

            using var doc = ReadManifest(folder);
            if (doc == null) return null;
            var root = doc.RootElement;

            if (root.TryGetProperty("options_page", out var optPage) && optPage.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(optPage.GetString()))
            {
                return optPage.GetString()!.TrimStart('/');
            }

            // Fallback auf das Popup, falls keine eigene Optionsseite existiert
            return GetNestedString(root, "options_ui", "page") ?? GetPopupFromManifest(root);
        }

        /// <param name="preferLarge">Für große Darstellung die feinste Auflösung zuerst.</param>
        public string? GetExtensionIconPath(string extensionId, string? extensionName = null, bool preferLarge = false)
        {
            string? folder = FindExtensionFolder(extensionId, extensionName);
            if (folder == null) return null;

            using var doc = ReadManifest(folder);
            if (doc == null) return null;
            var root = doc.RootElement;

            string[] sizes = preferLarge ? new[] { "128", "96", "64", "48", "38", "32", "19", "16" } : new[] { "32", "16", "48", "38", "19", "128" };
            var candidates = new List<JsonElement>();
            if (root.TryGetProperty("icons", out var icons)) candidates.Add(icons);
            foreach (var actionKey in new[] { "action", "browser_action", "page_action" })
            {
                if (root.TryGetProperty(actionKey, out var action) && action.ValueKind == JsonValueKind.Object &&
                    action.TryGetProperty("default_icon", out var defaultIcon))
                {
                    candidates.Add(defaultIcon);
                }
            }

            foreach (var candidate in candidates)
            {
                // default_icon darf auch ein einzelner Pfad sein
                if (candidate.ValueKind == JsonValueKind.String)
                {
                    string? path = ResolveIconFile(folder, candidate.GetString());
                    if (path != null) return path;
                    continue;
                }
                if (candidate.ValueKind != JsonValueKind.Object) continue;

                foreach (var size in sizes)
                {
                    if (candidate.TryGetProperty(size, out var iconProp) && iconProp.ValueKind == JsonValueKind.String)
                    {
                        string? path = ResolveIconFile(folder, iconProp.GetString());
                        if (path != null) return path;
                    }
                }
            }
            return null;
        }

        private static string? ResolveIconFile(string folder, string? relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return null;
            // Der Pfad stammt aus dem Manifest der Erweiterung: nur Dateien in ihrem eigenen Ordner
            string full = Path.GetFullPath(Path.Combine(folder, relativePath.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar)));
            if (!IsInside(folder, full)) return null;
            // SVG kann WPF nicht direkt als Bild laden
            return File.Exists(full) && !full.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? full : null;
        }

        #endregion

        /// <summary>Signatur prüfen, dann entpacken. Pakete mit ungültiger Signatur werden abgelehnt.</summary>
        private static CrxInfo ExtractCrx(string crxPath, string destinationDirectory)
        {
            if (new FileInfo(crxPath).Length > MaxCrxBytes) throw new InvalidDataException(Tr.Get("Ext_ErrorCrxTooLarge"));

            byte[] fileBytes = File.ReadAllBytes(crxPath);
            var package = CrxPackage.Verify(fileBytes);
            CrxPackage.Extract(fileBytes, package.ArchiveOffset, destinationDirectory);

            SanitizeUnpackedExtension(destinationDirectory);
            return package;
        }

        private readonly Dictionary<string, Task> _profileSetups = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Kompatibilitätsschicht in alle von Echo entpackten Erweiterungen einbauen bzw. aktualisieren – vor dem Start
        /// des Browser-Prozesses, denn WebView2 liest entpackte Erweiterungen beim Start neu von der Platte.
        /// </summary>
        public void ApplyCompatToInstalledExtensions()
        {
            List<string> folders;
            lock (_indexLock)
            {
                folders = FolderIndex.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }

            foreach (string folder in folders)
            {
                if (Directory.Exists(folder) && IsEchoCopy(folder))
                {
                    ExtensionCompat.Apply(folder);
                    TryApplySiteAccess(folder);
                }
            }
            ForgetDeletedFolders();
        }

        /// <summary>
        /// Erweiterungen eines Profils bereitstellen – pro Profil nur einmal, auch wenn mehrere Tabs gleichzeitig starten:
        /// Ein temporäres Inkognito-Profil bekommt alle in Echo installierten Erweiterungen, das normale Profil die,
        /// die WebView2 nicht mehr kennt (siehe <see cref="RestoreMissingExtensionsAsync"/>).
        /// </summary>
        public Task EnsureProfileExtensionsAsync(CoreWebView2Profile profile, bool isTemporaryProfile)
        {
            lock (_profileSetups)
            {
                string key = (isTemporaryProfile ? "temp:" : "") + profile.ProfileName;
                if (!_profileSetups.TryGetValue(key, out var setup))
                {
                    setup = isTemporaryProfile ? InstallAllIntoProfileAsync(profile) : RestoreMissingExtensionsAsync(profile);
                    _profileSetups[key] = setup;
                }
                return setup;
            }
        }

        /// <summary>
        /// WebView2 merkt sich entpackte Erweiterungen mit ihrem absoluten Pfad und vergisst sie, wenn der Ordner
        /// umzieht (z.B. beim Wechsel des Datenordners nach EchoBrowserData). Solche Erweiterungen werden aus ihrem
        /// Ordner neu geladen; ihre neue ID ersetzt die alte im Index und in den angehefteten Erweiterungen.
        /// </summary>
        private async Task RestoreMissingExtensionsAsync(CoreWebView2Profile profile)
        {
            try
            {
                List<KeyValuePair<string, string>> entries;
                lock (_indexLock)
                {
                    entries = FolderIndex.ToList();
                }

                var present = (await profile.GetBrowserExtensionsAsync()).Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var reloadedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var (id, folder) in entries)
                {
                    if (present.Contains(id) || !Directory.Exists(folder) || !reloadedFolders.Add(folder)) continue;
                    try
                    {
                        var ext = await profile.AddBrowserExtensionAsync(folder);
                        present.Add(ext.Id);
                        ExtensionCompat.MarkServiceWorkerRegistered(folder);
                        if (AppSettingsService.Instance.Settings.DisabledExtensionIds.Contains(id)) await ext.EnableAsync(false);
                        if (!ext.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) renamed[id] = ext.Id;
                        Log.Info($"Erweiterung neu geladen: {ext.Name} ({folder})");
                    }
                    catch (Exception ex)
                    {
                        Log.Warn($"Erweiterung konnte nicht neu geladen werden: {folder}", ex);
                    }
                }

                await RefreshChangedServiceWorkersAsync(profile);

                if (renamed.Count == 0)
                {
                    await RememberDisabledExtensionsAsync(profile);
                    return;
                }

                lock (_indexLock)
                {
                    foreach (var (oldId, newId) in renamed)
                    {
                        if (FolderIndex.Remove(oldId, out var folder)) FolderIndex[newId] = folder;
                    }
                    SaveFolderIndex();
                }

                var settings = AppSettingsService.Instance.Settings;
                if (RenamePinnedIds(settings.PinnedExtensionIds, renamed) | RenamePinnedIds(settings.DisabledExtensionIds, renamed) |
                    RenamePinnedIds(settings.KeepOpenExtensionPopupIds, renamed) | RenamePinnedIds(settings.ExtensionsBlockedInIncognito, renamed))
                {
                    AppSettingsService.Instance.Save();
                }
                RenameSiteAccess(renamed);
                await RememberDisabledExtensionsAsync(profile);
            }
            catch (Exception ex)
            {
                Log.Warn("Erweiterungen konnten nicht überprüft werden", ex);
            }
        }

        /// <summary>Stand des normalen Profils übernehmen – auch für Erweiterungen, die eine ältere Version ausgeschaltet hat.</summary>
        private async Task RememberDisabledExtensionsAsync(CoreWebView2Profile profile)
        {
            foreach (var ext in await GetInstalledExtensionsAsync(profile)) RememberEnabled(ext.Id, ext.IsEnabled);
        }

        /// <summary>
        /// WebView2 übernimmt einen geänderten Service Worker (Kompatibilitätsschicht) einer schon installierten
        /// Erweiterung beim Start nicht – sie läuft dann ganz ohne Hintergrund. Einmal aus- und wieder einschalten
        /// registriert ihn neu; Einstellungen und Anmeldedaten der Erweiterung (chrome.storage) bleiben erhalten.
        /// </summary>
        private async Task RefreshChangedServiceWorkersAsync(CoreWebView2Profile profile)
        {
            foreach (var ext in await profile.GetBrowserExtensionsAsync())
            {
                string? folder;
                lock (_indexLock)
                {
                    if (!FolderIndex.TryGetValue(ext.Id, out folder)) continue;
                }
                if (!ExtensionCompat.NeedsServiceWorkerRefresh(folder)) continue;

                try
                {
                    // Eine vom Nutzer ausgeschaltete Erweiterung registriert ihn beim Einschalten ohnehin neu
                    if (ext.IsEnabled)
                    {
                        await ext.EnableAsync(false);
                        await ext.EnableAsync(true);
                        Log.Info($"Hintergrund der Erweiterung neu gestartet: {ext.Name}");
                    }
                    ExtensionCompat.MarkServiceWorkerRegistered(folder);
                }
                catch (Exception ex)
                {
                    Log.Warn($"Hintergrund der Erweiterung konnte nicht neu gestartet werden: {ext.Name}", ex);
                }
            }
        }

        /// <summary>Alte IDs angehefteter Erweiterungen durch neue ersetzen (Reihenfolge bleibt).</summary>
        internal static bool RenamePinnedIds(List<string> pinned, IReadOnlyDictionary<string, string> renamed)
        {
            bool changed = false;
            for (int i = 0; i < pinned.Count; i++)
            {
                if (renamed.TryGetValue(pinned[i], out var newId))
                {
                    pinned[i] = newId;
                    changed = true;
                }
            }
            return changed;
        }

        private async Task InstallAllIntoProfileAsync(CoreWebView2Profile profile)
        {
            List<string> folders;
            lock (_indexLock)
            {
                var settings = AppSettingsService.Instance.Settings;
                var excluded = FolderIndex.Where(e => settings.DisabledExtensionIds.Contains(e.Key) || !IsAllowedInIncognito(e.Key)).Select(e => e.Value);
                folders = FolderIndex.Values.Except(excluded, StringComparer.OrdinalIgnoreCase).ToList();
            }

            var present = (await profile.GetBrowserExtensionsAsync()).Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string folder in folders)
            {
                if (!Directory.Exists(folder)) continue;
                try
                {
                    var ext = await profile.AddBrowserExtensionAsync(folder);
                    present.Add(ext.Id);
                }
                catch (Exception ex)
                {
                    Log.Warn($"Erweiterung konnte nicht ins Inkognito-Profil geladen werden: {folder}", ex);
                }
            }
        }

        /// <summary>Im normalen Fenster umgeschaltet: auch im gerade benutzten Inkognito-Profil umschalten.</summary>
        public async Task EnableInTemporaryProfileAsync(CoreWebView2Profile profile, string extensionId, bool isEnabled)
        {
            if (await FindInTemporaryProfileAsync(profile, extensionId) is { } ext)
            {
                await ext.EnableAsync(isEnabled);
                return;
            }
            if (!isEnabled || !IsAllowedInIncognito(extensionId)) return;

            string? folder;
            lock (_indexLock)
            {
                FolderIndex.TryGetValue(extensionId, out folder);
            }
            if (folder != null && Directory.Exists(folder)) await profile.AddBrowserExtensionAsync(folder);
        }

        public async Task RemoveFromTemporaryProfileAsync(CoreWebView2Profile profile, string extensionId)
        {
            if (await FindInTemporaryProfileAsync(profile, extensionId) is { } ext) await ext.RemoveAsync();
        }

        private async Task<CoreWebView2BrowserExtension?> FindInTemporaryProfileAsync(CoreWebView2Profile profile, string extensionId)
        {
            await EnsureProfileExtensionsAsync(profile, isTemporaryProfile: true); // wird vielleicht gerade erst eingerichtet
            return (await profile.GetBrowserExtensionsAsync()).FirstOrDefault(e => e.Id.Equals(extensionId, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Chromium-Version der installierten WebView2 Runtime, z.B. "156.0.4314.58".</summary>
        private static string GetBrowserVersion()
        {
            try
            {
                string version = CoreWebView2Environment.GetAvailableBrowserVersionString();
                if (Version.TryParse(version.Split(' ')[0], out var parsed)) return parsed.ToString();
            }
            catch (Exception ex)
            {
                Log.Warn("WebView2-Version konnte nicht ermittelt werden", ex);
            }
            return "140.0.0.0";
        }

        internal static string BuildWebStoreDownloadUrl(string extensionId, string browserVersion) =>
            $"https://clients2.google.com/service/update2/crx?response=redirect&prodversion={Uri.EscapeDataString(browserVersion)}" +
            $"&acceptformat=crx2,crx3&x=id%3D{extensionId}%26uc";

        /// <summary>Chrome-Erweiterungs-IDs bestehen aus genau 32 Buchstaben a–p.</summary>
        public static bool IsValidExtensionId(string? extensionId) =>
            extensionId != null && Regex.IsMatch(extensionId, "^[a-p]{32}$");

        /// <summary>Gibt es auf oberster Ebene Einträge mit "_" (außer "_locales"), die Chromium ablehnt?</summary>
        internal static bool HasReservedEntries(string directory) =>
            Directory.EnumerateFileSystemEntries(directory, "_*", SearchOption.TopDirectoryOnly)
                .Any(path => !Path.GetFileName(path).Equals("_locales", StringComparison.OrdinalIgnoreCase));

        internal static void SanitizeUnpackedExtension(string directory)
        {
            try
            {
                // Chromium lehnt entpackte Erweiterungen mit Namen ab, die mit '_' beginnen (z.B. '_metadata'
                // aus Web-Store-Paketen) – außer '_locales'. Geprüft wird nur die oberste Ebene, tiefer liegende
                // Dateien wie 'js/_helpers.js' gehören zur Erweiterung und bleiben erhalten.
                foreach (var dir in Directory.GetDirectories(directory, "_*", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(dir);
                    if (!name.Equals("_locales", StringComparison.OrdinalIgnoreCase))
                    {
                        try { Directory.Delete(dir, true); } catch { }
                    }
                }

                foreach (var file in Directory.GetFiles(directory, "_*", SearchOption.TopDirectoryOnly))
                {
                    try { File.Delete(file); } catch { }
                }
            }
            catch { }
        }

        private static void CopyDirectory(string source, string target)
        {
            foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, dir)));
            }
            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)), overwrite: true);
            }
        }

        /// <summary>
        /// Beginn des ZIP-Archivs in einer CRX-Datei. CRX2/CRX3 haben einen Kopf mit Länge ("Cr24", Version, Länge(n));
        /// er wird übersprungen statt nach "PK" gesucht – die Signaturen im Kopf können diese Bytes zufällig enthalten.
        /// </summary>
        internal static int FindZipSignatureOffset(byte[] bytes)
        {
            if (bytes.Length >= 16 && bytes[0] == (byte)'C' && bytes[1] == (byte)'r' && bytes[2] == (byte)'2' && bytes[3] == (byte)'4')
            {
                uint version = BitConverter.ToUInt32(bytes, 4);
                long offset = version switch
                {
                    3 => 12L + BitConverter.ToUInt32(bytes, 8),
                    2 => 16L + BitConverter.ToUInt32(bytes, 8) + BitConverter.ToUInt32(bytes, 12),
                    _ => -1
                };
                if (offset > 0 && offset + 4 <= bytes.Length &&
                    bytes[offset] == 0x50 && bytes[offset + 1] == 0x4B && bytes[offset + 2] == 0x03 && bytes[offset + 3] == 0x04)
                {
                    return (int)offset;
                }
            }
            return ScanForZipSignature(bytes);
        }

        private static int ScanForZipSignature(byte[] bytes)
        {
            // Standard ZIP local file header signature: PK\x03\x04
            byte[] signature = { 0x50, 0x4B, 0x03, 0x04 };
            int limit = Math.Min(bytes.Length - 4, 1024 * 1024); // Search in first 1MB

            for (int i = 0; i < limit; i++)
            {
                if (bytes[i] == signature[0] &&
                    bytes[i + 1] == signature[1] &&
                    bytes[i + 2] == signature[2] &&
                    bytes[i + 3] == signature[3])
                {
                    return i;
                }
            }

            return -1;
        }

        private static string? FindManifestDirectory(string baseDir)
        {
            if (File.Exists(Path.Combine(baseDir, "manifest.json")))
                return baseDir;

            foreach (var dir in Directory.GetDirectories(baseDir, "*", SearchOption.AllDirectories))
            {
                if (File.Exists(Path.Combine(dir, "manifest.json")))
                    return dir;
            }

            return null;
        }

        /// <summary>
        /// Skript für die Seiten des Chrome Web Store: Banner »In Echo installieren« zur angezeigten Erweiterung. Es läuft in
        /// einer fremden Seite – Farben und Texte von Echo gehen deshalb als Werte mit, und das Banner liegt in einem
        /// eigenen Schattenbaum, in den die Gestaltung der Seite nicht hineinwirkt.
        /// </summary>
        public static string GetWebStoreHelperScript()
        {
            // :root gibt es im Schattenbaum nicht, dort heißt die Wurzel :host
            string css = ":host" + ThemeManager.Instance.GetCssVariables()[":root".Length..] + WebStoreBannerCss;
            string texts = JsonSerializer.Serialize(new
            {
                region = Tr.Get("Ext_InstallTitle"),
                install = Tr.Get("Ext_StoreInstall"),
                busy = Tr.Get("Ext_StoreDownloading"),
                done = Tr.Get("Ext_StoreInstalled"),
                failed = Tr.Get("Ext_InstallError"),
                retry = Tr.Get("Downloads_Retry")
            });

            return $$"""
(function() {
    if (!location.hostname.includes('chromewebstore.google.com')) return;

    const texts = {{texts}};
    const css = {{JsonSerializer.Serialize(css)}};

    function getExtensionId() {
        const match = location.pathname.match(/\/detail\/(?:[^\/]+\/)?([a-p]{32})/i);
        return match ? match[1] : null;
    }

    function getExtensionTitle() {
        const h1 = document.querySelector('h1');
        if (h1 && h1.innerText) return h1.innerText.trim();
        return document.title.replace('- Chrome Web Store', '').trim();
    }

    let banner = null, box, title, status, button;
    let shownId = null;    // Erweiterung, zu der das Banner gerade gehört
    let pendingId = null;  // Erweiterung, deren Installation läuft

    function createBanner() {
        banner = document.createElement('div');
        const root = banner.attachShadow({ mode: 'closed' });
        const sheet = new CSSStyleSheet();
        sheet.replaceSync(css);
        root.adoptedStyleSheets = [sheet];

        box = document.createElement('section');
        box.setAttribute('aria-label', texts.region);
        const info = document.createElement('div');
        title = document.createElement('strong');
        status = document.createElement('p');
        status.setAttribute('role', 'status');
        button = document.createElement('button');
        button.type = 'button';
        button.addEventListener('click', install);

        info.append(title, status);
        box.append(info, button);
        root.append(box);
    }

    function show(state, message) {
        box.className = state;
        status.textContent =
            state === 'busy' ? texts.busy :
            state === 'done' ? '✓ ' + texts.done :
            state === 'failed' ? texts.failed.replace('{0}', () => message) : '';
        button.textContent = state === 'failed' ? texts.retry : texts.install;
        // Nicht »disabled«: Der Knopf verlöre dabei den Tastaturfokus
        button.setAttribute('aria-disabled', state === 'busy');
    }

    function updateBanner() {
        const extId = getExtensionId();
        if (!extId) {
            if (banner) banner.remove();
            shownId = null;
            return;
        }
        if (!document.body) return;

        if (!banner) createBanner();
        if (!banner.isConnected) document.body.appendChild(banner);
        // Der Store wechselt ohne Neuladen zur nächsten Erweiterung
        if (shownId !== extId) {
            shownId = extId;
            show(pendingId ? 'busy' : 'idle');
        }
        // Name kommt vom Entwickler der Erweiterung – nur als Text einsetzen, nie als HTML
        const name = getExtensionTitle();
        if (title.textContent !== name) title.textContent = name;
    }

    function install() {
        updateBanner();
        if (!shownId || pendingId) return;
        pendingId = shownId;
        show('busy');
        window.chrome.webview.postMessage({
            type: 'installExtensionFromWebStore',
            extensionId: shownId,
            extensionName: getExtensionTitle()
        });
    }

    // Googles eigener Installationsknopf wirkt in Echo nicht: Klicks darauf übernimmt das Banner
    const storeButtonTexts = ['hinzufügen', 'add to', 'install', 'ajouter à chrome', 'añadir a chrome'];
    document.addEventListener('click', function(e) {
        if (!getExtensionId()) return;

        const targetBtn = e.target.closest('button');
        if (!targetBtn) return;
        const txt = (targetBtn.innerText || targetBtn.textContent || '').trim().toLowerCase();
        if (storeButtonTexts.some(t => txt.includes(t))) {
            e.preventDefault();
            e.stopPropagation();
            install();
        }
    }, true);

    setInterval(updateBanner, 600);
    window.addEventListener('popstate', updateBanner);

    window.onEchoExtensionInstallResult = function(success, message) {
        if (!banner) return;
        const isShown = pendingId === shownId;
        pendingId = null;
        // Ohne Meldung hat der Nutzer selbst abgebrochen – das ist kein Fehler
        show(!isShown ? 'idle' : success ? 'done' : message ? 'failed' : 'idle', message);
    };
})();
""";
        }

        // Maße wie .dialog und .btn-primary in InternalPages/components.css
        private const string WebStoreBannerCss = """
section {
    position: fixed; right: var(--echo-space-5); bottom: var(--echo-space-5); z-index: 9999999; box-sizing: border-box;
    display: flex; flex-wrap: wrap; align-items: center; gap: var(--echo-space-3) var(--echo-space-4);
    max-width: min(440px, calc(100vw - 2 * var(--echo-space-5))); padding: var(--echo-space-4);
    border: 1px solid var(--echo-border); border-top-color: var(--echo-edge); border-radius: var(--echo-radius-xl);
    background: var(--echo-surface); color: var(--echo-text);
    box-shadow: 0 16px 40px rgb(0 0 0 / calc(0.5 * var(--echo-shadow-k)));
    font: 400 var(--echo-size-body)/1.5 var(--echo-font-ui);
    animation: enter var(--echo-motion-base) ease-out;
}
div { flex: 1 1 180px; min-width: 0; }
strong { display: block; font-weight: 600; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
p { margin: 0; color: var(--echo-text-secondary); font-size: var(--echo-size-caption); white-space: pre-line; overflow-wrap: anywhere; }
.done p { color: var(--echo-success); }
.failed p { color: var(--echo-danger); }
button {
    min-height: 34px; padding: 6px 14px;
    border: 1px solid var(--echo-accent); border-radius: var(--echo-radius-md);
    background: var(--echo-accent); color: var(--echo-accent-foreground); font: inherit; font-weight: 600; cursor: pointer;
    transition: background-color var(--echo-motion-fast), color var(--echo-motion-fast);
}
button:hover { background: var(--echo-accent-bright); border-color: var(--echo-accent-bright); color: var(--echo-accent-bright-foreground); }
button:focus-visible { outline: 2px solid var(--echo-focus); outline-offset: 2px; }
button[aria-disabled="true"] { opacity: 0.45; cursor: default; }
/* Schon installiert: keine Hauptaktion mehr */
.done button { background: var(--echo-surface); border-color: var(--echo-control-border); color: var(--echo-text); }
.done button:hover { background: var(--echo-surface-hover); }
@keyframes enter { from { transform: translateY(12px); opacity: 0; } }
@media (prefers-reduced-motion: reduce) { section { animation: none; } button { transition: none; } }
""";
    }
}
