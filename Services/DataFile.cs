using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Eine JSON-Datei mit Nutzerdaten (Lesezeichen, Einstellungen, Verlauf …). Regeln für alle an einer Stelle:
    /// <list type="bullet">
    /// <item>Kurz gesperrt (Virenscanner, Sicherung): einige Male erneut versuchen.</item>
    /// <item>Dauerhaft nicht lesbar: mit Standardwerten weiterarbeiten, aber nie darüber speichern
    /// (<see cref="IsWriteBlocked"/>) – die Daten sind ja noch da.</item>
    /// <item>Beschädigt: beiseitelegen und, wenn vorhanden, die Sicherung vom letzten erfolgreichen Start nehmen.</item>
    /// </list>
    /// </summary>
    public sealed class DataFile
    {
        /// <summary>Größere Dateien sind für Echos Daten nicht plausibel und würden den Start blockieren.</summary>
        internal const long MaxBytes = 64 * 1024 * 1024;

        private static readonly object BlockedSync = new();
        private static readonly List<string> Blocked = new();
        private static readonly List<DamagedFile> Damaged = new();

        private readonly bool _keepBackup;

        public string Path { get; }

        /// <summary>Beim Laden war die Datei nicht lesbar – in dieser Sitzung wird nicht darüber gespeichert.</summary>
        public bool IsWriteBlocked { get; private set; }

        /// <summary>Beim letzten Laden gab es Daten (aus der Datei oder der Sicherung).</summary>
        public bool WasLoaded { get; private set; }

        /// <summary>Sie stammen aus der Sicherung: Was seit dem vorletzten Start dazukam, fehlt.</summary>
        public bool WasRestored { get; private set; }

        /// <summary>Namen aller Dateien, die nicht gelesen werden konnten (für den Hinweis an den Nutzer).</summary>
        public static IReadOnlyList<string> BlockedFiles
        {
            get { lock (BlockedSync) return Blocked.ToList(); }
        }

        /// <summary>Alle Dateien, die beschädigt waren und beiseitegelegt wurden (für den Hinweis an den Nutzer).</summary>
        public static IReadOnlyList<DamagedFile> DamagedFiles
        {
            get { lock (BlockedSync) return Damaged.ToList(); }
        }

        /// <param name="keepBackup">
        /// Kopie des Stands beim letzten Start behalten. Nur für Daten, die der Nutzer selbst angelegt hat – nicht für
        /// Verlauf und Sitzung: Gelöschtes bliebe darin stehen.
        /// </param>
        public DataFile(string path, bool keepBackup = false)
        {
            Path = path;
            _keepBackup = keepBackup;
        }

        private string BackupPath => Path + ".bak";

        /// <summary>Datei lesen und mit <paramref name="parse"/> deuten. Null: keine (brauchbare) Datei.</summary>
        public T? Load<T>(Func<string, T?> parse) where T : class
        {
            WasLoaded = WasRestored = false;
            AtomicFile.DeleteLeftovers(Path);

            var result = TryLoad(Path, parse, out var error);
            if (result != null)
            {
                WasLoaded = true;
                if (_keepBackup) WriteBackup();
                return result;
            }
            if (error == null) return null; // es gibt noch keine Datei

            bool isDamaged = error is not (IOException or UnauthorizedAccessException) && AtomicFile.Quarantine(Path, error);
            if (!isDamaged) Block(error);

            var restored = _keepBackup ? TryLoad(BackupPath, parse, out _) : null;
            if (isDamaged)
            {
                lock (BlockedSync) Damaged.Add(new DamagedFile(Path, restored != null));
            }
            if (restored == null) return null;
            if (isDamaged) RestoreFromBackup();
            Log.Info($"{System.IO.Path.GetFileName(Path)}: Sicherung vom letzten Start verwendet");
            WasLoaded = WasRestored = true;
            return restored;
        }

        /// <summary>Im Hintergrund speichern (Reihenfolge und Wiederholung: <see cref="BackgroundFileWriter"/>).</summary>
        public void Save(string contents)
        {
            if (!IsWriteBlocked) BackgroundFileWriter.Enqueue(Path, contents);
        }

        /// <summary>Sofort speichern – für Löschungen, die auch bei einem Absturz gelten sollen.</summary>
        public void SaveNow(string contents)
        {
            if (!IsWriteBlocked) BackgroundFileWriter.WriteNow(Path, contents);
        }

        /// <summary>
        /// Der Nutzer löscht den ganzen Inhalt: Das gilt auch für eine Datei, die beim Laden gesperrt war – sonst wäre das
        /// Gelöschte beim nächsten Start wieder da. Gibt false zurück, wenn sie noch immer gesperrt ist.
        /// </summary>
        public bool Replace(string contents)
        {
            bool written = BackgroundFileWriter.WriteNow(Path, contents);
            if (written) IsWriteBlocked = false;
            return written || !IsWriteBlocked; // eine nur gerade gesperrte Datei schreibt der Hintergrund gleich noch
        }

        private void Block(Exception reason)
        {
            IsWriteBlocked = true;
            string name = System.IO.Path.GetFileName(Path);
            lock (BlockedSync)
            {
                if (!Blocked.Contains(name)) Blocked.Add(name);
            }
            Log.Error($"{name} ist nicht lesbar – Änderungen werden in dieser Sitzung nicht gespeichert", reason);
        }

        private static T? TryLoad<T>(string path, Func<string, T?> parse, out Exception? error) where T : class
        {
            error = null;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    var file = new FileInfo(path);
                    if (!file.Exists) return null;
                    if (file.Length > MaxBytes) throw new InvalidDataException($"Datei ist mit {file.Length} Bytes zu groß");

                    var result = parse(File.ReadAllText(path));
                    if (result == null) error = new InvalidDataException("Datei enthält keine Daten");
                    return result;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 4)
                {
                    Thread.Sleep(80 * (attempt + 1)); // zusammen höchstens 0,8 s
                }
                catch (Exception ex)
                {
                    error = ex;
                    return null;
                }
            }
        }

        /// <summary>
        /// Wiederhergestelltes sofort wieder zur Hauptdatei machen: Ändert der Nutzer nichts, speichert sonst niemand, und
        /// der nächste Start fände keine Datei und finge mit Standardwerten an.
        /// </summary>
        private void RestoreFromBackup()
        {
            try
            {
                File.Copy(BackupPath, Path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"{System.IO.Path.GetFileName(Path)} konnte nicht aus der Sicherung angelegt werden", ex);
            }
        }

        private void WriteBackup()
        {
            try
            {
                File.Copy(Path, BackupPath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Sicherung von {System.IO.Path.GetFileName(Path)} konnte nicht angelegt werden", ex);
            }
        }

        /// <summary>Aus JSON lesen; ungültiges JSON löst <see cref="JsonException"/> aus und legt die Datei beiseite.</summary>
        public T? LoadJson<T>() where T : class => Load(json => JsonSerializer.Deserialize<T>(json));
    }

    /// <summary>Beschädigte Datendatei; die Kopie liegt daneben (»name.json.corrupt-…«).</summary>
    public sealed record DamagedFile(string Path, bool WasRestored)
    {
        public string Name => System.IO.Path.GetFileName(Path);
    }
}
