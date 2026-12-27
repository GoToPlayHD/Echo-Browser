using System;
using System.Windows.Threading;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Speichern kurz nach der letzten Änderung bündeln, aber nie länger als eine feste Zeit aufschieben: Eine Seite,
    /// die ihren Titel jede Sekunde ändert (»(1) Neue Nachricht«), würde das Speichern sonst endlos verhindern.
    /// </summary>
    public sealed class SaveScheduler
    {
        private readonly DispatcherTimer _timer;
        private readonly TimeSpan _quiet;
        private readonly TimeSpan _maxDelay;
        private DateTime? _firstChange;

        public SaveScheduler(TimeSpan quiet, TimeSpan maxDelay, Action save)
        {
            _quiet = quiet;
            _maxDelay = maxDelay;
            _timer = new DispatcherTimer();
            _timer.Tick += (s, e) =>
            {
                Cancel();
                save();
            };
        }

        public void Schedule()
        {
            var now = DateTime.UtcNow;
            _firstChange ??= now;
            _timer.Stop();
            _timer.Interval = NextDelay(now, _firstChange.Value, _quiet, _maxDelay);
            _timer.Start();
        }

        /// <summary>Nichts mehr ausstehend (z.B. weil gerade direkt gespeichert wird).</summary>
        public void Cancel()
        {
            _timer.Stop();
            _firstChange = null;
        }

        internal static TimeSpan NextDelay(DateTime now, DateTime firstChange, TimeSpan quiet, TimeSpan maxDelay)
        {
            var left = firstChange + maxDelay - now;
            if (left < TimeSpan.Zero) return TimeSpan.Zero;
            return left < quiet ? left : quiet;
        }
    }
}
