using System;
using System.Drawing;
using System.Windows.Forms;

namespace WallpaperStudio
{
    internal sealed partial class StudioForm
    {
        private static readonly Color Background = Color.FromArgb(237, 241, 247);
        private static readonly Color Surface = Color.White;
        private static readonly Color Field = Color.FromArgb(246, 248, 252);
        private static readonly Color Border = Color.FromArgb(212, 221, 235);
        private static readonly Color TextMain = Color.FromArgb(27, 37, 59);
        private static readonly Color TextMuted = Color.FromArgb(81, 96, 118);
        private static readonly Color Accent = Color.FromArgb(66, 62, 180);
        private static readonly Color AccentSoft = Color.FromArgb(235, 233, 255);
        private static readonly Color PreviewInk = Color.FromArgb(19, 24, 40);
        private static readonly Color PreviewText = Color.FromArgb(170, 183, 208);
        private static readonly string[] FilterKinds = { "", "Scene", "Web", "Application", "Unknown" };
        private readonly ComboBox kindFilter = new ComboBox();
        private readonly Label selectedKind = new Label();
        private readonly Font libraryTitleFont = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
        private ImageList libraryRowHeight;

        private Control BuildWorkspace()
        {
            var workspace = Grid(1, 3, new Padding(16, 12, 16, 8));
            workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 63));
            workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            workspace.Controls.Add(BuildWorkspaceHeader(), 0, 0);

            var panes = Grid(3, 1, new Padding(0, 8, 0, 0));
            panes.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 270));
            panes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            panes.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
            panes.Controls.Add(BuildWorkspaceLibrary(), 0, 0);
            panes.Controls.Add(BuildWorkspacePreview(), 1, 0);
            panes.Controls.Add(BuildWorkspaceExport(), 2, 0);
            workspace.Controls.Add(panes, 0, 1);
            workspace.Controls.Add(BuildWorkspaceFooter(), 0, 2);
            return workspace;
        }

        private Control BuildWorkspaceHeader()
        {
            var layout = Grid(3, 2, new Padding(5, 0, 0, 4));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var mark = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 10, 9), BackColor = Accent };
            mark.Paint += (sender, e) =>
            {
                int size = Math.Min(mark.Width, mark.Height);
                using (var white = new SolidBrush(Color.White))
                using (var pale = new SolidBrush(Color.FromArgb(170, 168, 253)))
                {
                    e.Graphics.FillRectangle(white, size * 0.24f, size * 0.51f, size * 0.13f, size * 0.24f);
                    e.Graphics.FillRectangle(pale, size * 0.44f, size * 0.36f, size * 0.13f, size * 0.39f);
                    e.Graphics.FillRectangle(white, size * 0.64f, size * 0.22f, size * 0.13f, size * 0.53f);
                }
            };
            layout.Controls.Add(mark, 0, 0);
            layout.SetRowSpan(mark, 2);
            layout.Controls.Add(CreateLabel("壁纸工坊", 22, FontStyle.Bold, TextMain), 1, 0);
            FormatLabel(engineHint, 9F, FontStyle.Regular, TextMuted);
            engineHint.Text = "Wallpaper Engine 壁纸预览与导出";
            layout.Controls.Add(engineHint, 1, 1);
            var tools = Row(false);
            tools.FlowDirection = FlowDirection.RightToLeft;
            tools.Controls.Add(scan);
            tools.Controls.Add(addDirectory);
            layout.Controls.Add(tools, 2, 0);
            layout.SetRowSpan(tools, 2);
            return layout;
        }

        private Control BuildWorkspaceLibrary()
        {
            var panel = Grid(1, 5, new Padding(12));
            panel.BackColor = Surface;
            panel.Margin = new Padding(0, 0, 6, 0);
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            panel.Controls.Add(CreateLabel("壁纸库", 14, FontStyle.Bold, TextMain), 0, 0);
            search.Dock = DockStyle.Fill;
            search.BackColor = Field;
            search.ForeColor = TextMain;
            search.AccessibleName = "搜索壁纸标题、类型或 ID";
            SetSearchHint(search);
            tips.SetToolTip(search, "输入壁纸标题、类型或工坊 ID");
            panel.Controls.Add(search, 0, 1);
            ConfigureDropDown(kindFilter, "全部类型", "场景壁纸", "网页壁纸", "应用程序壁纸", "其他壁纸");
            kindFilter.AccessibleName = "筛选壁纸类型";
            kindFilter.SelectedIndexChanged += (sender, e) => RefreshLibrary();
            panel.Controls.Add(kindFilter, 0, 2);

            library.Dock = DockStyle.Fill;
            library.Margin = new Padding(0, 4, 0, 0);
            library.View = View.Details;
            library.FullRowSelect = true;
            library.MultiSelect = false;
            library.HideSelection = false;
            library.HeaderStyle = ColumnHeaderStyle.None;
            library.BorderStyle = BorderStyle.None;
            library.BackColor = Surface;
            library.ForeColor = TextMain;
            library.AccessibleName = "扫描到的壁纸项目";
            library.Columns.Add("壁纸", 220);
            library.Resize += (sender, e) => library.Columns[0].Width = Math.Max(100, library.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2);
            libraryRowHeight = new ImageList { ImageSize = new Size(1, 42), ColorDepth = ColorDepth.Depth32Bit };
            library.SmallImageList = libraryRowHeight;
            library.OwnerDraw = true;
            library.DrawSubItem += DrawWallpaperRow;
            panel.Controls.Add(library, 0, 3);
            FormatLabel(summary, 8.5F, FontStyle.Regular, TextMuted);
            summary.Text = "正在查找本机壁纸…";
            panel.Controls.Add(summary, 0, 4);
            return panel;
        }

        private static void SetSearchHint(TextBox box)
        {
            box.HandleCreated += (sender, e) => SendMessage(box.Handle, 0x1501, IntPtr.Zero, "搜索名称或工坊 ID");
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr parameter, string value);

        private void DrawWallpaperRow(object sender, DrawListViewSubItemEventArgs e)
        {
            if (e.ColumnIndex != 0) return;
            var item = (WallpaperItem)e.Item.Tag;
            bool selected = e.Item.Selected;
            var bounds = e.Bounds;
            if (bounds.IsEmpty) return;
            using (var fill = new SolidBrush(selected ? AccentSoft : Surface)) e.Graphics.FillRectangle(fill, bounds);
            using (var pen = new Pen(Border)) e.Graphics.DrawLine(pen, bounds.Left + 8, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);
            using (var chip = new SolidBrush(item.Kind == "Web" ? Color.FromArgb(15, 117, 120) : Accent))
                e.Graphics.FillRectangle(chip, bounds.Left + 3, bounds.Top + 9, 3, Math.Max(7, bounds.Height - 18));
            var name = new Rectangle(bounds.Left + 12, bounds.Top + 3, Math.Max(10, bounds.Width - 17), Math.Max(16, bounds.Height / 2));
            var details = new Rectangle(name.Left, bounds.Top + bounds.Height / 2 + 1, name.Width, Math.Max(12, bounds.Height / 2 - 3));
            TextRenderer.DrawText(e.Graphics, item.Title, libraryTitleFont, name, TextMain,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
            string metadata = DisplayKind(item.Kind) + (string.IsNullOrEmpty(item.Id) ? "" : "  ·  " + item.Id);
            TextRenderer.DrawText(e.Graphics, metadata, Font, details, TextMuted,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
            if (selected && library.Focused) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -1, -2));
        }

        private Control BuildWorkspacePreview()
        {
            var panel = Grid(1, 7, new Padding(15));
            panel.BackColor = Surface;
            panel.Margin = new Padding(6, 0, 6, 0);
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            FormatLabel(selectedKind, 9, FontStyle.Bold, Accent);
            selectedKind.Text = "工作区预览";
            panel.Controls.Add(selectedKind, 0, 0);
            FormatLabel(selectedTitle, 16, FontStyle.Bold, TextMain);
            panel.Controls.Add(selectedTitle, 0, 1);
            preview.Dock = DockStyle.Fill;
            preview.SizeMode = PictureBoxSizeMode.Zoom;
            preview.BackColor = PreviewInk;
            preview.Margin = new Padding(0, 6, 0, 8);
            preview.AccessibleName = "所选壁纸的封面和渲染画面";
            preview.Paint += DrawPreview;
            panel.Controls.Add(preview, 0, 2);
            panel.Controls.Add(BuildPointerRow(), 0, 3);
            panel.Controls.Add(BuildInteractionRow(), 0, 4);
            FormatLabel(selectedPath, 8.5F, FontStyle.Regular, TextMuted);
            panel.Controls.Add(selectedPath, 0, 5);
            var pathActions = Row(false);
            pathActions.Controls.Add(openDirectory);
            panel.Controls.Add(pathActions, 0, 6);
            return panel;
        }

        private Control BuildWorkspaceExport()
        {
            var panel = Grid(1, 12, new Padding(14));
            panel.BackColor = Surface;
            panel.Margin = new Padding(6, 0, 0, 0);
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 59));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 17));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
            panel.Controls.Add(CreateLabel("导出", 15, FontStyle.Bold, TextMain), 0, 0);
            ConfigureDropDown(mode, "内置场景渲染");
            panel.Controls.Add(SettingsRow(new[] { "渲染方式" }, new Control[] { mode }), 0, 1);
            panel.Controls.Add(BuildResolutionRow(), 0, 2);
            panel.Controls.Add(SettingsRow(new[] { "宽度（像素）", "高度（像素）" }, new Control[] { width, height }), 0, 3);
            panel.Controls.Add(new Panel { Height = 1, Dock = DockStyle.Top, Margin = new Padding(0, 7, 0, 0), BackColor = Border }, 0, 4);
            panel.Controls.Add(CreateLabel("时间与帧率", 11, FontStyle.Bold, TextMain), 0, 5);
            ConfigureFps();
            panel.Controls.Add(SettingsRow(new[] { "输出帧率", "时长（秒）", "PNG 取帧" }, new Control[] { fps, seconds, frame }), 0, 6);
            var caption = CreateLabel("MP4 仅导出画面。", 8.5F, FontStyle.Regular, TextMuted);
            panel.Controls.Add(caption, 0, 9);
            ConfigureOutputButton(exportVideo);
            ConfigureOutputButton(exportImage);
            panel.Controls.Add(exportVideo, 0, 10);
            panel.Controls.Add(exportImage, 0, 11);
            return panel;
        }

        private static void ConfigureOutputButton(Button button)
        {
            button.Dock = DockStyle.Fill;
            button.Margin = new Padding(0, 3, 0, 3);
            button.TextAlign = ContentAlignment.MiddleCenter;
        }

        private Control BuildWorkspaceFooter()
        {
            var layout = Grid(3, 1, new Padding(0, 6, 0, 0));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 152));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            FormatLabel(status, 9, FontStyle.Regular, TextMuted);
            status.Text = "正在初始化…";
            layout.Controls.Add(status, 0, 0);
            progressBar.Dock = DockStyle.Fill;
            progressBar.Margin = new Padding(5, 10, 10, 11);
            progressBar.Visible = false;
            layout.Controls.Add(progressBar, 1, 0);
            cancel.Visible = false;
            layout.Controls.Add(cancel, 2, 0);
            return layout;
        }

        private static Control SettingsRow(string[] labels, Control[] controls)
        {
            var row = Grid(controls.Length, 2, Padding.Empty);
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < controls.Length; i++)
            {
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / controls.Length));
                row.Controls.Add(CreateLabel(labels[i], 8.5F, FontStyle.Regular, TextMuted), i, 0);
                controls[i].AccessibleName = labels[i];
                row.Controls.Add(controls[i], i, 1);
            }
            return row;
        }

        private void UpdateWorkspaceDetails(WallpaperItem item)
        {
            selectedKind.Text = item == null ? "工作区预览" : DisplayKind(item.Kind) + "壁纸";
            if (item == null) selectedTitle.Text = "请选择壁纸";
        }
    }
}
