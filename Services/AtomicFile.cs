using System;
using System.IO;
using System.Text;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Schreibt Dateien atomar: erst in eine temporäre Datei, dann per Move ersetzen.
    /// Stürzt der Browser während des Schreibens ab, bleibt die alte Datei intakt
    /// statt halb geschrieben (was sonst beim nächsten Start zu stillem Datenverlust führt).
    /// </summary>
    public static class AtomicFile
    {
        private const string TempSuffix = ".tmp";

        public static void WriteAllText(string path, string contents)
        {
            // Eigener Name pro Vorgang: Zwei gleichzeitige Schreiber kämen sich sonst in derselben Datei in die Quere
            string tempPath = $"{path}.{Guid.NewGuid():N}{TempSuffix}";
            try
            {
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(new UTF8Encoding(false).GetBytes(contents));
                    // Vor dem Umbenennen wirklich auf die Platte: Nach einem Stromausfall wäre sonst womöglich der neue
                    // Name da, der Inhalt aber leer
                    stream.Flush(flushToDisk: true);
                }
                File.Move(tempPath, path, overwrite: true);
            }
            catch
            {
                TryDelete(tempPath);
                throw;
            }
        }

        /// <summary>Temporäre Dateien abgebrochener Schreibvorgänge wegräumen (beim Laden aufrufen).</summary>
        public static void DeleteLeftovers(string path)
        {
            try
            {
                string? folder = Path.GetDirectoryName(path);
                if (folder == null || !Directory.Exists(folder)) return;
                foreach (string file in Directory.GetFiles(folder, Path.GetFileName(path) + ".*" + TempSuffix)) TryDelete(file);
                TryDelete(path + TempSuffix); // Name bis Version 1.3.1
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unwichtig – nächster Start
            }
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* bleibt liegen */ }
        }

        /// <summary>
        /// Unlesbare Datei beiseitelegen ("name.json.corrupt-20261103-142500"), statt sie beim nächsten Speichern
        /// still mit Standardwerten zu überschreiben – so lassen sich die Daten notfalls noch retten.
        /// Gibt false zurück, wenn das nicht gelang – dann darf nicht über die Datei gespeichert werden.
        /// </summary>
        public static bool Quarantine(string path, Exception reason)
        {
            try
            {
                if (!File.Exists(path)) return true;
                string backup = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
                File.Move(path, backup, overwrite: true);
                Log.Warn($"{Path.GetFileName(path)} war unlesbar und wurde nach {Path.GetFileName(backup)} verschoben", reason);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn($"{Path.GetFileName(path)} konnte nicht beiseitegelegt werden", ex);
                return false;
            }
        }
    }
}
