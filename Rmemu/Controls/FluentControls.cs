using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Rmemu.Controls
{
    /// <summary>WinUI 风格复选框：自绘 18px 圆角方框 + 强调色勾选，替代 Win32 原生勾选框外观。</summary>
    public class FluentCheckBox : CheckBox
    {
        private bool hovered;

        public FluentCheckBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoSize = true;
            UseVisualStyleBackColor = false;
            Font = FluentTheme.BodyFont;
            ForeColor = FluentTheme.Foreground;
            BackColor = FluentTheme.Background;
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnCheckedChanged(EventArgs e) { AdjustSize(); Invalidate(); base.OnCheckedChanged(e); }
        protected override void OnTextChanged(EventArgs e) { AdjustSize(); Invalidate(); base.OnTextChanged(e); }
        protected override void OnFontChanged(EventArgs e) { AdjustSize(); Invalidate(); base.OnFontChanged(e); }

        private int BoxSize => 18.DpiZoom();

        private Size PreferredBoxSize()
        {
            int box = BoxSize;
            Size textSize = string.IsNullOrEmpty(Text)
                ? Size.Empty
                : TextRenderer.MeasureText(Text, Font, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            int width = box + 2 + (textSize.Width > 0 ? 8.DpiZoom() + textSize.Width : 0) + 2;
            int height = Math.Max(box, textSize.Height) + 2;
            return new Size(width, height);
        }

        /// <summary>自绘控件没有原生首选尺寸：显式给 WinForms 的 AutoSize 逻辑一个正确结果（否则文字会被裁切）。</summary>
        public override Size GetPreferredSize(Size proposedSize) => PreferredBoxSize();

        private void AdjustSize()
        {
            if(!AutoSize) return;
            Size size = PreferredBoxSize();
            if(Width != size.Width || Height != size.Height) Size = size;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            int box = BoxSize;
            int top = (Height - box) / 2;
            Rectangle boxRect = new Rectangle(1, Math.Max(0, top), box, box);
            bool hc = SystemInformation.HighContrast;
            bool enabled = Enabled;
            bool check = CheckState != CheckState.Unchecked;
            Color fill = check && enabled ? FluentTheme.Accent : Color.Empty;
            Color border = !enabled ? FluentTheme.Border : check ? FluentTheme.Accent : hovered ? FluentTheme.Foreground : FluentTheme.Muted;
            using(GraphicsPath path = FluentCard.Rounded(boxRect, 4.DpiZoom()))
            {
                if(check && enabled)
                    using(Brush brush = new SolidBrush(fill)) g.FillPath(brush, path);
                using(Pen pen = new Pen(border, check && enabled ? 1F : 1.2F)) g.DrawPath(pen, path);
            }
            if(check)
            {
                Color glyph = !enabled ? FluentTheme.Muted : hc ? SystemColors.WindowText : FluentTheme.AccentForeground;
                FluentIcons.Draw(g, CheckState == CheckState.Indeterminate ? "\uE738" : "\uE73E", boxRect, glyph, FluentIcons.SmallFont);
            }
            if(!string.IsNullOrEmpty(Text))
            {
                Rectangle textRect = new Rectangle(box + 1 + 8.DpiZoom(), 0, Math.Max(1, Width - box - 10.DpiZoom()), Height);
                Color textColor = !enabled ? FluentTheme.Muted : ForeColor;
                TextRenderer.DrawText(g, Text, Font, textRect, textColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
            if(Focused && ShowFocusCues)
                FluentPaint.DrawFocusRing(g, new Rectangle(0, Math.Max(0, top - 2), box + 4, box + 4), 5.DpiZoom());
        }
    }

    /// <summary>WinUI 风格单选框（自绘圆形），与 <see cref="FluentCheckBox"/> 配套。</summary>
    public class FluentRadioButton : RadioButton
    {
        private bool hovered;

        public FluentRadioButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoSize = true;
            UseVisualStyleBackColor = false;
            Font = FluentTheme.BodyFont;
            ForeColor = FluentTheme.Foreground;
            BackColor = FluentTheme.Background;
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
        protected override void OnTextChanged(EventArgs e) { AdjustSize(); Invalidate(); base.OnTextChanged(e); }
        protected override void OnFontChanged(EventArgs e) { AdjustSize(); Invalidate(); base.OnFontChanged(e); }

        private int CircleSize => 18.DpiZoom();

        private Size PreferredCircleSize()
        {
            int circle = CircleSize;
            Size textSize = string.IsNullOrEmpty(Text)
                ? Size.Empty
                : TextRenderer.MeasureText(Text, Font, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            int width = circle + 2 + (textSize.Width > 0 ? 8.DpiZoom() + textSize.Width : 0) + 2;
            int height = Math.Max(circle, textSize.Height) + 2;
            return new Size(width, height);
        }

        public override Size GetPreferredSize(Size proposedSize) => PreferredCircleSize();

        private void AdjustSize()
        {
            if(!AutoSize) return;
            Size size = PreferredCircleSize();
            if(Width != size.Width || Height != size.Height) Size = size;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            int size = CircleSize;
            int top = (Height - size) / 2;
            Rectangle circle = new Rectangle(1, Math.Max(0, top), size, size);
            bool enabled = Enabled;
            Color border = !enabled ? FluentTheme.Border : Checked ? FluentTheme.Accent : hovered ? FluentTheme.Foreground : FluentTheme.Muted;
            using(Pen pen = new Pen(border, Checked ? 1.6F : 1.2F)) g.DrawEllipse(pen, circle);
            if(Checked)
            {
                int dot = Math.Max(2, (int)(size * 0.42));
                using(Brush brush = new SolidBrush(enabled ? FluentTheme.Accent : FluentTheme.Muted))
                    g.FillEllipse(brush, circle.Left + (size - dot) / 2, circle.Top + (size - dot) / 2, dot, dot);
            }
            if(!string.IsNullOrEmpty(Text))
            {
                Rectangle textRect = new Rectangle(size + 1 + 8.DpiZoom(), 0, Math.Max(1, Width - size - 10.DpiZoom()), Height);
                TextRenderer.DrawText(g, Text, Font, textRect, enabled ? ForeColor : FluentTheme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
            if(Focused && ShowFocusCues)
                FluentPaint.DrawFocusRing(g, new Rectangle(0, Math.Max(0, top - 2), size + 4, size + 4), 5.DpiZoom());
        }
    }

    /// <summary>WinUI 风格输入框（无经典 3D 边框，卡片底色，主题字体）。</summary>
    public class FluentTextBox : TextBox
    {
        public FluentTextBox()
        {
            BorderStyle = BorderStyle.None;
            BackColor = FluentTheme.Surface;
            ForeColor = FluentTheme.Foreground;
            Font = FluentTheme.BodyFont;
        }
    }

    /// <summary>WinUI 风格数字框（替代 Win32 NumericUpDown）：4px 圆角输入框 + 上下步进；点击文本可直接输入。
    /// 保持与 NumericUpDown 相近的 Value/Minimum/Maximum/ValueChanged 语义。
    /// </summary>
    public class FluentNumberBox : Control
    {
        private decimal value;
        private decimal minimum;
        private decimal maximum = 100;
        private decimal increment = 1;
        private bool hovered;
        private bool hasValue;
        private TextBox editor;
        private bool editing;

        public FluentNumberBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            Font = FluentTheme.BodyFont;
            ForeColor = FluentTheme.Foreground;
            BackColor = FluentTheme.Background;
            Height = 32.DpiZoom();
            Width = 96.DpiZoom();
            TabStop = true;
            AccessibleRole = AccessibleRole.SpinButton;
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public decimal Value
        {
            get => value;
            set
            {
                decimal clamped = Math.Min(maximum, Math.Max(minimum, value));
                if(hasValue && clamped == this.value) { if(editor != null && !editing) editor.Text = Format(clamped); return; }
                this.value = clamped;
                hasValue = true;
                if(editor != null && !editing) editor.Text = Format(clamped);
                Invalidate();
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public decimal Minimum
        {
            get => minimum;
            set
            {
                minimum = value;
                if(maximum < minimum) maximum = minimum;
                if(hasValue && this.value < minimum) Value = minimum;
                Invalidate();
            }
        }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public decimal Maximum
        {
            get => maximum;
            set
            {
                maximum = Math.Max(minimum, value);
                if(hasValue && this.value > maximum) Value = maximum;
                Invalidate();
            }
        }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public decimal Increment
        {
            get => increment;
            set => increment = value <= 0 ? 1 : value;
        }
        private HorizontalAlignment textAlign = HorizontalAlignment.Center;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public HorizontalAlignment TextAlign
        {
            get => textAlign;
            set { textAlign = value; Invalidate(); }
        }
        public event EventHandler ValueChanged;

        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); if(editor != null) editor.Font = Font; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); if(editor != null) editor.Enabled = Enabled; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e)
        {
            CommitEditor();
            Invalidate();
            base.OnLostFocus(e);
        }
        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }

        private string Format(decimal number) => number.ToString("0.####", System.Globalization.CultureInfo.CurrentCulture);

        private int ButtonWidth => 26.DpiZoom();

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if(!Enabled || e.Button != MouseButtons.Left) return;
            Focus();
            if(e.X >= Width - ButtonWidth)
            {
                Step(e.Y < Height / 2 ? increment : -increment);
            }
            else
            {
                BeginEdit();
            }
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if(Enabled && Focused) Step(e.Delta > 0 ? increment : -increment);
            base.OnMouseWheel(e);
        }
        protected override bool IsInputKey(Keys keyData)
            => (keyData & Keys.KeyCode) == Keys.Up || (keyData & Keys.KeyCode) == Keys.Down || base.IsInputKey(keyData);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(Enabled)
            {
                if(e.KeyCode == Keys.Up) { Step(increment); e.Handled = true; return; }
                if(e.KeyCode == Keys.Down) { Step(-increment); e.Handled = true; return; }
            }
            base.OnKeyDown(e);
        }

        private void Step(decimal delta)
        {
            Value = value + delta;
        }

        private void BeginEdit()
        {
            if(editing || !Enabled) return;
            editing = true;
            if(editor == null)
            {
                editor = new TextBox
                {
                    BorderStyle = BorderStyle.None,
                    TextAlign = textAlign,
                    Font = Font,
                    ForeColor = FluentTheme.Foreground,
                    BackColor = FluentTheme.Surface,
                    Visible = false
                };
                editor.KeyDown += (sender, e) =>
                {
                    if(e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitEditor(); Focus(); }
                    else if(e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; editing = false; editor.Visible = false; editor.Text = Format(value); Focus(); }
                };
                editor.LostFocus += (sender, e) => CommitEditor();
                Controls.Add(editor);
            }
            editor.Text = Format(value);
            editor.Enabled = Enabled;
            editor.SetBounds(8.DpiZoom(), Math.Max(2, (Height - editor.PreferredHeight) / 2),
                Math.Max(20, Width - ButtonWidth - 10.DpiZoom()), editor.PreferredHeight);
            editor.Visible = true;
            editor.BringToFront();
            editor.Focus();
            editor.SelectAll();
        }

        private void CommitEditor()
        {
            if(!editing || editor == null) return;
            editing = false;
            editor.Visible = false;
            if(decimal.TryParse(editor.Text.Trim(), System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.CurrentCulture, out decimal parsed))
                Value = parsed;
            else editor.Text = Format(value);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? FluentTheme.Background);
            Rectangle bounds = new Rectangle(1, 1, Math.Max(2, Width - 3), Math.Max(2, Height - 3));
            FluentPaint.DrawTextControl(g, bounds, hovered, Focused && !editing, Enabled);
            if(editing) return;
            string text = hasValue ? Format(value) : "0";
            TextFormatFlags align = textAlign == HorizontalAlignment.Right ? TextFormatFlags.Right
                : textAlign == HorizontalAlignment.Left ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter;
            Color color = !Enabled ? FluentTheme.Muted : ForeColor;
            TextRenderer.DrawText(g, text, Font, new Rectangle(8.DpiZoom(), 0, Math.Max(10, Width - ButtonWidth - 10.DpiZoom()), Height), color,
                align | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            // 右侧上下步进箭头（WinUI NumberBox 风格）
            Color arrow = Enabled ? FluentTheme.Muted : FluentTheme.Border;
            int bw = ButtonWidth;
            int half = Height / 2;
            FluentIcons.Draw(g, "\uE70E", new Rectangle(Width - bw, 1, bw, half), arrow, FluentIcons.SmallFont);
            FluentIcons.Draw(g, "\uE70D", new Rectangle(Width - bw, half, bw, half), arrow, FluentIcons.SmallFont);
        }
    }

    /// <summary>WinUI 风格弹出菜单（替代裸 ContextMenuStrip）：圆角弹窗 + 细边框 + 克制的悬停底色。</summary>
    public class FluentMenu : ContextMenuStrip
    {
        public FluentMenu()
        {
            Renderer = FluentTheme.MenuRenderer;
            ShowImageMargin = false;
            ShowCheckMargin = true;
            DropShadowEnabled = true;
            Font = FluentTheme.BodyFont;
            BackColor = FluentTheme.Surface;
            ForeColor = FluentTheme.Foreground;
            Padding = new Padding(4, 4, 4, 4).DpiZoom();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            WindowFrame.ApplyPopup(Handle);
            ApplyRoundedRegion();
        }
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            ApplyRoundedRegion();
        }
        private void ApplyRoundedRegion()
        {
            if(Width <= 0 || Height <= 0 || IsDisposed) return;
            try
            {
                int radius = 8.DpiZoom();
                using(GraphicsPath path = FluentCard.Rounded(new Rectangle(0, 0, Width, Height), radius))
                    Region = SystemInformation.HighContrast ? null : new Region(path);
            }
            catch(ArgumentException) { }
        }
    }

    /// <summary>
    /// 现代无边框对话框基类：DWM 圆角 + 主题细边框 + 自绘标题栏（标题/关闭按钮/可拖动），Esc 关闭。
    /// 子类沿用既有的 Dock/布局代码，基类只负责窗框与标题条。
    /// </summary>
    public class FluentDialog : Form
    {
        private readonly Panel captionBar;
        private readonly Label captionTitle;
        private readonly FluentButton captionClose;
        private bool closeBox = true;

        public FluentDialog()
        {
            Font = FluentTheme.BodyFont;
            ForeColor = FluentTheme.Foreground;
            BackColor = FluentTheme.Background;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowIcon = false;
            ShowInTaskbar = false;
            MaximizeBox = false;
            MinimizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            Padding = new Padding(1);

            captionBar = new Panel { Dock = DockStyle.Top, Height = CaptionHeight, BackColor = FluentTheme.Background, Name = "Caption" };
            captionTitle = new Label
            {
                Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(16.DpiZoom(), 0, 0, 0), Font = FluentTheme.BodyFont,
                BackColor = FluentTheme.Background, ForeColor = FluentTheme.Foreground, Name = "CaptionTitle"
            };
            captionClose = new FluentButton
            {
                Dock = DockStyle.Right, Width = 46.DpiZoom(), Height = CaptionHeight, Text = "",
                Glyph = "\uE8BB", Quiet = true, GlyphFont = FluentIcons.SmallFont, AutoFit = false,
                TabStop = false, DangerHover = true, AccessibleName = AppString.W("CloseWindow")
            };
            captionClose.Click += (sender, e) => { if(closeBox) Close(); };
            captionBar.Controls.Add(captionTitle);
            captionBar.Controls.Add(captionClose);
            Controls.Add(captionBar);
            MouseEventHandler drag = (sender, e) =>
            {
                if(e.Button != MouseButtons.Left || e.Clicks != 1) return;
                ReleaseCapture();
                SendMessage(Handle, 0x00A1, new IntPtr(2), IntPtr.Zero);
            };
            captionBar.MouseDown += drag;
            captionTitle.MouseDown += drag;
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        protected int CaptionHeight => 40.DpiZoom();

        /// <summary>标题条（供需要放额外按钮的子类使用）。</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        protected Panel CaptionPanel => captionBar;

        /// <summary>是否显示关闭按钮。</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        protected bool CloseBox
        {
            get => closeBox;
            set { closeBox = value; captionClose.Visible = value; }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            if(captionTitle != null) captionTitle.Text = Text;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            FluentTheme.Apply(this);
        }

        protected override void OnLoad(EventArgs e)
        {
            // 让标题条在停靠顺序里最后处理（占据顶部），其余 Dock=Fill 的内容占剩余区域。
            if(Controls.Contains(captionBar)) captionBar.SendToBack();
            base.OnLoad(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            WindowFrame.Apply(Handle);
        }

        /// <summary>是否允许拖动边缘调整大小（需重写 WM_NCHITTEST 才能生效，参考 ResizeLimitedForm）。</summary>
        protected virtual bool Resizable => false;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                if(Resizable) parameters.Style |= 0x00040000; // WS_THICKFRAME
                return parameters;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            // 边框统一由主题色描边（Windows 11 上 DWM 边框颜色也设成同一色，视觉上是一条细线）。
            using(Pen pen = new Pen(FluentTheme.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(e.KeyCode == Keys.Escape && CancelButton == null)
            {
                Close();
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wparam, IntPtr lparam);
    }
}
