using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace CornerHud
{
    internal enum ProgramRanking { Network, CPU, GPU, InternetTotal }

    internal sealed class ProgramHardwareSampler
    {
        private const uint QueryLimitedInformation = 0x1000;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private Dictionary<int, ProcessTimes> previous = new Dictionary<int, ProcessTimes>();
        private double lastSample;

        public void Reset()
        {
            previous.Clear();
            lastSample = 0;
        }

        public Dictionary<string, ProgramLoad> Read(List<ProcessGpuUsage> gpuSamples)
        {
            double now = clock.Elapsed.TotalSeconds;
            double elapsed = now - lastSample;
            double processorCount = Math.Max(1, GetActiveProcessorCount(0xffff));
            double timeToPercent = elapsed > 0 && elapsed <= 3 ? 100 / (elapsed * processorCount * 1e7) : 0;
            var current = new Dictionary<int, ProcessTimes>();
            var names = new Dictionary<int, string>();
            var loads = new Dictionary<string, ProgramLoad>(StringComparer.OrdinalIgnoreCase);
            Process[] processes;
            try { processes = Process.GetProcesses(); }
            catch (Win32Exception) { processes = new Process[0]; }
            foreach (Process process in processes)
            using (process)
            {
                int pid = process.Id;
                if (pid == 0)
                    continue;

                string name;
                try { name = pid == 4 ? "System" : process.ProcessName; }
                catch (InvalidOperationException) { continue; }
                catch (Win32Exception) { continue; }
                names[pid] = name;

                ProcessTimes measured;
                if (!ReadTimes(pid, out measured))
                    continue;
                current[pid] = measured;

                ProcessTimes before;
                if (timeToPercent > 0 && previous.TryGetValue(pid, out before) &&
                    measured.Created == before.Created && measured.Total >= before.Total)
                {
                    ProgramLoad load = LoadFor(loads, name);
                    double cpu = (measured.Total - before.Total) * timeToPercent;
                    load.Cpu = Math.Min(100, (load.Cpu ?? 0) + cpu);
                }
            }
            previous = current;
            lastSample = now;

            var programEngines = new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase);
            foreach (ProcessGpuUsage usage in gpuSamples)
            {
                string name;
                if (!names.TryGetValue(usage.ProcessId, out name))
                    name = usage.ProcessId == 4 ? "System" : "PID " + usage.ProcessId;

                Dictionary<string, double> engines;
                if (!programEngines.TryGetValue(name, out engines))
                {
                    engines = new Dictionary<string, double>(StringComparer.Ordinal);
                    programEngines.Add(name, engines);
                }
                double accumulated;
                engines.TryGetValue(usage.Engine, out accumulated);
                engines[usage.Engine] = accumulated + usage.Percent;
            }

            foreach (var item in programEngines)
            {
                ProgramLoad load = LoadFor(loads, item.Key);
                foreach (var engine in item.Value)
                {
                    double percent = Math.Min(100, engine.Value);
                    if (!load.Gpu.HasValue || percent > load.Gpu.Value)
                    {
                        load.Gpu = percent;
                        load.GpuEngine = EngineLabel(engine.Key);
                    }
                }
            }
            return loads;
        }

        private static ProgramLoad LoadFor(Dictionary<string, ProgramLoad> loads, string name)
        {
            ProgramLoad load;
            if (!loads.TryGetValue(name, out load))
            {
                load = new ProgramLoad();
                loads.Add(name, load);
            }
            return load;
        }

        private static string EngineLabel(string engine)
        {
            const string marker = "_engtype_";
            int start = engine.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
                return null;
            string type = engine.Substring(start + marker.Length);
            switch (type.ToUpperInvariant())
            {
                case "3D": return "3D";
                case "VIDEODECODE": return "Decode";
                case "VIDEOENCODE": return "Encode";
                case "VIDEOPROCESSING": return "Video";
                case "COMPUTE": return "Compute";
                case "COPY": return "Copy";
                case "OVERLAY": return "Overlay";
                default: return null;
            }
        }

        private static bool ReadTimes(int pid, out ProcessTimes times)
        {
            times = new ProcessTimes();
            IntPtr handle = OpenProcess(QueryLimitedInformation, false, (uint)pid);
            if (handle == IntPtr.Zero)
                return false;
            try
            {
                ulong exited, kernel, user;
                if (!GetProcessTimes(handle, out times.Created, out exited, out kernel, out user))
                    return false;
                times.Total = kernel + user;
                return true;
            }
            finally { CloseHandle(handle); }
        }

        private struct ProcessTimes
        {
            public ulong Created;
            public ulong Total;
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetActiveProcessorCount(ushort group);

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessTimes(IntPtr handle, out ulong created, out ulong exited, out ulong kernel, out ulong user);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }

    internal sealed class ProgramLoad
    {
        public double? Cpu;
        public double? Gpu;
        public string GpuEngine;
    }

    internal struct ProcessGpuUsage
    {
        public int ProcessId;
        public string Engine;
        public double Percent;
    }

    internal sealed class ProgramActivity
    {
        public readonly string Name;
        public readonly double? Cpu;
        public readonly double? Gpu;
        public readonly string GpuEngine;
        public readonly Traffic Network;
        public readonly ulong? InternetTotal;

        public ProgramActivity(string name, ProgramLoad load, bool gpuAvailable, Traffic network, ulong? internetTotal)
        {
            Name = name;
            Cpu = load == null ? null : load.Cpu;
            Gpu = !gpuAvailable ? (double?)null : load == null ? 0 : load.Gpu ?? 0;
            GpuEngine = load == null ? null : load.GpuEngine;
            Network = network;
            InternetTotal = internetTotal;
        }
    }

    internal sealed class ProgramActivitySnapshot
    {
        private const int MaximumRows = 10;
        private static readonly Traffic NoTraffic = new Traffic(0, 0);
        private readonly ProgramActivity[] networkRows;
        private readonly ProgramActivity[] cpuRows;
        private readonly ProgramActivity[] gpuRows;
        private readonly ProgramActivity[] internetRows;
        private readonly string networkStatus;
        private readonly bool networkAvailable;
        private readonly bool gpuAvailable;

        public ProgramActivitySnapshot(Dictionary<string, ProgramLoad> hardware, bool gpuAvailable, ProgramTrafficSnapshot traffic)
        {
            this.gpuAvailable = gpuAvailable;
            networkStatus = traffic.Status;
            networkAvailable = traffic.Available;
            var activities = new Dictionary<string, ProgramActivity>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in traffic.Programs)
            {
                ProgramLoad load;
                hardware.TryGetValue(item.Name, out load);
                activities[item.Name] = new ProgramActivity(item.Name, load, gpuAvailable, item.Rate, TotalFor(traffic, item.Name));
            }
            foreach (var item in hardware)
            {
                if (!activities.ContainsKey(item.Key))
                    activities.Add(item.Key, new ProgramActivity(item.Key, item.Value, gpuAvailable,
                        traffic.Available ? NoTraffic : null, TotalFor(traffic, item.Key)));
            }
            foreach (var total in traffic.InternetTotals)
            {
                if (!activities.ContainsKey(total.Key))
                    activities.Add(total.Key, new ProgramActivity(total.Key, null, gpuAvailable,
                        traffic.Available ? NoTraffic : null, total.Value));
            }

            // Network rows arrive ranked, with recently active programs kept through quiet intervals.
            networkRows = traffic.Programs.Take(MaximumRows).Select(item => activities[item.Name]).ToArray();
            cpuRows = Rank(activities.Values, item => item.Cpu);
            gpuRows = Rank(activities.Values, item => item.Gpu);
            internetRows = activities.Values.Where(item => item.InternetTotal > 0)
                .OrderByDescending(item => item.InternetTotal)
                .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .Take(MaximumRows).ToArray();
        }

        public ProgramActivity[] Rows(ProgramRanking ranking)
        {
            if (ranking == ProgramRanking.CPU)
                return cpuRows;
            if (ranking == ProgramRanking.GPU)
                return gpuRows;
            return ranking == ProgramRanking.InternetTotal ? internetRows : networkRows;
        }

        public string EmptyMessage(ProgramRanking ranking)
        {
            if (ranking == ProgramRanking.Network)
                return networkStatus ?? "No recent program traffic";
            if (ranking == ProgramRanking.CPU)
                return "No active program CPU readings yet";
            if (ranking == ProgramRanking.InternetTotal)
                return networkAvailable ? "No Internet transfers recorded this session" : networkStatus;
            return gpuAvailable ? "No active program GPU usage" : "GPU counters unavailable or warming up";
        }

        private static ulong? TotalFor(ProgramTrafficSnapshot traffic, string name)
        {
            ulong total;
            if (traffic.InternetTotals.TryGetValue(name, out total))
                return total;
            return traffic.Available ? (ulong?)0 : null;
        }

        private static ProgramActivity[] Rank(IEnumerable<ProgramActivity> source, Func<ProgramActivity, double?> metric)
        {
            return source.Where(item => metric(item) >= .05)
                .OrderByDescending(metric)
                .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .Take(MaximumRows)
                .ToArray();
        }
    }
}
