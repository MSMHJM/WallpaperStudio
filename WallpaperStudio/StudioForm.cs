using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace WallpaperStudio;

internal sealed class StudioForm : Form
{
	private static readonly Color Background = Color.FromArgb(22, 27, 37);

	private static readonly Color Surface = Color.FromArgb(32, 39, 52);

	private static readonly Color Field = Color.FromArgb(42, 50, 65);

	private static readonly Color TextMain = Color.FromArgb(239, 242, 248);

	private static readonly Color TextMuted = Color.FromArgb(166, 180, 201);

	private static readonly Color Accent = Color.FromArgb(57, 175, 159);

	private readonly List<string> extraRoots = new List<string>();

	private readonly ListView library = new ListView();

	private readonly TextBox search = new TextBox();

	private readonly PictureBox preview = new PictureBox();

	private readonly Label selectedTitle = new Label();

	private readonly Label selectedPath = new Label();

	private readonly Label status = new Label();

	private readonly Label summary = new Label();

	private readonly Label engineHint = new Label();

	private readonly ProgressBar progressBar = new ProgressBar();

	private readonly ComboBox mode = new ComboBox();

	private readonly NumericUpDown width = CreateNumber(0m, 0m, 8192m, 1m);

	private readonly NumericUpDown height = CreateNumber(0m, 0m, 8192m, 1m);

	private readonly ComboBox fps = new ComboBox();

	private readonly NumericUpDown seconds = CreateNumber(12m, 1m, 120m, 1m);

	private readonly NumericUpDown frame = CreateNumber(0m, 0m, 30m, 0.1m, 1);

	private readonly Button exportVideo = CreateButton("导出 MP4", primary: true);

	private readonly Button exportImage = CreateButton("导出 PNG", primary: false);

	private readonly Button openDirectory = CreateButton("打开项目目录", primary: false);

	private readonly Button scan = CreateButton("重新扫描", primary: false);

	private readonly Button addDirectory = CreateButton("添加目录…", primary: false);

	private readonly Button cancel = CreateButton("取消", primary: false);

	private readonly Button renderPreview = CreateButton("渲染预览", primary: false);

	private readonly Button clearPoint = CreateButton("清除区域", primary: false);

	private readonly ComboBox pointerMode = new ComboBox();

	private WallpaperItem shownItem;

	private PointF? pointer;

	private bool nativePreview;

	private bool rebuildingList;

	private readonly ToolTip tips = new ToolTip();

	private ScanResult result = new ScanResult();

	private CancellationTokenSource operation;

	private bool rendering;

	private readonly Button settingsButton = CreateButton("壁纸设置…", primary: false);

	private List<WallpaperProperty> wallpaperProperties = new List<WallpaperProperty>();

	private readonly Dictionary<string, Dictionary<string, object>> settingsByWallpaper = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);

	private Dictionary<string, object> propertyOverrides = new Dictionary<string, object>();

	private readonly ComboBox scaleChoice = new ComboBox();

	private readonly Label baseSizeLabel = new Label();

	private Size baseSize;

	private bool settingSize;

	private int probeVersion;

	private bool probingSize;

	private RectangleF? interactionRegion;

	private PointF? regionStart;

	private PointF regionEnd;

	private WallpaperItem Selected
	{
		get
		{
			if (library.SelectedItems.Count != 0)
			{
				return (WallpaperItem)library.SelectedItems[0].Tag;
			}
			return null;
		}
	}

	private bool LiveInteraction => pointerMode.SelectedIndex == 2;

	private bool HasNativeInteraction
	{
		get
		{
			if (!pointer.HasValue && !LiveInteraction)
			{
				return propertyOverrides.Count > 0;
			}
			return true;
		}
	}

	public StudioForm()
	{
		Text = "壁纸工坊 1.2";
		base.Name = "WallpaperStudio";
		base.StartPosition = FormStartPosition.CenterScreen;
		base.ClientSize = new Size(1120, 720);
		MinimumSize = new Size(880, 660);
		BackColor = Background;
		ForeColor = TextMain;
		Font = new Font("Microsoft YaHei UI", 9f);
		base.AutoScaleMode = AutoScaleMode.Dpi;
		DoubleBuffered = true;
		AllowDrop = true;
		TableLayoutPanel tableLayoutPanel = Grid(1, 3, new Padding(22, 16, 22, 12));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 76f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 48f));
		tableLayoutPanel.Controls.Add(BuildHeader(), 0, 0);
		TableLayoutPanel tableLayoutPanel2 = Grid(2, 1, Padding.Empty);
		tableLayoutPanel2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));
		tableLayoutPanel2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));
		tableLayoutPanel2.Controls.Add(BuildLibrary(), 0, 0);
		tableLayoutPanel2.Controls.Add(BuildDetails(), 1, 0);
		tableLayoutPanel.Controls.Add(tableLayoutPanel2, 0, 1);
		tableLayoutPanel.Controls.Add(BuildFooter(), 0, 2);
		base.Controls.Add(tableLayoutPanel);
		scan.Click += async delegate
		{
			await ScanAsync();
		};
		addDirectory.Click += async delegate
		{
			await AddDirectoryAsync();
		};
		renderPreview.Click += async delegate
		{
			await PreviewAsync();
		};
		clearPoint.Click += delegate
		{
			ClearInteractionRegion();
		};
		settingsButton.Click += delegate
		{
			EditWallpaperSettings();
		};
		preview.MouseDown += StartRegion;
		preview.MouseMove += MoveRegion;
		preview.MouseUp += FinishRegion;
		preview.MouseCaptureChanged += delegate
		{
			if (!preview.Capture && regionStart.HasValue)
			{
				AbortRegion();
			}
		};
		search.TextChanged += delegate
		{
			RefreshLibrary();
		};
		library.SelectedIndexChanged += delegate
		{
			RefreshDetails();
		};
		library.DoubleClick += delegate
		{
			OpenSelectedDirectory();
		};
		library.KeyDown += delegate(object s, KeyEventArgs e)
		{
			if (e.KeyCode == Keys.Return)
			{
				OpenSelectedDirectory();
			}
		};
		openDirectory.Click += delegate
		{
			OpenSelectedDirectory();
		};
		mode.SelectedIndexChanged += delegate
		{
			RefreshActions();
		};
		cancel.Click += delegate
		{
			if (operation != null)
			{
				operation.Cancel();
			}
		};
		exportVideo.Click += async delegate
		{
			await ExportAsync(asImage: false);
		};
		exportImage.Click += async delegate
		{
			await ExportAsync(asImage: true);
		};
		base.Shown += async delegate
		{
			await ScanAsync();
		};
		base.DragEnter += delegate(object s, DragEventArgs e)
		{
			if (operation == null && e.Data.GetDataPresent(DataFormats.FileDrop))
			{
				e.Effect = DragDropEffects.Copy;
			}
		};
		base.DragDrop += async delegate(object s, DragEventArgs e)
		{
			if (e.Data.GetData(DataFormats.FileDrop) is string[] source && operation == null)
			{
				foreach (string item in from p in source
					select (!Directory.Exists(p)) ? ((!File.Exists(p)) ? null : Path.GetDirectoryName(p)) : p into p
					where p != null
					select p)
				{
					RememberRoot(item);
				}
				await ScanAsync();
			}
		};
		base.FormClosing += delegate(object s, FormClosingEventArgs e)
		{
			if (operation != null)
			{
				operation.Cancel();
				e.Cancel = true;
				status.Text = "正在停止当前任务…";
			}
		};
		base.FormClosed += delegate
		{
			if (preview.Image != null)
			{
				preview.Image.Dispose();
			}
			tips.Dispose();
		};
		RefreshActions();
	}

	private Control BuildHeader()
	{
		TableLayoutPanel tableLayoutPanel = Grid(2, 2, Padding.Empty);
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 42f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 25f));
		Label control = CreateLabel("壁纸工坊", 23f, FontStyle.Bold, TextMain);
		FormatLabel(engineHint, 9f, FontStyle.Regular, TextMuted);
		engineHint.Text = "Wallpaper Engine 场景和网页壁纸";
		tableLayoutPanel.Controls.Add(control, 0, 0);
		tableLayoutPanel.Controls.Add(engineHint, 0, 1);
		FlowLayoutPanel flowLayoutPanel = Row(wrap: false);
		flowLayoutPanel.Controls.Add(addDirectory);
		flowLayoutPanel.Controls.Add(scan);
		tableLayoutPanel.Controls.Add(flowLayoutPanel, 1, 0);
		tableLayoutPanel.SetRowSpan(flowLayoutPanel, 2);
		return tableLayoutPanel;
	}

	private Control BuildLibrary()
	{
		TableLayoutPanel tableLayoutPanel = Grid(1, 4, new Padding(15));
		tableLayoutPanel.BackColor = Surface;
		tableLayoutPanel.Margin = new Padding(0, 0, 8, 0);
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
		tableLayoutPanel.Controls.Add(CreateLabel("壁纸库", 13f, FontStyle.Bold, TextMain), 0, 0);
		TableLayoutPanel tableLayoutPanel2 = Grid(2, 1, new Padding(0, 5, 0, 3));
		tableLayoutPanel2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54f));
		tableLayoutPanel2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		tableLayoutPanel2.Controls.Add(CreateLabel("搜索", 9f, FontStyle.Regular, TextMuted), 0, 0);
		search.Dock = DockStyle.Fill;
		search.BackColor = Field;
		search.ForeColor = TextMain;
		search.AccessibleName = "搜索壁纸标题、类型或 ID";
		tips.SetToolTip(search, "输入壁纸标题、类型或工坊 ID");
		tableLayoutPanel2.Controls.Add(search, 1, 0);
		tableLayoutPanel.Controls.Add(tableLayoutPanel2, 0, 1);
		library.Dock = DockStyle.Fill;
		library.Margin = Padding.Empty;
		library.View = View.Details;
		library.FullRowSelect = true;
		library.MultiSelect = false;
		library.HideSelection = false;
		library.HeaderStyle = ColumnHeaderStyle.Nonclickable;
		library.BorderStyle = BorderStyle.None;
		library.BackColor = Background;
		library.ForeColor = TextMain;
		library.AccessibleName = "扫描到的壁纸项目";
		library.Columns.Add("壁纸标题", 280);
		library.Columns.Add("类型", 60);
		library.Columns.Add("工坊 ID", 94);
		library.Resize += delegate
		{
			library.Columns[0].Width = Math.Max(110, library.ClientSize.Width - 180);
		};
		tableLayoutPanel.Controls.Add(library, 0, 2);
		FormatLabel(summary, 9f, FontStyle.Regular, TextMuted);
		summary.Text = "正在查找本机壁纸目录…";
		tableLayoutPanel.Controls.Add(summary, 0, 3);
		return tableLayoutPanel;
	}

	private Control BuildDetails()
	{
		TableLayoutPanel tableLayoutPanel = Grid(1, 10, new Padding(15));
		tableLayoutPanel.BackColor = Surface;
		tableLayoutPanel.Margin = new Padding(8, 0, 0, 0);
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 31f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 28f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 35f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 35f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 57f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 57f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));
		preview.Dock = DockStyle.Fill;
		preview.SizeMode = PictureBoxSizeMode.Zoom;
		preview.BackColor = Background;
		preview.Margin = new Padding(0, 0, 0, 6);
		preview.AccessibleName = "所选壁纸的渲染画面";
		preview.Paint += DrawPreview;
		tableLayoutPanel.Controls.Add(preview, 0, 0);
		FormatLabel(selectedTitle, 13f, FontStyle.Bold, TextMain);
		FormatLabel(selectedPath, 8.5f, FontStyle.Regular, TextMuted);
		tableLayoutPanel.Controls.Add(selectedTitle, 0, 1);
		tableLayoutPanel.Controls.Add(selectedPath, 0, 2);
		mode.DropDownStyle = ComboBoxStyle.DropDownList;
		mode.BackColor = Field;
		mode.ForeColor = TextMain;
		mode.Dock = DockStyle.Fill;
		mode.Items.Add("便携渲染");
		mode.SelectedIndex = 0;
		TableLayoutPanel tableLayoutPanel2 = Grid(2, 1, Padding.Empty);
		tableLayoutPanel2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80f));
		tableLayoutPanel2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		tableLayoutPanel2.Controls.Add(CreateLabel("导出方式", 9f, FontStyle.Regular, TextMuted), 0, 0);
		tableLayoutPanel2.Controls.Add(mode, 1, 0);
		tableLayoutPanel.Controls.Add(BuildPointerRow(), 0, 3);
		tableLayoutPanel.Controls.Add(BuildInteractionRow(), 0, 4);
		tableLayoutPanel.Controls.Add(tableLayoutPanel2, 0, 5);
		tableLayoutPanel.Controls.Add(BuildResolutionRow(), 0, 6);
		ConfigureFps();
		tableLayoutPanel.Controls.Add(SettingsRow(new string[3] { "宽度 (px)", "高度 (px)", "输出帧率 (FPS)" }, new Control[3] { width, height, fps }), 0, 7);
		tableLayoutPanel.Controls.Add(SettingsRow(new string[2] { "视频时长 (秒)", "图片取帧时间 (秒)" }, new Control[2] { seconds, frame }), 0, 8);
		FlowLayoutPanel flowLayoutPanel = Row(wrap: false);
		flowLayoutPanel.Controls.Add(exportVideo);
		flowLayoutPanel.Controls.Add(exportImage);
		flowLayoutPanel.Controls.Add(openDirectory);
		tableLayoutPanel.Controls.Add(flowLayoutPanel, 0, 9);
		return tableLayoutPanel;
	}

	private Control BuildFooter()
	{
		TableLayoutPanel tableLayoutPanel = Grid(3, 1, new Padding(0, 9, 0, 0));
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160f));
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		FormatLabel(status, 9f, FontStyle.Regular, TextMuted);
		tableLayoutPanel.Controls.Add(status, 0, 0);
		progressBar.Dock = DockStyle.Fill;
		progressBar.Margin = new Padding(8, 12, 6, 10);
		progressBar.Visible = false;
		tableLayoutPanel.Controls.Add(progressBar, 1, 0);
		cancel.Margin = new Padding(5, 0, 0, 0);
		cancel.Visible = false;
		tableLayoutPanel.Controls.Add(cancel, 2, 0);
		return tableLayoutPanel;
	}

	private static Control SettingsRow(string[] labels, Control[] controls)
	{
		TableLayoutPanel tableLayoutPanel = Grid(controls.Length, 2, Padding.Empty);
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		for (int i = 0; i < controls.Length; i++)
		{
			tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / (float)controls.Length));
			tableLayoutPanel.Controls.Add(CreateLabel(labels[i], 9f, FontStyle.Regular, TextMuted), i, 0);
			controls[i].AccessibleName = labels[i];
			tableLayoutPanel.Controls.Add(controls[i], i, 1);
		}
		return tableLayoutPanel;
	}

	private async Task ScanAsync()
	{
		if (operation != null)
		{
			return;
		}
		string[] roots = extraRoots.ToArray();
		BeginOperation(isRender: false, "正在扫描 Steam 和 Wallpaper Engine 的壁纸目录…");
		try
		{
			CancellationToken token = operation.Token;
			result = await Task.Run(() => WallpaperScanner.Scan(roots, token), token);
			int? num = await Task.Run(() => Exporter.ReadNativeFpsLimit(result.EnginePath), token);
			engineHint.Text = (num.HasValue ? ("小红车当前设置 " + num.Value + " FPS · 可在小红车「设置 → 性能」调整") : "Wallpaper Engine 场景和网页壁纸");
			tips.SetToolTip(engineHint, engineHint.Text);
			while (mode.Items.Count > 1)
			{
				mode.Items.RemoveAt(1);
			}
			if (!string.IsNullOrEmpty(result.EnginePath))
			{
				mode.Items.Add("小红车窗口采集");
			}
			mode.SelectedIndex = 0;
			RefreshLibrary();
			if (Selected != null && mode.Items.Count > 1)
			{
				mode.SelectedIndex = ((Selected.Kind == "Web" || HasNativeInteraction || Exporter.EngineRunning(result.EnginePath)) ? 1 : 0);
			}
			status.Text = ((result.Roots.Count == 0) ? "未找到壁纸库。可点击“添加目录”或拖入本地项目文件夹。" : "扫描完成。");
		}
		catch (OperationCanceledException)
		{
			status.Text = "已取消扫描。";
		}
		catch (Exception ex2)
		{
			ShowError("扫描失败", ex2);
		}
		finally
		{
			EndOperation();
		}
	}

	private async Task AddDirectoryAsync()
	{
		using (FolderBrowserDialog folderBrowserDialog = new FolderBrowserDialog
		{
			Description = "选择壁纸项目、工坊内容目录或 Steam 库。",
			ShowNewFolderButton = false
		})
		{
			if (folderBrowserDialog.ShowDialog(this) != DialogResult.OK)
			{
				return;
			}
			RememberRoot(folderBrowserDialog.SelectedPath);
		}
		await ScanAsync();
	}

	private void RememberRoot(string folder)
	{
		if (!extraRoots.Contains(folder, StringComparer.OrdinalIgnoreCase))
		{
			extraRoots.Add(folder);
		}
	}

	private void RefreshLibrary()
	{
		WallpaperItem selected = Selected;
		string text = search.Text.Trim();
		ListViewItem listViewItem = null;
		rebuildingList = true;
		library.BeginUpdate();
		try
		{
			library.Items.Clear();
			foreach (WallpaperItem item in result.Items)
			{
				string text2 = DisplayKind(item.Kind);
				if (Match(item.Title, text) || Match(item.Id, text) || Match(text2, text) || Match(item.Kind, text) || Match(item.DirectoryPath, text))
				{
					ListViewItem listViewItem2 = new ListViewItem(new string[3]
					{
						item.Title ?? "",
						text2,
						item.Id ?? ""
					});
					listViewItem2.Tag = item;
					library.Items.Add(listViewItem2);
					if (selected != null && StringComparer.OrdinalIgnoreCase.Equals(selected.DirectoryPath, item.DirectoryPath))
					{
						listViewItem = listViewItem2;
					}
				}
			}
			if (listViewItem == null && text.Length > 0 && library.Items.Count > 0)
			{
				listViewItem = library.Items[0];
			}
			if (listViewItem != null)
			{
				listViewItem.Selected = true;
				listViewItem.EnsureVisible();
			}
		}
		finally
		{
			library.EndUpdate();
			rebuildingList = false;
		}
		summary.Text = $"显示 {library.Items.Count}/{result.Items.Count} 个 · 已跳过 {result.SkippedVideos} 个视频 · {result.Roots.Count} 个目录";
		tips.SetToolTip(summary, string.Join(Environment.NewLine, result.Roots.Take(12)));
		RefreshDetails();
	}

	private void RefreshDetails()
	{
		if (rebuildingList)
		{
			return;
		}
		WallpaperItem selected = Selected;
		selectedTitle.Text = ((selected == null) ? "未选中壁纸" : selected.Title);
		selectedPath.Text = ((selected == null) ? "" : selected.DirectoryPath);
		tips.SetToolTip(selectedPath, selectedPath.Text);
		if (shownItem == null || selected == null || !StringComparer.OrdinalIgnoreCase.Equals(shownItem.DirectoryPath, selected.DirectoryPath))
		{
			shownItem = selected;
			if (mode.Items.Count > 1 && selected != null)
			{
				mode.SelectedIndex = ((selected.Kind == "Web" || Exporter.EngineRunning(result.EnginePath)) ? 1 : 0);
			}
			pointer = null;
			interactionRegion = null;
			AbortRegion();
			if (pointerMode.SelectedIndex >= 0)
			{
				pointerMode.SelectedIndex = 0;
			}
			LoadWallpaperSettings(selected);
			if (HasNativeInteraction && mode.Items.Count > 1)
			{
				mode.SelectedIndex = 1;
			}
			nativePreview = false;
			SetPreview(LoadCover(selected));
			ProbeResolution(selected);
			UpdatePointer();
		}
		RefreshActions();
	}

	private void OpenSelectedDirectory()
	{
		WallpaperItem selected = Selected;
		if (selected == null)
		{
			return;
		}
		try
		{
			Process.Start(new ProcessStartInfo(selected.DirectoryPath)
			{
				UseShellExecute = true
			});
		}
		catch (Exception ex)
		{
			ShowError("无法打开目录", ex);
		}
	}

	private async Task ExportAsync(bool asImage)
	{
		WallpaperItem item = Selected;
		if (item == null || operation != null)
		{
			return;
		}
		if (width.Value < 2m || height.Value < 2m || width.Value * height.Value > 34000000m)
		{
			MessageBox.Show(this, "请填写 2 至 8192 像素的宽度和高度，总像素最多 3400 万。", Text, MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		int value = 30;
		if (!asImage && !TryReadFps(out value))
		{
			return;
		}
		bool capture = mode.SelectedIndex == 1;
		bool flag = capture && LiveInteraction;
		if (capture)
		{
			string text = (flag ? "保存路径后会打开实时壁纸窗口。在窗口内操作，使 X 效果出现，再按 F8 开始采集。" : (pointer.HasValue ? "采集时会将鼠标移到所选区域中心。请保持鼠标静止。" : "小红车会打开临时壁纸窗口并采集画面。"));
			if (MessageBox.Show(this, text, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Asterisk) != DialogResult.OK)
			{
				return;
			}
		}
		using SaveFileDialog dialog = new SaveFileDialog
		{
			Title = (asImage ? "保存壁纸图片" : "保存壁纸视频"),
			Filter = (asImage ? "PNG 图片 (*.png)|*.png" : "MP4 视频 (*.mp4)|*.mp4"),
			DefaultExt = (asImage ? "png" : "mp4"),
			AddExtension = true,
			OverwritePrompt = true,
			FileName = SafeName(item.Title)
		};
		if (dialog.ShowDialog(this) != DialogResult.OK)
		{
			return;
		}
		ExportOptions options = new ExportOptions
		{
			OutputPath = dialog.FileName,
			Width = (int)width.Value,
			Height = (int)height.Value,
			Seconds = seconds.Value,
			Fps = value,
			FrameTime = ((flag && asImage) ? 0m : frame.Value),
			Image = asImage,
			Capture = capture,
			PointerX = ((capture && !flag && pointer.HasValue) ? new double?(pointer.Value.X) : ((double?)null)),
			PointerY = ((capture && !flag && pointer.HasValue) ? new double?(pointer.Value.Y) : ((double?)null)),
			HoldPointer = (pointerMode.SelectedIndex == 1),
			NativeProperties = (capture ? NativePropertyJson() : null),
			BeforeCapture = (flag ? new Action<IntPtr, CancellationToken>(WaitForLiveCapture) : null)
		};
		BeginOperation(isRender: true, "正在准备导出…");
		string engine = result.EnginePath;
		CancellationToken token = operation.Token;
		Progress<Tuple<int, string>> uiProgress = new Progress<Tuple<int, string>>(delegate(Tuple<int, string> p)
		{
			if (rendering)
			{
				progressBar.Value = Math.Max(0, Math.Min(p.Item1, 100));
				status.Text = p.Item2;
			}
		});
		int lastProgress = -1;
		Action<int, string> report = delegate(int num, string message)
		{
			if (Interlocked.Exchange(ref lastProgress, num) != num)
			{
				((IProgress<Tuple<int, string>>)uiProgress).Report(Tuple.Create(num, message));
			}
		};
		if (capture)
		{
			base.WindowState = FormWindowState.Minimized;
		}
		try
		{
			await Task.Run(delegate
			{
				Exporter.Export(item, options, engine, report, token);
			}, token);
			string text2 = (asImage ? "" : (options.NativeCapturedFps.HasValue ? $" · 输出 {options.Fps} FPS，采集约 {options.NativeCapturedFps.Value:0.#} FPS" : (" · 输出 " + options.Fps + " FPS")));
			status.Text = "已保存" + text2 + " · " + options.OutputPath;
			tips.SetToolTip(status, options.OutputPath);
		}
		catch (OperationCanceledException)
		{
			status.Text = "已取消导出。";
		}
		catch (Exception ex2)
		{
			if (capture)
			{
				base.WindowState = FormWindowState.Normal;
			}
			ShowError("导出失败", ex2);
		}
		finally
		{
			if (capture)
			{
				base.WindowState = FormWindowState.Normal;
			}
			EndOperation();
		}
	}

	private void BeginOperation(bool isRender, string text)
	{
		operation = new CancellationTokenSource();
		rendering = isRender;
		status.Text = text;
		tips.SetToolTip(status, "");
		progressBar.Style = (isRender ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee);
		progressBar.Value = 0;
		progressBar.Visible = true;
		cancel.Visible = true;
		RefreshActions();
	}

	private void EndOperation()
	{
		rendering = false;
		operation.Dispose();
		operation = null;
		progressBar.Visible = false;
		cancel.Visible = false;
		RefreshActions();
	}

	private void RefreshActions()
	{
		bool flag = operation == null;
		WallpaperItem selected = Selected;
		bool flag2 = mode.SelectedIndex == 1;
		bool flag3 = selected != null && (selected.Kind == "Scene" || (selected.Kind == "Web" && !string.IsNullOrEmpty(result.EnginePath)));
		bool flag4 = flag && flag3 && !probingSize && (flag2 || selected.Kind == "Scene");
		exportVideo.Enabled = flag4;
		exportImage.Enabled = flag4;
		scan.Enabled = flag;
		addDirectory.Enabled = flag;
		mode.Enabled = flag && mode.Items.Count > 1 && (selected == null || selected.Kind == "Scene") && !HasNativeInteraction;
		openDirectory.Enabled = selected != null && flag;
		NumericUpDown[] array = new NumericUpDown[4] { width, height, seconds, frame };
		for (int i = 0; i < array.Length; i++)
		{
			array[i].Enabled = flag4;
		}
		fps.Enabled = flag;
		renderPreview.Enabled = flag && flag3 && !probingSize;
		scaleChoice.Enabled = flag4 && !baseSize.IsEmpty;
		pointerMode.Enabled = flag && flag3 && mode.Items.Count > 1;
		clearPoint.Enabled = flag && (pointer.HasValue || LiveInteraction);
		settingsButton.Enabled = flag && flag3 && wallpaperProperties.Exists((WallpaperProperty property) => property.Kind != "group") && mode.Items.Count > 1;
		library.Enabled = !rendering;
		search.Enabled = !rendering;
	}

	private void ShowError(string title, Exception ex)
	{
		status.Text = title + " · " + ex.Message.Split('\n')[0];
		MessageBox.Show(this, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Hand);
	}

	private static string SafeName(string title)
	{
		string text = new string((title ?? "").Select((char c) => (!Path.GetInvalidFileNameChars().Contains(c) && !char.IsControl(c)) ? c : '_').ToArray()).Trim().TrimEnd('.');
		if (text.Length > 90)
		{
			text = text.Substring(0, 90).TrimEnd('.', ' ');
		}
		if (text.Length != 0)
		{
			return text;
		}
		return "wallpaper";
	}

	private static bool Match(string value, string query)
	{
		if (value != null)
		{
			return value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
		}
		return false;
	}

	private static string DisplayKind(string kind)
	{
		return kind switch
		{
			"Scene" => "场景", 
			"Web" => "网页", 
			"Application" => "程序", 
			_ => "未知", 
		};
	}

	private static TableLayoutPanel Grid(int columns, int rows, Padding padding)
	{
		return new TableLayoutPanel
		{
			ColumnCount = columns,
			RowCount = rows,
			Dock = DockStyle.Fill,
			Margin = Padding.Empty,
			Padding = padding
		};
	}

	private static FlowLayoutPanel Row(bool wrap)
	{
		return new FlowLayoutPanel
		{
			Dock = DockStyle.Fill,
			AutoSize = true,
			WrapContents = wrap,
			Margin = Padding.Empty
		};
	}

	private static Button CreateButton(string text, bool primary)
	{
		Button button = new Button();
		button.Text = text;
		button.FlatStyle = FlatStyle.Flat;
		button.AutoSize = true;
		button.MinimumSize = new Size(84, 34);
		button.ForeColor = (primary ? Background : TextMain);
		button.BackColor = (primary ? Accent : Field);
		button.UseVisualStyleBackColor = false;
		button.Margin = new Padding(0, 0, 8, 0);
		button.Padding = new Padding(5, 0, 5, 0);
		button.FlatAppearance.BorderSize = 0;
		return button;
	}

	private static NumericUpDown CreateNumber(decimal value, decimal min, decimal max, decimal step, int decimals = 0)
	{
		return new NumericUpDown
		{
			Dock = DockStyle.Top,
			Minimum = min,
			Maximum = max,
			Value = value,
			Increment = step,
			DecimalPlaces = decimals,
			BackColor = Field,
			ForeColor = TextMain,
			Margin = new Padding(0, 0, 10, 0)
		};
	}

	private static Label CreateLabel(string text, float size, FontStyle style, Color color)
	{
		Label label = new Label
		{
			Text = text
		};
		FormatLabel(label, size, style, color);
		return label;
	}

	private static void FormatLabel(Label label, float size, FontStyle style, Color color)
	{
		label.Dock = DockStyle.Fill;
		label.AutoEllipsis = true;
		label.TextAlign = ContentAlignment.MiddleLeft;
		label.ForeColor = color;
		label.Font = new Font("Microsoft YaHei UI", size, style);
		label.Margin = Padding.Empty;
	}

	private string NativePropertyJson()
	{
		if (propertyOverrides.Count != 0)
		{
			return new JavaScriptSerializer
			{
				MaxJsonLength = 24000
			}.Serialize(propertyOverrides);
		}
		return null;
	}

	private void LoadWallpaperSettings(WallpaperItem item)
	{
		wallpaperProperties = WallpaperProperty.Read(item);
		propertyOverrides = ((item != null && settingsByWallpaper.TryGetValue(item.DirectoryPath, out var value)) ? value : new Dictionary<string, object>());
	}

	private async void EditWallpaperSettings()
	{
		WallpaperItem selected = Selected;
		if (selected == null || wallpaperProperties.Count == 0 || operation != null)
		{
			return;
		}
		using Form dialog = new Form();
		using ToolTip hints = new ToolTip();
		dialog.Text = "壁纸设置 · " + selected.Title;
		dialog.StartPosition = FormStartPosition.CenterParent;
		dialog.FormBorderStyle = FormBorderStyle.Sizable;
		bool flag = (dialog.ShowInTaskbar = false);
		bool maximizeBox = (dialog.MinimizeBox = flag);
		dialog.MaximizeBox = maximizeBox;
		dialog.Font = Font;
		dialog.MinimumSize = new Size(400, 260);
		dialog.ClientSize = new Size(560, Math.Max(200, Math.Min(490, 92 + wallpaperProperties.Count * 35)));
		TableLayoutPanel tableLayoutPanel = new TableLayoutPanel
		{
			Dock = DockStyle.Fill,
			AutoScroll = true,
			Padding = new Padding(12),
			ColumnCount = 2
		};
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
		List<Tuple<WallpaperProperty, Func<object>>> list = new List<Tuple<WallpaperProperty, Func<object>>>();
		foreach (WallpaperProperty wallpaperProperty in wallpaperProperties)
		{
			Label label = new Label
			{
				Text = wallpaperProperty.Label,
				Dock = DockStyle.Fill,
				TextAlign = ContentAlignment.MiddleLeft,
				AutoEllipsis = true
			};
			int row = tableLayoutPanel.RowCount++;
			tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
			tableLayoutPanel.Controls.Add(label, 0, row);
			if (wallpaperProperty.Kind == "group")
			{
				label.ForeColor = SystemColors.HotTrack;
				tableLayoutPanel.SetColumnSpan(label, 2);
				continue;
			}
			if (!propertyOverrides.TryGetValue(wallpaperProperty.Id, out var value))
			{
				value = wallpaperProperty.Initial;
			}
			Func<object> read;
			Control control = CreatePropertyEditor(wallpaperProperty, value, out read);
			control.AccessibleName = wallpaperProperty.Label;
			tableLayoutPanel.Controls.Add(control, 1, row);
			list.Add(Tuple.Create(wallpaperProperty, read));
			string text = wallpaperProperty.Label + " · " + wallpaperProperty.Id;
			if (!string.IsNullOrEmpty(wallpaperProperty.Condition))
			{
				text = text + "\n壁纸显示条件 " + wallpaperProperty.Condition;
			}
			hints.SetToolTip(label, text);
			hints.SetToolTip(control, text);
		}
		Label value2 = new Label
		{
			Dock = DockStyle.Top,
			Height = 36,
			Padding = new Padding(12, 0, 12, 0),
			TextAlign = ContentAlignment.MiddleLeft,
			Text = "设置用于本工具的预览和导出。采集时请保持小红车运行。"
		};
		FlowLayoutPanel flowLayoutPanel = new FlowLayoutPanel
		{
			Dock = DockStyle.Bottom,
			Height = 43,
			FlowDirection = FlowDirection.RightToLeft,
			Padding = new Padding(8, 4, 8, 0)
		};
		Button button = new Button
		{
			Text = "应用",
			DialogResult = DialogResult.OK,
			AutoSize = true
		};
		flowLayoutPanel.Controls.Add(button);
		flowLayoutPanel.Controls.Add(new Button
		{
			Text = "应用并预览",
			DialogResult = DialogResult.Yes,
			AutoSize = true
		});
		flowLayoutPanel.Controls.Add(new Button
		{
			Text = "恢复作者默认值",
			DialogResult = DialogResult.Retry,
			AutoSize = true
		});
		Button button2 = new Button
		{
			Text = "取消",
			DialogResult = DialogResult.Cancel,
			AutoSize = true
		};
		flowLayoutPanel.Controls.Add(button2);
		dialog.Controls.Add(tableLayoutPanel);
		dialog.Controls.Add(value2);
		dialog.Controls.Add(flowLayoutPanel);
		dialog.AcceptButton = button;
		dialog.CancelButton = button2;
		DialogResult dialogResult = dialog.ShowDialog(this);
		switch (dialogResult)
		{
		case DialogResult.OK:
		case DialogResult.Yes:
		{
			Dictionary<string, object> obj = (from entry in list
				select new
				{
					Property = entry.Item1,
					Value = entry.Item2()
				} into entry
				where !SameValue(entry.Value, entry.Property.Initial)
				select entry).ToDictionary(entry => entry.Property.Id, entry => entry.Value);
			try
			{
				NativePropertyCommand.Encode(new JavaScriptSerializer().Serialize(obj));
			}
			catch (ArgumentException ex)
			{
				ShowError("无法应用壁纸设置", ex);
				return;
			}
			propertyOverrides = obj;
			settingsByWallpaper[selected.DirectoryPath] = propertyOverrides;
			break;
		}
		case DialogResult.Retry:
			settingsByWallpaper.Remove(selected.DirectoryPath);
			propertyOverrides = new Dictionary<string, object>();
			break;
		default:
			return;
		}
		if (mode.Items.Count > 1)
		{
			mode.SelectedIndex = 1;
		}
		nativePreview = false;
		SetPreview(LoadCover(selected));
		UpdatePointer();
		status.Text = ((propertyOverrides.Count > 0) ? ("已应用 " + propertyOverrides.Count + " 项设置 · 可渲染预览或直接导出") : "已恢复壁纸作者的默认设置");
		if (dialogResult == DialogResult.Yes)
		{
			await PreviewAsync();
		}
	}

	private static bool SameValue(object left, object right)
	{
		if (!object.Equals(left, right))
		{
			if (!(left is string) && !(right is string) && !(left is bool) && !(right is bool) && WallpaperProperty.TryNumber(left, out var num) && WallpaperProperty.TryNumber(right, out var num2))
			{
				return num == num2;
			}
			return false;
		}
		return true;
	}

	private static Control CreatePropertyEditor(WallpaperProperty property, object previous, out Func<object> read)
	{
		switch (property.Kind)
		{
		case "bool":
		{
			CheckBox check = new CheckBox
			{
				Checked = object.Equals(previous, true),
				Dock = DockStyle.Fill
			};
			read = () => check.Checked;
			return check;
		}
		case "slider":
		{
			NumericUpDown number = new NumericUpDown
			{
				Minimum = property.Minimum,
				Maximum = property.Maximum,
				Increment = property.Step,
				DecimalPlaces = property.Precision,
				Dock = DockStyle.Fill,
				Value = Math.Max(property.Minimum, Math.Min(property.Maximum, (decimal)previous))
			};
			read = () => number.Value;
			return number;
		}
		case "combo":
		{
			ComboBox choices = new ComboBox
			{
				DropDownStyle = ComboBoxStyle.DropDownList,
				Dock = DockStyle.Fill
			};
			choices.Items.AddRange(property.Options.Cast<object>().ToArray());
			int val = property.Options.FindIndex((WallpaperProperty.Option option) => SameValue(option.Value, previous));
			choices.SelectedIndex = Math.Max(val, 0);
			read = () => ((WallpaperProperty.Option)choices.SelectedItem).Value;
			return choices;
		}
		case "color":
		{
			string text2 = (string)previous;
			Color color = ParseColor(text2);
			Button pick = new Button
			{
				Text = "选择颜色…",
				UseVisualStyleBackColor = false,
				BackColor = color,
				ForeColor = (((double)color.GetBrightness() < 0.48) ? Color.White : Color.Black),
				Dock = DockStyle.Fill
			};
			string serialized = text2;
			pick.Click += delegate
			{
				using ColorDialog colorDialog = new ColorDialog
				{
					Color = color,
					FullOpen = true
				};
				if (colorDialog.ShowDialog(pick.FindForm()) == DialogResult.OK)
				{
					color = colorDialog.Color;
					serialized = string.Join(" ", new byte[3] { color.R, color.G, color.B }.Select((byte component) => ((double)(int)component / 255.0).ToString("0.######", CultureInfo.InvariantCulture)));
					pick.BackColor = color;
					pick.ForeColor = (((double)color.GetBrightness() < 0.48) ? Color.White : Color.Black);
				}
			};
			read = () => serialized;
			return pick;
		}
		default:
		{
			TextBox text = new TextBox
			{
				Text = (string)previous,
				MaxLength = 1024,
				Dock = DockStyle.Fill
			};
			read = () => text.Text;
			return text;
		}
		}
	}

	private static Color ParseColor(string text)
	{
		string[] array = text.Split(new char[1] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
		if (array.Length >= 3 && array.Take(3).All((string component) => WallpaperProperty.TryNumber(component, out var _)))
		{
			int[] array2 = array.Take(3).Select(delegate(string component)
			{
				WallpaperProperty.TryNumber(component, out var val);
				return (int)Math.Round(255m * Math.Max(0m, Math.Min(1m, val)));
			}).ToArray();
			return Color.FromArgb(array2[0], array2[1], array2[2]);
		}
		return Color.White;
	}

	private void WaitForLiveCapture(IntPtr wallpaper, CancellationToken token)
	{
		TaskCompletionSource<bool> ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		LiveCaptureBar bar = null;
		BeginInvoke((Action)delegate
		{
			if (token.IsCancellationRequested)
			{
				return;
			}
			try
			{
				bar = new LiveCaptureBar(wallpaper, ready);
				bar.Show();
			}
			catch (Exception exception)
			{
				ready.TrySetException(exception);
			}
		});
		try
		{
			using (token.Register(delegate
			{
				ready.TrySetCanceled();
			}))
			{
				ready.Task.GetAwaiter().GetResult();
			}
		}
		finally
		{
			if (base.IsHandleCreated)
			{
				Invoke((Action)delegate
				{
					if (bar != null)
					{
						bar.Dispose();
					}
				});
			}
		}
	}

	private Control BuildResolutionRow()
	{
		TableLayoutPanel tableLayoutPanel = Grid(3, 1, Padding.Empty);
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80f));
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44f));
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56f));
		tableLayoutPanel.Controls.Add(CreateLabel("等比缩放", 9f, FontStyle.Regular, TextMuted), 0, 0);
		ConfigureDropDown(scaleChoice, "100% · 原始", "75%", "50%", "25%", "手动宽高");
		FormatLabel(baseSizeLabel, 8.5f, FontStyle.Regular, TextMuted);
		baseSizeLabel.Margin = new Padding(6, 0, 0, 0);
		tableLayoutPanel.Controls.Add(scaleChoice, 1, 0);
		tableLayoutPanel.Controls.Add(baseSizeLabel, 2, 0);
		scaleChoice.SelectedIndexChanged += delegate
		{
			ApplyScale();
		};
		width.ValueChanged += delegate
		{
			MarkManualSize();
		};
		height.ValueChanged += delegate
		{
			MarkManualSize();
		};
		return tableLayoutPanel;
	}

	private Control BuildPointerRow()
	{
		FlowLayoutPanel flowLayoutPanel = Row(wrap: false);
		flowLayoutPanel.Controls.Add(renderPreview);
		flowLayoutPanel.Controls.Add(clearPoint);
		flowLayoutPanel.Controls.Add(settingsButton);
		return flowLayoutPanel;
	}

	private Control BuildInteractionRow()
	{
		TableLayoutPanel tableLayoutPanel = Grid(2, 1, Padding.Empty);
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80f));
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		tableLayoutPanel.Controls.Add(CreateLabel("X 交互", 9f, FontStyle.Regular, TextMuted), 0, 0);
		ConfigureDropDown(pointerMode, "在预览画框 · 悬停", "在预览画框 · 按住左键", "实时操作 · F8 开始采集");
		pointerMode.SelectedIndexChanged += delegate
		{
			if (LiveInteraction && mode.Items.Count > 1)
			{
				mode.SelectedIndex = 1;
			}
			UpdatePointer();
		};
		tableLayoutPanel.Controls.Add(pointerMode, 1, 0);
		tips.SetToolTip(pointerMode, "可在渲染预览上拖出 X 区域，或选择实时操作并在小红车窗口按 F8。只有壁纸自身支持相应交互时才会生效。");
		return tableLayoutPanel;
	}

	private void ConfigureFps()
	{
		fps.Dock = DockStyle.Top;
		fps.BackColor = Field;
		fps.ForeColor = TextMain;
		fps.Margin = new Padding(0, 0, 10, 0);
		fps.DropDownStyle = ComboBoxStyle.DropDown;
		fps.MaxLength = 3;
		fps.Items.AddRange(new object[7] { "24", "30", "48", "50", "60", "90", "120" });
		fps.Text = "60";
		tips.SetToolTip(fps, "可选择预设或输入 1–120 的整数。小红车和显示器决定实时采集的实际画面更新速度。");
	}

	private bool TryReadFps(out int value)
	{
		if (int.TryParse(fps.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 1 && value <= 120)
		{
			return true;
		}
		MessageBox.Show(this, "请输入 1 到 120 之间的整数帧率。", Text, MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
		fps.Focus();
		return false;
	}

	private static void ConfigureDropDown(ComboBox control, params string[] items)
	{
		control.Dock = DockStyle.Fill;
		control.DropDownStyle = ComboBoxStyle.DropDownList;
		control.BackColor = Field;
		control.ForeColor = TextMain;
		control.Items.AddRange(items);
		control.SelectedIndex = 0;
	}

	private async void ProbeResolution(WallpaperItem item)
	{
		int version = ++probeVersion;
		probingSize = item != null && item.Kind == "Scene";
		baseSize = Size.Empty;
		SetDimensions(0, 0);
		scaleChoice.SelectedIndex = 4;
		baseSizeLabel.Text = ((item == null) ? "" : (probingSize ? "读取原始尺寸…" : "无固定尺寸 · 请填写宽高"));
		if (!probingSize)
		{
			return;
		}
		Size? size = await Task.Run(() => Exporter.ProbeSize(item.DirectoryPath));
		if (!base.IsDisposed && version == probeVersion)
		{
			probingSize = false;
			if (size.HasValue)
			{
				baseSize = size.Value;
				baseSizeLabel.Text = "原始 " + SizeText(baseSize);
				scaleChoice.SelectedIndex = 0;
				ApplyScale();
			}
			else
			{
				baseSizeLabel.Text = "未读到原始尺寸 · 请填写宽高";
			}
			RefreshActions();
		}
	}

	private void ApplyScale()
	{
		if (!settingSize && !baseSize.IsEmpty && scaleChoice.SelectedIndex >= 0 && scaleChoice.SelectedIndex <= 3)
		{
			double num = (new double[4] { 1.0, 0.75, 0.5, 0.25 })[scaleChoice.SelectedIndex];
			if ((double)((long)baseSize.Width * (long)baseSize.Height) * num * num > 34000000.0)
			{
				num = Math.Sqrt(34000000.0 / ((double)baseSize.Width * (double)baseSize.Height));
			}
			if ((double)baseSize.Width * num > (double)width.Maximum || (double)baseSize.Height * num > (double)height.Maximum)
			{
				num = Math.Min((double)width.Maximum / (double)baseSize.Width, (double)height.Maximum / (double)baseSize.Height);
			}
			SetDimensions(ScaledDimension(baseSize.Width, num), ScaledDimension(baseSize.Height, num));
		}
	}

	private void SetDimensions(int newWidth, int newHeight)
	{
		settingSize = true;
		try
		{
			width.Value = newWidth;
			height.Value = newHeight;
		}
		finally
		{
			settingSize = false;
		}
	}

	private void MarkManualSize()
	{
		if (!settingSize && scaleChoice.Items.Count > 4)
		{
			scaleChoice.SelectedIndex = 4;
		}
	}

	private static int ScaledDimension(int dimension, double ratio)
	{
		return Math.Max(2, (int)((double)dimension * ratio));
	}

	private static string SizeText(Size size)
	{
		return size.Width + "×" + size.Height;
	}

	private async Task PreviewAsync()
	{
		WallpaperItem item = Selected;
		if (item == null || operation != null)
		{
			return;
		}
		bool capture = Exporter.EngineRunning(result.EnginePath);
		bool flag = capture && LiveInteraction;
		if ((item.Kind == "Web" || HasNativeInteraction) && !capture)
		{
			MessageBox.Show(this, "实时和 X 交互预览需要正在运行的 Wallpaper Engine。", Text, MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			return;
		}
		int num = (int)width.Value;
		int num2 = (int)height.Value;
		if (num < 2 || num2 < 2)
		{
			num = 960;
			num2 = 540;
		}
		double ratio = Math.Min(1.0, Math.Min(1280.0 / (double)num, 720.0 / (double)num2));
		string path = Path.Combine(Path.GetTempPath(), "WallpaperStudio-" + Guid.NewGuid().ToString("N") + ".png");
		ExportOptions options = new ExportOptions
		{
			OutputPath = path,
			Width = ScaledDimension(num, ratio),
			Height = ScaledDimension(num2, ratio),
			Seconds = 1m,
			Fps = 30,
			FrameTime = (flag ? 0m : frame.Value),
			Image = true,
			Capture = capture,
			PointerX = ((capture && !flag && pointer.HasValue) ? new double?(pointer.Value.X) : ((double?)null)),
			PointerY = ((capture && !flag && pointer.HasValue) ? new double?(pointer.Value.Y) : ((double?)null)),
			HoldPointer = (pointerMode.SelectedIndex == 1),
			NativeProperties = (capture ? NativePropertyJson() : null),
			BeforeCapture = (flag ? new Action<IntPtr, CancellationToken>(WaitForLiveCapture) : null)
		};
		BeginOperation(isRender: true, "正在渲染壁纸预览…");
		CancellationToken token = operation.Token;
		string engine = result.EnginePath;
		if (capture)
		{
			base.WindowState = FormWindowState.Minimized;
		}
		try
		{
			try
			{
				await Task.Run(delegate
				{
					Exporter.Export(item, options, engine, delegate
					{
					}, token);
				}, token);
			}
			catch (InvalidOperationException) when (capture && item.Kind == "Scene" && !HasNativeInteraction)
			{
				options.Capture = false;
				await Task.Run(delegate
				{
					Exporter.Export(item, options, engine, delegate
					{
					}, token);
				}, token);
			}
			if (Selected != null && StringComparer.OrdinalIgnoreCase.Equals(item.DirectoryPath, Selected.DirectoryPath))
			{
				using (Image original = Image.FromFile(path))
				{
					SetPreview(new Bitmap(original));
				}
				nativePreview = options.Capture;
				status.Text = (nativePreview ? "预览完成。可在画面上拖出 X 区域或点击选点。" : "便携渲染预览完成。");
				UpdatePointer();
			}
		}
		catch (OperationCanceledException)
		{
			status.Text = "已取消预览。";
		}
		catch (Exception ex3)
		{
			if (capture)
			{
				base.WindowState = FormWindowState.Normal;
			}
			ShowError("渲染预览失败", ex3);
		}
		finally
		{
			if (capture)
			{
				base.WindowState = FormWindowState.Normal;
			}
			try
			{
				File.Delete(path);
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
			EndOperation();
		}
	}

	private static Image LoadCover(WallpaperItem item)
	{
		if (item == null || string.IsNullOrEmpty(item.PreviewPath))
		{
			return null;
		}
		try
		{
			using FileStream stream = File.OpenRead(item.PreviewPath);
			using Image original = Image.FromStream(stream);
			return new Bitmap(original);
		}
		catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException || ex is OutOfMemoryException)
		{
			return null;
		}
	}

	private void SetPreview(Image image)
	{
		Image image2 = preview.Image;
		preview.Image = image;
		image2?.Dispose();
		preview.Invalidate();
	}

	private Rectangle PreviewContent()
	{
		if (preview.Image == null)
		{
			return Rectangle.Empty;
		}
		double num = Math.Min((double)preview.ClientSize.Width / (double)preview.Image.Width, (double)preview.ClientSize.Height / (double)preview.Image.Height);
		int num2 = (int)((double)preview.Image.Width * num);
		int num3 = (int)((double)preview.Image.Height * num);
		return new Rectangle((preview.ClientSize.Width - num2) / 2, (preview.ClientSize.Height - num3) / 2, num2, num3);
	}

	private void StartRegion(object sender, MouseEventArgs e)
	{
		if (operation == null && nativePreview && !LiveInteraction && e.Button == MouseButtons.Left)
		{
			Rectangle bounds = PreviewContent();
			if (bounds.Contains(e.Location))
			{
				regionStart = (regionEnd = NormalizePoint(bounds, e.Location));
				preview.Capture = true;
				preview.Invalidate();
			}
		}
	}

	private void MoveRegion(object sender, MouseEventArgs e)
	{
		if (regionStart.HasValue)
		{
			regionEnd = NormalizePoint(PreviewContent(), e.Location);
			preview.Invalidate();
		}
	}

	private void FinishRegion(object sender, MouseEventArgs e)
	{
		if (regionStart.HasValue && e.Button == MouseButtons.Left)
		{
			Rectangle bounds = PreviewContent();
			regionEnd = NormalizePoint(bounds, e.Location);
			RectangleF value = MakeRegion(regionStart.Value, regionEnd);
			interactionRegion = ((value.Width * (float)bounds.Width >= 5f && value.Height * (float)bounds.Height >= 5f) ? new RectangleF?(value) : ((RectangleF?)null));
			pointer = (interactionRegion.HasValue ? new PointF(value.Left + value.Width / 2f, value.Top + value.Height / 2f) : regionEnd);
			AbortRegion();
			if (mode.Items.Count > 1)
			{
				mode.SelectedIndex = 1;
			}
			UpdatePointer();
		}
	}

	private static PointF NormalizePoint(Rectangle bounds, Point location)
	{
		return new PointF(Math.Max(0f, Math.Min(1f, (float)(location.X - bounds.Left) / (float)Math.Max(1, bounds.Width))), Math.Max(0f, Math.Min(1f, (float)(location.Y - bounds.Top) / (float)Math.Max(1, bounds.Height))));
	}

	private static RectangleF MakeRegion(PointF a, PointF b)
	{
		return RectangleF.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
	}

	private void AbortRegion()
	{
		regionStart = null;
		preview.Capture = false;
		preview.Invalidate();
	}

	private void ClearInteractionRegion()
	{
		pointer = null;
		interactionRegion = null;
		if (LiveInteraction)
		{
			pointerMode.SelectedIndex = 0;
		}
		AbortRegion();
		status.Text = "已清除交互区域。";
		UpdatePointer();
	}

	private void UpdatePointer()
	{
		preview.Cursor = ((nativePreview && !LiveInteraction) ? Cursors.Cross : Cursors.Default);
		renderPreview.Text = (LiveInteraction ? "实时预览" : (pointer.HasValue ? "验证 X 效果" : "渲染预览"));
		preview.Invalidate();
		if (LiveInteraction)
		{
			status.Text = "实时模式将在小红车窗口内等待 F8。";
		}
		else if (pointer.HasValue)
		{
			status.Text = string.Format("{0} {1:P0} × {2:P0} · {3}", interactionRegion.HasValue ? "X 区域中心" : "X 选点", pointer.Value.X, pointer.Value.Y, (pointerMode.SelectedIndex == 1) ? "按住左键" : "鼠标悬停");
		}
		RefreshActions();
	}

	private void DrawPreview(object sender, PaintEventArgs e)
	{
		if (preview.Image == null)
		{
			string text = ((Selected == null) ? "从左侧选择壁纸" : "点击“渲染预览”查看壁纸画面");
			TextRenderer.DrawText(e.Graphics, text, Font, preview.ClientRectangle, TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
		}
		else
		{
			if (LiveInteraction)
			{
				return;
			}
			Rectangle rectangle = PreviewContent();
			RectangleF? rectangleF = (regionStart.HasValue ? new RectangleF?(MakeRegion(regionStart.Value, regionEnd)) : interactionRegion);
			if (rectangleF.HasValue)
			{
				RectangleF value = rectangleF.Value;
				float x = (float)rectangle.Left + value.Left * (float)rectangle.Width;
				float y = (float)rectangle.Top + value.Top * (float)rectangle.Height;
				float num = value.Width * (float)rectangle.Width;
				float num2 = value.Height * (float)rectangle.Height;
				using (SolidBrush brush = new SolidBrush(Color.FromArgb(65, Accent)))
				{
					e.Graphics.FillRectangle(brush, x, y, num, num2);
				}
				using Pen pen = new Pen(Accent, 2f);
				e.Graphics.DrawRectangle(pen, x, y, num, num2);
			}
			if (pointer.HasValue && !regionStart.HasValue)
			{
				float x2 = (float)rectangle.Left + (float)rectangle.Width * pointer.Value.X;
				float y2 = (float)rectangle.Top + (float)rectangle.Height * pointer.Value.Y;
				using (Pen pen2 = new Pen(Color.Black, 4f))
				{
					DrawCross(e.Graphics, pen2, x2, y2);
				}
				using Pen pen3 = new Pen(Color.White, 2f);
				DrawCross(e.Graphics, pen3, x2, y2);
			}
		}
	}

	private static void DrawCross(Graphics graphics, Pen pen, float x, float y)
	{
		graphics.DrawEllipse(pen, x - 9f, y - 9f, 18f, 18f);
		graphics.DrawLine(pen, x - 13f, y, x + 13f, y);
		graphics.DrawLine(pen, x, y - 13f, x, y + 13f);
	}
}
