using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WallpaperStudio;

internal sealed class LiveCaptureBar : Form
{
	private const int HotkeyId = 23001;

	private readonly IntPtr wallpaper;

	private readonly TaskCompletionSource<bool> ready;

	private readonly Label instruction;

	private readonly Timer timer;

	private bool registered;

	private int countdown;

	protected override bool ShowWithoutActivation => true;

	public LiveCaptureBar(IntPtr wallpaper, TaskCompletionSource<bool> ready)
	{
		LiveCaptureBar liveCaptureBar = this;
		this.wallpaper = wallpaper;
		this.ready = ready;
		Text = "X 实时采集";
		base.AccessibleName = "X 实时采集控制条";
		base.StartPosition = FormStartPosition.Manual;
		base.FormBorderStyle = FormBorderStyle.FixedToolWindow;
		base.ShowInTaskbar = false;
		base.TopMost = true;
		Font = new Font("Microsoft YaHei UI", 9f);
		BackColor = Color.FromArgb(32, 39, 52);
		ForeColor = Color.White;
		base.ClientSize = new Size(610, 62);
		Rectangle workingArea = Screen.FromHandle(wallpaper).WorkingArea;
		base.Location = new Point(workingArea.Left + Math.Max(0, (workingArea.Width - base.Width) / 2), workingArea.Bottom - base.Height - 8);
		instruction = new Label
		{
			Text = "在壁纸窗口内操作。让 X 效果显示后按 F8 开始采集。",
			Dock = DockStyle.Top,
			Height = 29,
			TextAlign = ContentAlignment.MiddleCenter
		};
		FlowLayoutPanel flowLayoutPanel = new FlowLayoutPanel
		{
			Dock = DockStyle.Fill,
			FlowDirection = FlowDirection.RightToLeft,
			Padding = new Padding(6, 0, 6, 0)
		};
		Button button = new Button
		{
			Text = "取消",
			AutoSize = true,
			ForeColor = Color.Black
		};
		Button button2 = new Button
		{
			Text = "3 秒后采集",
			AutoSize = true,
			ForeColor = Color.Black
		};
		flowLayoutPanel.Controls.Add(button);
		flowLayoutPanel.Controls.Add(button2);
		base.Controls.Add(flowLayoutPanel);
		base.Controls.Add(instruction);
		button.Click += delegate
		{
			ready.TrySetCanceled();
		};
		button2.Click += delegate
		{
			liveCaptureBar.countdown = 3;
			liveCaptureBar.UpdateCountdown();
			SetForegroundWindow(wallpaper);
		};
		timer = new Timer
		{
			Interval = 1000
		};
		timer.Tick += delegate
		{
			if (!IsWindow(wallpaper))
			{
				ready.TrySetException(new InvalidOperationException("壁纸窗口已关闭。"));
			}
			else if (liveCaptureBar.countdown > 0 && --liveCaptureBar.countdown == 0)
			{
				liveCaptureBar.CaptureIfFocused();
			}
			else if (liveCaptureBar.countdown > 0)
			{
				liveCaptureBar.UpdateCountdown();
			}
		};
	}

	protected override void OnShown(EventArgs e)
	{
		base.OnShown(e);
		registered = RegisterHotKey(base.Handle, 23001, 16384u, 119u);
		if (!registered)
		{
			instruction.Text = "F8 已被占用。点击「3 秒后采集」，再回到壁纸窗口操作。";
		}
		timer.Start();
	}

	private void UpdateCountdown()
	{
		instruction.Text = "即将开始采集 · " + countdown + " 秒。请把光标移回壁纸窗口。";
	}

	private void CaptureIfFocused()
	{
		IntPtr intPtr = WindowFromPoint(Cursor.Position);
		if (intPtr == wallpaper || IsChild(wallpaper, intPtr))
		{
			Hide();
			ready.TrySetResult(result: true);
		}
		else
		{
			instruction.Text = "把光标移到壁纸窗口里的 X 区域，再按 F8 或重新倒计时。";
		}
	}

	protected override void WndProc(ref Message message)
	{
		if (message.Msg == 786 && message.WParam.ToInt32() == 23001)
		{
			CaptureIfFocused();
		}
		else
		{
			base.WndProc(ref message);
		}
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
			if (registered && base.IsHandleCreated)
			{
				UnregisterHotKey(base.Handle, 23001);
			}
			registered = false;
		}
		base.Dispose(disposing);
	}

	[DllImport("user32.dll")]
	private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

	[DllImport("user32.dll")]
	private static extern bool UnregisterHotKey(IntPtr window, int id);

	[DllImport("user32.dll")]
	private static extern bool SetForegroundWindow(IntPtr window);

	[DllImport("user32.dll")]
	private static extern bool IsWindow(IntPtr window);

	[DllImport("user32.dll")]
	private static extern IntPtr WindowFromPoint(Point point);

	[DllImport("user32.dll")]
	private static extern bool IsChild(IntPtr parent, IntPtr child);
}
