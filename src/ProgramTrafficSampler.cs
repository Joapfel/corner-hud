using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;

namespace CornerHud
{
    internal sealed class ProgramTrafficSampler : IDisposable
    {
        private static readonly ProgramTrafficSnapshot Waiting = new ProgramTrafficSnapshot("Collecting program traffic…");
        private static readonly ProgramTrafficSnapshot Idle = new ProgramTrafficSnapshot("No active program traffic");
        private readonly object gate = new object();
        private readonly string sessionName;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Dictionary<int, CachedName> names = new Dictionary<int, CachedName>();
        private KernelNetworkTrace trace;
        private ProgramTrafficSnapshot unavailable;
        private double lastSample;
        private bool disposed;

        public ProgramTrafficSampler()
        {
            using (Process self = Process.GetCurrentProcess())
                sessionName = "CornerHUD-Network-" + self.SessionId;
        }

        public ProgramTrafficSnapshot Read(bool enabled)
        {
            lock (gate)
            {
                if (disposed)
                    return null;
                if (!enabled)
                {
                    Stop();
                    unavailable = null;
                    return null;
                }
                if (unavailable != null)
                    return unavailable;

                if (trace == null)
                {
                    uint error = KernelNetworkTrace.Start(sessionName, out trace);
                    if (error != 0)
                    {
                        unavailable = new ProgramTrafficSnapshot(error == 5 || error == 1314
                            ? "Run as administrator for program traffic"
                            : "Windows network tracing unavailable (" + error + ")");
                        return unavailable;
                    }
                    lastSample = clock.Elapsed.TotalSeconds;
                    return Waiting;
                }
                if (!trace.IsRunning)
                {
                    Stop();
                    unavailable = new ProgramTrafficSnapshot("Network tracing stopped. Reopen this view to retry.");
                    return unavailable;
                }

                double now = clock.Elapsed.TotalSeconds;
                double elapsed = now - lastSample;
                lastSample = now;
                Dictionary<int, KernelNetworkTrace.TransferBytes> counts = trace.TakeCounts();
                if (elapsed <= 0 || elapsed > 3)
                    return Waiting;
                if (counts.Count == 0)
                    return Idle;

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
                }

                double toMbps = 8e-6 / elapsed;
                ProgramRate[] programs = grouped.OrderByDescending(entry => entry.Value.Down + entry.Value.Up)
                    .ThenBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                    .Take(10)
                    .Select(entry => new ProgramRate(entry.Key, new Traffic(entry.Value.Down * toMbps, entry.Value.Up * toMbps)))
                    .ToArray();
                return new ProgramTrafficSnapshot(programs);
            }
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

    internal sealed class ProgramTrafficSnapshot
    {
        private static readonly ProgramRate[] Empty = new ProgramRate[0];
        public readonly ProgramRate[] Programs;
        public readonly string Status;

        public ProgramTrafficSnapshot(string status)
        {
            Programs = Empty;
            Status = status;
        }

        public ProgramTrafficSnapshot(ProgramRate[] programs)
        {
            Programs = programs;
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
