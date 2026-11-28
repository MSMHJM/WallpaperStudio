using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WallpaperStudio
{
    internal sealed partial class StudioForm : Form
    {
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
        private readonly NumericUpDown width = CreateNumber(0, 0, 8192, 1);
        private readonly NumericUpDown height = CreateNumber(0, 0, 8192, 1);
        private readonly ComboBox fps = new ComboBox();
        private readonly NumericUpDown seconds = CreateNumber(12, 1, 120, 1);
        private readonly NumericUpDown frame = CreateNumber(0, 0, 30, 0.1m, 1);
        private readonly Button exportVideo = CreateButton("导出 MP4", true);
        private readonly Button exportImage = CreateButton("导出 PNG", false);
        private readonly Button openDirectory = CreateButton("打开项目目录", false);
        private readonly Button scan = CreateButton("重新扫描", false);
        private readonly Button addDirectory = CreateButton("添加目录…", false);
        private readonly Button cancel = CreateButton("取消", false);
        private readonly Button renderPreview = CreateButton("渲染预览", false);
        private readonly Button clearPoint = CreateButton("清除区域", false);
        private readonly ComboBox pointerMode = new ComboBox();
        private WallpaperItem shownItem;
        private PointF? pointer;
        private bool nativePreview;
        private bool rebuildingList;
        private readonly ToolTip tips = new ToolTip();
        private ScanResult result = new ScanResult();
        private CancellationTokenSource operation;
        private bool rendering;

        public StudioForm()
        {
            Text = "壁纸工坊 2.1";
            Name = "WallpaperStudio";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1260, 742);
            MinimumSize = new Size(748, 520);
            BackColor = Background;
            ForeColor = TextMain;
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.Dpi;
            DoubleBuffered = true;
            AllowDrop = true;

            Controls.Add(BuildWorkspace());

            scan.Click += async (s, e) => await ScanAsync();
            addDirectory.Click += async (s, e) => await AddDirectoryAsync();
            renderPreview.Click += async (s, e) => await PreviewAsync();
            clearPoint.Click += (s, e) => ClearInteractionRegion();
            settingsButton.Click += (s, e) => EditWallpaperSettings();
            preview.MouseDown += StartRegion;
            preview.MouseMove += MoveRegion;
            preview.MouseUp += FinishRegion;
            preview.MouseCaptureChanged += (s, e) => { if (!preview.Capture && regionStart.HasValue) AbortRegion(); };
            search.TextChanged += (s, e) => RefreshLibrary();
            library.SelectedIndexChanged += (s, e) => RefreshDetails();
            library.DoubleClick += (s, e) => OpenSelectedDirectory();
            library.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) OpenSelectedDirectory(); };
            openDirectory.Click += (s, e) => OpenSelectedDirectory();
            mode.SelectedIndexChanged += (s, e) => RefreshActions();
            cancel.Click += (s, e) => { if (operation != null) operation.Cancel(); };
            exportVideo.Click += async (s, e) => await ExportAsync(false);
            exportImage.Click += async (s, e) => await ExportAsync(true);
            Shown += async (s, e) => await ScanAsync();
            DragEnter += (s, e) => { if (operation == null && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += async (s, e) =>
            {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths == null || operation != null) return;
                var folders = paths.Select(p => Directory.Exists(p) ? p : File.Exists(p) ? Path.GetDirectoryName(p) : null).Where(p => p != null);
                foreach (string folder in folders) RememberRoot(folder);
                await ScanAsync();
            };
            FormClosing += (s, e) =>
            {
                if (operation == null) return;
                operation.Cancel();
                e.Cancel = true;
                status.Text = "正在停止当前任务…";
            };
            FormClosed += (s, e) =>
            {
                if (preview.Image != null) preview.Image.Dispose();
                tips.Dispose();
                if (libraryRowHeight != null) libraryRowHeight.Dispose();
                libraryTitleFont.Dispose();
            };
            RefreshActions();
        }

        private async Task ScanAsync()
        {
            if (operation != null) return;
            var roots = extraRoots.ToArray();
            BeginOperation(false, "正在扫描 Steam 和 Wallpaper Engine 的壁纸目录…");
            try
            {
                var token = operation.Token;
                result = await Task.Run(() => WallpaperScanner.Scan(roots, token), token);
                int? nativeLimit = await Task.Run(() => Exporter.ReadNativeFpsLimit(result.EnginePath), token);
                engineHint.Text = nativeLimit.HasValue
                    ? "小红车当前设置 " + nativeLimit.Value + " FPS · 可在小红车「设置 → 性能」调整"
                    : "Wallpaper Engine 场景和网页壁纸";
                tips.SetToolTip(engineHint, engineHint.Text);
                while (mode.Items.Count > 1) mode.Items.RemoveAt(1);
                if (!string.IsNullOrEmpty(result.EnginePath)) mode.Items.Add("小红车窗口采集");
                mode.SelectedIndex = 0;
                RefreshLibrary();
                if (Selected != null && mode.Items.Count > 1)
                    mode.SelectedIndex = Selected.Kind == "Web" || HasNativeInteraction || Exporter.EngineRunning(result.EnginePath) ? 1 : 0;
                status.Text = result.Roots.Count == 0 ? "未找到壁纸库。可点击“添加目录”或拖入本地项目文件夹。" : "扫描完成。";
            }
            catch (OperationCanceledException) { status.Text = "已取消扫描。"; }
            catch (Exception ex) { ShowError("扫描失败", ex); }
            finally { EndOperation(); }
        }

        private async Task AddDirectoryAsync()
        {
            using (var dialog = new FolderBrowserDialog { Description = "选择壁纸项目、工坊内容目录或 Steam 库。", ShowNewFolderButton = false })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                RememberRoot(dialog.SelectedPath);
            }
            await ScanAsync();
        }

        private void RememberRoot(string folder)
        {
            if (!extraRoots.Contains(folder, StringComparer.OrdinalIgnoreCase)) extraRoots.Add(folder);
        }

        private WallpaperItem Selected { get { return library.SelectedItems.Count == 0 ? null : (WallpaperItem)library.SelectedItems[0].Tag; } }

        private void RefreshLibrary()
        {
            var current = Selected;
            var query = search.Text.Trim();
            ListViewItem selection = null;
            rebuildingList = true;
            library.BeginUpdate();
            try
            {
                library.Items.Clear();
                foreach (var item in result.Items)
                {
                    string kind = DisplayKind(item.Kind);
                    if (kindFilter.SelectedIndex > 0 && !StringComparer.Ordinal.Equals(item.Kind, FilterKinds[kindFilter.SelectedIndex])) continue;
                    if (!Match(item.Title, query) && !Match(item.Id, query) && !Match(kind, query) && !Match(item.Kind, query) && !Match(item.DirectoryPath, query)) continue;
                    var row = new ListViewItem(new[] { item.Title ?? "", kind, item.Id ?? "" });
                    row.Tag = item;
                    library.Items.Add(row);
                    if (current != null && StringComparer.OrdinalIgnoreCase.Equals(current.DirectoryPath, item.DirectoryPath)) selection = row;
                }
                if (selection == null && query.Length > 0 && library.Items.Count > 0) selection = library.Items[0];
                if (selection != null) { selection.Selected = true; selection.EnsureVisible(); }
            }
            finally { library.EndUpdate(); rebuildingList = false; }
            summary.Text = string.Format("显示 {0}/{1} 个 · 已跳过 {2} 个视频 · {3} 个目录", library.Items.Count, result.Items.Count, result.SkippedVideos, result.Roots.Count);
            tips.SetToolTip(summary, string.Join(Environment.NewLine, result.Roots.Take(12)));
            RefreshDetails();
        }

        private void RefreshDetails()
        {
            if (rebuildingList) return;
            var item = Selected;
            selectedTitle.Text = item == null ? "未选中壁纸" : item.Title;
            selectedPath.Text = item == null ? "" : item.DirectoryPath;
            tips.SetToolTip(selectedPath, selectedPath.Text);
            if (shownItem == null || item == null || !StringComparer.OrdinalIgnoreCase.Equals(shownItem.DirectoryPath, item.DirectoryPath))
            {
                shownItem = item;
                if (mode.Items.Count > 1 && item != null)
                    mode.SelectedIndex = item.Kind == "Web" || Exporter.EngineRunning(result.EnginePath) ? 1 : 0;
                pointer = null;
                interactionRegion = null;
                AbortRegion();
                if (pointerMode.SelectedIndex >= 0) pointerMode.SelectedIndex = 0;
                LoadWallpaperSettings(item);
                if (HasNativeInteraction && mode.Items.Count > 1) mode.SelectedIndex = 1;
                nativePreview = false;
                SetPreview(LoadCover(item));
                ProbeResolution(item);
                UpdatePointer();
            }
            UpdateWorkspaceDetails(item);
            RefreshActions();
        }

        private void OpenSelectedDirectory()
        {
            var item = Selected;
            if (item == null) return;
            try { Process.Start(new ProcessStartInfo(item.DirectoryPath) { UseShellExecute = true }); }
            catch (Exception ex) { ShowError("无法打开目录", ex); }
        }

        private async Task ExportAsync(bool asImage)
        {
            var item = Selected;
            if (item == null || operation != null) return;
            if (width.Value < 2 || height.Value < 2 || width.Value * height.Value > 34000000)
            {
                MessageBox.Show(this, "请填写 2 至 8192 像素的宽度和高度，总像素最多 3400 万。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            int outputFps = 30;
            if (!asImage && !TryReadFps(out outputFps)) return;
            bool capture = mode.SelectedIndex == 1;
            bool live = capture && LiveInteraction;
            if (capture)
            {
                string message = live ? "保存路径后会打开实时壁纸窗口。在窗口内操作，使 X 效果出现，再按 F8 开始采集。" :
                    pointer.HasValue ? "采集时会将鼠标移到所选区域中心。请保持鼠标静止。" :
                    "小红车会打开临时壁纸窗口并采集画面。";
                if (MessageBox.Show(this, message, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            }
            using (var dialog = new SaveFileDialog
            {
                Title = asImage ? "保存壁纸图片" : "保存壁纸视频",
                Filter = asImage ? "PNG 图片 (*.png)|*.png" : "MP4 视频 (*.mp4)|*.mp4",
                DefaultExt = asImage ? "png" : "mp4",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = SafeName(item.Title)
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var options = new ExportOptions
                {
                    OutputPath = dialog.FileName, Width = (int)width.Value, Height = (int)height.Value,
                    Seconds = seconds.Value, Fps = outputFps, FrameTime = live && asImage ? 0m : frame.Value,
                    Image = asImage, Capture = capture,
                    PointerX = capture && !live && pointer.HasValue ? (double?)pointer.Value.X : null,
                    PointerY = capture && !live && pointer.HasValue ? (double?)pointer.Value.Y : null,
                    HoldPointer = pointerMode.SelectedIndex == 1,
                    NativeProperties = capture ? NativePropertyJson() : null,
                    BeforeCapture = live ? (Action<IntPtr, CancellationToken>)WaitForLiveCapture : null
                };
                BeginOperation(true, "正在准备导出…");
                var engine = result.EnginePath;
                var token = operation.Token;
                var uiProgress = new Progress<Tuple<int, string>>(p =>
                {
                    if (!rendering) return;
                    progressBar.Value = Math.Max(0, Math.Min(p.Item1, 100));
                    status.Text = p.Item2;
                });
                int lastProgress = -1;
                Action<int, string> report = (value, message) =>
                {
                    if (Interlocked.Exchange(ref lastProgress, value) != value) ((IProgress<Tuple<int, string>>)uiProgress).Report(Tuple.Create(value, message));
                };
                if (capture) WindowState = FormWindowState.Minimized;
                try
                {
                    await Task.Run(() => Exporter.Export(item, options, engine, report, token), token);
                    string rate = asImage ? "" : options.NativeCapturedFps.HasValue
                        ? string.Format(" · 输出 {0} FPS，采集约 {1:0.#} FPS", options.Fps, options.NativeCapturedFps.Value)
                        : " · 输出 " + options.Fps + " FPS";
                    status.Text = "已保存" + rate + " · " + options.OutputPath;
                    tips.SetToolTip(status, options.OutputPath);
                }
                catch (OperationCanceledException) { status.Text = "已取消导出。"; }
                catch (Exception ex)
                {
                    if (capture) WindowState = FormWindowState.Normal;
                    ShowError("导出失败", ex);
                }
                finally
                {
                    if (capture) WindowState = FormWindowState.Normal;
                    EndOperation();
                }
            }
        }

        private void BeginOperation(bool isRender, string text)
        {
            operation = new CancellationTokenSource();
            rendering = isRender;
            status.Text = text;
            tips.SetToolTip(status, "");
            progressBar.Style = isRender ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee;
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
            bool ready = operation == null;
            var item = Selected;
            bool capture = mode.SelectedIndex == 1;
            bool supported = item != null && (item.Kind == "Scene" || item.Kind == "Web" && !string.IsNullOrEmpty(result.EnginePath));
            bool export = ready && supported && !probingSize && (capture || item.Kind == "Scene");
            exportVideo.Enabled = export;
            exportImage.Enabled = export;
            scan.Enabled = ready;
            addDirectory.Enabled = ready;
            mode.Enabled = ready && mode.Items.Count > 1 && (item == null || item.Kind == "Scene") && !HasNativeInteraction;
            openDirectory.Enabled = item != null && ready;
            foreach (var control in new[] { width, height, seconds, frame }) control.Enabled = export;
            fps.Enabled = ready;
            renderPreview.Enabled = ready && supported && !probingSize;
            scaleChoice.Enabled = export && !baseSize.IsEmpty;
            pointerMode.Enabled = ready && supported && mode.Items.Count > 1;
            clearPoint.Enabled = ready && (pointer.HasValue || LiveInteraction);
            kindFilter.Enabled = ready;
            settingsButton.Enabled = ready && supported && wallpaperProperties.Exists(property => property.Kind != "group") && mode.Items.Count > 1;
            library.Enabled = !rendering;
            search.Enabled = !rendering;
        }

        private void ShowError(string title, Exception ex)
        {
            status.Text = title + " · " + ex.Message.Split('\n')[0];
            MessageBox.Show(this, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private static string SafeName(string title)
        {
            var name = new string((title ?? "").Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
            if (name.Length > 90) name = name.Substring(0, 90).TrimEnd('.', ' ');
            return name.Length == 0 ? "wallpaper" : name;
        }

        private static bool Match(string value, string query) { return value != null && value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0; }
        private static string DisplayKind(string kind)
        {
            switch (kind)
            {
                case "Scene": return "场景";
                case "Web": return "网页";
                case "Application": return "程序";
                default: return "未知";
            }
        }

        private static TableLayoutPanel Grid(int columns, int rows, Padding padding)
        {
            var grid = new TableLayoutPanel { ColumnCount = columns, RowCount = rows, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = padding };
            // A single implicit AutoSize column can keep the previous preferred width when a pane shrinks.
            if (columns == 1) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return grid;
        }

        private static FlowLayoutPanel Row(bool wrap)
        {
            return new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = wrap, Margin = Padding.Empty };
        }

        private static Button CreateButton(string text, bool primary)
        {
            var button = new Button
            {
                Text = text, FlatStyle = FlatStyle.Flat, AutoSize = true, MinimumSize = new Size(84, 34),
                ForeColor = primary ? Color.White : TextMain, BackColor = primary ? Accent : Field, UseVisualStyleBackColor = false,
                Margin = new Padding(0, 0, 8, 0), Padding = new Padding(5, 0, 5, 0)
            };
            button.Cursor = Cursors.Hand;
            button.FlatAppearance.BorderSize = primary ? 0 : 1;
            button.FlatAppearance.BorderColor = Border;
            return button;
        }

        private static NumericUpDown CreateNumber(decimal value, decimal min, decimal max, decimal step, int decimals = 0)
        {
            return new NumericUpDown
            {
                Dock = DockStyle.Top, Minimum = min, Maximum = max, Value = value, Increment = step, DecimalPlaces = decimals,
                BackColor = Field, ForeColor = TextMain, Margin = new Padding(0, 0, 10, 0)
            };
        }

        private static Label CreateLabel(string text, float size, FontStyle style, Color color)
        {
            var label = new Label { Text = text };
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
    }
}
