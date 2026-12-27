using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Einfaches Protokoll: eine Datei pro Tag unter %LOCALAPPDATA%\EchoBrowserData\logs, die letzten 7 Tage bleiben erhalten.
    /// Schreibt zusätzlich in die Debug-Ausgabe. Fehler beim Schreiben werden ignoriert – Logging darf nie selbst abstürzen.
    /// <para>
    /// Privatsphäre: keine vollständigen Adressen protokollieren, sondern <see cref="Site"/>. Einträge und Datei sind in
    /// der Größe begrenzt, damit kein Fehler in einer Schleife (oder eine Webseite) die Festplatte füllt.
    /// </para>
    /// </summary>
    public static class Log
    {
        private const int KeepDays = 7;
        internal const int MaxEntryLength = 8 * 1024;
        internal const long MaxFileSize = 5 * 1024 * 1024;

        private static readonly object Sync = new();
        private static bool _cleanedUp;

        public static void Info(string message) => Write("INFO", message, null);

        public static void Warn(string message, Exception? ex = null) => Write("WARN", message, ex);

        public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

        /// <summary>
        /// Adresse fürs Protokoll: nur Schema und Host, ohne Pfad und Suchbegriffe. Im Inkognito-Modus gar nichts,
        /// sonst stünde der Besuch auf der Festplatte.
        /// </summary>
        public static string Site(string? url, bool isIncognito)
        {
            if (isIncognito) return "(Inkognito)";
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "(ungültige Adresse)";
            return uri.Host.Length > 0 ? $"{uri.Scheme}://{uri.Host}" : uri.Scheme + ":";
        }

        /// <summary>Meldung kürzen; Zeilenumbrüche und Steuerzeichen könnten sonst Einträge vortäuschen.</summary>
        internal static string Clean(string message)
        {
            if (message.Length > MaxEntryLength) message = message[..MaxEntryLength] + " … (gekürzt)";
            if (!message.Any(char.IsControl)) return message;

            var text = new StringBuilder(message.Length);
            foreach (char c in message) text.Append(char.IsControl(c) ? ' ' : c);
            return text.ToString();
        }

        private static void Write(string level, string message, Exception? ex)
        {
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {Clean(message)}";
            if (ex != null)
            {
                string details = ex.ToString();
                line += Environment.NewLine + (details.Length > MaxEntryLength ? details[..MaxEntryLength] + " …" : details);
            }

            Debug.WriteLine(line);

            lock (Sync)
            {
                try
                {
                    Directory.CreateDirectory(AppPaths.LogFolder);
                    var file = new FileInfo(Path.Combine(AppPaths.LogFolder, $"echo-{DateTime.Now:yyyy-MM-dd}.log"));
                    if (file.Exists && file.Length > MaxFileSize) return;
                    File.AppendAllText(file.FullName, line + Environment.NewLine);

                    if (!_cleanedUp)
                    {
                        _cleanedUp = true;
                        DeleteOldFiles();
                    }
                }
                catch
                {
                    // Protokoll nicht schreibbar – ignorieren
                }
            }
        }

        private static void DeleteOldFiles()
        {
            var oldFiles = new DirectoryInfo(AppPaths.LogFolder)
                .GetFiles("echo-*.log")
                .OrderByDescending(f => f.Name)
                .Skip(KeepDays);

            foreach (var file in oldFiles)
            {
                file.Delete();
            }
        }
    }
}
