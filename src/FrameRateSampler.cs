using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualBasic.FileIO;

namespace CornerHud
{
    internal sealed class FrameRateSampler : IDisposable
    {
        private readonly object sync = new object();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Dictionary<string, FrameWindow> swapChains = new Dictionary<string, FrameWindow>();
        private readonly uint ownPid;
        private readonly string sessionName;
        private Process child;
        private uint targetPid;
        private string status = "Add PresentMon.exe for FPS";

        public FrameRateSampler(string executable)
        {
            using (Process self = Process.GetCurrentProcess())
            {
                ownPid = (uint)self.Id;
                sessionName = "CornerHUD-Session-" + self.SessionId;
            }

            if (!File.Exists(executable))
                return;
            var start = new ProcessStartInfo
            {
                FileName = Path.GetFullPath(executable),
                Arguments = "--output_stdout --no_console_stats --v1_metrics --exclude_dropped " +
                    "--no_track_gpu --no_track_input --stop_existing_session --session_name " + sessionName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            try
            {
                Process capture = Process.Start(start);
                child = capture;
                status = "Waiting for foreground frames";
                capture.ErrorDataReceived += delegate { };
                capture.BeginErrorReadLine();
                Task.Run(() => ReadFrames(capture));
            }
            catch (Win32Exception)
            {
                status = "Could not start PresentMon";
            }
        }

        public string Status
        {
            get
            {
                lock (sync)
                    return status;
            }
        }

        public double? Read()
        {
            uint pid;
            GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            lock (sync)
            {
                uint foreground = pid == ownPid ? 0 : pid;
                if (targetPid != foreground)
                {
                    targetPid = foreground;
                    swapChains.Clear();
                }

                FrameWindow best = null;
                double now = clock.Elapsed.TotalSeconds;
                foreach (FrameWindow window in swapChains.Values)
                {
                    window.Prune(now);
                    if (best == null || window.Count > best.Count)
                        best = window;
                }

                return best != null && best.Count >= 2 ? (double?)best.Fps : null;
            }
        }

        private void ReadFrames(Process capture)
        {
            try
            {
                using (var csv = new TextFieldParser(capture.StandardOutput))
                {
                    csv.SetDelimiters(",");
                    int processColumn = -1;
                    int chainColumn = -1;
                    int timeColumn = -1;
                    while (!csv.EndOfData)
                    {
                        string[] fields;
                        try { fields = csv.ReadFields(); }
                        catch (MalformedLineException) { continue; }
                        if (fields == null)
                            continue;

                        if (timeColumn < 0)
                        {
                            processColumn = FindColumn(fields, "ProcessID");
                            chainColumn = FindColumn(fields, "SwapChainAddress");
                            timeColumn = FindColumn(fields, "MsBetweenDisplayChange");
                            if (processColumn < 0 || chainColumn < 0)
                                timeColumn = -1;
                            continue;
                        }

                        if (fields.Length <= Math.Max(processColumn, Math.Max(chainColumn, timeColumn)))
                            continue;
                        uint pid;
                        if (!uint.TryParse(fields[processColumn], NumberStyles.None, CultureInfo.InvariantCulture, out pid))
                            continue;
                        RecordFrame(pid, fields[chainColumn], fields[timeColumn]);
                    }
                }
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            finally
            {
                lock (sync)
                {
                    swapChains.Clear();
                    status = "PresentMon stopped. Check capture permissions.";
                }
            }
        }

        private static int FindColumn(string[] fields, string name)
        {
            return Array.FindIndex(fields, field => string.Equals(field, name, StringComparison.OrdinalIgnoreCase));
        }

        private void RecordFrame(uint pid, string chain, string interval)
        {
            lock (sync)
            {
                if (pid == 0 || pid != targetPid)
                    return;
                double milliseconds;
                if (!double.TryParse(interval, NumberStyles.Float, CultureInfo.InvariantCulture, out milliseconds) ||
                    double.IsNaN(milliseconds) || milliseconds <= 0 || milliseconds > 1000)
                    return;

                double now = clock.Elapsed.TotalSeconds;
                FrameWindow window;
                if (!swapChains.TryGetValue(chain, out window))
                {
                    if (swapChains.Count >= 64)
                        swapChains.Clear();
                    window = new FrameWindow();
                    swapChains.Add(chain, window);
                }
                window.Add(now, milliseconds);
            }
        }

        public void Dispose()
        {
            if (child == null)
                return;
            try
            {
                if (!child.HasExited)
                {
                    var stop = new ProcessStartInfo
                    {
                        FileName = child.StartInfo.FileName,
                        Arguments = "--terminate_existing_session --session_name " + sessionName,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (Process stopper = Process.Start(stop))
                    {
                        if (!stopper.WaitForExit(600))
                            stopper.Kill();
                    }
                    child.WaitForExit(200);
                }
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            finally
            {
                try { if (!child.HasExited) child.Kill(); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
                finally { child.Dispose(); }
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    }

    internal sealed class FrameWindow
    {
        private readonly Queue<Frame> frames = new Queue<Frame>();
        private double milliseconds;

        public int Count { get { return frames.Count; } }
        public double Fps { get { return 1000 * Count / milliseconds; } }

        public void Add(double time, double duration)
        {
            frames.Enqueue(new Frame(time, duration));
            milliseconds += duration;
            Prune(time);
        }

        public void Prune(double now)
        {
            while (frames.Count > 0 && (frames.Count > 2000 || now - frames.Peek().Time > 1.25))
                milliseconds -= frames.Dequeue().Duration;
            if (frames.Count == 0)
                milliseconds = 0;
        }

        private struct Frame
        {
            public readonly double Time;
            public readonly double Duration;

            public Frame(double time, double duration)
            {
                Time = time;
                Duration = duration;
            }
        }
    }
}
