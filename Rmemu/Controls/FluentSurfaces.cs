using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Rmemu.Ui;
using Rmemu.Platform;

namespace Rmemu.Controls
{
    internal static class FluentIcons
    {
        //Segoe Fluent Icons 只在 Windows 11 随系统提供；Windows 10 用同码位的 Segoe MDL2 Assets。
        internal static readonly Font Font = new Font(ResolveFamily(), 12F);
        /// <summary>标题栏/下拉箭头等小图标用。</summary>
        internal static readonly Font SmallFont = new Font(Font.FontFamily, 10F);

        private static string ResolveFamily()
        {
            foreach(string candidate in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            {
                try { using(Font probe = new Font(candidate, 12F)) if(probe.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase)) return candidate; }
                catch(ArgumentException) { }
            }
            return "Segoe UI";
        }

        internal static void Draw(Graphics graphics, string glyph, Rectangle bounds, Color color, Font font = null)
        {
            if(!string.IsNullOrEmpty(glyph)) TextRenderer.DrawText(graphics, glyph, font ?? Font, bounds, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>WinUI 3 通用绘制：两色焦点环与文本输入框（填充 + 描边 + 底部强调线）。</summary>
    internal static class FluentPaint
    {
        internal static void DrawFocusRing(Graphics graphics, Rectangle bounds, int radius)
        {
            using(GraphicsPath outer = FluentCard.Rounded(bounds, radius))
            using(var pen = new Pen(FluentTheme.Foreground, 2F)) graphics.DrawPath(pen, outer);
            Rectangle inner = Rectangle.Inflate(bounds, -2, -2);
            if(inner.Width <= 2 || inner.Height <= 2) return;
            using(GraphicsPath path = FluentCard.Rounded(inner, Math.Max(1, radius - 1)))
            using(var pen = new Pen(FluentTheme.Background, 1F)) graphics.DrawPath(pen, path);
        }

        internal static void DrawTextControl(Graphics g, Rectangle bounds, bool hovered, bool focused, bool enabled)
            => DrawTextControl(g, bounds, hovered ? 1 : 0, focused, enabled);

        internal static void DrawTextControl(Graphics g, Rectangle bounds, double hover, bool focused, bool enabled)
        {
            int radius = 4.DpiZoom();
            // WinUI TextBox / ComboBox 的悬停：ControlFill 过渡到 ControlFillHover（由调用方给缓动后的 hover 0..1）。
            Color fill = !enabled ? FluentTheme.ControlFill
                : FluentEase.Mix(FluentTheme.ControlFill, FluentTheme.ControlFillHover, hover);
            using(GraphicsPath path = FluentCard.Rounded(bounds, radius))
            {
                using(var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                using(var pen = new Pen(FluentTheme.Border)) g.DrawPath(pen, path);
            }
            // WinUI 文本框/下拉框的底部描边比其余边略深，聚焦时换成 2px 强调色。
            bool accent = focused && enabled;
            using(var pen = new Pen(accent ? FluentTheme.Accent : FluentTheme.BorderStrong, accent ? 2F : 1F))
                g.DrawLine(pen, bounds.Left + radius, bounds.Bottom, bounds.Right - radius, bounds.Bottom);
        }
    }

    internal sealed class FluentButton : Button, FluentMotion.IAnimated
    {
        private bool hovered;
        private bool pressed;
        private bool hoverTarget, pressTarget;
        private FluentTween hoverTween, pressTween, selectTween;
        private bool selected;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool Primary { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool Quiet { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Selected
        {
            get => selected;
            set
            {
                if(selected == value) return;
                selected = value;
                // 导航选中：指示条与选中底色按 Fluent 2 Standard 曲线过渡（约 167ms），不再瞬切。
                if(IsNavigation && IsHandleCreated && !IsDisposed && FluentMotion.AnimationsEnabled)
                {
                    selectTween.Start(value ? 1 : 0, FluentCurve.Standard, FluentMotion.Fast, FluentMotion.Now);
                    FluentMotion.Play(this);
                }
                else selectTween.Snap(value ? 1 : 0);
                Invalidate();
            }
        }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Glyph { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool IsNavigation { get; set; }
        /// <summary>窗口关闭按钮：悬停变成系统红底白字（WinUI 标题栏标准行为）。</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool DangerHover { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public Font GlyphFont { get; set; }

        public FluentButton()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        /// <summary>Width needed to show the glyph and the whole label, never below <paramref name="minimum"/>.</summary>
        internal int FitWidth(int minimum)
        {
            if(string.IsNullOrEmpty(Text)) return minimum;
            int icon = string.IsNullOrEmpty(Glyph) ? 0 : 26.DpiZoom();
            // Same flags as OnPaint (which keeps DrawText's default padding), plus room for the ellipsis rounding.
            int text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine).Width;
            return Math.Max(minimum, 12.DpiZoom() * 2 + icon + text + 10.DpiZoom());
        }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); if(AutoFit && !IsNavigation) Width = FitWidth(Width); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); if(AutoFit && !IsNavigation) Width = FitWidth(Width); }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public bool AutoFit { get; set; } = true;
        protected override void OnMouseEnter(EventArgs e) { hovered = true; StartAnimation(true, pressTarget); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e)
        {
            hovered = pressed = false;
            StartAnimation(false, false);
            base.OnMouseLeave(e);
        }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = e.Button == MouseButtons.Left; StartAnimation(hoverTarget, pressed); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; StartAnimation(hoverTarget, false); base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e)
        {
            hoverTarget = pressTarget = false;
            hoverTween.Snap(0); pressTween.Snap(0);
            Invalidate();
            base.OnEnabledChanged(e);
        }

        private void StartAnimation(bool hover, bool press)
        {
            // 高对比度/未启用时不做过渡，直接切状态（WinUI 在 HC 下也不做动效）。
            if(SystemInformation.HighContrast || !Enabled || !IsHandleCreated)
            {
                hoverTarget = hover;
                pressTarget = press;
                hoverTween.Snap(hover ? 1 : 0);
                pressTween.Snap(press ? 1 : 0);
                Invalidate();
                return;
            }
            double now = FluentMotion.Now;
            if(hover != hoverTarget)
            {
                hoverTarget = hover;
                hoverTween.Start(hover ? 1 : 0, FluentCurve.Standard, FluentMotion.Fast, now);
            }
            if(press != pressTarget)
            {
                pressTarget = press;
                // 按下反馈要快（83ms），松开略缓（167ms），手感干脆又不突兀。
                pressTween.Start(press ? 1 : 0, FluentCurve.Standard, press ? FluentMotion.Faster : FluentMotion.Fast, now);
            }
            if(hoverTween.Running || pressTween.Running || selectTween.Running) FluentMotion.Play(this);
            Invalidate();
        }

        /// <summary>供窗体在非客户区命中（如最大化按钮 HTMAXBUTTON 贴靠布局）时手动驱动悬停态。</summary>
        internal void SetExternalHover(bool hover, bool press)
        {
            hovered = hover;
            pressed = press;
            StartAnimation(hover, press);
        }

        bool FluentMotion.IAnimated.Advance(double now)
        {
            if(IsDisposed) return false;
            bool hoverRunning = hoverTween.Advance(now);
            bool pressRunning = pressTween.Advance(now);
            bool selectRunning = selectTween.Advance(now);
            Invalidate();
            return hoverRunning || pressRunning || selectRunning;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color parent = Parent?.BackColor ?? FluentTheme.Background;
            g.Clear(parent);
            Rectangle bounds = new Rectangle(1, 1, Math.Max(1, Width - 3), Math.Max(1, Height - 3));
            int radius = 4.DpiZoom();
            bool hc = SystemInformation.HighContrast;
            double h = hc ? (hovered ? 1 : 0) : hoverTween.Value;
            double p = hc ? (pressed ? 1 : 0) : pressTween.Value;
            double sel = hc ? (selected ? 1 : 0) : selectTween.Value;
            if(!Enabled) { h = 0; p = 0; }
            Color fill, stroke = Color.Empty, textColor;
            if(DangerHover)
            {
                fill = FluentEase.Mix(parent, Enabled ? FluentTheme.Danger : parent, h);
                textColor = FluentEase.Mix(FluentTheme.Foreground, Color.White, h);
                if(hc && hovered) textColor = SystemColors.HighlightText;
            }
            else if(Primary)
            {
                fill = Enabled
                    ? FluentEase.Mix(FluentEase.Mix(FluentTheme.Accent, FluentTheme.AccentHover, h), FluentTheme.AccentPressed, p)
                    : FluentTheme.ControlFill;
                textColor = !Enabled ? FluentTheme.Muted : hc ? SystemColors.HighlightText : FluentTheme.AccentForeground;
            }
            else if(IsNavigation)
            {
                Color baseFill = FluentEase.Mix(FluentEase.Mix(parent, FluentTheme.Subtle, h), FluentTheme.SubtlePressed, p);
                fill = FluentEase.Mix(baseFill, FluentTheme.NavSelected, sel);
                textColor = !Enabled ? FluentTheme.Muted : hc && (selected || hovered) ? SystemColors.HighlightText : FluentTheme.Foreground;
            }
            else if(Quiet)
            {
                Color baseFill = Selected ? FluentTheme.Subtle : parent;
                fill = Enabled ? FluentEase.Mix(FluentEase.Mix(baseFill, FluentTheme.Subtle, h), FluentTheme.SubtlePressed, p) : parent;
                textColor = !Enabled ? FluentTheme.Muted : hc && hovered ? SystemColors.HighlightText : FluentTheme.Foreground;
            }
            else
            {
                fill = Enabled
                    ? FluentEase.Mix(FluentEase.Mix(FluentTheme.ControlFill, FluentTheme.ControlFillHover, h), FluentTheme.ControlFillPressed, p)
                    : parent;
                stroke = FluentTheme.Border;
                textColor = !Enabled ? FluentTheme.Muted : hc && hovered ? SystemColors.HighlightText : FluentTheme.Foreground;
            }
            using(GraphicsPath path = FluentCard.Rounded(bounds, radius))
            {
                using(var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                if(!stroke.IsEmpty) using(var pen = new Pen(stroke)) g.DrawPath(pen, path);
            }
            // 导航选中：WinUI NavigationView 的左侧强调色指示条（淡入并略微长高，不再瞬闪）。
            if(IsNavigation && sel > 0.01)
            {
                int pillHeight = Math.Max(2, (int)Math.Round(16.DpiZoom() * sel));
                Rectangle pill = new Rectangle(1, (Height - pillHeight) / 2, 3.DpiZoom(), pillHeight);
                using(GraphicsPath pillPath = FluentCard.Rounded(pill, 2.DpiZoom()))
                using(var brush = new SolidBrush(hc ? SystemColors.Highlight : FluentEase.WithAlpha(FluentTheme.Accent, sel))) g.FillPath(brush, pillPath);
            }
            int inset = 12.DpiZoom();
            bool hasText = !string.IsNullOrEmpty(Text);
            int iconWidth = string.IsNullOrEmpty(Glyph) ? 0 : 26.DpiZoom();
            if(iconWidth > 0)
                FluentIcons.Draw(g, Glyph, hasText ? new Rectangle(inset, 0, iconWidth, Height) : ClientRectangle, textColor, GlyphFont);
            Rectangle text = new Rectangle(inset + iconWidth, 0, Math.Max(1, Width - inset * 2 - iconWidth), Height);
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            flags |= IsNavigation || TextAlign == ContentAlignment.MiddleLeft ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter;
            if(hasText) TextRenderer.DrawText(g, Text, Font, text, textColor, flags);
            if(FluentFocus.ShowRing(this)) FluentPaint.DrawFocusRing(g, bounds, radius);
        }
    }

    internal sealed class FluentSelect : Control, FluentMotion.IAnimated
    {
        private int selectedIndex = -1;
        private bool hovered;
        private bool expanded;
        private FluentTween hoverTween;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public List<object> Items { get; } = new List<object>();
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public int SelectedIndex
        {
            get => selectedIndex;
            set
            {
                if(value < -1 || value >= Items.Count) throw new ArgumentOutOfRangeException(nameof(value));
                if(selectedIndex == value) return;
                selectedIndex = value;
                Invalidate();
                if(IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public event EventHandler SelectedIndexChanged;

        public FluentSelect()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.ComboBox;
            Height = 32.DpiZoom();
        }
        protected override void OnMouseEnter(EventArgs e) { hovered = true; StartHover(true); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; StartHover(false); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { hoverTween.Snap(0); Invalidate(); base.OnEnabledChanged(e); }
        private void StartHover(bool value)
        {
            if(SystemInformation.HighContrast || !Enabled || !IsHandleCreated) { hoverTween.Snap(value ? 1 : 0); Invalidate(); return; }
            hoverTween.Start(value ? 1 : 0, FluentCurve.Standard, FluentMotion.Fast, FluentMotion.Now);
            if(hoverTween.Running) FluentMotion.Play(this);
            Invalidate();
        }
        bool FluentMotion.IAnimated.Advance(double now)
        {
            if(IsDisposed) return false;
            bool running = hoverTween.Advance(now);
            Invalidate();
            return running;
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); OpenMenu(); }
        private void OpenMenu()
        {
            if(!Enabled || Items.Count == 0) return;
            expanded = true;
            if(IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
            var menu = new FluentMenu { MinimumSize = new Size(Width, 0), MaximumSize = new Size(Math.Max(Width, 300.DpiZoom()), 500.DpiZoom()) };
            for(int i = 0; i < Items.Count; i++)
            {
                int index = i;
                var entry = new ToolStripMenuItem(Items[i].ToString()) { Checked = i == SelectedIndex };
                entry.Click += (s, e) => SelectedIndex = index;
                menu.Items.Add(entry);
            }
            menu.Closed += (s, e) =>
            {
                expanded = false;
                if(!IsDisposed && IsHandleCreated) { AccessibilityNotifyClients(AccessibleEvents.StateChange, -1); BeginInvoke(new Action(menu.Dispose)); }
                else menu.Dispose();
            };
            FluentTheme.Apply(menu);
            menu.Show(this, new Point(0, Height + 3));
        }
        protected override bool IsInputKey(Keys keyData)
            => (keyData & Keys.KeyCode) == Keys.Up || (keyData & Keys.KeyCode) == Keys.Down || base.IsInputKey(keyData);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || e.Alt && e.KeyCode == Keys.Down) OpenMenu();
            else if(e.KeyCode == Keys.Down && Items.Count > 0) SelectedIndex = Math.Min(Items.Count - 1, SelectedIndex + 1);
            else if(e.KeyCode == Keys.Up && Items.Count > 0) SelectedIndex = Math.Max(0, SelectedIndex - 1);
            else { base.OnKeyDown(e); return; }
            e.Handled = e.SuppressKeyPress = true;
        }
        protected override AccessibleObject CreateAccessibilityInstance() => new SelectAccessibleObject(this);
        private sealed class SelectAccessibleObject : ControlAccessibleObject
        {
            private readonly FluentSelect owner;
            public SelectAccessibleObject(FluentSelect owner) : base(owner) { this.owner = owner; }
            public override string Value
            {
                get => owner.SelectedIndex < 0 ? "" : owner.Items[owner.SelectedIndex].ToString();
                set
                {
                    int index = owner.Items.FindIndex(item => string.Equals(item.ToString(), value, StringComparison.CurrentCultureIgnoreCase));
                    if(index < 0) throw new ArgumentException(AppString.W("OptionMissing"), nameof(value));
                    owner.SelectedIndex = index;
                }
            }
            public override AccessibleStates State => base.State | (owner.expanded ? AccessibleStates.Expanded : AccessibleStates.Collapsed);
            public override string DefaultAction => AppString.W("Expand");
            public override void DoDefaultAction() { if(owner.Enabled) owner.OpenMenu(); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.Clear(Parent?.BackColor ?? FluentTheme.Background);
            Rectangle bounds = new Rectangle(1, 1, Math.Max(2, Width - 3), Math.Max(2, Height - 3));
            double hover = SystemInformation.HighContrast ? (hovered ? 1 : 0) : hoverTween.Value;
            FluentPaint.DrawTextControl(e.Graphics, bounds, hover, Focused, Enabled);
            string value = SelectedIndex >= 0 ? Items[SelectedIndex].ToString() : AppString.W("SelectLocation");
            Color color = !Enabled ? FluentTheme.Muted : SystemInformation.HighContrast && hovered ? SystemColors.HighlightText : FluentTheme.Foreground;
            TextRenderer.DrawText(e.Graphics, value, Font, new Rectangle(12.DpiZoom(), 0, Math.Max(1, Width - 44.DpiZoom()), Height), color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            FluentIcons.Draw(e.Graphics, "\uE70D", new Rectangle(Width - 30.DpiZoom(), 0, 24.DpiZoom(), Height), FluentTheme.Muted, FluentIcons.SmallFont);
        }
    }

    internal sealed class FluentSearchBox : UserControl, FluentMotion.IAnimated
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public TextBox Editor { get; }
        private bool hovered;
        private FluentTween hoverTween;
        public FluentSearchBox()
        {
            DoubleBuffered = true;
            Height = 32.DpiZoom();
            Editor = new FluentTextBox { BorderStyle = BorderStyle.None, PlaceholderText = AppString.W("SearchPlaceholder"), AccessibleName = AppString.W("SearchList") };
            Controls.Add(Editor);
            Editor.GotFocus += (s, e) => Invalidate();
            Editor.LostFocus += (s, e) => Invalidate();
            Editor.FontChanged += (s, e) => PerformLayout();
            Editor.MouseEnter += (s, e) => SetHover(true);
            Editor.MouseLeave += (s, e) => SetHover(ClientRectangle.Contains(PointToClient(Cursor.Position)));
            MouseEnter += (s, e) => SetHover(true);
            MouseLeave += (s, e) => SetHover(false);
            Click += (s, e) => Editor.Focus();
        }
        private void SetHover(bool value)
        {
            if(hovered == value) return;
            hovered = value;
            if(SystemInformation.HighContrast || !IsHandleCreated) { hoverTween.Snap(value ? 1 : 0); Invalidate(); return; }
            hoverTween.Start(value ? 1 : 0, FluentCurve.Standard, FluentMotion.Fast, FluentMotion.Now);
            if(hoverTween.Running) FluentMotion.Play(this);
            Invalidate();
        }
        bool FluentMotion.IAnimated.Advance(double now)
        {
            if(IsDisposed) return false;
            bool running = hoverTween.Advance(now);
            Invalidate();
            return running;
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if(Editor == null) return;
            Editor.SetBounds(36.DpiZoom(), Math.Max(4, (Height - Editor.PreferredHeight) / 2), Math.Max(1, Width - 48.DpiZoom()), Editor.PreferredHeight);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.Clear(Parent?.BackColor ?? FluentTheme.Background);
            Rectangle bounds = new Rectangle(1, 1, Math.Max(2, Width - 3), Math.Max(2, Height - 3));
            double hover = SystemInformation.HighContrast ? (hovered ? 1 : 0) : hoverTween.Value;
            FluentPaint.DrawTextControl(e.Graphics, bounds, hover, Editor.Focused, true);
            FluentIcons.Draw(e.Graphics, "\uE721", new Rectangle(10.DpiZoom(), 0, 24.DpiZoom(), Height), FluentTheme.Muted, FluentIcons.SmallFont);
        }
    }

    internal class FluentCard : Panel
    {
        public FluentCard() { DoubleBuffered = true; }
        // Children inherit the card surface rather than the page background behind its rounded corners.
        public override Color BackColor { get => FluentTheme.Surface; set { /* 卡片背景恒为 Surface */ } }
        internal static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            int d = Math.Max(2, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
            var path = new GraphicsPath();
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.Clear(Parent?.BackColor ?? FluentTheme.Background);
            // WinUI 3 卡片：8px 圆角 + 1px 细描边 + 卡片层底色。
            using(GraphicsPath path = Rounded(new Rectangle(1, 1, Math.Max(2, Width - 3), Math.Max(2, Height - 3)), 8.DpiZoom()))
            {
                using(var brush = new SolidBrush(FluentTheme.Surface)) e.Graphics.FillPath(brush, path);
                using(var pen = new Pen(FluentTheme.Border)) e.Graphics.DrawPath(pen, path);
            }
            base.OnPaint(e);
        }
    }

    internal sealed class FluentTaskTile : Button, FluentMotion.IAnimated
    {
        private bool hovered;
        private bool pressed;
        private FluentTween hoverTween, pressTween;
        private readonly Font titleFont = new Font(FluentTheme.BodyFont.FontFamily, 10.5F, FontStyle.Bold);
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Description { get; set; }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] public string Glyph { get; set; }
        public FluentTaskTile()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
        }
        protected override void OnMouseEnter(EventArgs e) { hovered = true; StartHover(true); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = pressed = false; StartHover(false); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = e.Button == MouseButtons.Left; StartPress(pressed); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; StartPress(false); base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        private void StartHover(bool value)
        {
            if(SystemInformation.HighContrast || !Enabled || !IsHandleCreated) { hoverTween.Snap(value ? 1 : 0); Invalidate(); return; }
            hoverTween.Start(value ? 1 : 0, FluentCurve.Standard, FluentMotion.Fast, FluentMotion.Now);
            if(hoverTween.Running || pressTween.Running) FluentMotion.Play(this);
            Invalidate();
        }
        private void StartPress(bool value)
        {
            if(SystemInformation.HighContrast || !Enabled || !IsHandleCreated) { pressTween.Snap(value ? 1 : 0); Invalidate(); return; }
            pressTween.Start(value ? 1 : 0, FluentCurve.Standard, value ? FluentMotion.Faster : FluentMotion.Fast, FluentMotion.Now);
            if(hoverTween.Running || pressTween.Running) FluentMotion.Play(this);
            Invalidate();
        }
        bool FluentMotion.IAnimated.Advance(double now)
        {
            if(IsDisposed) return false;
            bool hoverRunning = hoverTween.Advance(now);
            bool pressRunning = pressTween.Advance(now);
            Invalidate();
            return hoverRunning || pressRunning;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? FluentTheme.Background);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle bounds = new Rectangle(1, 1, Width - 3, Height - 3);
            bool hc = SystemInformation.HighContrast;
            double h = hc ? (hovered ? 1 : 0) : hoverTween.Value;
            double p = hc ? (pressed ? 1 : 0) : pressTween.Value;
            using(GraphicsPath path = FluentCard.Rounded(bounds, 8.DpiZoom()))
            {
                Color fill = FluentEase.Mix(FluentTheme.Surface, FluentTheme.ControlFillHover, h);
                fill = FluentEase.Mix(fill, FluentTheme.ControlFillPressed, p);
                using(var brush = new SolidBrush(fill)) e.Graphics.FillPath(brush, path);
                using(var pen = new Pen(FluentEase.Mix(FluentTheme.Border, FluentTheme.BorderStrong, h))) e.Graphics.DrawPath(pen, path);
            }
            bool highlighted = hovered && hc;
            Color titleColor = highlighted ? SystemColors.HighlightText : FluentTheme.Foreground;
            Color detailColor = highlighted ? SystemColors.HighlightText : FluentTheme.Muted;
            FluentIcons.Draw(e.Graphics, Glyph, new Rectangle(16.DpiZoom(), 0, 28.DpiZoom(), Height), highlighted ? SystemColors.HighlightText : FluentTheme.Accent);
            int x = 56.DpiZoom(), width = Math.Max(1, Width - 84.DpiZoom());
            TextRenderer.DrawText(e.Graphics, Text, titleFont, new Rectangle(x, 13.DpiZoom(), width, 24.DpiZoom()), titleColor, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, Description, Font, new Rectangle(x, 38.DpiZoom(), width, 20.DpiZoom()), detailColor, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            FluentIcons.Draw(e.Graphics, "\uE76C", new Rectangle(Width - 30.DpiZoom(), 0, 20.DpiZoom(), Height), detailColor, FluentIcons.SmallFont);
            if(FluentFocus.ShowRing(this)) FluentPaint.DrawFocusRing(e.Graphics, bounds, 8.DpiZoom());
        }
        protected override void Dispose(bool disposing) { if(disposing) titleFont.Dispose(); base.Dispose(disposing); }
    }

    /// <summary>标题栏的应用图标：优先取可执行文件的真实图标，取不到时回退到强调色方块 + R。</summary>
    internal sealed class FluentBrandMark : Control
    {
        private readonly Bitmap icon;

        public FluentBrandMark()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            try
            {
                using(Icon applicationIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
                    if(applicationIcon != null) icon = applicationIcon.ToBitmap();
            }
            catch(Exception ex) when(ex is ArgumentException || ex is System.Security.SecurityException || ex is System.IO.IOException) { icon = null; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.Clear(Parent?.BackColor ?? FluentTheme.Background);
            Rectangle bounds = new Rectangle(0, (Height - Width) / 2, Width, Width);
            if(icon != null)
            {
                e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                e.Graphics.DrawImage(icon, bounds);
                return;
            }
            using(GraphicsPath path = FluentCard.Rounded(bounds, 4.DpiZoom()))
            using(var brush = new SolidBrush(FluentTheme.Accent)) e.Graphics.FillPath(brush, path);
            TextRenderer.DrawText(e.Graphics, "R", Font, bounds, FluentTheme.AccentForeground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing) icon?.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class MenuIllustration : Control
    {
        public MenuIllustration() { DoubleBuffered = true; }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(FluentTheme.Surface);
            int left = 24.DpiZoom(), top = 16.DpiZoom(), width = Math.Min(Width - 44.DpiZoom(), 174.DpiZoom());
            if(width <= 0) return;
            using(var pen = new Pen(FluentTheme.Border))
            using(var brush = new SolidBrush(FluentTheme.Background))
            using(var frame = FluentCard.Rounded(new Rectangle(left, top, width, 110.DpiZoom()), 8.DpiZoom()))
            {
                g.FillPath(brush, frame);
                g.DrawPath(pen, frame);
            }
            for(int i = 0; i < 3; i++)
            {
                int y = top + (14 + i * 29).DpiZoom();
                if(i == 0)
                    using(var brush = new SolidBrush(FluentTheme.NavSelected))
                    using(var row = FluentCard.Rounded(new Rectangle(left + 6.DpiZoom(), y - 4.DpiZoom(), width - 12.DpiZoom(), 26.DpiZoom()), 3.DpiZoom()))
                        g.FillPath(brush, row);
                FluentIcons.Draw(g, i == 0 ? "\uE700" : i == 1 ? "\uE8C8" : "\uE713", new Rectangle(left + 12.DpiZoom(), y, 20.DpiZoom(), 18.DpiZoom()), i == 0 ? FluentTheme.Accent : FluentTheme.Muted, FluentIcons.SmallFont);
                using(var pen = new Pen(i == 0 ? FluentTheme.Accent : FluentTheme.Border, 3.DpiZoom())) g.DrawLine(pen, left + 44.DpiZoom(), y + 9.DpiZoom(), left + (i == 2 ? 105 : 125).DpiZoom(), y + 9.DpiZoom());
            }
        }
    }
}
