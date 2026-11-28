using System;
using System.Drawing;
using System.Windows.Forms;

namespace WallpaperStudio
{
    internal sealed class WorkspacePanes : TableLayoutPanel
    {
        private const double DefaultSideShare = 0.17;
        private readonly ColumnStyle libraryColumn = new ColumnStyle(SizeType.Absolute);
        private readonly ColumnStyle exportColumn = new ColumnStyle(SizeType.Absolute);
        private readonly ColumnStyle leftGutter = new ColumnStyle(SizeType.Absolute);
        private readonly ColumnStyle rightGutter = new ColumnStyle(SizeType.Absolute);
        private double leftShare = DefaultSideShare;
        private double rightShare = DefaultSideShare;

        public WorkspacePanes(Control library, Control preview, Control export, ToolTip tips)
        {
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            Padding = new Padding(0, 8, 0, 0);
            ColumnCount = 5;
            RowCount = 1;
            ColumnStyles.Add(libraryColumn);
            ColumnStyles.Add(leftGutter);
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            ColumnStyles.Add(rightGutter);
            ColumnStyles.Add(exportColumn);
            RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            library.Margin = preview.Margin = export.Margin = Padding.Empty;
            var leftDivider = new Divider("壁纸库与预览分隔线", x => MoveDivider(true, x), () => SetShare(true, DefaultSideShare));
            var rightDivider = new Divider("预览与导出分隔线", x => MoveDivider(false, x), () => SetShare(false, DefaultSideShare));
            tips.SetToolTip(leftDivider, "左右拖动调整壁纸库宽度，双击恢复默认比例");
            tips.SetToolTip(rightDivider, "左右拖动调整导出栏宽度，双击恢复默认比例");
            Controls.Add(library, 0, 0);
            Controls.Add(leftDivider, 1, 0);
            Controls.Add(preview, 2, 0);
            Controls.Add(rightDivider, 3, 0);
            Controls.Add(export, 4, 0);
            LayoutPanes();
        }

        private int Pixels(int logical) { return (logical * DeviceDpi + 48) / 96; }

        private int DividerWidth { get { return Math.Min(Pixels(12), ClientSize.Width / 2); } }
        private int UsableWidth { get { return ClientSize.Width - 2 * DividerWidth; } }
        private int LibraryMinimum { get { return Pixels(172); } }
        private int PreviewMinimum { get { return Pixels(264); } }
        private int ExportMinimum { get { return Pixels(208); } }
        private int MinimumTotal { get { return LibraryMinimum + PreviewMinimum + ExportMinimum; } }
        private int FlexibleWidth { get { return UsableWidth - MinimumTotal; } }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutPanes();
        }

        private void LayoutPanes()
        {
            if (exportColumn == null || ColumnStyles.Count != 5) return;
            int usable = UsableWidth;
            int extra = FlexibleWidth;
            // Keep the shares when shrinking to the minimums so enlarging restores the user's arrangement.
            int leftWidth = extra >= 0 ? LibraryMinimum + (int)(extra * leftShare + 1e-8) : usable * LibraryMinimum / MinimumTotal;
            int rightWidth = extra >= 0 ? ExportMinimum + (int)(extra * rightShare + 1e-8) : usable * ExportMinimum / MinimumTotal;
            int divider = DividerWidth;
            SuspendLayout();
            try
            {
                libraryColumn.Width = leftWidth;
                exportColumn.Width = rightWidth;
                leftGutter.Width = rightGutter.Width = divider;
            }
            finally { ResumeLayout(true); }
        }

        private void MoveDivider(bool left, int x)
        {
            int extra = FlexibleWidth;
            if (extra <= 0) return;
            int sidebar = left ? x - LibraryMinimum : ClientSize.Width - x - DividerWidth - ExportMinimum;
            SetShare(left, (double)sidebar / extra);
        }

        private void SetShare(bool left, double requested)
        {
            double other = left ? rightShare : leftShare;
            double share = Math.Max(0d, Math.Min(1d - other, requested));
            if (left) leftShare = share;
            else rightShare = share;
            LayoutPanes();
        }

        private sealed class Divider : Control
        {
            private static readonly Color Grip = Color.FromArgb(136, 147, 170);
            private static readonly Color ActiveGrip = Color.FromArgb(66, 62, 180);
            private readonly Action<int> move;
            private readonly Action reset;
            private bool hovering;
            private bool dragging;
            private int dragOffset;

            public Divider(string name, Action<int> move, Action reset)
            {
                this.move = move;
                this.reset = reset;
                AccessibleName = name;
                AccessibleDescription = "左右键调整宽度，按回车恢复默认比例";
                AccessibleRole = AccessibleRole.Grip;
                Cursor = Cursors.VSplit;
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                TabStop = true;
                SetStyle(ControlStyles.Selectable | ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.StandardDoubleClick, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (Width < 2) return;
                int gripWidth = Math.Max(2, Width / 4);
                int gripHeight = Math.Min(Height, 3 * Width);
                using (var fill = new SolidBrush(dragging || hovering || Focused ? ActiveGrip : Grip))
                    e.Graphics.FillRectangle(fill, (Width - gripWidth) / 2, (Height - gripHeight) / 2, gripWidth, gripHeight);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                Focus();
                if (e.Clicks == 2) { reset(); return; }
                dragOffset = e.X;
                dragging = true;
                Capture = true;
                Invalidate();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (dragging) move(Parent.PointToClient(PointToScreen(e.Location)).X - dragOffset);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (e.Button == MouseButtons.Left) Capture = false;
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                if (!Capture) dragging = false;
                Invalidate();
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovering = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovering = false; Invalidate(); }
            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

            protected override bool IsInputKey(Keys keyData)
            {
                return keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Enter || base.IsInputKey(keyData);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                if (e.KeyCode == Keys.Left) move(Left - Width);
                else if (e.KeyCode == Keys.Right) move(Left + Width);
                else if (e.KeyCode == Keys.Enter) reset();
                else return;
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }
    }
}
