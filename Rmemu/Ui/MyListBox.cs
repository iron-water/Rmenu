using Rmemu.Controls;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace Rmemu.Ui
{
    public class MyListBox : Panel
    {
        public MyListBox()
        {
            AutoScroll = true;
            BackColor = FluentTheme.Background;
            Font = FluentTheme.BodyFont;
            DoubleBuffered = true;
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(new MouseEventArgs(e.Button, e.Clicks, e.X, e.Y, Math.Sign(e.Delta) * 50.DpiZoom()));
        }
    }

    public class MyList : FlowLayoutPanel
    {
        private MyListBox resizeOwner;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public MyListBox Owner
        {
            get => Parent as MyListBox;
            set => Parent = value;
        }
        public MyList(MyListBox owner) : this() { Owner = owner; }
        public MyList()
        {
            AutoSize = true;
            WrapContents = false;
            FlowDirection = FlowDirection.TopDown;
            Dock = DockStyle.Top;
            DoubleBuffered = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            BackColor = FluentTheme.Background;
            Font = FluentTheme.BodyFont;
        }

        protected override void OnParentChanged(EventArgs e)
        {
            if(resizeOwner != null) resizeOwner.Resize -= OnOwnerResize;
            base.OnParentChanged(e);
            resizeOwner = Owner;
            if(resizeOwner != null) resizeOwner.Resize += OnOwnerResize;
            ResizeItems();
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing && resizeOwner != null)
            {
                resizeOwner.Resize -= OnOwnerResize;
                resizeOwner = null;
            }
            base.Dispose(disposing);
        }
        private void OnOwnerResize(object sender, EventArgs e) => ResizeItems();
        private void ResizeItems()
        {
            if(Owner == null) return;
            foreach(Control item in Controls)
                item.Width = Math.Max(0, Owner.ClientSize.Width - Owner.Padding.Horizontal - Padding.Horizontal - item.Margin.Horizontal);
        }
        protected override void OnControlAdded(ControlEventArgs e)
        {
            base.OnControlAdded(e);
            if(e.Control is MyListItem item)
            {
                item.MouseEnter += OnItemMouseEnter;
                // 只给新增项算宽度，避免每 Add 一项都全量 O(n) 重排（列表动辄上百行）。
                if(Owner != null)
                    item.Width = Math.Max(0, Owner.ClientSize.Width - Owner.Padding.Horizontal - Padding.Horizontal - item.Margin.Horizontal);
            }
        }
        protected override void OnControlRemoved(ControlEventArgs e)
        {
            if(e.Control is MyListItem item) item.MouseEnter -= OnItemMouseEnter;
            if(hoveredItem == e.Control) HoveredItem = null;
            base.OnControlRemoved(e);
        }
        private void OnItemMouseEnter(object sender, EventArgs e) => HoveredItem = sender as MyListItem;
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            foreach(Control item in Controls) item.ContextMenuStrip?.Close();
            base.OnMouseWheel(e);
        }

        private MyListItem hoveredItem;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public MyListItem HoveredItem
        {
            get => hoveredItem;
            set
            {
                if(hoveredItem == value) return;
                MyListItem previous = hoveredItem;
                hoveredItem = value;
                previous?.ApplyTheme();
                hoveredItem?.ApplyTheme();
                HoveredItemChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        public event EventHandler HoveredItemChanged;

        public void AddItem(MyListItem item)
        {
            if(item == null) return;
            Controls.Add(item);
        }
        public void AddItems(MyListItem[] items) => Array.ForEach(items, AddItem);
        public void AddItems(List<MyListItem> items)
        {
            SuspendLayout();
            try { items.ForEach(AddItem); }
            finally { ResumeLayout(); }
        }
        public void SetItemIndex(MyListItem item, int newIndex) => Controls.SetChildIndex(item, newIndex);
        public int GetItemIndex(MyListItem item) => Controls.GetChildIndex(item);
        public void InsertItem(MyListItem item, int index)
        {
            if(item == null) return;
            AddItem(item);
            SetItemIndex(item, index);
        }
        public virtual void ClearItems()
        {
            SuspendLayout();
            try
            {
                HoveredItem = null;
                while(Controls.Count > 0)
                {
                    Control item = Controls[Controls.Count - 1];
                    Controls.Remove(item);
                    item.Dispose();
                }
            }
            finally { ResumeLayout(); }
        }
        public void SortItemByText()
        {
            List<MyListItem> items = new List<MyListItem>();
            foreach(MyListItem item in Controls) items.Add(item);
            items.Sort(new TextComparer());
            SuspendLayout();
            for(int i = 0; i < items.Count; i++) Controls.SetChildIndex(items[i], i);
            ResumeLayout();
        }
        public class TextComparer : IComparer<MyListItem>
        {
            public int Compare(MyListItem x, MyListItem y)
                => StringComparer.CurrentCultureIgnoreCase.Compare(x?.Text, y?.Text);
        }
    }

    /// <summary>
    /// 列表行：整个行只有一个窗口，背景/图标/文本/焦点环全部在 OnPaint 里自绘，
    /// 仅动作控件（开关/按钮）是子窗口。之前每行 7 个 HWND（文本、图标、分隔线、
    /// 动作 FlowLayoutPanel、滚动条占位 Panel），加载上百行时窗口句柄与布局风暴是卡顿主因。
    /// </summary>
    public class MyListItem : Panel
    {
        private readonly List<Control> actions = new List<Control>();
        private Rectangle textBounds = Rectangle.Empty;
        private Rectangle imageBounds = Rectangle.Empty;
        private bool arranging;
        private bool actionsStacked;
        private int unstackedHeight;

        public MyListItem()
        {
            SuspendLayout();
            Font = FluentTheme.BodyFont;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            TabStop = true;
            HasImage = true;
            Height = 52.DpiZoom();
            Margin = new Padding(0, 0, 0, 1).DpiZoom();
            ForeColor = FluentTheme.Foreground;
            BackColor = FluentTheme.Surface;
            ResumeLayout();
        }

        private Image image;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Image Image
        {
            get => image;
            set
            {
                if(ReferenceEquals(image, value)) return;
                image = value;
                PerformLayout();
                Invalidate();
            }
        }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public override string Text
        {
            get => base.Text;
            set
            {
                string text = value ?? string.Empty;
                if(base.Text == text) return;
                base.Text = text;
                AccessibleName = text;
                PerformLayout();
                Invalidate();
            }
        }
        private bool hasImage;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool HasImage
        {
            get => hasImage;
            set { hasImage = value; PerformLayout(); Invalidate(); }
        }
        private bool wrapText;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool WrapText
        {
            get => wrapText;
            set { wrapText = value; PerformLayout(); Invalidate(); }
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            if(arranging) return;
            arranging = true;
            try
            {
                int inset = 16.DpiZoom();
                int gap = 12.DpiZoom();
                int iconSize = 24.DpiZoom();
                int actionWidth = 0;
                int actionHeight = 0;
                foreach(Control action in actions)
                {
                    if(!action.Visible && Visible) continue;
                    actionWidth += action.Width + action.Margin.Right;
                    actionHeight = Math.Max(actionHeight, action.Height);
                }
                bool showImage = HasImage && image != null;
                int contentLeft = inset + Padding.Left;
                int textLeft = showImage ? contentLeft + iconSize + gap : contentLeft;
                bool stacked = actionWidth > 0 && ClientSize.Width - actionWidth - textLeft - gap < 180.DpiZoom();
                int textWidth = Math.Max(1, ClientSize.Width - textLeft - Padding.Right - (stacked ? inset : actionWidth + gap));
                int textHeight = WrapText
                    ? TextRenderer.MeasureText(Text, Font, new Size(textWidth, int.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height
                    : Font.Height;
                int contentHeight = Math.Max(showImage ? iconSize : 0, textHeight);
                if(!stacked) contentHeight = Math.Max(contentHeight, actionHeight);
                int requiredHeight = Math.Max(52.DpiZoom(), contentHeight + 24.DpiZoom()
                    + (stacked ? actionHeight + gap : 0));
                if(!WrapText && stacked && !actionsStacked) unstackedHeight = Height;
                if(WrapText || stacked) Height = requiredHeight;
                else if(actionsStacked) Height = unstackedHeight;
                actionsStacked = stacked;
                int mainHeight = stacked ? Height - actionHeight - gap : Height;
                imageBounds = showImage
                    ? new Rectangle(contentLeft, Math.Max(0, (mainHeight - iconSize) / 2), iconSize, iconSize)
                    : Rectangle.Empty;
                textBounds = new Rectangle(textLeft, 8.DpiZoom(), textWidth, Math.Max(1, mainHeight - 16.DpiZoom()));
                // 动作控件从右往左排：actions[0] 贴最右（与旧 RightToLeft 流一致）。
                int cursor = ClientSize.Width;
                foreach(Control action in actions)
                {
                    if(!action.Visible && Visible) continue;
                    cursor -= action.Width + action.Margin.Right;
                    int top = stacked ? mainHeight + (actionHeight - action.Height) / 2 : (Height - action.Height) / 2;
                    action.Location = new Point(Math.Max(0, cursor), Math.Max(0, top));
                }
                base.OnLayout(levent);
            }
            finally { arranging = false; }
        }
        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            PerformLayout();
            Invalidate();
        }
        protected override void OnForeColorChanged(EventArgs e)
        {
            base.OnForeColorChanged(e);
            Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            OnMouseEnter(EventArgs.Empty);
            if(e.Button == MouseButtons.Left) Focus();
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(e.KeyCode == Keys.Apps || e.Shift && e.KeyCode == Keys.F10)
            {
                ContextMenuStrip?.Show(this, new Point(18.DpiZoom(), Height));
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if(!ClientRectangle.Contains(PointToClient(Cursor.Position)) && Parent is MyList list && list.HoveredItem == this)
                list.HoveredItem = null;
        }
        internal void ApplyTheme()
        {
            bool selected = (Parent as MyList)?.HoveredItem == this;
            bool hc = SystemInformation.HighContrast;
            BackColor = selected && hc ? SystemColors.Highlight : selected ? FluentTheme.Hover : FluentTheme.Surface;
            ForeColor = !Enabled ? FluentTheme.Muted
                : selected && hc ? SystemColors.HighlightText : FluentTheme.Foreground;
            foreach(Control action in actions) action.BackColor = BackColor;
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if(Width <= 0 || Height <= 0) return;
            Graphics g = e.Graphics;
            bool hovered = (Parent as MyList)?.HoveredItem == this;
            bool hc = SystemInformation.HighContrast;
            int inset = 16.DpiZoom();
            using(Pen divider = new Pen(FluentTheme.Border))
                g.DrawLine(divider, inset, Height - 1, Math.Max(inset, Width - inset), Height - 1);
            // WinUI 风格：悬停时在行首出现强调色小药丸，代替整行变色之外的额外噪音。
            if(hovered && !hc)
            {
                int pillHeight = 16.DpiZoom();
                Rectangle pill = new Rectangle(6.DpiZoom(), Math.Max(0, (Height - pillHeight) / 2), 3.DpiZoom(), pillHeight);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using(GraphicsPath path = FluentCard.Rounded(pill, 2.DpiZoom()))
                using(Brush brush = new SolidBrush(FluentTheme.Accent)) g.FillPath(brush, path);
                g.SmoothingMode = SmoothingMode.Default;
            }
            if(image != null && !imageBounds.IsEmpty)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(image, imageBounds);
            }
            if(!string.IsNullOrEmpty(Text) && !textBounds.IsEmpty)
            {
                TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.Left;
                flags |= WrapText ? TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl
                    : TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
                TextRenderer.DrawText(g, Text, Font, textBounds, ForeColor, flags);
            }
            if(Focused && ShowFocusCues)
                FluentPaint.DrawFocusRing(g, new Rectangle(2.DpiZoom(), 2.DpiZoom(),
                    Math.Max(1, Width - 4.DpiZoom() - 1), Math.Max(1, Height - 4.DpiZoom() - 1)), 4.DpiZoom());
        }
        public void AddCtr(Control ctr) => AddCtr(ctr, 12.DpiZoom());
        public void AddCtr(Control ctr, int space)
        {
            if(ctr == null) return;
            ctr.Margin = new Padding(0, 0, space, 0);
            ctr.MouseEnter += OnActionMouseEnter;
            ctr.MouseDown += OnActionMouseDown;
            ctr.MouseLeave += OnActionMouseLeave;
            ctr.SizeChanged += OnActionSizeChanged;
            ctr.VisibleChanged += OnActionSizeChanged;
            actions.Add(ctr);
            ctr.BackColor = BackColor;
            Controls.Add(ctr);
            if(string.IsNullOrEmpty(ctr.AccessibleName) && ctr is MyCheckBox) ctr.AccessibleName = Text;
            PerformLayout();
        }
        private void OnActionMouseEnter(object sender, EventArgs e) => OnMouseEnter(e);
        private void OnActionMouseDown(object sender, MouseEventArgs e) => OnMouseEnter(e);
        private void OnActionMouseLeave(object sender, EventArgs e) => OnMouseLeave(e);
        private void OnActionSizeChanged(object sender, EventArgs e) => PerformLayout();
        public void AddCtrs(Control[] ctrs) => Array.ForEach(ctrs, AddCtr);
        public void RemoveCtrAt(int index)
        {
            if(index < 0 || index >= actions.Count) return;
            Control control = actions[index];
            control.MouseEnter -= OnActionMouseEnter;
            control.MouseDown -= OnActionMouseDown;
            control.MouseLeave -= OnActionMouseLeave;
            control.SizeChanged -= OnActionSizeChanged;
            control.VisibleChanged -= OnActionSizeChanged;
            actions.RemoveAt(index);
            Controls.Remove(control);
            PerformLayout();
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                ContextMenuStrip menu = ContextMenuStrip;
                ContextMenuStrip = null;
                menu?.Dispose();
            }
            base.Dispose(disposing);
        }
        public int GetCtrIndex(Control ctr) => actions.IndexOf(ctr);
        public void SetCtrIndex(Control ctr, int newIndex)
        {
            int current = actions.IndexOf(ctr);
            if(current < 0) return;
            newIndex = Math.Max(0, Math.Min(actions.Count - 1, newIndex));
            if(current == newIndex) return;
            actions.RemoveAt(current);
            actions.Insert(newIndex, ctr);
            PerformLayout();
        }
    }
}
