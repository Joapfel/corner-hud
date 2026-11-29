using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Xml;
using System.Xml.Linq;

namespace CornerHud
{
    internal sealed class PowerSnapshot
    {
        public readonly string Status;
        public readonly DateTimeOffset Start;
        public readonly DateTimeOffset End;
        public readonly PowerEntry[] Apps;
        public readonly PowerEntry[] Rails;

        public PowerSnapshot(string status)
        {
            Status = status;
        }

        public PowerSnapshot(DateTimeOffset start, DateTimeOffset end, PowerEntry[] apps, PowerEntry[] rails)
        {
            Start = start;
            End = end;
            Apps = apps;
            Rails = rails;
        }
    }

    internal sealed class PowerEntry
    {
        public readonly string Name;
        public readonly double WattHours;

        public PowerEntry(string name, double wattHours)
        {
            Name = name;
            WattHours = wattHours;
        }
    }

    internal static class PowerSnapReport
    {
        public const int MaxApps = 5;
        public const int MaxRails = 3;
        private const double MillijoulesPerWattHour = 3600000;

        public static PowerSnapshot Read()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    return new PowerSnapshot("Run as administrator for PowerSnap");

            string report = Path.Combine(Path.GetTempPath(), "CornerHUD-PowerSnap-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                var command = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                    "/sleepstudy /xml /output \"" + report + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var process = Process.Start(command))
                {
                    if (!process.WaitForExit(20000))
                    {
                        if (!process.HasExited)
                            process.Kill();
                        process.WaitForExit(2000);
                        return new PowerSnapshot("Windows energy report timed out");
                    }
                    if (process.ExitCode != 0 || !File.Exists(report))
                        return new PowerSnapshot("Windows energy report unavailable");
                }

                using (XmlReader xml = XmlReader.Create(report, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    MaxCharactersInDocument = 8 * 1024 * 1024,
                    XmlResolver = null
                }))
                    return Parse(XDocument.Load(xml));
            }
            catch (Win32Exception) { return new PowerSnapshot("Could not run Windows PowerCfg"); }
            catch (XmlException) { return new PowerSnapshot("Windows energy report could not be read"); }
            catch (IOException) { return new PowerSnapshot("Windows energy report could not be read"); }
            catch (UnauthorizedAccessException) { return new PowerSnapshot("Windows energy report access denied"); }
            catch (InvalidOperationException) { return new PowerSnapshot("Windows energy report unavailable"); }
            finally
            {
                try { File.Delete(report); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal static PowerSnapshot Parse(XDocument report)
        {
            PowerSnapshot latest = null;
            if (report.Root != null && report.Root.Name.LocalName == "SleepStudy")
            {
                XNamespace ns = report.Root.Name.Namespace;
                foreach (XElement scenario in report.Root.Descendants(ns + "SrumData"))
                {
                    PowerSnapshot snapshot = ReadInterval(scenario);
                    if (snapshot != null && (latest == null || snapshot.End > latest.End))
                        latest = snapshot;
                }
            }
            return latest ?? new PowerSnapshot("No app or hardware energy in the Windows report");
        }

        private static PowerSnapshot ReadInterval(XElement data)
        {
            XElement interval = data.Parent;
            XNamespace ns = data.Name.Namespace;
            DateTimeOffset start;
            long ticks;
            if ((string)interval.Attribute("Type") != "Active" ||
                !DateTimeOffset.TryParse((string)(interval.Attribute("Timestamp") ?? interval.Attribute("TimeStamp")),
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out start) ||
                !long.TryParse((string)interval.Attribute("Duration"), NumberStyles.None, CultureInfo.InvariantCulture, out ticks) ||
                ticks <= 0 || ticks > DateTimeOffset.MaxValue.Ticks - start.Ticks)
                return null;

            // SleepStudy durations are 100 ns ticks. Its app records report average mW for the interval.
            var duration = TimeSpan.FromTicks(ticks);
            PowerEntry[] apps = Top(data.Descendants(ns + "PowerEstimationRecord").Select(row =>
                new PowerEntry(AppName((string)row.Attribute("AppId")),
                    Nonnegative(row, "TotalPowerConsumption") * duration.TotalHours / 1000)), MaxApps);

            // Reported rail energy is in millijoules. Package and core rails overlap, so prefer the package.
            var meters = data.Descendants(ns + "EnergyMeterRecord").ToArray();
            var railIds = new HashSet<string>(meters
                .Where(row => Nonnegative(row, "EnergyConsumption") > 0)
                .Select(row => (string)row.Attribute("RailId")), StringComparer.OrdinalIgnoreCase);
            PowerEntry[] rails = Top(meters.Where(row => !HasPackage((string)row.Attribute("RailId"), railIds))
                .Select(row => new PowerEntry(RailName((string)row.Attribute("RailId")),
                    Nonnegative(row, "EnergyConsumption") / MillijoulesPerWattHour)), MaxRails);
            return apps.Length == 0 && rails.Length == 0 ? null : new PowerSnapshot(start, start + duration, apps, rails);
        }

        private static PowerEntry[] Top(IEnumerable<PowerEntry> rows, int limit)
        {
            return rows.Where(row => row.WattHours > 0 && !string.IsNullOrWhiteSpace(row.Name))
                .GroupBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => new PowerEntry(group.Key, group.Sum(row => row.WattHours)))
                .OrderByDescending(row => row.WattHours)
                .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
                .Take(limit).ToArray();
        }

        private static ulong Nonnegative(XElement row, string field)
        {
            ulong value;
            return ulong.TryParse((string)row.Attribute(field), NumberStyles.None, CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        private static string AppName(string appId)
        {
            if (string.IsNullOrWhiteSpace(appId))
                return null;
            int path = Math.Max(appId.LastIndexOf('\\'), appId.LastIndexOf('/'));
            return appId.Substring(path + 1).Trim();
        }

        private static bool HasPackage(string railId, HashSet<string> railIds)
        {
            if (railId == null || !railId.StartsWith("RAPL_Package", StringComparison.OrdinalIgnoreCase))
                return false;
            int core = railId.IndexOf("_Core", StringComparison.OrdinalIgnoreCase);
            return core >= 0 && railIds.Contains(railId.Substring(0, core) + "_PKG");
        }

        private static string RailName(string railId)
        {
            const string prefix = "RAPL_Package";
            const string suffix = "_PKG";
            if (railId != null && railId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                railId.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return "CPU package " + railId.Substring(prefix.Length, railId.Length - prefix.Length - suffix.Length);
            return railId;
        }
    }
}
