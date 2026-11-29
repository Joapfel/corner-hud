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
        private const int HotkeyMessage = 0x0312;
        private const int DpiChangedMessage = 0x02E0;
        private const uint Modifiers = 0x0002 | 0x0004 | 0x4000; // Ctrl, Shift, and no auto-repeat.
        internal const string ShortcutPrefix = "Ctrl + Shift";
        private enum Corner { TopLeft, TopRight, BottomRight, BottomLeft }

        private readonly NetworkSampler network;
        private readonly FrameRateSampler fps;
        private readonly StartupPreference startup;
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
        private readonly ToolStripMenuItem powerItem;
        private readonly ToolStripMenuItem barItem;
        private readonly ToolStripMenuItem cornerItem;
        private readonly ToolStripItem[] cornerChoices;
        private readonly ToolStripMenuItem topEdgeItem;
        private readonly ToolStripMenuItem bottomEdgeItem;
        private readonly ToolStripMenuItem shortcutsItem;
        private readonly ToolStripMenuItem startupItem;
        private readonly HashSet<Keys> shortcuts = new HashSet<Keys>();
        private string screenName;
        private Corner corner;
        private OverlayMode mode;
        private OverlayMode powerReturnMode;
        private OverlayMode barReturnMode = OverlayMode.Detail;
        private bool barAtBottom;
        private PowerSnapshot power;
        private bool powerPending;
        private double powerRefreshAt;
        private ProgramRanking ranking;
        private bool showShortcuts;
        private bool disposing;
        private string connectionKey;
        private Task<Sample> pending;
        private float scale = 1;
        private bool ShowsPrograms { get { return mode == OverlayMode.Detail || mode == OverlayMode.Programs; } }

        public OverlayWindow(string presentMon, IPAddress router, bool detail, StartupPreference startup)
        {
            this.startup = startup;
            mode = detail ? OverlayMode.Detail : OverlayMode.Bar;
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

            showItem = new ToolStripMenuItem("Show or hide", null, delegate { ToggleVisible(); });
            detailItem = new ToolStripMenuItem("Network detail", null, delegate { ToggleDetail(); }) { Checked = detail };
            programsItem = new ToolStripMenuItem("Show up to 10 programs", null, delegate { TogglePrograms(); });
            powerItem = new ToolStripMenuItem("PowerSnap", null, delegate { TogglePower(); });
            barItem = new ToolStripMenuItem("Edge bar", null, delegate { ToggleBar(); });
            cornerItem = new ToolStripMenuItem("Move to next corner", null, delegate { NextCorner(); });
            shortcutsItem = new ToolStripMenuItem("Show shortcuts", null, delegate { ToggleShortcuts(); });
            startupItem = new ToolStripMenuItem("Start at Windows sign-in", null, delegate { ToggleStartup(); })
            { Checked = startup.Enabled == true };
            menu.Items.Add(showItem);
            menu.Items.Add(detailItem);
            menu.Items.Add(programsItem);
            menu.Items.Add(powerItem);
            menu.Items.Add(barItem);
            var position = new ToolStripMenuItem("Position");
            position.DropDownItems.Add(cornerItem);
            cornerChoices = new[]
            {
                position.DropDownItems.Add("Top left", null, delegate { SetCorner(Corner.TopLeft); }),
                position.DropDownItems.Add("Top right", null, delegate { SetCorner(Corner.TopRight); }),
                position.DropDownItems.Add("Bottom right", null, delegate { SetCorner(Corner.BottomRight); }),
                position.DropDownItems.Add("Bottom left", null, delegate { SetCorner(Corner.BottomLeft); })
            };
            topEdgeItem = new ToolStripMenuItem("Top edge", null, delegate { SetBarEdge(false); }) { Available = false, Checked = true };
            bottomEdgeItem = new ToolStripMenuItem("Bottom edge", null, delegate { SetBarEdge(true); }) { Available = false };
            position.DropDownItems.Add(topEdgeItem);
            position.DropDownItems.Add(bottomEdgeItem);
            menu.Items.Add(position);
            menu.Items.Add("Next monitor", null, delegate { NextMonitor(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(shortcutsItem);
            menu.Items.Add(startupItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { Close(); });
            tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "Corner HUD", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ToggleVisible(); };

            timer.Tick += async delegate
            {
                await RefreshSampleAsync();
                await RefreshPowerAsync();
            };
            Shown += async delegate
            {
                Place();
                timer.Start();
                await RefreshSampleAsync();
            };
            UpdateViewMenu();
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
            RegisterShortcut(Keys.F3, barItem);
            RegisterShortcut(Keys.F4, powerItem);
            RegisterShortcut(Keys.F5, startupItem);
            RegisterShortcut(Keys.F6, shortcutsItem);
            RegisterShortcut(Keys.F7);
            RegisterShortcut(Keys.F8, showItem);
            RegisterShortcut(Keys.F9, detailItem);
            RegisterShortcut(Keys.F10, programsItem);
            RegisterShortcut(Keys.F11, cornerItem);
        }

        private void RegisterShortcut(Keys key, ToolStripMenuItem item = null)
        {
            bool available = RegisterHotKey(Handle, (int)key, Modifiers, (uint)key);
            if (available)
                shortcuts.Add(key);
            if (item != null)
                item.ShortcutKeyDisplayString = available ? ShortcutPrefix + " + " + key : "Shortcut unavailable";
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            foreach (Keys key in shortcuts)
                UnregisterHotKey(Handle, (int)key);
            shortcuts.Clear();
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == HotkeyMessage)
            {
                switch ((Keys)message.WParam.ToInt32())
                {
                    case Keys.F3: ToggleBar(); break;
                    case Keys.F4: TogglePower(); break;
                    case Keys.F5: ToggleStartup(); break;
                    case Keys.F6: ToggleShortcuts(); break;
                    case Keys.F7: NextRanking(); break;
                    case Keys.F8: ToggleVisible(); break;
                    case Keys.F9: ToggleDetail(); break;
                    case Keys.F10: TogglePrograms(); break;
                    case Keys.F11: NextCorner(); break;
                }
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

        private void ToggleShortcuts()
        {
            if (mode == OverlayMode.Bar)
            {
                showShortcuts = true;
                shortcutsItem.Checked = true;
                SetMode(barReturnMode);
                return;
            }
            showShortcuts = !showShortcuts;
            shortcutsItem.Checked = showShortcuts;
            Place();
            if (!Visible)
                Show();
            Invalidate();
        }

        private void ToggleStartup()
        {
            bool updated = startup.Toggle();
            startupItem.Checked = startup.Enabled == true;
            string message = updated
                ? startupItem.Checked ? "Starts at Windows sign-in." : "Startup at Windows sign-in is off."
                : "Could not change Windows startup.";
            tray.ShowBalloonTip(2500, "Corner HUD", message, updated ? ToolTipIcon.Info : ToolTipIcon.Warning);
            Invalidate();
        }

        internal void ToggleDetail()
        {
            SetMode(ShowsPrograms ? OverlayMode.Compact : OverlayMode.Detail);
        }

        private void TogglePrograms()
        {
            SetMode(mode == OverlayMode.Programs ? OverlayMode.Detail : OverlayMode.Programs);
        }

        private void ToggleBar()
        {
            if (mode == OverlayMode.Bar)
            {
                SetMode(barReturnMode);
                return;
            }
            if (mode != OverlayMode.Power || powerReturnMode != OverlayMode.Bar)
                barReturnMode = mode;
            SetMode(OverlayMode.Bar);
        }

        private async void TogglePower()
        {
            if (mode == OverlayMode.Power)
            {
                SetMode(powerReturnMode);
                return;
            }
            if (mode != OverlayMode.Bar || barReturnMode != OverlayMode.Power)
                powerReturnMode = mode;
            SetMode(OverlayMode.Power);
            await RefreshPowerAsync();
        }

        private async Task RefreshPowerAsync()
        {
            if (disposing || !Visible || mode != OverlayMode.Power || powerPending || clock.Elapsed.TotalSeconds < powerRefreshAt)
                return;
            powerPending = true;
            try
            {
                PowerSnapshot snapshot = await Task.Run(() => PowerSnapReport.Read());
                if (!disposing)
                {
                    power = snapshot;
                    if (mode == OverlayMode.Power && Visible)
                    {
                        Place();
                        Invalidate();
                    }
                }
            }
            finally
            {
                powerPending = false;
                powerRefreshAt = clock.Elapsed.TotalSeconds + 300;
            }
        }

        private void NextRanking()
        {
            ranking = ranking == ProgramRanking.Network ? ProgramRanking.CPU
                : ranking == ProgramRanking.CPU ? ProgramRanking.GPU
                : ranking == ProgramRanking.GPU ? ProgramRanking.InternetTotal : ProgramRanking.Network;
            if (!ShowsPrograms || !Visible)
                SetMode(ShowsPrograms ? mode : OverlayMode.Detail);
            else
                Invalidate();
        }

        private void SetMode(OverlayMode next)
        {
            mode = next;
            UpdateViewMenu();
            Place();
            if (!Visible)
                Show();
            Invalidate();
        }

        private void UpdateViewMenu()
        {
            detailItem.Checked = ShowsPrograms;
            programsItem.Checked = mode == OverlayMode.Programs;
            powerItem.Checked = mode == OverlayMode.Power;
            bool bar = mode == OverlayMode.Bar;
            barItem.Text = bar ? "Back to nerd screen" : "Edge bar";
            barItem.Checked = bar;
            cornerItem.Text = bar ? "Switch screen edge" : "Move to next corner";
            foreach (ToolStripItem choice in cornerChoices)
                choice.Available = !bar;
            topEdgeItem.Available = bar;
            bottomEdgeItem.Available = bar;
        }

        private void NextCorner()
        {
            if (mode == OverlayMode.Bar)
                SetBarEdge(!barAtBottom);
            else
                SetCorner((Corner)(((int)corner + 1) % 4));
        }

        private void SetBarEdge(bool bottom)
        {
            barAtBottom = bottom;
            topEdgeItem.Checked = !bottom;
            bottomEdgeItem.Checked = bottom;
            Place();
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
            bool bar = mode == OverlayMode.Bar;
            int viewWidth = bar ? HudView.BarWidth : HudView.Width;
            int viewHeight = HudView.Height(mode, showShortcuts, power);
            int maximumHeight = bar ? viewHeight : HudView.Height(OverlayMode.Programs, true);
            float dpiScale = IsHandleCreated ? Math.Max(96, GetDpiForWindow(Handle)) / 96f : 1;
            // Fit the tallest view at the same scale so expanding never changes the width.
            scale = Math.Min(dpiScale, Math.Min(area.Width / (viewWidth + 28f), area.Height / (maximumHeight + 28f)));

            int width = (int)Math.Round(viewWidth * scale);
            int height = (int)Math.Round(viewHeight * scale);
            int margin = (int)Math.Round(14 * scale);
            bool right = corner == Corner.TopRight || corner == Corner.BottomRight;
            bool bottom = bar ? barAtBottom : corner == Corner.BottomRight || corner == Corner.BottomLeft;
            int x = bar ? area.Left + (area.Width - width) / 2 : right ? area.Right - width - margin : area.Left + margin;
            int y = bottom ? area.Bottom - height - margin : area.Top + margin;
            SetBounds(Math.Max(area.Left, x), Math.Max(area.Top, y), width, height);

            using (GraphicsPath shape = HudView.Outline(width, height, (bar ? HudView.BarRadius : 10) * scale))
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
                bool measurePrograms = Visible && ShowsPrograms;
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
            view.Draw(e.Graphics, history, mode, ranking, fps.Status, showShortcuts, startup.Enabled, shortcuts, power);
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
