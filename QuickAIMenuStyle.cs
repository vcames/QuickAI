using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace QuickAI
{
    public sealed class QuickAIColorTable : ProfessionalColorTable
    {
        public static readonly Color Bg        = Color.FromArgb(255, 250, 250, 251);
        public static readonly Color BgHover   = Color.FromArgb(255, 235, 238, 245);
        public static readonly Color Separator = Color.FromArgb(255, 229, 231, 235);
        public static readonly Color Border    = Color.FromArgb(255, 229, 231, 235);
        public static readonly Color Text      = Color.FromArgb(255,  55,  65,  81);
        public static readonly Color TextDim   = Color.FromArgb(255, 156, 163, 175);

        public override Color ToolStripDropDownBackground   => Bg;
        public override Color ImageMarginGradientBegin      => Bg;
        public override Color ImageMarginGradientMiddle     => Bg;
        public override Color ImageMarginGradientEnd        => Bg;
        public override Color MenuBorder                    => Border;
        public override Color MenuItemBorder                => BgHover;
        public override Color MenuItemSelected              => BgHover;
        public override Color MenuItemSelectedGradientBegin => BgHover;
        public override Color MenuItemSelectedGradientEnd   => BgHover;
        public override Color SeparatorDark                 => Separator;
        public override Color SeparatorLight                => Separator;
        public override Color ToolStripBorder               => Color.Transparent;
    }

    public sealed class QuickAIRenderer : ToolStripProfessionalRenderer
    {
        /// <summary>Windows 11 (build 22000+) lets DWM draw the rounded corners, so the border is not custom-drawn.</summary>
        public static readonly bool UseDwmCorners =
            Environment.OSVersion.Version.Build >= 22000;

        public QuickAIRenderer() : base(new QuickAIColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(QuickAIColorTable.Bg);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;

            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            using var path = RoundedRect(r, 6);
            using var brush = new SolidBrush(QuickAIColorTable.BgHover);
            g.FillPath(brush, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? QuickAIColorTable.Text : QuickAIColorTable.TextDim;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(QuickAIColorTable.Separator);
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 12, y, e.Item.Width - 12, y);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (UseDwmCorners) return;   // Windows 11: let DWM handle it to avoid a doubled border.

            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            using var path = RoundedRect(r, 8);
            using var pen = new Pen(QuickAIColorTable.Border);
            g.DrawPath(pen, path);
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }   // <- QuickAIRenderer ends here

    public static class QuickAIMenuFactory    // <- must stay a sibling of QuickAIRenderer; do not nest it
    {
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        private static void TryApplyDwmRoundCorners(IntPtr hwnd)
        {
            if (Environment.OSVersion.Version.Build < 22000) return;
            try
            {
                int pref = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
            }
            catch { }
        }

        public static ContextMenuStrip Create(Action onShow, Action onHelp, Action onExit)
        {
            var menu = new ContextMenuStrip
            {
                Renderer          = new QuickAIRenderer(),
                Font              = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point),
                ShowImageMargin   = true,
                ImageScalingSize  = new Size(18, 18),
                DropShadowEnabled = !QuickAIRenderer.UseDwmCorners,
                BackColor         = QuickAIColorTable.Bg,
                Padding           = new Padding(0, 4, 0, 4),
                Opacity           = 0.95f,
            };
        
            menu.Items.Add(new ToolStripMenuItem("Show", MakeEmojiIcon("👁", 18, -1.5f), (s, e) => onShow()));
            menu.Items.Add(new ToolStripMenuItem("Help", MakeEmojiIcon("❓", 18, -0.5f), (s, e) => onHelp()));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Exit", MakeEmojiIcon("🔌", 18, -2.0f), (s, e) => onExit()));

            foreach (ToolStripItem item in menu.Items)
                item.Padding = item is ToolStripSeparator
                    ? new Padding(0, 4, 0, 4)
                    : new Padding(10, 5, 10, 5);

            menu.Opened += (s, e) => TryApplyDwmRoundCorners(menu.Handle);
            return menu;
        }

        private static Bitmap MakeEmojiIcon(string emoji, int size, float yOffset = -1.0f)
        {
            var bmp = new Bitmap(size, size);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode     = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            using var font = new Font("Segoe UI Emoji", size * 0.68f, FontStyle.Regular, GraphicsUnit.Pixel);
            var sf = new StringFormat
            {
                Alignment     = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
            };
            g.DrawString(emoji, font, Brushes.Black,
                new RectangleF(0, yOffset, size, size), sf);

            return bmp;
        }
    }   // <- QuickAIMenuFactory ends here
}       // <- namespace QuickAI ends here