using System;
using System.Collections.Generic;
using System.IO;

namespace EchoBrowser.Services
{
    /// <summary>Zielpfade und Risiko heruntergeladener Dateien. Der Dateiname kommt immer von der Website.</summary>
    public static class DownloadPaths
    {
        /// <summary>
        /// Freier Pfad im Zielordner: »Rechnung.pdf«, »Rechnung (1).pdf« … WebView2 überschreibt eine vorhandene Datei
        /// ohne Nachfrage – eine Website könnte sonst durch einen passenden Namen Dateien des Nutzers ersetzen.
        /// </summary>
        /// <param name="isTaken">Belegt durch eine Datei oder einen noch laufenden Download.</param>
        public static string Unique(string folder, string fileName, Func<string, bool> isTaken)
        {
            string path = Path.Combine(folder, fileName);
            if (!isTaken(path)) return path;

            string extension = Path.GetExtension(fileName);
            // "archiv.tar.gz" → "archiv (1).tar.gz"
            string inner = Path.GetExtension(Path.GetFileNameWithoutExtension(fileName));
            if (inner.Equals(".tar", StringComparison.OrdinalIgnoreCase)) extension = inner + extension;
            string name = fileName[..^extension.Length];

            for (int i = 1; i < 10_000; i++)
            {
                path = Path.Combine(folder, $"{name} ({i}){extension}");
                if (!isTaken(path)) return path;
            }
            return Path.Combine(folder, $"{name} ({Guid.NewGuid():N}){extension}");
        }

        /// <summary>Dateitypen, die beim Öffnen etwas ausführen, installieren oder als Laufwerk einbinden.</summary>
        private static readonly HashSet<string> RiskyExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".msi", ".msp", ".msix", ".msixbundle", ".appx", ".appxbundle", ".appinstaller", ".com", ".scr", ".pif", ".cpl",
            ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".sct", ".jar", ".jnlp",
            ".lnk", ".url", ".scf", ".reg", ".inf", ".msc", ".chm", ".gadget", ".library-ms", ".search-ms", ".settingcontent-ms",
            ".iso", ".img", ".vhd", ".vhdx", ".xll", ".rdp", ".diagcab", ".application", ".appref-ms", ".py", ".pyw", ".pyz",
            ".docm", ".dotm", ".xlsm", ".xlsb", ".xltm", ".xla", ".xlam", ".pptm", ".potm", ".ppsm", ".ppam"
        };

        /// <summary>Vor dem Öffnen nachfragen? Entscheidend ist die letzte Endung (»Rechnung.pdf.js« ist ein Skript).</summary>
        public static bool IsRisky(string path) => RiskyExtensions.Contains(Path.GetExtension(path.TrimEnd('.', ' ')));
    }
}
