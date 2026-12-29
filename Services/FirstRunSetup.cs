using System;
using System.Windows;
using EchoBrowser.Models;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Ablauf der Ersteinrichtung (Views/FirstRunWindow). Jede Auswahl gilt sofort und steht sofort in settings.json; hier
    /// steht nur, ob die Einrichtung noch offen ist und bei welchem Schritt. Fährt der PC mittendrin herunter, geht sie
    /// beim nächsten Start dort weiter.
    /// </summary>
    public static class FirstRunSetup
    {
        public const int StepCount = 4;

        public static bool IsNeeded(AppSettings settings) => !settings.HasCompletedFirstRunLanguageSetup;

        /// <summary>
        /// Die Sprache von Windows gilt nur, bis die Einrichtung zum ersten Mal erscheint. Danach hat der Nutzer sie vielleicht
        /// schon geändert.
        /// </summary>
        public static bool UsesWindowsLanguage(AppSettings settings) => IsNeeded(settings) && settings.FirstRunStep == 0;

        /// <summary>Schritt, mit dem das Fenster beginnt (1 bis <see cref="StepCount"/>).</summary>
        public static int StartStep(AppSettings settings) =>
            IsNeeded(settings) ? Math.Clamp(settings.FirstRunStep, 1, StepCount) : 1;

        /// <summary>Fortschritt merken. Wer die Einrichtung noch einmal öffnet, ist schon fertig – dann bleibt alles, wie es ist.</summary>
        public static void Reached(int step)
        {
            var service = AppSettingsService.Instance;
            if (!IsNeeded(service.Settings) || service.Settings.FirstRunStep == step) return;
            service.Settings.FirstRunStep = step;
            service.Save();
        }

        /// <summary>Durchlaufen, übersprungen oder geschlossen: Die Einrichtung kommt nicht von selbst wieder.</summary>
        public static void Complete()
        {
            var service = AppSettingsService.Instance;
            if (!IsNeeded(service.Settings)) return;
            service.Settings.HasCompletedFirstRunLanguageSetup = true;
            service.Settings.FirstRunStep = 0;
            service.Save();
        }

        private const double CardWidth = 864;
        private const double CardHeight = 528;
        private const double ShadowMargin = 24;
        private const double CompactMargin = 8;
        /// <summary>Schmaler hat neben den Fragen kein Bild mehr Platz.</summary>
        private const double MinWidthWithPicture = 760;

        /// <summary>
        /// Lage des Fensters in geräteunabhängigen Einheiten: mittig über dem Hauptfenster, aber immer ganz im
        /// Arbeitsbereich des Bildschirms. Auf kleinen oder stark vergrößerten Bildschirmen schrumpfen erst der Rand für den
        /// Schatten, dann die Karte, zuletzt entfällt das Bild.
        /// </summary>
        /// <param name="owner">Hauptfenster in Bildschirmpixeln.</param>
        /// <param name="workArea">Arbeitsbereich (ohne Taskleiste) in Bildschirmpixeln.</param>
        /// <param name="scale">Skalierung des Bildschirms, 1,5 = 150 %.</param>
        public static FirstRunLayout Layout(Rect owner, Rect workArea, double scale)
        {
            double availableWidth = workArea.Width / scale, availableHeight = workArea.Height / scale;
            bool fits = availableWidth >= CardWidth + 2 * ShadowMargin && availableHeight >= CardHeight + 2 * ShadowMargin;
            double margin = fits ? ShadowMargin : CompactMargin;

            double width = Math.Min(CardWidth + 2 * margin, availableWidth);
            double height = Math.Min(CardHeight + 2 * margin, availableHeight);
            double left = (owner.Left + owner.Width / 2) / scale - width / 2;
            double top = (owner.Top + owner.Height / 2) / scale - height / 2;
            left = Math.Clamp(left, workArea.Left / scale, workArea.Left / scale + availableWidth - width);
            top = Math.Clamp(top, workArea.Top / scale, workArea.Top / scale + availableHeight - height);

            return new FirstRunLayout(new Rect(left, top, width, height), margin, IsCompact: !fits,
                ShowsPicture: width - 2 * margin >= MinWidthWithPicture);
        }
    }

    /// <summary>Lage und Dichte des Einrichtungsfensters, siehe <see cref="FirstRunSetup.Layout"/>.</summary>
    /// <param name="Margin">Rand um die Karte, in dem ihr Schatten liegt.</param>
    /// <param name="IsCompact">Wenig Platz: engere Abstände.</param>
    /// <param name="ShowsPicture">Neben den Fragen ist Platz für das Bild.</param>
    public sealed record FirstRunLayout(Rect Bounds, double Margin, bool IsCompact, bool ShowsPicture);
}
