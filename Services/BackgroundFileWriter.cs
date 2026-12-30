using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Schreibt Dateien atomar im Hintergrund statt auf dem UI-Thread. Mehrere Aufträge für dieselbe Datei werden
    /// zusammengefasst (nur der neueste Inhalt wird geschrieben). Ein älterer Stand überschreibt nie einen neueren,
    /// und ein fehlgeschlagener Versuch (Datei kurz gesperrt) wird wiederholt.
    /// Der Inhalt wird vom Aufrufer auf dem UI-Thread erzeugt – so sieht der Hintergrund nie halb geänderte Daten.
    /// Beim Beenden wartet <see cref="Flush"/>, bis alles auf der Platte ist.
    /// </summary>
    public static class BackgroundFileWriter
    {
        private sealed record Job(string Path, string Contents, long Version, int Attempt);

        private const int MaxAttempts = 6;

        private static readonly object Sync = new();
        /// <summary>Immer nur ein Schreibvorgang – auch zwischen Hintergrund und <see cref="WriteNow"/>.</summary>
        private static readonly object WriteLock = new();
        /// <summary>Wer zugleich wartet, kehrte sonst zurück, während der andere seine Datei noch schreibt.</summary>
        private static readonly object FlushLock = new();
        private static readonly Dictionary<string, Job> Pending = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Zu lange gesperrt: neuer Versuch, sobald wieder etwas gespeichert wird, spätestens beim Beenden.</summary>
        private static readonly Dictionary<string, Job> GivenUp = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Neueste Version je Datei; ältere Aufträge werden verworfen.</summary>
        private static readonly Dictionary<string, long> Latest = new(StringComparer.OrdinalIgnoreCase);
        private static Task _worker = Task.CompletedTask;
        private static bool _running;

        public static void Enqueue(string path, string contents)
        {
            lock (Sync)
            {
                Pending[path] = NewJob(path, contents);
                TryGivenUpAgain();
                StartWorker();
            }
        }

        private static void StartWorker()
        {
            if (_running) return;
            _running = true;
            _worker = Task.Run(DrainAsync);
        }

        private static void TryGivenUpAgain()
        {
            foreach (var job in GivenUp.Values) Pending.TryAdd(job.Path, job with { Attempt = 1 });
            GivenUp.Clear();
        }

        /// <summary>
        /// Sofort und synchron schreiben. Noch wartende ältere Stände derselben Datei entfallen. Gibt false zurück, wenn die
        /// Datei gerade gesperrt ist – der Hintergrund versucht es dann weiter.
        /// </summary>
        public static bool WriteNow(string path, string contents)
        {
            Job job;
            lock (Sync)
            {
                job = NewJob(path, contents);
                Pending.Remove(path);
                GivenUp.Remove(path);
                if (GivenUp.Count > 0)
                {
                    TryGivenUpAgain();
                    StartWorker();
                }
            }
            // Gerade gesperrt: im Hintergrund weiter versuchen
            if (TryWrite(job)) return true;
            Retry(job);
            return false;
        }

        /// <summary>Wartet, bis alle ausstehenden Dateien geschrieben sind (beim Beenden der App).</summary>
        public static void Flush(TimeSpan? timeout = null)
        {
            lock (FlushLock)
            {
                // Erst selbst schreiben, was noch wartet (der Hintergrund macht zwischen Versuchen Pausen)
                Job[] jobs;
                lock (Sync)
                {
                    TryGivenUpAgain();
                    jobs = Pending.Values.ToArray();
                    Pending.Clear();
                }
                foreach (var job in jobs)
                {
                    for (int attempt = 0; attempt < 5 && !TryWrite(job); attempt++) Thread.Sleep(100);
                }

                Task worker;
                lock (Sync) worker = _worker;
                try
                {
                    worker.Wait(timeout ?? TimeSpan.FromSeconds(5));
                }
                catch (AggregateException)
                {
                    // Fehler wurden bereits protokolliert
                }
            }
        }

        private static Job NewJob(string path, string contents)
        {
            long version = Latest.GetValueOrDefault(path) + 1;
            Latest[path] = version;
            return new Job(path, contents, version, 0);
        }

        private static async Task DrainAsync()
        {
            while (true)
            {
                Job[] jobs;
                lock (Sync)
                {
                    if (Pending.Count == 0)
                    {
                        _running = false;
                        return;
                    }
                    jobs = Pending.Values.ToArray();
                    Pending.Clear();
                }

                bool failed = false;
                foreach (var job in jobs)
                {
                    if (TryWrite(job)) continue;
                    failed = true;
                    Retry(job);
                }
                if (failed) await Task.Delay(300);
            }
        }

        private static void Retry(Job job)
        {
            lock (Sync)
            {
                if (job.Attempt + 1 >= MaxAttempts)
                {
                    Log.Error($"{Path.GetFileName(job.Path)} konnte nach mehreren Versuchen nicht gespeichert werden");
                    if (Latest[job.Path] == job.Version) GivenUp[job.Path] = job;
                    return;
                }
                if (Latest[job.Path] != job.Version || Pending.ContainsKey(job.Path)) return; // es gibt Neueres
                Pending[job.Path] = job with { Attempt = job.Attempt + 1 };
                StartWorker();
            }
        }

        /// <summary>true: geschrieben oder von einem neueren Stand überholt.</summary>
        private static bool TryWrite(Job job)
        {
            lock (WriteLock)
            {
                lock (Sync)
                {
                    if (Latest[job.Path] != job.Version) return true;
                }
                try
                {
                    AtomicFile.WriteAllText(job.Path, job.Contents);
                    return true;
                }
                catch (Exception ex)
                {
                    if (job.Attempt == 0) Log.Warn($"{Path.GetFileName(job.Path)} konnte nicht gespeichert werden – neuer Versuch", ex);
                    return false;
                }
            }
        }
    }
}
