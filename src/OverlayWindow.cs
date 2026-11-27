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
        private const int HotkeyMessage = 0x0312;
        private const int DpiChangedMessage = 0x02E0;
        private const uint Modifiers = 0x0002 | 0x0004 | 0x4000; // Ctrl, Shift, and no auto-repeat.
        private const string HideShortcut = "Ctrl + Shift + F8";
        private const string DetailShortcut = "Ctrl + Shift + F9";
        private readonly NetworkSampler network;
        private readonly FrameRateSampler fps;
        private readonly HardwareSampler hardware = new HardwareSampler();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Timer timer = new Timer { Interval = 1000 };
        private readonly HudView view = new HudView();
        private readonly List<Sample> history = new List<Sample>();
        private readonly NotifyIcon tray;
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly ToolStripMenuItem showItem;
        private readonly ToolStripMenuItem detailItem;
        private string screenName;
        private bool right;
        private bool bottom;
        private bool detail;
        private bool hideShortcutAvailable;
        private bool detailShortcutAvailable;
        private bool disposing;
        private string connectionKey;
        private Task<Sample> pending;
        private float scale = 1;

        public OverlayWindow(string presentMon, IPAddress router, bool detail)
        {
            this.detail = detail;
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
            menu.Items.Add(showItem);
            menu.Items.Add(detailItem);
            var position = new ToolStripMenuItem("Position");
            position.DropDownItems.Add("Top left", null, delegate { SetCorner(false, false); });
            position.DropDownItems.Add("Top right", null, delegate { SetCorner(true, false); });
            position.DropDownItems.Add("Bottom left", null, delegate { SetCorner(false, true); });
            position.DropDownItems.Add("Bottom right", null, delegate { SetCorner(true, true); });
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
            hideShortcutAvailable = RegisterHotKey(Handle, ToggleId, Modifiers, (uint)Keys.F8);
            if (showItem != null)
                showItem.Text = hideShortcutAvailable
                    ? "Show or hide  (" + HideShortcut + ")"
                    : "Show or hide  (shortcut unavailable)";
            detailShortcutAvailable = RegisterHotKey(Handle, DetailId, Modifiers, (uint)Keys.F9);
            if (detailItem != null)
                detailItem.Text = detailShortcutAvailable
                    ? "Network detail  (" + DetailShortcut + ")"
                    : "Network detail  (shortcut unavailable)";
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            UnregisterHotKey(Handle, ToggleId);
            UnregisterHotKey(Handle, DetailId);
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
            detail = !detail;
            detailItem.Checked = detail;
            Place();
            if (!Visible)
                Show();
            Invalidate();
        }

        private void SetCorner(bool placeRight, bool placeBottom)
        {
            right = placeRight;
            bottom = placeBottom;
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
            if (IsHandleCreated)
                scale = Math.Max(96, GetDpiForWindow(Handle)) / 96f;

            int width = (int)Math.Round(HudView.Width * scale);
            int height = (int)Math.Round((detail ? HudView.DetailHeight : HudView.CompactHeight) * scale);
            int margin = (int)Math.Round(14 * scale);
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
                pending = Task.Run(async () =>
                {
                    var sample = new Sample { Cpu = hardware.ReadCpu(), Gpu = hardware.ReadGpu(), Fps = fps.Read() };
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
            view.Draw(e.Graphics, history, detail, fps.Status,
                hideShortcutAvailable ? HideShortcut : "Use tray icon",
                detailShortcutAvailable ? DetailShortcut : "Use tray menu");
        }

        protected override void Dispose(bool disposingManaged)
        {
            if (disposingManaged && !disposing)
            {
                disposing = true;
                timer.Dispose();
                tray.Dispose();
                menu.Dispose();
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
