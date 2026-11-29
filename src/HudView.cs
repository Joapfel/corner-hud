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
        private const int CompactWidth = 336;
        private const int DetailWidth = 410;
        private const int CompactBodyHeight = 146;
        private const int DetailBodyHeight = 420;
        private const int ProgramHeaderHeight = 60;
        private const int ProgramRowHeight = 16;
        private const int ShortcutFooterHeight = 36;
        private const int ShortcutRowHeight = 26;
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
        private readonly Font label = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly Font small = new Font("Segoe UI", 11, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly Font value = new Font("Consolas", 13, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly Font large = new Font("Consolas", 39, FontStyle.Bold, GraphicsUnit.Pixel);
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
        private int right;

        public static int Width(OverlayMode mode)
        {
            return mode == OverlayMode.Compact ? CompactWidth : DetailWidth;
        }

        public static int Height(OverlayMode mode, bool showShortcuts)
        {
            return (mode == OverlayMode.Compact ? CompactBodyHeight
                : DetailBodyHeight + ProgramHeaderHeight + ProgramLimit(mode) * ProgramRowHeight + 4)
                + ShortcutFooterHeight + (showShortcuts ? 2 * ShortcutRowHeight : 0);
        }

        private static int ProgramLimit(OverlayMode mode)
        {
            return mode == OverlayMode.Programs ? 10 : 3;
        }

        public void Draw(Graphics g, IList<Sample> history, OverlayMode mode, ProgramRanking ranking, string fpsStatus,
            bool showShortcuts, bool? startupEnabled, ISet<Keys> shortcuts)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Sample current = history.Count == 0 ? new Sample() : history[history.Count - 1];
            int width = Width(mode);
            int height = Height(mode, showShortcuts);
            right = width - 16;
            using (GraphicsPath shape = Outline(width - 1, height - 1, 10))
            using (var border = new Pen(Border))
                g.DrawPath(border, shape);

            DrawPerformance(g, current);
            DrawTraffic(g, current.Network);
            if (mode != OverlayMode.Compact)
            {
                DrawDetails(g, history, current, fpsStatus);
                DrawPrograms(g, current.Programs, ranking, ProgramLimit(mode));
            }

            int footer = height - ShortcutFooterHeight - (showShortcuts ? 2 * ShortcutRowHeight : 0);
            DrawShortcuts(g, footer, mode, showShortcuts, startupEnabled, shortcuts);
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
                x = ShortcutPill(g, format, x, y, Keys.F8, shortcuts, "Hide overlay", "Hide via tray");
                ShortcutPill(g, format, x, y, Keys.F6, shortcuts, expanded ? "Fewer shortcuts" : "More shortcuts",
                    expanded ? "Fewer via tray" : "More via tray");
                if (!expanded)
                    return;

                y += ShortcutRowHeight;
                x = ShortcutPill(g, format, 13, y, Keys.F9, shortcuts, mode == OverlayMode.Compact ? "Expand detail" : "Collapse detail");
                x = ShortcutPill(g, format, x, y, Keys.F10, shortcuts, mode == OverlayMode.Programs ? "3 programs" : "10 programs");
                ShortcutPill(g, format, x, y, Keys.F11, shortcuts, "Next corner");
                y += ShortcutRowHeight;
                x = ShortcutPill(g, format, 13, y, Keys.F7, shortcuts, "Change ranking");
                ShortcutPill(g, format, x, y, Keys.F5, shortcuts,
                    startupEnabled.HasValue ? (startupEnabled.Value ? "Startup on" : "Startup off") : "Toggle startup");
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

        private void Meter(Graphics g, string name, double? usage, int y)
        {
            Text(g, name, small, Muted, 153, y);
            Right(g, usage.HasValue ? Number(usage, "0") + "%" : "—", value, TextColor, right - 1, y - 2);
            using (var track = new SolidBrush(Grid))
            using (var fill = new SolidBrush(Wan))
            {
                int meterWidth = right - 159;
                g.FillRectangle(track, 156, y + 15, meterWidth, 3);
                if (usage.HasValue)
                    g.FillRectangle(fill, 156, y + 15, (float)(meterWidth * usage.Value / 100), 3);
            }
        }

        private void DrawTraffic(Graphics g, NetworkSample current)
        {
            Text(g, "Network", small, Muted, 13, 72);
            Right(g, "↓ Down", small, Muted, right - 98, 72);
            Right(g, "↑ Up", small, Muted, right, 72);
            TrafficRow(g, "Router WAN", current.Router, Wan, false, 92);
            TrafficRow(g, "This PC", current.Pc, Pc, true, 116);
        }

        private void TrafficRow(Graphics g, string name, Traffic rates, Color color, bool dashed, int y)
        {
            using (Pen mark = SeriesPen(color, dashed))
                g.DrawLine(mark, 16, y + 8, 29, y + 8);
            Text(g, name, label, TextColor, 35, y);
            Right(g, FormatRate(GetRate(rates, true)), value, TextColor, right - 98, y);
            Right(g, FormatRate(GetRate(rates, false)), value, TextColor, right, y);
        }

        private void DrawDetails(Graphics g, IList<Sample> history, Sample current, string fpsStatus)
        {
            Rule(g, 144);
            Text(g, "Last 60 seconds", label, TextColor, 13, 151);
            Right(g, "Shared scale per chart", small, Muted, right, 153);
            Chart(g, history, current.Time, true, 175);
            Chart(g, history, current.Time, false, 245);
            Text(g, "−60s", small, Muted, 14, 305);
            Right(g, "Now", small, Muted, right - 1, 305);
            Rule(g, 324);

            NetworkSample network = current.Network;
            string ping = !network.RouterPingMs.HasValue ? "—" :
                network.RouterPingMs.Value == 0 ? "<1 ms" : network.RouterPingMs.Value + " ms";
            Text(g, "Router ping " + ping, small, Muted, 13, 332);
            Right(g, "PC link " + (network.LinkMbps > 0 ? network.LinkMbps.ToString("N0") + " Mb/s" : "—"),
                small, Muted, right, 332);
            Text(g, "Today · while HUD runs", small, Muted, 13, 352);
            Right(g, "Down / Up", small, Muted, right, 352);
            Usage(g, "Router", network.RouterToday, 369);
            Usage(g, "PC adapter", network.PcToday, 386);

            string note = network.Router == null && network.RouterStatus != null
                ? network.RouterStatus
                : current.Fps.HasValue ? "PC adapter includes local transfers." : fpsStatus;
            Text(g, note, small, Muted, 13, 404);
        }

        private void DrawPrograms(Graphics g, ProgramActivitySnapshot activity, ProgramRanking ranking, int limit)
        {
            Rule(g, DetailBodyHeight);
            Text(g, "Top " + limit + " programs", label, TextColor, 13, DetailBodyHeight + 5);
            string rankName = ranking == ProgramRanking.InternetTotal ? "Internet total" : ranking.ToString();
            Right(g, "Ranked by " + rankName, small, Wan, right, DetailBodyHeight + 7);
            Text(g, "Internet totals since launch", small, Muted, 13, DetailBodyHeight + 24);
            int header = DetailBodyHeight + 41;
            Text(g, "Program", small, Muted, 13, header);
            Right(g, "CPU", small, ranking == ProgramRanking.CPU ? Wan : Muted, 143, header);
            Right(g, "GPU", small, ranking == ProgramRanking.GPU ? Wan : Muted, 224, header);
            Color networkHeading = ranking == ProgramRanking.Network ? Wan : Muted;
            Right(g, "↓ Mb/s", small, networkHeading, 273, header);
            Right(g, "↑ Mb/s", small, networkHeading, 321, header);
            Right(g, "Internet total", small, ranking == ProgramRanking.InternetTotal ? Wan : Muted, right, header);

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
                    g.DrawString(program.Name, small, nameBrush, new RectangleF(13, y + 1, 96, ProgramRowHeight), programName);
                    Right(g, FormatPercent(program.Cpu), small, TextColor, 143, y + 1);
                    string gpu = FormatPercent(program.Gpu);
                    if (program.GpuEngine != null)
                        gpu += " " + program.GpuEngine;
                    Right(g, gpu, small, TextColor, 224, y + 1);
                    Right(g, RateNumber(GetRate(program.Network, true)), value, TextColor, 273, y);
                    Right(g, RateNumber(GetRate(program.Network, false)), value, TextColor, 321, y);
                    Right(g, FormatProgramBytes(program.InternetTotal), value, TextColor, right, y);
                }
            }
        }

        private static string FormatProgramBytes(ulong? total)
        {
            if (!total.HasValue)
                return "—";
            ulong bytes = total.Value;
            if (bytes < 1000)
                return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            if (bytes < 1000000)
                return (bytes / 1e3).ToString("0.#", CultureInfo.InvariantCulture) + " KB";
            return FormatBytes(bytes);
        }

        private static string FormatPercent(double? percent)
        {
            return percent.HasValue ? Number(percent, percent.Value >= 10 ? "0" : "0.0") + "%" : "—";
        }

        private void Usage(Graphics g, string device, Bytes totals, int y)
        {
            Text(g, device, small, TextColor, 13, y);
            string data = totals == null ? "—" : FormatBytes(totals.Down) + " / " + FormatBytes(totals.Up);
            Right(g, data, small, TextColor, right, y);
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
            Right(g, scale.ToString("0.##", CultureInfo.InvariantCulture) + " Mb/s", small, Muted, right, y);

            var plot = new RectangleF(16, y + 17, right - 17, 39);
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
                g.DrawLine(pen, 16, y, right - 1, y);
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
            large.Dispose();
            rightAlign.Dispose();
            programName.Dispose();
        }
    }
}
