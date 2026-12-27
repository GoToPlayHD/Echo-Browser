using System;
using System.Windows.Media.Imaging;

namespace EchoBrowser.Services
{
    /// <summary>Bilder von der Platte laden, ohne die Datei offen zu halten.</summary>
    public static class ImageFiles
    {
        /// <summary>
        /// Bild sofort ganz einlesen. Sonst bliebe die Datei gesperrt, solange das Bild lebt – Symbole von Erweiterungen
        /// ließen sich dann weder aktualisieren noch löschen.
        /// </summary>
        public static BitmapImage Load(string path, int decodePixelWidth = 0)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path, UriKind.Absolute);
            if (decodePixelWidth > 0) image.DecodePixelWidth = decodePixelWidth;
            image.EndInit();
            image.Freeze();
            return image;
        }
    }
}
