using System;
using System.Drawing;
using System.IO;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WallpaperStudio
{
    internal sealed partial class StudioForm
    {
        private readonly ComboBox scaleChoice = new ComboBox();
        private readonly Label baseSizeLabel = new Label();
        private Size baseSize;
        private bool settingSize;
        private int probeVersion;
        private bool probingSize;
        private RectangleF? interactionRegion;
        private PointF? regionStart;
        private PointF regionEnd;
        private bool LiveInteraction { get { return pointerMode.SelectedIndex == 2; } }
        private bool HasNativeInteraction { get { return pointer.HasValue || LiveInteraction || propertyOverrides.Count > 0; } }

        private Control BuildResolutionRow()
        {
            var row = Grid(2, 2, Padding.Empty);
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 66));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.Controls.Add(CreateLabel("等比缩放", 9, FontStyle.Regular, TextMuted), 0, 0);
            ConfigureDropDown(scaleChoice, "100% · 原始", "75%", "50%", "25%", "手动宽高");
            scaleChoice.Margin = Padding.Empty;
            FormatLabel(baseSizeLabel, 8.5F, FontStyle.Regular, TextMuted);
            row.Controls.Add(scaleChoice, 1, 0);
            row.Controls.Add(baseSizeLabel, 0, 1);
            row.SetColumnSpan(baseSizeLabel, 2);
            scaleChoice.SelectedIndexChanged += (s, e) => ApplyScale();
            width.ValueChanged += (s, e) => MarkManualSize();
            height.ValueChanged += (s, e) => MarkManualSize();
            return row;
        }

        private Control BuildPointerRow()
        {
            var row = Grid(3, 1, Padding.Empty);
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var actions = new[] { renderPreview, clearPoint, settingsButton };
            for (int i = 0; i < actions.Length; i++)
            {
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / actions.Length));
                var button = actions[i];
                button.AutoSize = false;
                button.AutoEllipsis = true;
                button.MinimumSize = Size.Empty;
                button.Dock = DockStyle.Fill;
                button.Padding = Padding.Empty;
                button.Margin = new Padding(0, 2, i == actions.Length - 1 ? 0 : 4, 3);
                row.Controls.Add(button, i, 0);
            }
            return row;
        }

        private Control BuildInteractionRow()
        {
            var row = Grid(2, 1, Padding.Empty);
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.Controls.Add(CreateLabel("X 交互", 9, FontStyle.Regular, TextMuted), 0, 0);
            ConfigureDropDown(pointerMode, "在预览画框 · 悬停", "在预览画框 · 按住左键", "实时操作 · F8 开始采集");
            pointerMode.SelectedIndexChanged += (s, e) =>
            {
                if (LiveInteraction && mode.Items.Count > 1) mode.SelectedIndex = 1;
                UpdatePointer();
            };
            row.Controls.Add(pointerMode, 1, 0);
            tips.SetToolTip(pointerMode, "可在渲染预览上拖出 X 区域，或选择实时操作并在小红车窗口按 F8。只有壁纸自身支持相应交互时才会生效。");
            return row;
        }

        private void ConfigureFps()
        {
            fps.Dock = DockStyle.Top;
            fps.BackColor = Field;
            fps.ForeColor = TextMain;
            fps.Margin = new Padding(0, 0, 10, 0);
            fps.DropDownStyle = ComboBoxStyle.DropDown;
            fps.MaxLength = 3;
            fps.Items.AddRange(new object[] { "24", "30", "48", "50", "60", "90", "120" });
            fps.Text = "60";
            tips.SetToolTip(fps, "可选择预设或输入 1–120 的整数。小红车和显示器决定实时采集的实际画面更新速度。");
        }

        private bool TryReadFps(out int value)
        {
            if (int.TryParse(fps.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 1 && value <= 120) return true;
            MessageBox.Show(this, "请输入 1 到 120 之间的整数帧率。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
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
            baseSizeLabel.Text = item == null ? "" : probingSize ? "读取原始尺寸…" : "无固定尺寸 · 请填写宽高";
            if (!probingSize) return;
            Size? dimensions = await Task.Run(() => Exporter.ProbeSize(item.DirectoryPath));
            if (IsDisposed || version != probeVersion) return;
            probingSize = false;
            if (dimensions.HasValue)
            {
                baseSize = dimensions.Value;
                baseSizeLabel.Text = "原始 " + SizeText(baseSize);
                scaleChoice.SelectedIndex = 0;
                ApplyScale();
            }
            else baseSizeLabel.Text = "未读到原始尺寸 · 请填写宽高";
            RefreshActions();
        }

        private void ApplyScale()
        {
            if (settingSize || baseSize.IsEmpty || scaleChoice.SelectedIndex < 0 || scaleChoice.SelectedIndex > 3) return;
            var ratio = new[] { 1d, 0.75, 0.5, 0.25 }[scaleChoice.SelectedIndex];
            if ((long)baseSize.Width * baseSize.Height * ratio * ratio > 34000000)
                ratio = Math.Sqrt(34000000d / ((double)baseSize.Width * baseSize.Height));
            if (baseSize.Width * ratio > (double)width.Maximum || baseSize.Height * ratio > (double)height.Maximum)
                ratio = Math.Min((double)width.Maximum / baseSize.Width, (double)height.Maximum / baseSize.Height);
            SetDimensions(ScaledDimension(baseSize.Width, ratio), ScaledDimension(baseSize.Height, ratio));
        }

        private void SetDimensions(int newWidth, int newHeight)
        {
            settingSize = true;
            try
            {
                width.Value = newWidth;
                height.Value = newHeight;
            }
            finally { settingSize = false; }
        }

        private void MarkManualSize()
        {
            if (!settingSize && scaleChoice.Items.Count > 4) scaleChoice.SelectedIndex = 4;
        }

        private static int ScaledDimension(int dimension, double ratio) { return Math.Max(2, (int)(dimension * ratio)); }
        private static string SizeText(Size size) { return size.Width + "×" + size.Height; }

        private async Task PreviewAsync()
        {
            var item = Selected;
            if (item == null || operation != null) return;
            bool capture = Exporter.EngineRunning(result.EnginePath);
            bool live = capture && LiveInteraction;
            if ((item.Kind == "Web" || HasNativeInteraction) && !capture)
            {
                MessageBox.Show(this, "实时和 X 交互预览需要正在运行的 Wallpaper Engine。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            int previewWidth = (int)width.Value, previewHeight = (int)height.Value;
            if (previewWidth < 2 || previewHeight < 2) { previewWidth = 960; previewHeight = 540; }
            var ratio = Math.Min(1d, Math.Min(1280d / previewWidth, 720d / previewHeight));
            var path = Path.Combine(Path.GetTempPath(), "WallpaperStudio-" + Guid.NewGuid().ToString("N") + ".png");
            var options = new ExportOptions
            {
                OutputPath = path, Width = ScaledDimension(previewWidth, ratio), Height = ScaledDimension(previewHeight, ratio),
                Seconds = 1, Fps = 30, FrameTime = live ? 0m : frame.Value, Image = true, Capture = capture,
                PointerX = capture && !live && pointer.HasValue ? (double?)pointer.Value.X : null,
                PointerY = capture && !live && pointer.HasValue ? (double?)pointer.Value.Y : null,
                HoldPointer = pointerMode.SelectedIndex == 1,
                NativeProperties = capture ? NativePropertyJson() : null,
                BeforeCapture = live ? (Action<IntPtr, CancellationToken>)WaitForLiveCapture : null
            };
            BeginOperation(true, "正在渲染壁纸预览…");
            var token = operation.Token;
            var engine = result.EnginePath;
            if (capture) WindowState = FormWindowState.Minimized;
            try
            {
                try { await Task.Run(() => Exporter.Export(item, options, engine, (p, m) => { }, token), token); }
                catch (InvalidOperationException) when (capture && item.Kind == "Scene" && !HasNativeInteraction)
                {
                    options.Capture = false;
                    await Task.Run(() => Exporter.Export(item, options, engine, (p, m) => { }, token), token);
                }
                if (Selected == null || !StringComparer.OrdinalIgnoreCase.Equals(item.DirectoryPath, Selected.DirectoryPath)) return;
                using (var image = Image.FromFile(path)) SetPreview(new Bitmap(image));
                nativePreview = options.Capture;
                status.Text = nativePreview ? "预览完成。可在画面上拖出 X 区域或点击选点。" : "便携渲染预览完成。";
                UpdatePointer();
            }
            catch (OperationCanceledException) { status.Text = "已取消预览。"; }
            catch (Exception ex)
            {
                if (capture) WindowState = FormWindowState.Normal;
                ShowError("渲染预览失败", ex);
            }
            finally
            {
                if (capture) WindowState = FormWindowState.Normal;
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                EndOperation();
            }
        }

        private static Image LoadCover(WallpaperItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.PreviewPath)) return null;
            try
            {
                using (var stream = File.OpenRead(item.PreviewPath))
                using (var cover = Image.FromStream(stream))
                    return new Bitmap(cover);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException || ex is OutOfMemoryException) { return null; }
        }

        private void SetPreview(Image image)
        {
            var previous = preview.Image;
            preview.Image = image;
            if (previous != null) previous.Dispose();
            preview.Invalidate();
        }

        private Rectangle PreviewContent()
        {
            if (preview.Image == null) return Rectangle.Empty;
            double ratio = Math.Min((double)preview.ClientSize.Width / preview.Image.Width, (double)preview.ClientSize.Height / preview.Image.Height);
            int imageWidth = (int)(preview.Image.Width * ratio);
            int imageHeight = (int)(preview.Image.Height * ratio);
            return new Rectangle((preview.ClientSize.Width - imageWidth) / 2, (preview.ClientSize.Height - imageHeight) / 2, imageWidth, imageHeight);
        }

        private void StartRegion(object sender, MouseEventArgs e)
        {
            if (operation != null || !nativePreview || LiveInteraction || e.Button != MouseButtons.Left) return;
            var content = PreviewContent();
            if (!content.Contains(e.Location)) return;
            regionStart = regionEnd = NormalizePoint(content, e.Location);
            preview.Capture = true;
            preview.Invalidate();
        }

        private void MoveRegion(object sender, MouseEventArgs e)
        {
            if (!regionStart.HasValue) return;
            regionEnd = NormalizePoint(PreviewContent(), e.Location);
            preview.Invalidate();
        }

        private void FinishRegion(object sender, MouseEventArgs e)
        {
            if (!regionStart.HasValue || e.Button != MouseButtons.Left) return;
            var content = PreviewContent();
            regionEnd = NormalizePoint(content, e.Location);
            RectangleF region = MakeRegion(regionStart.Value, regionEnd);
            interactionRegion = region.Width * content.Width >= 5 && region.Height * content.Height >= 5 ? (RectangleF?)region : null;
            pointer = interactionRegion.HasValue ? new PointF(region.Left + region.Width / 2, region.Top + region.Height / 2) : regionEnd;
            AbortRegion();
            if (mode.Items.Count > 1) mode.SelectedIndex = 1;
            UpdatePointer();
        }

        private static PointF NormalizePoint(Rectangle bounds, Point location)
        {
            return new PointF(Math.Max(0, Math.Min(1, (float)(location.X - bounds.Left) / Math.Max(1, bounds.Width))),
                Math.Max(0, Math.Min(1, (float)(location.Y - bounds.Top) / Math.Max(1, bounds.Height))));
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
            if (LiveInteraction) pointerMode.SelectedIndex = 0;
            AbortRegion();
            status.Text = "已清除交互区域。";
            UpdatePointer();
        }

        private void UpdatePointer()
        {
            preview.Cursor = nativePreview && !LiveInteraction ? Cursors.Cross : Cursors.Default;
            renderPreview.Text = LiveInteraction ? "实时预览" : pointer.HasValue ? "验证 X 效果" : "渲染预览";
            preview.Invalidate();
            if (LiveInteraction) status.Text = "实时模式将在小红车窗口内等待 F8。";
            else if (pointer.HasValue)
                status.Text = string.Format("{0} {1:P0} × {2:P0} · {3}", interactionRegion.HasValue ? "X 区域中心" : "X 选点", pointer.Value.X, pointer.Value.Y,
                    pointerMode.SelectedIndex == 1 ? "按住左键" : "鼠标悬停");
            RefreshActions();
        }

        private void DrawPreview(object sender, PaintEventArgs e)
        {
            if (preview.Image == null)
            {
                string message = Selected == null ? "从左侧选择壁纸" : "点击“渲染预览”查看壁纸画面";
                TextRenderer.DrawText(e.Graphics, message, Font, preview.ClientRectangle, PreviewText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            if (LiveInteraction) return;
            var content = PreviewContent();
            RectangleF? area = regionStart.HasValue ? (RectangleF?)MakeRegion(regionStart.Value, regionEnd) : interactionRegion;
            if (area.HasValue)
            {
                var r = area.Value;
                float left = content.Left + r.Left * content.Width, top = content.Top + r.Top * content.Height;
                float w = r.Width * content.Width, h = r.Height * content.Height;
                using (var fill = new SolidBrush(Color.FromArgb(65, Accent))) e.Graphics.FillRectangle(fill, left, top, w, h);
                using (var line = new Pen(Accent, 2)) e.Graphics.DrawRectangle(line, left, top, w, h);
            }
            if (!pointer.HasValue || regionStart.HasValue) return;
            float x = content.Left + content.Width * pointer.Value.X;
            float y = content.Top + content.Height * pointer.Value.Y;
            using (var outline = new Pen(Color.Black, 4)) DrawCross(e.Graphics, outline, x, y);
            using (var highlight = new Pen(Color.White, 2)) DrawCross(e.Graphics, highlight, x, y);
        }

        private static void DrawCross(Graphics graphics, Pen pen, float x, float y)
        {
            graphics.DrawEllipse(pen, x - 9, y - 9, 18, 18);
            graphics.DrawLine(pen, x - 13, y, x + 13, y);
            graphics.DrawLine(pen, x, y - 13, x, y + 13);
        }
    }
}
