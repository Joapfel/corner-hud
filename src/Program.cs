using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace CornerHud
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool detail = false;
            bool fromStartup = false;
            IPAddress router = null;
            string defaultPresentMon = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PresentMon.exe");
            string presentMon = defaultPresentMon;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--detail")
                    detail = true;
                else if (args[i] == "--startup")
                    fromStartup = true;
                else if (args[i] == "--presentmon" && i + 1 < args.Length)
                    presentMon = args[++i];
                else if (args[i] == "--router" && i + 1 < args.Length &&
                    IPAddress.TryParse(args[++i], out router) && NetworkSampler.IsPrivateIpv4(router))
                    continue;
                else
                {
                    MessageBox.Show("Usage: CornerHUD.exe [--detail] [--presentmon path] [--router private-IPv4]",
                        "Corner HUD", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            }

            bool firstInstance;
            using (var instance = new Mutex(true, "Local\\CornerHud", out firstInstance))
            {
                if (!firstInstance)
                {
                    if (!fromStartup)
                        MessageBox.Show("Corner HUD is already running in the notification area.", "Corner HUD");
                    return;
                }

                string startupOptions = router == null ? "" : " --router " + router;
                if (presentMon != defaultPresentMon && File.Exists(presentMon))
                    startupOptions += " --presentmon \"" + Path.GetFullPath(presentMon) + "\"";
                var startup = new StartupPreference(Application.ExecutablePath, startupOptions, fromStartup);
                using (var overlay = new OverlayWindow(presentMon, router, detail, startup))
                    Application.Run(overlay);
            }
        }
    }

    internal enum OverlayMode { Compact, Detail, Programs, Power, Bar }

    internal sealed class Traffic
    {
        public readonly double Down;
        public readonly double Up;

        public Traffic(double down, double up)
        {
            Down = down;
            Up = up;
        }
    }

    internal sealed class Bytes
    {
        public readonly ulong Down;
        public readonly ulong Up;

        public Bytes(ulong down, ulong up)
        {
            Down = down;
            Up = up;
        }

        public Bytes Since(Bytes previous)
        {
            if (previous == null)
                return new Bytes(0, 0);
            return new Bytes(Down >= previous.Down ? Down - previous.Down : 0,
                Up >= previous.Up ? Up - previous.Up : 0);
        }

        public Bytes Add(Bytes other)
        {
            return new Bytes(Down + other.Down, Up + other.Up);
        }

        public Traffic MegabitsPerSecond(double elapsed)
        {
            return new Traffic(Down * 8e-6 / elapsed, Up * 8e-6 / elapsed);
        }
    }

    internal sealed class NetworkSample
    {
        public Traffic Router;
        public Traffic Pc;
        public Bytes RouterToday;
        public Bytes PcToday;
        public string RouterStatus;
        public string AdapterName;
        public long LinkMbps;
        public long? RouterPingMs;
        public string ConnectionKey;
    }

    internal sealed class Sample
    {
        public double Time;
        public double? Cpu;
        public double? Gpu;
        public double? Fps;
        public NetworkSample Network = new NetworkSample();
        public ProgramActivitySnapshot Programs;
    }
}
