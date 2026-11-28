using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WallpaperStudio
{
    internal sealed partial class StudioForm
    {
        private void WaitForLiveCapture(IntPtr wallpaper, CancellationToken token)
        {
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            LiveCaptureBar bar = null;
            BeginInvoke(new Action(() =>
            {
                if (token.IsCancellationRequested) return;
                try
                {
                    bar = new LiveCaptureBar(wallpaper, ready);
                    bar.Show();
                }
                catch (Exception error) { ready.TrySetException(error); }
            }));
            try
            {
                using (token.Register(() => ready.TrySetCanceled()))
                    ready.Task.GetAwaiter().GetResult();
            }
            finally
            {
                if (IsHandleCreated)
                    Invoke(new Action(() => { if (bar != null) bar.Dispose(); }));
            }
        }
    }

    internal sealed class LiveCaptureBar : Form
    {
        private const int HotkeyId = 23001;
        private readonly IntPtr wallpaper;
        private readonly TaskCompletionSource<bool> ready;
        private readonly Label instruction;
        private readonly System.Windows.Forms.Timer timer;
        private bool registered;
        private int countdown;

        public LiveCaptureBar(IntPtr wallpaper, TaskCompletionSource<bool> ready)
        {
            this.wallpaper = wallpaper;
            this.ready = ready;
            Text = "X 实时采集";
            AccessibleName = "X 实时采集控制条";
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ShowInTaskbar = false;
            TopMost = true;
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.FromArgb(28, 33, 57);
            ForeColor = Color.White;
            ClientSize = new Size(610, 62);
            var work = Screen.FromHandle(wallpaper).WorkingArea;
            Location = new Point(work.Left + Math.Max(0, (work.Width - Width) / 2), work.Bottom - Height - 8);
            instruction = new Label
            {
                Text = "在壁纸窗口内操作。让 X 效果显示后按 F8 开始采集。",
                Dock = DockStyle.Top, Height = 29, TextAlign = ContentAlignment.MiddleCenter
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6, 0, 6, 0) };
            var cancel = new Button { Text = "取消", AutoSize = true, BackColor = Color.FromArgb(236, 239, 255), ForeColor = Color.FromArgb(27, 37, 59), UseVisualStyleBackColor = false };
            var delayed = new Button { Text = "3 秒后采集", AutoSize = true, BackColor = Color.FromArgb(236, 239, 255), ForeColor = Color.FromArgb(27, 37, 59), UseVisualStyleBackColor = false };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(delayed);
            Controls.Add(buttons);
            Controls.Add(instruction);
            cancel.Click += (s, e) => ready.TrySetCanceled();
            delayed.Click += (s, e) =>
            {
                countdown = 3;
                UpdateCountdown();
                SetForegroundWindow(wallpaper);
            };
            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += (s, e) =>
            {
                if (!IsWindow(wallpaper))
                {
                    ready.TrySetException(new InvalidOperationException("壁纸窗口已关闭。"));
                    return;
                }
                if (countdown > 0 && --countdown == 0) CaptureIfFocused();
                else if (countdown > 0) UpdateCountdown();
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            registered = RegisterHotKey(Handle, HotkeyId, 0x4000, (uint)Keys.F8);
            if (!registered) instruction.Text = "F8 已被占用。点击「3 秒后采集」，再回到壁纸窗口操作。";
            timer.Start();
        }

        private void UpdateCountdown()
        {
            instruction.Text = "即将开始采集 · " + countdown + " 秒。请把光标移回壁纸窗口。";
        }

        private void CaptureIfFocused()
        {
            var target = WindowFromPoint(Cursor.Position);
            if (target == wallpaper || IsChild(wallpaper, target))
            {
                Hide();
                ready.TrySetResult(true);
            }
            else instruction.Text = "把光标移到壁纸窗口里的 X 区域，再按 F8 或重新倒计时。";
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312 && message.WParam.ToInt32() == HotkeyId)
            {
                CaptureIfFocused();
                return;
            }
            base.WndProc(ref message);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            ready.TrySetCanceled();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                if (registered && IsHandleCreated) UnregisterHotKey(Handle, HotkeyId);
                registered = false;
            }
            base.Dispose(disposing);
        }

        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    }
}
