using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CornerHud
{
    internal sealed class OverlayWindow : Form
    {
        private const int ToggleId = 1;
        private const int DetailId = 2;
        private const int ProgramsId = 3;
        private const int CornerId = 4;
        private const int RankingId = 5;
        private const int HotkeyMessage = 0x0312;
        private const int DpiChangedMessage = 0x02E0;
        private const uint Modifiers = 0x0002 | 0x0004 | 0x4000; // Ctrl, Shift, and no auto-repeat.
        private const string HideShortcut = "Ctrl + Shift + F8";
        private const string DetailShortcut = "Ctrl + Shift + F9";
        private const string ProgramsShortcut = "Ctrl + Shift + F10";
        private const string CornerShortcut = "Ctrl + Shift + F11";
        private const string RankingShortcut = "Ctrl + Shift + F7";
        private const string TrayHint = "Use tray menu";
        private enum Corner { TopLeft, TopRight, BottomRight, BottomLeft }

        private readonly NetworkSampler network;
        private readonly FrameRateSampler fps;
        private readonly HardwareSampler hardware = new HardwareSampler();
        private readonly ProgramHardwareSampler programHardware = new ProgramHardwareSampler();
        private readonly ProgramTrafficSampler programs = new ProgramTrafficSampler();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Timer timer = new Timer { Interval = 1000 };
        private readonly HudView view = new HudView();
        private readonly List<Sample> history = new List<Sample>();
        private readonly NotifyIcon tray;
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly ToolStripMenuItem showItem;
        private readonly ToolStripMenuItem detailItem;
        private readonly ToolStripMenuItem programsItem;
        private readonly ToolStripMenuItem cornerItem;
        private string screenName;
        private Corner corner;
        private OverlayMode mode;
        private ProgramRanking ranking;
        private bool hideShortcutAvailable;
        private bool detailShortcutAvailable;
        private bool programsShortcutAvailable;
        private bool cornerShortcutAvailable;
        private bool rankingShortcutAvailable;
        private bool disposing;
        private string connectionKey;
        private Task<Sample> pending;
        private float scale = 1;

        public OverlayWindow(string presentMon, IPAddress router, bool detail)
        {
            mode = detail ? OverlayMode.Detail : OverlayMode.Compact;
            network = new NetworkSampler(router);
            fps = new FrameRateSampler(presentMon);
            Text = "Corner HUD";
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = HudView.Background;
            Opacity = .97;
            DoubleBuffered = true;
            screenName = Screen.FromPoint(Cursor.Position).DeviceName;

            showItem = new ToolStripMenuItem("Show or hide  (" + HideShortcut + ")", null, delegate { ToggleVisible(); });
            detailItem = new ToolStripMenuItem("Network detail  (" + DetailShortcut + ")", null, delegate { ToggleDetail(); }) { Checked = detail };
            programsItem = new ToolStripMenuItem("Show up to 10 programs  (" + ProgramsShortcut + ")", null, delegate { TogglePrograms(); });
            cornerItem = new ToolStripMenuItem("Move to next corner  (" + CornerShortcut + ")", null, delegate { NextCorner(); });
            menu.Items.Add(showItem);
            menu.Items.Add(detailItem);
            menu.Items.Add(programsItem);
            var position = new ToolStripMenuItem("Position");
            position.DropDownItems.Add(cornerItem);
            position.DropDownItems.Add("Top left", null, delegate { SetCorner(Corner.TopLeft); });
            position.DropDownItems.Add("Top right", null, delegate { SetCorner(Corner.TopRight); });
            position.DropDownItems.Add("Bottom right", null, delegate { SetCorner(Corner.BottomRight); });
            position.DropDownItems.Add("Bottom left", null, delegate { SetCorner(Corner.BottomLeft); });
            menu.Items.Add(position);
            menu.Items.Add("Next monitor", null, delegate { NextMonitor(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { Close(); });
            tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "Corner HUD", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ToggleVisible(); };

            timer.Tick += async delegate { await RefreshSampleAsync(); };
            Shown += async delegate
            {
                Place();
                timer.Start();
                await RefreshSampleAsync();
            };
            Place();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                // Layered + transparent passes mouse input to the game. No-activate preserves keyboard focus.
                parameters.ExStyle |= 0x00080000 | 0x00000020 | 0x08000000 | 0x00000080;
                return parameters;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            hideShortcutAvailable = RegisterShortcut(ToggleId, Keys.F8, showItem, "Show or hide", HideShortcut);
            detailShortcutAvailable = RegisterShortcut(DetailId, Keys.F9, detailItem, "Network detail", DetailShortcut);
            programsShortcutAvailable = RegisterShortcut(ProgramsId, Keys.F10, programsItem, "Show up to 10 programs", ProgramsShortcut);
            cornerShortcutAvailable = RegisterShortcut(CornerId, Keys.F11, cornerItem, "Move to next corner", CornerShortcut);
            rankingShortcutAvailable = RegisterHotKey(Handle, RankingId, Modifiers, (uint)Keys.F7);
        }

        private bool RegisterShortcut(int id, Keys key, ToolStripMenuItem item, string action, string shortcut)
        {
            bool available = RegisterHotKey(Handle, id, Modifiers, (uint)key);
            if (item != null)
                item.Text = action + "  (" + (available ? shortcut : "shortcut unavailable") + ")";
            return available;
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            UnregisterHotKey(Handle, ToggleId);
            UnregisterHotKey(Handle, DetailId);
            UnregisterHotKey(Handle, ProgramsId);
            UnregisterHotKey(Handle, CornerId);
            UnregisterHotKey(Handle, RankingId);
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == HotkeyMessage)
            {
                int id = message.WParam.ToInt32();
                if (id == ToggleId)
                    ToggleVisible();
                else if (id == DetailId)
                    ToggleDetail();
                else if (id == ProgramsId)
                    TogglePrograms();
                else if (id == CornerId)
                    NextCorner();
                else if (id == RankingId)
                    NextRanking();
                return;
            }
            base.WndProc(ref message);
            if (message.Msg == DpiChangedMessage && !disposing && IsHandleCreated)
                BeginInvoke(new Action(Place));
        }

        private void ToggleVisible()
        {
            if (Visible)
                Hide();
            else
            {
                Place();
                Show();
            }
        }

        internal void ToggleDetail()
        {
            SetMode(mode == OverlayMode.Compact ? OverlayMode.Detail : OverlayMode.Compact);
        }

        private void TogglePrograms()
        {
            SetMode(mode == OverlayMode.Programs ? OverlayMode.Detail : OverlayMode.Programs);
        }

        private void NextRanking()
        {
            ranking = ranking == ProgramRanking.Network ? ProgramRanking.CPU
                : ranking == ProgramRanking.CPU ? ProgramRanking.GPU
                : ranking == ProgramRanking.GPU ? ProgramRanking.InternetTotal : ProgramRanking.Network;
            if (mode == OverlayMode.Compact || !Visible)
                SetMode(mode == OverlayMode.Compact ? OverlayMode.Detail : mode);
            else
                Invalidate();
        }

        private void SetMode(OverlayMode next)
        {
            mode = next;
            detailItem.Checked = mode != OverlayMode.Compact;
            programsItem.Checked = mode == OverlayMode.Programs;
            Place();
            if (!Visible)
                Show();
            Invalidate();
        }

        private void NextCorner()
        {
            SetCorner((Corner)(((int)corner + 1) % 4));
        }

        private void SetCorner(Corner next)
        {
            corner = next;
            Place();
        }

        private void NextMonitor()
        {
            Screen[] screens = Screen.AllScreens;
            int index = Array.FindIndex(screens, screen => screen.DeviceName == screenName);
            screenName = screens[(index + 1) % screens.Length].DeviceName;
            Place();
        }

        private void Place()
        {
            Screen screen = Array.Find(Screen.AllScreens, item => item.DeviceName == screenName) ?? Screen.PrimaryScreen;
            Rectangle area = screen.WorkingArea;
            int viewWidth = HudView.Width(mode);
            int viewHeight = HudView.Height(mode);
            float dpiScale = IsHandleCreated ? Math.Max(96, GetDpiForWindow(Handle)) / 96f : 1;
            scale = Math.Min(dpiScale, Math.Min(area.Width / (viewWidth + 28f), area.Height / (viewHeight + 28f)));

            int width = (int)Math.Round(viewWidth * scale);
            int height = (int)Math.Round(viewHeight * scale);
            int margin = (int)Math.Round(14 * scale);
            bool right = corner == Corner.TopRight || corner == Corner.BottomRight;
            bool bottom = corner == Corner.BottomRight || corner == Corner.BottomLeft;
            int x = right ? area.Right - width - margin : area.Left + margin;
            int y = bottom ? area.Bottom - height - margin : area.Top + margin;
            SetBounds(Math.Max(area.Left, x), Math.Max(area.Top, y), width, height);

            using (GraphicsPath shape = HudView.Outline(width, height, 10 * scale))
            {
                Region old = Region;
                Region = new Region(shape);
                if (old != null)
                    old.Dispose();
            }
        }

        private async Task RefreshSampleAsync()
        {
            if (disposing || pending != null)
                return;

            try
            {
                bool measurePrograms = Visible && mode != OverlayMode.Compact;
                pending = Task.Run(async () =>
                {
                    var gpuProcesses = measurePrograms ? new List<ProcessGpuUsage>() : null;
                    var sample = new Sample { Cpu = hardware.ReadCpu(), Gpu = hardware.ReadGpu(gpuProcesses), Fps = fps.Read() };
                    var traffic = programs.Read(measurePrograms);
                    if (measurePrograms)
                    {
                        var loads = programHardware.Read(gpuProcesses);
                        if (traffic != null)
                            sample.Programs = new ProgramActivitySnapshot(loads, sample.Gpu.HasValue, traffic);
                    }
                    else
                        programHardware.Reset();
                    sample.Network = await network.ReadAsync().ConfigureAwait(false);
                    sample.Time = clock.Elapsed.TotalSeconds;
                    return sample;
                });
                Sample current = await pending;
                if (!disposing)
                    AddSample(current);
            }
            finally
            {
                pending = null;
            }
        }

        internal void AddSample(Sample current)
        {
            if (connectionKey != current.Network.ConnectionKey)
            {
                history.Clear();
                connectionKey = current.Network.ConnectionKey;
            }

            history.Add(current);
            history.RemoveAll(sample => current.Time - sample.Time > 62);
            if (Visible)
                Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.ScaleTransform(scale, scale);
            view.Draw(e.Graphics, history, mode, ranking, fps.Status,
                hideShortcutAvailable ? HideShortcut : "Use tray icon",
                detailShortcutAvailable ? DetailShortcut : TrayHint,
                programsShortcutAvailable ? ProgramsShortcut : TrayHint,
                cornerShortcutAvailable ? CornerShortcut : TrayHint,
                rankingShortcutAvailable ? RankingShortcut : "Shortcut unavailable");
        }

        protected override void Dispose(bool disposingManaged)
        {
            if (disposingManaged && !disposing)
            {
                disposing = true;
                timer.Dispose();
                tray.Dispose();
                menu.Dispose();
                programs.Dispose();
                fps.Dispose();
                view.Dispose();

                if (pending == null || pending.IsCompleted)
                    DisposeCollectors();
                else
                    pending.ContinueWith(delegate { DisposeCollectors(); }, TaskScheduler.Default);
            }
            base.Dispose(disposingManaged);
        }

        private void DisposeCollectors()
        {
            hardware.Dispose();
            network.Dispose();
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(IntPtr window, int id);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr window);
    }
}
