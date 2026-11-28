using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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

	private readonly ProgressBar progressBar = new ProgressBar();

	private readonly ComboBox mode = new ComboBox();

	private readonly NumericUpDown width = CreateNumber(0m, 0m, 8192m, 1m);

	private readonly NumericUpDown height = CreateNumber(0m, 0m, 8192m, 1m);

	private readonly NumericUpDown fps = CreateNumber(30m, 12m, 60m, 1m);

	private readonly NumericUpDown seconds = CreateNumber(12m, 1m, 120m, 1m);

	private readonly NumericUpDown frame = CreateNumber(0m, 0m, 30m, 0.1m, 1);

	private readonly Button exportVideo = CreateButton("导出 MP4", primary: true);

	private readonly Button exportImage = CreateButton("导出 PNG", primary: false);

	private readonly Button openDirectory = CreateButton("打开项目目录", primary: false);

	private readonly Button scan = CreateButton("重新扫描", primary: false);

	private readonly Button addDirectory = CreateButton("添加目录…", primary: false);

	private readonly Button cancel = CreateButton("取消", primary: false);

	private readonly Button renderPreview = CreateButton("渲染预览", primary: false);

	private readonly Button clearPoint = CreateButton("清除选点", primary: false);

	private readonly ComboBox pointerMode = new ComboBox();

	private WallpaperItem shownItem;

	private PointF? pointer;

	private bool nativePreview;

	private bool rebuildingList;

	private readonly ToolTip tips = new ToolTip();

	private ScanResult result = new ScanResult();

	private CancellationTokenSource operation;

	private bool rendering;

	private readonly ComboBox scaleChoice = new ComboBox();

	private readonly Label baseSizeLabel = new Label();

	private Size baseSize;

	private bool settingSize;

	private int probeVersion;

	private bool probingSize;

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

	public StudioForm()
	{
		Text = "壁纸工坊";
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
			pointer = null;
			UpdatePointer();
		};
		preview.MouseClick += ChoosePoint;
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
		Label control2 = CreateLabel("Wallpaper Engine 场景和网页壁纸", 9f, FontStyle.Regular, TextMuted);
		tableLayoutPanel.Controls.Add(control, 0, 0);
		tableLayoutPanel.Controls.Add(control2, 0, 1);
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
		TableLayoutPanel tableLayoutPanel = Grid(1, 9, new Padding(15));
		tableLayoutPanel.BackColor = Surface;
		tableLayoutPanel.Margin = new Padding(8, 0, 0, 0);
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 31f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 28f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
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
		tableLayoutPanel.Controls.Add(tableLayoutPanel2, 0, 4);
		tableLayoutPanel.Controls.Add(BuildResolutionRow(), 0, 5);
		tableLayoutPanel.Controls.Add(SettingsRow(new string[3] { "宽度 (px)", "高度 (px)", "帧率 (FPS)" }, new Control[3] { width, height, fps }), 0, 6);
		tableLayoutPanel.Controls.Add(SettingsRow(new string[2] { "视频时长 (秒)", "图片取帧时间 (秒)" }, new Control[2] { seconds, frame }), 0, 7);
		FlowLayoutPanel flowLayoutPanel = Row(wrap: false);
		flowLayoutPanel.Controls.Add(exportVideo);
		flowLayoutPanel.Controls.Add(exportImage);
		flowLayoutPanel.Controls.Add(openDirectory);
		tableLayoutPanel.Controls.Add(flowLayoutPanel, 0, 8);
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
				mode.SelectedIndex = ((Selected.Kind == "Web" || pointer.HasValue || Exporter.EngineRunning(result.EnginePath)) ? 1 : 0);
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
		bool capture = mode.SelectedIndex == 1;
		if (capture && MessageBox.Show(this, "小红车会打开临时壁纸窗口。选点模式会移动鼠标到壁纸内，请在导出完成前保持鼠标静止。视频只保存画面。", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Asterisk) != DialogResult.OK)
		{
			return;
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
			Fps = (int)fps.Value,
			FrameTime = frame.Value,
			Image = asImage,
			Capture = capture,
			PointerX = ((capture && pointer.HasValue) ? new double?(pointer.Value.X) : ((double?)null)),
			PointerY = ((capture && pointer.HasValue) ? new double?(pointer.Value.Y) : ((double?)null)),
			HoldPointer = (pointerMode.SelectedIndex == 1)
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
		Action<int, string> report = delegate(int value, string message)
		{
			if (Interlocked.Exchange(ref lastProgress, value) != value)
			{
				((IProgress<Tuple<int, string>>)uiProgress).Report(Tuple.Create(value, message));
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
			status.Text = "已保存 · " + options.OutputPath;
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
		mode.Enabled = flag && mode.Items.Count > 1 && (selected == null || selected.Kind == "Scene");
		openDirectory.Enabled = selected != null && flag;
		NumericUpDown[] array = new NumericUpDown[5] { width, height, seconds, fps, frame };
		for (int i = 0; i < array.Length; i++)
		{
			array[i].Enabled = flag4;
		}
		renderPreview.Enabled = flag && flag3 && !probingSize;
		scaleChoice.Enabled = flag4 && !baseSize.IsEmpty;
		pointerMode.Enabled = flag && nativePreview;
		clearPoint.Enabled = flag && pointer.HasValue;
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
		TableLayoutPanel tableLayoutPanel = Grid(3, 1, Padding.Empty);
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
		ConfigureDropDown(pointerMode, "点击预览选点 · 鼠标悬停", "点击预览选点 · 按住左键");
		pointerMode.SelectedIndexChanged += delegate
		{
			UpdatePointer();
		};
		tableLayoutPanel.Controls.Add(renderPreview, 0, 0);
		tableLayoutPanel.Controls.Add(pointerMode, 1, 0);
		tableLayoutPanel.Controls.Add(clearPoint, 2, 0);
		tips.SetToolTip(pointerMode, "渲染预览后点击画面选点。导出时在对应位置悬停或按住鼠标，触发壁纸已有的交互效果。");
		return tableLayoutPanel;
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
		if (item.Kind == "Web" && !capture)
		{
			MessageBox.Show(this, "网页壁纸预览需要正在运行的 Wallpaper Engine。", Text, MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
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
			Fps = 12,
			FrameTime = frame.Value,
			Image = true,
			Capture = capture,
			PointerX = ((capture && pointer.HasValue) ? new double?(pointer.Value.X) : ((double?)null)),
			PointerY = ((capture && pointer.HasValue) ? new double?(pointer.Value.Y) : ((double?)null)),
			HoldPointer = (pointerMode.SelectedIndex == 1)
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
			catch (InvalidOperationException) when (capture && item.Kind == "Scene" && !pointer.HasValue)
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
				status.Text = (nativePreview ? "预览完成。点击画面可以选取鼠标交互位置。" : "便携渲染预览完成。");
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

	private void ChoosePoint(object sender, MouseEventArgs e)
	{
		if (operation != null || !nativePreview || e.Button != MouseButtons.Left)
		{
			return;
		}
		Rectangle rectangle = PreviewContent();
		if (rectangle.Contains(e.Location))
		{
			pointer = new PointF((float)(e.X - rectangle.Left) / (float)rectangle.Width, (float)(e.Y - rectangle.Top) / (float)rectangle.Height);
			if (mode.Items.Count > 1)
			{
				mode.SelectedIndex = 1;
			}
			UpdatePointer();
		}
	}

	private void UpdatePointer()
	{
		preview.Cursor = (nativePreview ? Cursors.Cross : Cursors.Default);
		preview.Invalidate();
		clearPoint.Enabled = operation == null && pointer.HasValue;
		pointerMode.Enabled = operation == null && nativePreview;
		if (pointer.HasValue)
		{
			status.Text = string.Format("选点 {0:P0} × {1:P0} · {2} · 再点渲染预览可验证效果", pointer.Value.X, pointer.Value.Y, (pointerMode.SelectedIndex == 1) ? "按住左键" : "鼠标悬停");
		}
	}

	private void DrawPreview(object sender, PaintEventArgs e)
	{
		if (preview.Image == null)
		{
			string text = ((Selected == null) ? "从左侧选择壁纸" : "点击“渲染预览”查看壁纸画面");
			TextRenderer.DrawText(e.Graphics, text, Font, preview.ClientRectangle, TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
		}
		else if (pointer.HasValue)
		{
			Rectangle rectangle = PreviewContent();
			float x = (float)rectangle.Left + (float)rectangle.Width * pointer.Value.X;
			float y = (float)rectangle.Top + (float)rectangle.Height * pointer.Value.Y;
			using (Pen pen = new Pen(Color.Black, 4f))
			{
				DrawCross(e.Graphics, pen, x, y);
			}
			using Pen pen2 = new Pen(Color.White, 2f);
			DrawCross(e.Graphics, pen2, x, y);
		}
	}

	private static void DrawCross(Graphics graphics, Pen pen, float x, float y)
	{
		graphics.DrawEllipse(pen, x - 9f, y - 9f, 18f, 18f);
		graphics.DrawLine(pen, x - 13f, y, x + 13f, y);
		graphics.DrawLine(pen, x, y - 13f, x, y + 13f);
	}
}
