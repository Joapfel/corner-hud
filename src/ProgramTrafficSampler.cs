using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;

namespace CornerHud
{
    internal sealed class ProgramTrafficSampler : IDisposable
    {
        private const string Waiting = "Collecting program traffic…";
        private readonly object gate = new object();
        private readonly string sessionName;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Dictionary<int, CachedName> names = new Dictionary<int, CachedName>();
        private readonly Dictionary<string, ulong> internetTotals = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        private readonly ProgramTrafficHistory history = new ProgramTrafficHistory();
        private KernelNetworkTrace trace;
        private string unavailable;
        private double lastSample;
        private bool disposed;

        public ProgramTrafficSampler()
        {
            using (Process self = Process.GetCurrentProcess())
                sessionName = "CornerHUD-Network-" + self.SessionId;
        }

        public ProgramTrafficSnapshot Read(bool includeRows)
        {
            lock (gate)
            {
                if (disposed)
                    return null;
                if (unavailable != null)
                    return includeRows ? new ProgramTrafficSnapshot(unavailable, false, SnapshotTotals()) : null;

                if (trace == null)
                {
                    uint error = KernelNetworkTrace.Start(sessionName, out trace);
                    if (error != 0)
                    {
                        unavailable = error == 5 || error == 1314
                            ? "Run as administrator for program traffic"
                            : "Windows network tracing unavailable (" + error + ")";
                        return includeRows ? new ProgramTrafficSnapshot(unavailable, false, SnapshotTotals()) : null;
                    }
                    lastSample = clock.Elapsed.TotalSeconds;
                    return includeRows ? new ProgramTrafficSnapshot(Waiting, true, SnapshotTotals()) : null;
                }
                if (!trace.IsRunning)
                {
                    Stop();
                    unavailable = "Network tracing stopped. Restart Corner HUD to retry.";
                    return includeRows ? new ProgramTrafficSnapshot(unavailable, false, SnapshotTotals()) : null;
                }

                Dictionary<int, KernelNetworkTrace.TransferBytes> counts = trace.TakeCounts();
                double now = clock.Elapsed.TotalSeconds;
                double start = lastSample;
                lastSample = now;
                if (names.Count > 256)
                    names.Clear();
                var grouped = new Dictionary<string, KernelNetworkTrace.TransferBytes>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in counts)
                {
                    string name = ProcessName(entry.Key, now);
                    KernelNetworkTrace.TransferBytes total;
                    grouped.TryGetValue(name, out total);
                    total.Down += entry.Value.Down;
                    total.Up += entry.Value.Up;
                    grouped[name] = total;
                    if (entry.Value.Internet > 0)
                    {
                        ulong internet;
                        internetTotals.TryGetValue(name, out internet);
                        internetTotals[name] = internet + entry.Value.Internet;
                    }
                }

                if (now <= start || now - start >= ProgramTrafficHistory.RetentionSeconds)
                {
                    // A long wait invalidates the rate window. The captured bytes still count toward the session.
                    history.Clear();
                    return includeRows ? new ProgramTrafficSnapshot(Waiting, true, SnapshotTotals()) : null;
                }

                ProgramRate[] programs = history.Record(start, now, grouped, includeRows);
                if (!includeRows)
                    return null;
                var totals = SnapshotTotals();
                return programs.Length == 0 ? new ProgramTrafficSnapshot("No active program traffic", true, totals)
                    : new ProgramTrafficSnapshot(programs, totals);
            }
        }

        private Dictionary<string, ulong> SnapshotTotals()
        {
            return new Dictionary<string, ulong>(internetTotals, StringComparer.OrdinalIgnoreCase);
        }

        private string ProcessName(int pid, double now)
        {
            if (pid == 0 || pid == 4)
                return "System";

            CachedName cached;
            if (names.TryGetValue(pid, out cached) && now < cached.Expires)
                return cached.Name;

            string name = "PID " + pid;
            try
            {
                using (Process process = Process.GetProcessById(pid))
                    name = process.ProcessName;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            names[pid] = new CachedName { Name = name, Expires = now + 5 };
            return name;
        }

        private void Stop()
        {
            if (trace != null)
            {
                trace.Dispose();
                trace = null;
                names.Clear();
                history.Clear();
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                Stop();
            }
        }

        private struct CachedName
        {
            public string Name;
            public double Expires;
        }
    }

    internal sealed class ProgramTrafficHistory
    {
        public const int RateWindowSeconds = 5;
        public const int RetentionSeconds = 30;
        private readonly Queue<Interval> intervals = new Queue<Interval>();
        private readonly Dictionary<string, double> lastActive = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private double? startedAt;

        public ProgramRate[] Record(double start, double end, Dictionary<string, KernelNetworkTrace.TransferBytes> counts,
            bool includeRows = true)
        {
            if (!startedAt.HasValue)
                startedAt = start;
            if (counts.Count > 0)
            {
                intervals.Enqueue(new Interval { Start = start, End = end, Counts = counts });
                foreach (string name in counts.Keys)
                    lastActive[name] = end;
            }

            double cutoff = Math.Max(startedAt.Value, end - RateWindowSeconds);
            while (intervals.Count > 0 && intervals.Peek().End <= cutoff)
                intervals.Dequeue();
            foreach (string name in lastActive.Where(entry => end - entry.Value >= RetentionSeconds).Select(entry => entry.Key).ToArray())
                lastActive.Remove(name);
            if (!includeRows)
                return null;

            var totals = new Dictionary<string, AveragedBytes>(StringComparer.OrdinalIgnoreCase);
            foreach (Interval interval in intervals)
            {
                double fraction = (interval.End - Math.Max(cutoff, interval.Start)) / (interval.End - interval.Start);
                foreach (var entry in interval.Counts)
                {
                    AveragedBytes total;
                    totals.TryGetValue(entry.Key, out total);
                    total.Down += entry.Value.Down * fraction;
                    total.Up += entry.Value.Up * fraction;
                    totals[entry.Key] = total;
                }
            }

            double toMbps = 8e-6 / (end - cutoff);
            return lastActive.Keys.Select(name =>
                {
                    AveragedBytes total;
                    totals.TryGetValue(name, out total);
                    return new ProgramRate(name, new Traffic(total.Down * toMbps, total.Up * toMbps));
                })
                .OrderByDescending(program => program.Rate.Down + program.Rate.Up)
                .ThenByDescending(program => lastActive[program.Name])
                .ThenBy(program => program.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public void Clear()
        {
            intervals.Clear();
            lastActive.Clear();
            startedAt = null;
        }

        private struct Interval
        {
            public double Start;
            public double End;
            public Dictionary<string, KernelNetworkTrace.TransferBytes> Counts;
        }

        private struct AveragedBytes
        {
            public double Down;
            public double Up;
        }
    }

    internal sealed class ProgramTrafficSnapshot
    {
        private static readonly ProgramRate[] Empty = new ProgramRate[0];
        private static readonly IReadOnlyDictionary<string, ulong> NoTotals = new Dictionary<string, ulong>();
        public readonly ProgramRate[] Programs;
        public readonly string Status;
        public readonly bool Available;
        public readonly IReadOnlyDictionary<string, ulong> InternetTotals;

        public ProgramTrafficSnapshot(string status, bool available = false, IReadOnlyDictionary<string, ulong> internetTotals = null)
        {
            Programs = Empty;
            Status = status;
            Available = available;
            InternetTotals = internetTotals ?? NoTotals;
        }

        public ProgramTrafficSnapshot(ProgramRate[] programs, IReadOnlyDictionary<string, ulong> internetTotals = null)
        {
            Programs = programs;
            Available = true;
            InternetTotals = internetTotals ?? NoTotals;
        }
    }

    internal sealed class ProgramRate
    {
        public readonly string Name;
        public readonly Traffic Rate;

        public ProgramRate(string name, Traffic rate)
        {
            Name = name;
            Rate = rate;
        }
    }
}
