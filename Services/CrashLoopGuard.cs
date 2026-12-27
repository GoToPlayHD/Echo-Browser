using System;
using System.Collections.Generic;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Erkennt Absturzschleifen: Stürzt etwas mehrmals kurz hintereinander ab, soll Echo es nicht wieder von selbst
    /// laden, sondern den Nutzer entscheiden lassen. Sonst startet dieselbe Seite den Absturz sofort erneut.
    /// </summary>
    public sealed class CrashLoopGuard
    {
        public const int MaxCrashes = 3;
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

        private readonly Queue<DateTime> _crashes = new();

        /// <summary>Absturz merken. Gibt true zurück, wenn es zu viele in kurzer Zeit waren.</summary>
        public bool Record(DateTime now)
        {
            _crashes.Enqueue(now);
            return IsLooping(now);
        }

        public bool IsLooping(DateTime now)
        {
            while (_crashes.Count > 0 && now - _crashes.Peek() > Window) _crashes.Dequeue();
            return _crashes.Count >= MaxCrashes;
        }
    }
}
