using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace CornerHud
{
    internal sealed class HardwareSampler : IDisposable
    {
        private readonly GpuCounter gpu = new GpuCounter();
        private ulong previousIdle;
        private ulong previousTotal;

        public double? ReadCpu()
        {
            ulong idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user))
                return null;

            ulong total = kernel + user;
            double? result = null;
            if (previousTotal != 0 && total > previousTotal && idle >= previousIdle)
            {
                double idleShare = (idle - previousIdle) / (double)(total - previousTotal);
                result = Math.Max(0, Math.Min(100, (1 - idleShare) * 100));
            }
            previousTotal = total;
            previousIdle = idle;
            return result;
        }

        public double? ReadGpu(List<ProcessGpuUsage> processes = null)
        {
            return gpu.Read(processes);
        }

        public void Dispose()
        {
            gpu.Dispose();
        }

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    }

    internal sealed class GpuCounter : IDisposable
    {
        private const uint MoreData = 0x800007D2u;
        private const uint FormatDouble = 0x00000200u;
        private const int MaxBufferSize = 4 * 1024 * 1024;
        private static readonly int ItemSize = Marshal.SizeOf(typeof(CounterItem));
        private IntPtr query;
        private IntPtr counter;
        private IntPtr buffer;
        private int capacity;

        public GpuCounter()
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out query) == 0)
                PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out counter);
        }

        public double? Read(List<ProcessGpuUsage> processes)
        {
            if (counter == IntPtr.Zero || PdhCollectQueryData(query) != 0)
                return null;

            int bytes = capacity;
            int count;
            uint status = PdhGetFormattedCounterArray(counter, FormatDouble, ref bytes, out count, buffer);
            if (status == MoreData && bytes > 0 && bytes <= MaxBufferSize)
            {
                if (bytes > capacity)
                {
                    buffer = buffer == IntPtr.Zero ? Marshal.AllocHGlobal(bytes) : Marshal.ReAllocHGlobal(buffer, (IntPtr)bytes);
                    capacity = bytes;
                }
                status = PdhGetFormattedCounterArray(counter, FormatDouble, ref bytes, out count, buffer);
            }
            if (status != 0 || count <= 0 || buffer == IntPtr.Zero)
                return null;

            var engines = new Dictionary<string, double>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                var item = (CounterItem)Marshal.PtrToStructure(IntPtr.Add(buffer, i * ItemSize), typeof(CounterItem));
                if (item.Status > 1 || double.IsNaN(item.Value) || double.IsInfinity(item.Value) || item.Value < 0)
                    continue;

                string instance = Marshal.PtrToStringUni(item.Name);
                int engineStart = instance == null ? -1 : instance.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                if (engineStart < 0)
                    continue;

                // Per-process instances share an engine when their adapter LUID, physical adapter, and engine match.
                string engine = instance.Substring(engineStart);
                int duplicateSuffix = engine.IndexOf('#');
                if (duplicateSuffix >= 0)
                    engine = engine.Substring(0, duplicateSuffix);
                double previous;
                engines.TryGetValue(engine, out previous);
                engines[engine] = previous + item.Value;

                int pid;
                if (processes != null && item.Value > 0 && engineStart > 5 &&
                    instance.StartsWith("pid_", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(instance.Substring(4, engineStart - 5), out pid) && pid > 0)
                    processes.Add(new ProcessGpuUsage { ProcessId = pid, Engine = engine, Percent = item.Value });
            }

            double? busiest = null;
            foreach (double value in engines.Values)
                busiest = Math.Max(busiest ?? 0, Math.Min(100, value));
            return busiest;
        }

        public void Dispose()
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);
            if (query != IntPtr.Zero)
                PdhCloseQuery(query);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CounterItem
        {
            public IntPtr Name;
            public uint Status;
            public double Value;
        }

        [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQuery(string dataSource, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode)]
        private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", CharSet = CharSet.Unicode)]
        private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref int bytes, out int count, IntPtr buffer);

        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);
    }
}
