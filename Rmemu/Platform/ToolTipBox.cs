using Rmemu.Ui;
using System.Drawing;
using System.Windows.Forms;

namespace Rmemu.Platform
{
    /// <summary>全局共享的主题提示框（自绘 WinUI 风格）：不再每个控件 new 一个 ToolTip。</summary>
    public static class ToolTipBox
    {
        private static readonly object gate = new object();
        private static ToolTip shared;

        private static ToolTip Shared
        {
            get
            {
                ToolTip tip = shared;
                if(tip != null) return tip;
                lock(gate)
                {
                    if(shared != null) return shared;
                    var created = new ToolTip
                    {
                        InitialDelay = 400,
                        ReshowDelay = 100,
                        AutoPopDelay = 10000,
                        OwnerDraw = true,
                        BackColor = FluentTheme.Surface,
                        ForeColor = FluentTheme.Foreground
                    };
                    created.Draw += OnDraw;
                    created.Popup += OnPopup;
                    shared = created;
                    return shared;
                }
            }
        }

        private static void OnPopup(object sender, PopupEventArgs e)
        {
            // 给自绘文本留出内边距。
            Size current = e.ToolTipSize;
            if(current.Width > 0 && current.Height > 0)
            {
                int extraWidth = 16.DpiZoom();
                int extraHeight = 10.DpiZoom();
                Size target = new Size(System.Math.Min(460.DpiZoom(), current.Width + extraWidth), current.Height + extraHeight);
                if(target != current) e.ToolTipSize = target;
            }
        }

        private static void OnDraw(object sender, DrawToolTipEventArgs e)
        {
            Graphics g = e.Graphics;
            bool hc = SystemInformation.HighContrast;
            Color background = hc ? SystemColors.Info : FluentTheme.Surface;
            Color foreground = hc ? SystemColors.InfoText : FluentTheme.Foreground;
            using(Brush brush = new SolidBrush(background)) g.FillRectangle(brush, e.Bounds);
            using(Pen pen = new Pen(hc ? SystemColors.InfoText : FluentTheme.Border))
                g.DrawRectangle(pen, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
            Rectangle textRect = new Rectangle(8.DpiZoom(), 4.DpiZoom(), System.Math.Max(1, e.Bounds.Width - 16.DpiZoom()), System.Math.Max(1, e.Bounds.Height - 8.DpiZoom()));
            TextRenderer.DrawText(g, e.ToolTipText, e.Font ?? FluentTheme.BodyFont, textRect, foreground,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        public static void SetToolTip(Control ctr, string tip)
        {
            if(tip.IsNullOrWhiteSpace()) return;
            Shared.SetToolTip(ctr, tip);
        }

        /// <summary>清掉某个控件上已设的提示文本。</summary>
        public static void ClearToolTip(Control ctr)
        {
            if(ctr != null) Shared.SetToolTip(ctr, string.Empty);
        }

        public static void SetToolTip(ToolStripItem item, string tip)
        {
            //必须先设置item的Owner
            item.Owner.ShowItemToolTips = true;
            item.ToolTipText = tip;
        }
    }
}
