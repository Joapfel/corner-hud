using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace CornerHud
{
    internal sealed class HudView : IDisposable
    {
        public const int Width = 336;
        public const int BarWidth = 924;
        public const int BarRadius = 16;
        private const int BarMetricsHeight = 94;
        private const int BarHeight = BarMetricsHeight + 29;
        private const int RightEdge = Width - 16;
        private const int CompactBodyHeight = 146;
        private const int DetailBodyHeight = 420;
        private const int PowerBodyHeight = 305;
        private const int PowerStatusBodyHeight = 121;
        private const int ProgramHeaderHeight = 60;
        private const int ProgramRowHeight = 16;
        private const int ShortcutFooterHeight = 36;
        private const int ShortcutRowHeight = 26;
        private const int ExpandedShortcutHeight = 3 * ShortcutRowHeight;
        private const int ShortcutPillHeight = 20;
        private const double HistorySeconds = 60;
        public static readonly Color Background = Color.FromArgb(18, 28, 35);
        private static readonly Color Border = Color.FromArgb(75, 93, 101);
        private static readonly Color TextColor = Color.FromArgb(239, 245, 247);
        private static readonly Color Muted = Color.FromArgb(174, 189, 197);
        private static readonly Color Grid = Color.FromArgb(49, 65, 74);
        private static readonly Color ShortcutFill = Color.FromArgb(29, 44, 53);
        private static readonly Color Wan = Color.FromArgb(164, 239, 200);
        private static readonly Color Pc = Color.FromArgb(255, 194, 133);
        private static readonly Color BarLight = Color.FromArgb(28, 48, 56);
        private static readonly Color BarDark = Color.FromArgb(18, 30, 40);
        private static readonly Color BarBorder = Color.FromArgb(58, 85, 90);
        private static readonly string[] ProgramByteUnits = { "B", "KB", "MB", "GB", "TB", "PB", "EB" };
        private readonly Font label = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly Font small = new Font("Segoe UI", 11, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly Font value = new Font("Consolas", 13, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly Font tableValue = new Font("Consolas", 11, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly Font large = new Font("Consolas", 39, FontStyle.Bold, GraphicsUnit.Pixel);
        private readonly Font barValue = new Font("Consolas", 34, FontStyle.Bold, GraphicsUnit.Pixel);
        private readonly Font barPercent = new Font("Consolas", 20, FontStyle.Bold, GraphicsUnit.Pixel);
        private readonly StringFormat rightAlign = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Far,
            FormatFlags = StringFormatFlags.NoWrap
        };
        private readonly StringFormat programName = new StringFormat
        {
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };

        public static int Height(OverlayMode mode, bool showShortcuts, PowerSnapshot power = null)
        {
            if (mode == OverlayMode.Bar)
                return BarHeight;
            int body = DetailBodyHeight + ProgramHeaderHeight + ProgramLimit(mode) * ProgramRowHeight + 4;
            if (mode == OverlayMode.Compact)
                body = CompactBodyHeight;
            else if (mode == OverlayMode.Power)
                body = power == null || power.Status != null ? PowerStatusBodyHeight : PowerBodyHeight;
            return body + ShortcutFooterHeight + (showShortcuts ? ExpandedShortcutHeight : 0);
        }

        private static int ProgramLimit(OverlayMode mode)
        {
            return mode == OverlayMode.Programs ? 10 : 3;
        }

        public void Draw(Graphics g, IList<Sample> history, OverlayMode mode, ProgramRanking ranking, string fpsStatus,
            bool showShortcuts, bool? startupEnabled, ISet<Keys> shortcuts, PowerSnapshot power = null)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Sample current = history.Count == 0 ? new Sample() : history[history.Count - 1];
            if (mode == OverlayMode.Bar)
            {
                DrawBar(g, current, shortcuts);
                return;
            }
            int height = Height(mode, showShortcuts, power);
            using (GraphicsPath shape = Outline(Width - 1, height - 1, 10))
            using (var border = new Pen(Border))
                g.DrawPath(border, shape);

            DrawPerformance(g, current);
            if (mode == OverlayMode.Power)
                DrawPower(g, power);
            else
            {
                DrawTraffic(g, current.Network);
                if (mode != OverlayMode.Compact)
                {
                    DrawDetails(g, history, current, fpsStatus);
                    DrawPrograms(g, current.Programs, ranking, ProgramLimit(mode));
                }
            }

            int footer = height - ShortcutFooterHeight - (showShortcuts ? ExpandedShortcutHeight : 0);
            DrawShortcuts(g, footer, mode, showShortcuts, startupEnabled, shortcuts);
        }

        private void DrawBar(Graphics g, Sample current, ISet<Keys> shortcuts)
        {
            const int performanceEnd = 322;
            const int pcEnd = 622;
            var bounds = new Rectangle(0, 0, BarWidth - 1, BarHeight - 1);
            using (GraphicsPath shape = Outline(bounds.Width, bounds.Height, BarRadius))
            using (var fill = new LinearGradientBrush(bounds, BarLight, BarDark, 12f))
            using (var stroke = new Pen(BarBorder))
            using (var divider = new Pen(Grid))
            {
                g.FillPath(fill, shape);
                g.DrawPath(stroke, shape);
                g.DrawLine(divider, performanceEnd, 10, performanceEnd, BarMetricsHeight - 13);
                g.DrawLine(divider, pcEnd, 10, pcEnd, BarMetricsHeight - 13);
                g.DrawLine(divider, 18, BarMetricsHeight - 3, BarWidth - 18, BarMetricsHeight - 3);
            }

            Text(g, "FPS", label, Muted, 18, 21);
            Text(g, Number(current.Fps, "0"), barValue, Wan, 17, 35);
            BarUsage(g, "CPU", current.Cpu, 118);
            BarUsage(g, "GPU", current.Gpu, 219);
            BarNetwork(g, "This PC", current.Network.Pc, Pc, performanceEnd + 18);
            BarNetwork(g, "Router WAN", current.Network.Router, Wan, pcEnd + 18);

            const int shortcutY = BarMetricsHeight + 3;
            using (var format = StringFormat.GenericTypographic)
            {
                float x = pcEnd + 8;
                if (shortcuts.Contains(Keys.F3) || shortcuts.Contains(Keys.F8))
                {
                    const string prefix = OverlayWindow.ShortcutPrefix + " +";
                    Text(g, prefix, small, Muted, x, shortcutY + 3);
                    x += g.MeasureString(prefix, small, PointF.Empty, format).Width + 8;
                }
                x = ShortcutPill(g, format, x, shortcutY, Keys.F3, shortcuts, "Nerd screen", "Nerd screen via tray");
                ShortcutPill(g, format, x, shortcutY, Keys.F8, shortcuts, "Hide overlay", "Hide via tray");
            }
        }

        private void BarUsage(Graphics g, string name, double? usage, int x)
        {
            Text(g, name, label, Muted, x + 1, 21);
            string number = Number(usage, "0");
            Text(g, number, barValue, TextColor, x, 35);
            if (usage.HasValue)
            {
                using (var format = StringFormat.GenericTypographic)
                    Text(g, "%", barPercent, TextColor, x + g.MeasureString(number, barValue, PointF.Empty, format).Width, 49);
            }
        }

        private void BarNetwork(Graphics g, string name, Traffic traffic, Color accent, int x)
        {
            Text(g, name, label, accent, x + 1, 10);
            using (var format = StringFormat.GenericTypographic)
                Text(g, "Mb/s", small, Muted, x + g.MeasureString(name, label, PointF.Empty, format).Width + 8, 12);
            BarRate(g, "↓ Down", GetRate(traffic, true), x);
            BarRate(g, "↑ Up", GetRate(traffic, false), x + 145);
        }

        private void BarRate(Graphics g, string direction, double? rate, int x)
        {
            Text(g, direction, label, Muted, x + 1, 28);
            Text(g, Number(rate, rate >= 1000 ? "0" : "0.0"), barValue, TextColor, x, 44);
        }

        private void DrawShortcuts(Graphics g, int top, OverlayMode mode, bool expanded, bool? startupEnabled, ISet<Keys> shortcuts)
        {
            Rule(g, top);
            int y = top + 7;
            using (var format = StringFormat.GenericTypographic)
            {
                float x = 13;
                if (expanded ? shortcuts.Count > 0 : shortcuts.Contains(Keys.F8) || shortcuts.Contains(Keys.F6))
                {
                    string prefix = OverlayWindow.ShortcutPrefix + (expanded ? " for all" : " +");
                    Text(g, prefix, small, Muted, x, y + 3);
                    x += g.MeasureString(prefix, small, PointF.Empty, format).Width + 8;
                }
                if (!expanded)
                {
                    x = ShortcutPill(g, format, x, y, Keys.F6, shortcuts, "More shortcuts", "More via tray");
                    ShortcutPill(g, format, x, y, Keys.F8, shortcuts, "Hide overlay", "Hide via tray");
                    return;
                }

                x = ShortcutPill(g, format, x, y, Keys.F3, shortcuts, "Edge bar", "Bar via tray");
                ShortcutPill(g, format, x, y, Keys.F4, shortcuts, mode == OverlayMode.Power ? "Back to HUD" : "PowerSnap",
                    mode == OverlayMode.Power ? "Back via tray" : "Power via tray");
                y += ShortcutRowHeight;
                x = ShortcutPill(g, format, 13, y, Keys.F5, shortcuts,
                    startupEnabled.HasValue ? (startupEnabled.Value ? "Startup on" : "Startup off") : "Toggle startup");
                x = ShortcutPill(g, format, x, y, Keys.F6, shortcuts, "Fewer shortcuts", "Fewer via tray");
                ShortcutPill(g, format, x, y, Keys.F7, shortcuts, "Rank order");
                y += ShortcutRowHeight;
                x = ShortcutPill(g, format, 13, y, Keys.F8, shortcuts, "Hide overlay", "Hide via tray");
                x = ShortcutPill(g, format, x, y, Keys.F9, shortcuts,
                    mode == OverlayMode.Compact || mode == OverlayMode.Power ? "Expand detail" : "Collapse detail");
                ShortcutPill(g, format, x, y, Keys.F10, shortcuts, mode == OverlayMode.Programs ? "3 programs" : "10 programs");
                y += ShortcutRowHeight;
                ShortcutPill(g, format, 13, y, Keys.F11, shortcuts, "Next corner");
            }
        }

        private float ShortcutPill(Graphics g, StringFormat format, float x, int y, Keys key, ISet<Keys> shortcuts,
            string action, string trayAction = null)
        {
            bool available = shortcuts.Contains(key);
            string keyText = available ? key.ToString() : "—";
            if (!available && trayAction != null)
            {
                keyText = "";
                action = trayAction;
            }
            float keyWidth = keyText.Length == 0 ? 0 : g.MeasureString(keyText, small, PointF.Empty, format).Width + 6;
            float width = (float)Math.Ceiling(keyWidth + g.MeasureString(action, small, PointF.Empty, format).Width) + 16;
            using (GraphicsPath pill = Outline(width, ShortcutPillHeight, ShortcutPillHeight / 2, x, y))
            using (var fill = new SolidBrush(ShortcutFill))
            using (var stroke = new Pen(Grid))
            {
                g.FillPath(fill, pill);
                g.DrawPath(stroke, pill);
            }
            if (keyWidth > 0)
                Text(g, keyText, small, available ? Wan : Muted, x + 7, y + 3);
            Text(g, action, small, TextColor, x + 7 + keyWidth, y + 3);
            return x + width + 6;
        }

        private void DrawPerformance(Graphics g, Sample current)
        {
            Text(g, Number(current.Fps, "0"), large, Wan, 12, 7);
            Text(g, "FPS", small, Muted, 105, 34);
            Meter(g, "CPU", current.Cpu, 13);
            Meter(g, "GPU", current.Gpu, 37);
            Rule(g, 64);
        }

        private void DrawPower(Graphics g, PowerSnapshot power)
        {
            Text(g, "PowerSnap", label, TextColor, 13, 74);
            Right(g, "Windows energy report", small, Muted, RightEdge, 76);
            if (power == null || power.Status != null)
            {
                Text(g, power == null ? "Reading the Windows energy report…" : power.Status, small, Muted, 13, 97);
                return;
            }

            DateTimeOffset start = power.Start.ToLocalTime();
            DateTimeOffset end = power.End.ToLocalTime();
            const string dateAndTime = "dd MMM HH:mm";
            string interval = start.ToString(dateAndTime) + " – " +
                end.ToString(start.Date == end.Date ? "HH:mm" : dateAndTime);
            Text(g, interval, small, Muted, 13, 97);
            Rule(g, 119);
            DrawEnergyRows(g, "App energy estimates", power.Apps, "No app estimates for this interval", 125);
            Rule(g, 227);
            DrawEnergyRows(g, "Hardware telemetry", power.Rails, "No metered hardware for this interval", 233);
        }

        private void DrawEnergyRows(Graphics g, string heading, PowerEntry[] rows, string empty, int y)
        {
            Text(g, heading, small, Wan, 13, y);
            Right(g, "Wh", small, Muted, RightEdge, y);
            y += 17;
            if (rows.Length == 0)
            {
                Text(g, empty, small, Muted, 13, y);
                return;
            }
            using (var nameBrush = new SolidBrush(TextColor))
            {
                foreach (PowerEntry entry in rows)
                {
                    g.DrawString(entry.Name, small, nameBrush, new RectangleF(13, y, 222, ProgramRowHeight), programName);
                    string amount = entry.WattHours < .0001 ? "<0.0001" : Number(entry.WattHours, "0.####");
                    Right(g, amount, tableValue, TextColor, RightEdge, y);
                    y += ProgramRowHeight;
                }
            }
        }

        private void Meter(Graphics g, string name, double? usage, int y)
        {
            Text(g, name, small, Muted, 153, y);
            Right(g, usage.HasValue ? Number(usage, "0") + "%" : "—", value, TextColor, RightEdge - 1, y - 2);
            using (var track = new SolidBrush(Grid))
            using (var fill = new SolidBrush(Wan))
            {
                int meterWidth = RightEdge - 159;
                g.FillRectangle(track, 156, y + 15, meterWidth, 3);
                if (usage.HasValue)
                    g.FillRectangle(fill, 156, y + 15, (float)(meterWidth * usage.Value / 100), 3);
            }
        }

        private void DrawTraffic(Graphics g, NetworkSample current)
        {
            Text(g, "Network", small, Muted, 13, 72);
            Right(g, "↓ Down", small, Muted, RightEdge - 98, 72);
            Right(g, "↑ Up", small, Muted, RightEdge, 72);
            TrafficRow(g, "Router WAN", current.Router, Wan, false, 92);
            TrafficRow(g, "This PC", current.Pc, Pc, true, 116);
        }

        private void TrafficRow(Graphics g, string name, Traffic rates, Color color, bool dashed, int y)
        {
            using (Pen mark = SeriesPen(color, dashed))
                g.DrawLine(mark, 16, y + 8, 29, y + 8);
            Text(g, name, label, TextColor, 35, y);
            Right(g, FormatRate(GetRate(rates, true)), value, TextColor, RightEdge - 98, y);
            Right(g, FormatRate(GetRate(rates, false)), value, TextColor, RightEdge, y);
        }

        private void DrawDetails(Graphics g, IList<Sample> history, Sample current, string fpsStatus)
        {
            Rule(g, 144);
            Text(g, "Last 60 seconds", label, TextColor, 13, 151);
            Right(g, "Shared scale per chart", small, Muted, RightEdge, 153);
            Chart(g, history, current.Time, true, 175);
            Chart(g, history, current.Time, false, 245);
            Text(g, "−60s", small, Muted, 14, 305);
            Right(g, "Now", small, Muted, RightEdge - 1, 305);
            Rule(g, 324);

            NetworkSample network = current.Network;
            string ping = !network.RouterPingMs.HasValue ? "—" :
                network.RouterPingMs.Value == 0 ? "<1 ms" : network.RouterPingMs.Value + " ms";
            Text(g, "Router ping " + ping, small, Muted, 13, 332);
            Right(g, "PC link " + (network.LinkMbps > 0 ? network.LinkMbps.ToString("N0") + " Mb/s" : "—"),
                small, Muted, RightEdge, 332);
            Text(g, "Today · while HUD runs", small, Muted, 13, 352);
            Right(g, "Down / Up", small, Muted, RightEdge, 352);
            Usage(g, "Router", network.RouterToday, 369);
            Usage(g, "PC adapter", network.PcToday, 386);

            string note = network.Router == null && network.RouterStatus != null
                ? network.RouterStatus
                : current.Fps.HasValue ? "PC adapter includes local transfers." : fpsStatus;
            Text(g, note, small, Muted, 13, 404);
        }

        private void DrawPrograms(Graphics g, ProgramActivitySnapshot activity, ProgramRanking ranking, int limit)
        {
            const int cpuRight = 107;
            const int gpuRight = 187;
            const int downRight = 225;
            const int upRight = 263;

            Rule(g, DetailBodyHeight);
            Text(g, "Top " + limit + " programs", label, TextColor, 13, DetailBodyHeight + 5);
            string rankName = ranking == ProgramRanking.InternetTotal ? "Internet total" : ranking.ToString();
            Right(g, "Ranked by " + rankName, small, Wan, RightEdge, DetailBodyHeight + 7);
            Text(g, "Internet totals since launch", small, Muted, 13, DetailBodyHeight + 24);
            Right(g, "Rates in Mb/s", small, Muted, RightEdge, DetailBodyHeight + 24);
            int header = DetailBodyHeight + 41;
            Text(g, "Program", small, Muted, 13, header);
            Right(g, "CPU", small, ranking == ProgramRanking.CPU ? Wan : Muted, cpuRight, header);
            Right(g, "GPU", small, ranking == ProgramRanking.GPU ? Wan : Muted, gpuRight, header);
            Color networkHeading = ranking == ProgramRanking.Network ? Wan : Muted;
            Right(g, "Down", small, networkHeading, downRight, header);
            Right(g, "Up", small, networkHeading, upRight, header);
            Right(g, "Total", small, ranking == ProgramRanking.InternetTotal ? Wan : Muted, RightEdge, header);

            int y = DetailBodyHeight + ProgramHeaderHeight;
            ProgramActivity[] rows = activity == null ? null : activity.Rows(ranking);
            if (rows == null || rows.Length == 0)
            {
                Text(g, activity == null ? "Collecting program readings…" : activity.EmptyMessage(ranking), small, Muted, 13, y);
                return;
            }

            using (var nameBrush = new SolidBrush(TextColor))
            {
                for (int i = 0; i < Math.Min(limit, rows.Length); i++, y += ProgramRowHeight)
                {
                    ProgramActivity program = rows[i];
                    g.DrawString(program.Name, small, nameBrush, new RectangleF(13, y + 1, 64, ProgramRowHeight), programName);
                    Right(g, FormatPercent(program.Cpu), small, TextColor, cpuRight, y + 1);
                    string gpu = FormatPercent(program.Gpu);
                    if (program.GpuEngine != null)
                        gpu += " " + program.GpuEngine;
                    Right(g, gpu, small, TextColor, gpuRight, y + 1);
                    Right(g, RateNumber(GetRate(program.Network, true)), tableValue, TextColor, downRight, y + 1);
                    Right(g, RateNumber(GetRate(program.Network, false)), tableValue, TextColor, upRight, y + 1);
                    Right(g, FormatProgramBytes(program.InternetTotal), tableValue, TextColor, RightEdge, y + 1);
                }
            }
        }

        private static string FormatProgramBytes(ulong? total)
        {
            if (!total.HasValue)
                return "—";
            double bytes = total.Value;
            int unit = 0;
            while (bytes >= 1000 && unit < ProgramByteUnits.Length - 1)
            {
                bytes /= 1000;
                unit++;
            }
            return bytes.ToString("0.#", CultureInfo.InvariantCulture) + " " + ProgramByteUnits[unit];
        }

        private static string FormatPercent(double? percent)
        {
            return percent.HasValue ? Number(percent, percent.Value >= 10 ? "0" : "0.0") + "%" : "—";
        }

        private void Usage(Graphics g, string device, Bytes totals, int y)
        {
            Text(g, device, small, TextColor, 13, y);
            string data = totals == null ? "—" : FormatBytes(totals.Down) + " / " + FormatBytes(totals.Up);
            Right(g, data, small, TextColor, RightEdge, y);
        }

        private void Chart(Graphics g, IList<Sample> history, double now, bool download, int y)
        {
            double peak = 0;
            foreach (Sample sample in history)
            {
                if (now - sample.Time > HistorySeconds)
                    continue;
                peak = Math.Max(peak, Math.Max(GetRate(sample.Network.Router, download) ?? 0,
                    GetRate(sample.Network.Pc, download) ?? 0));
            }
            double scale = ChartScale(peak);
            Text(g, download ? "Download" : "Upload", small, TextColor, 13, y);
            Right(g, scale.ToString("0.##", CultureInfo.InvariantCulture) + " Mb/s", small, Muted, RightEdge, y);

            var plot = new RectangleF(16, y + 17, RightEdge - 17, 39);
            using (var grid = new Pen(Grid))
            {
                for (int tick = 0; tick <= 2; tick++)
                    g.DrawLine(grid, plot.Left, plot.Top + tick * plot.Height / 2, plot.Right, plot.Top + tick * plot.Height / 2);
                for (int tick = 1; tick <= 3; tick++)
                    g.DrawLine(grid, plot.Left + tick * plot.Width / 4, plot.Top, plot.Left + tick * plot.Width / 4, plot.Bottom);
            }

            GraphicsState state = g.Save();
            g.SetClip(RectangleF.Inflate(plot, 1, 1));
            DrawSeries(g, history, plot, now, scale, download, true, Wan);
            DrawSeries(g, history, plot, now, scale, download, false, Pc);
            g.Restore(state);
        }

        private static void DrawSeries(Graphics g, IList<Sample> history, RectangleF plot, double now, double scale,
            bool download, bool router, Color color)
        {
            using (Pen pen = SeriesPen(color, !router))
            using (var dot = new SolidBrush(color))
            {
                var segment = new List<PointF>();
                double previousTime = double.NegativeInfinity;
                foreach (Sample sample in history)
                {
                    double? rate = GetRate(router ? sample.Network.Router : sample.Network.Pc, download);
                    if (!rate.HasValue || sample.Time - previousTime > 2.5)
                    {
                        DrawSegment(g, pen, dot, segment);
                        segment.Clear();
                    }
                    if (rate.HasValue)
                    {
                        float x = plot.Right - (float)((now - sample.Time) / HistorySeconds) * plot.Width;
                        float y = plot.Bottom - (float)Math.Min(rate.Value / scale, 1) * plot.Height;
                        segment.Add(new PointF(x, y));
                    }
                    previousTime = sample.Time;
                }
                DrawSegment(g, pen, dot, segment);
            }
        }

        private static Pen SeriesPen(Color color, bool dashed)
        {
            return new Pen(color, 1.7f)
            {
                DashStyle = dashed ? DashStyle.Dash : DashStyle.Solid,
                LineJoin = LineJoin.Round
            };
        }

        private static void DrawSegment(Graphics g, Pen pen, Brush dot, List<PointF> segment)
        {
            if (segment.Count > 1)
                g.DrawLines(pen, segment.ToArray());
            else if (segment.Count == 1)
                g.FillEllipse(dot, segment[0].X - 1.5f, segment[0].Y - 1.5f, 3, 3);
        }

        internal static double ChartScale(double peak)
        {
            if (peak <= 1)
                return 1;
            double magnitude = Math.Pow(10, Math.Floor(Math.Log10(peak)));
            if (magnitude >= peak)
                return magnitude;
            if (2 * magnitude >= peak)
                return 2 * magnitude;
            if (5 * magnitude >= peak)
                return 5 * magnitude;
            return 10 * magnitude;
        }

        private static double? GetRate(Traffic rates, bool download)
        {
            return rates == null ? (double?)null : download ? rates.Down : rates.Up;
        }

        private static string FormatRate(double? rate)
        {
            return rate.HasValue ? RateNumber(rate) + " Mb/s" : "—";
        }

        private static string RateNumber(double? rate)
        {
            return rate.HasValue ? Number(rate, rate.Value >= 100 ? "0" : "0.0") : "—";
        }

        private static string FormatBytes(ulong bytes)
        {
            if (bytes >= 1000000000)
                return (bytes / 1e9).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
            return (bytes / 1e6).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        }

        private static string Number(double? number, string format)
        {
            return number.HasValue ? number.Value.ToString(format, CultureInfo.InvariantCulture) : "—";
        }

        private void Rule(Graphics g, int y)
        {
            using (var pen = new Pen(Grid))
                g.DrawLine(pen, 16, y, RightEdge - 1, y);
        }

        private static void Text(Graphics g, string text, Font font, Color color, float x, float y)
        {
            using (var brush = new SolidBrush(color))
                g.DrawString(text, font, brush, x, y);
        }

        private void Right(Graphics g, string text, Font font, Color color, float x, float y)
        {
            using (var brush = new SolidBrush(color))
                g.DrawString(text, font, brush, x, y, rightAlign);
        }

        internal static GraphicsPath Outline(float width, float height, float radius, float x = 0, float y = 0)
        {
            float diameter = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(x, y, diameter, diameter, 180, 90);
            path.AddArc(x + width - diameter, y, diameter, diameter, 270, 90);
            path.AddArc(x + width - diameter, y + height - diameter, diameter, diameter, 0, 90);
            path.AddArc(x, y + height - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        public void Dispose()
        {
            label.Dispose();
            small.Dispose();
            value.Dispose();
            tableValue.Dispose();
            large.Dispose();
            barValue.Dispose();
            barPercent.Dispose();
            rightAlign.Dispose();
            programName.Dispose();
        }
    }
}
