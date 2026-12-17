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
    /// <summary>
    /// 批量装载作用域：装载列表时（切页、打开对话框）暂停逐项布局与逐项主题套用，
    /// 结束时统一设行宽、统一套主题、只做一次布局。避免 N 行 × 多次重排的卡顿。
    /// </summary>
    internal static class UiBatch
    {
        private static int depth;
        private static readonly List<MyList> lists = new List<MyList>();
        private static readonly List<Control> deferredTheme = new List<Control>();
        internal static bool Active => depth > 0;

        internal static void Register(MyList list)
        {
            if(list == null || lists.Contains(list)) return;
            lists.Add(list);
            list.SuspendLayout();
            if(list.Owner != null && !list.Owner.IsDisposed) list.Owner.SuspendLayout();
        }

        internal static void DeferTheme(Control control)
        {
            if(control != null) deferredTheme.Add(control);
        }

        internal static IDisposable Begin()
        {
            depth++;
            return new Scope();
        }

        private sealed class Scope : IDisposable
        {
            private bool disposed;
            public void Dispose()
            {
                if(disposed) return;
                disposed = true;
                if(--depth > 0) return;
                Flush();
            }
        }

        private static void Flush()
        {
            MyList[] pendingLists = lists.ToArray();
            Control[] pendingTheme = deferredTheme.ToArray();
            lists.Clear();
            deferredTheme.Clear();
            foreach(MyList list in pendingLists)
            {
                if(list.IsDisposed) continue;
                list.ResumeLayout(true);
                if(list.Owner != null && !list.Owner.IsDisposed) list.Owner.ResumeLayout(true);
            }
            foreach(Control control in pendingTheme)
                if(control != null && !control.IsDisposed) FluentTheme.ApplyDeferred(control);
        }
    }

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

    /// <summary>
    /// 纵向堆叠列表：自绘排版代替 FlowLayoutPanel（后者每次子项尺寸变化都会整表重排并级联触发行布局）。
    /// 行宽 = 列表可用宽 − 行 Margin；行高由行自己算（MyListItem.OnLayout），列表只负责按顺序堆叠并报告总高，
    /// 由 AutoScroll 父容器（MyListBox）据此更新滚动范围。
    /// </summary>
    public class MyList : Panel
    {
        private MyListBox resizeOwner;
        private bool layingOut;
        private bool layoutPending;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public MyListBox Owner
        {
            get => Parent as MyListBox;
            set => Parent = value;
        }
        public MyList(MyListBox owner) : this() { Owner = owner; }
        public MyList()
        {
            Dock = DockStyle.Top;
            DoubleBuffered = true;
            BackColor = FluentTheme.Background;
            Font = FluentTheme.BodyFont;
        }

        protected override void OnParentChanged(EventArgs e)
        {
            if(resizeOwner != null) resizeOwner.Resize -= OnOwnerResize;
            base.OnParentChanged(e);
            resizeOwner = Owner;
            if(resizeOwner != null) resizeOwner.Resize += OnOwnerResize;
            PerformLayout();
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
        private void OnOwnerResize(object sender, EventArgs e) => PerformLayout();

        protected override void OnLayout(LayoutEventArgs levent)
        {
            // 行宽/行高变化会回调到这里：排队后统一重排，避免递归。
            if(layingOut) { layoutPending = true; return; }
            layingOut = true;
            try
            {
                int guard = 0;
                do
                {
                    layoutPending = false;
                    StackItems();
                } while(layoutPending && ++guard < 8);
            }
            finally { layingOut = false; }
            base.OnLayout(levent);
        }

        private void StackItems()
        {
            // 逐项定位时挂起 AutoScroll 父容器的布局：否则每次改子项位置都会触发整块滚动区重算（O(n²)）。
            MyListBox owner = Owner;
            bool suspendOwner = owner != null && !owner.IsDisposed;
            if(suspendOwner) owner.SuspendLayout();
            try
            {
                int available = Math.Max(0, ClientSize.Width - Padding.Horizontal);
                int y = Padding.Top;
                foreach(Control item in Controls)
                {
                    if(!item.Visible) continue;
                    int width = Math.Max(0, available - item.Margin.Horizontal);
                    if(item.Width != width) item.Width = width; // 触发行自身重排（高度随之变化）
                    int x = Padding.Left + item.Margin.Left;
                    y += item.Margin.Top;
                    var location = new Point(x, y);
                    if(item.Location != location) item.Location = location;
                    y += item.Height + item.Margin.Bottom;
                }
                int total = y + Padding.Bottom;
                if(Height != total) Height = total; // AutoScroll 父容器据此更新滚动范围与滚动条
            }
            finally
            {
                if(suspendOwner) owner.ResumeLayout(true);
            }
        }

        protected override void OnControlAdded(ControlEventArgs e)
        {
            base.OnControlAdded(e);
            if(e.Control is MyListItem item) item.MouseEnter += OnItemMouseEnter;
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
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            PerformLayout();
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
            if(UiBatch.Active) UiBatch.Register(this);
            Controls.Add(item);
        }
        public void AddItems(MyListItem[] items) => Array.ForEach(items, AddItem);
        public void AddItems(List<MyListItem> items)
        {
            SuspendLayout();
            try { items.ForEach(AddItem); }
            finally { ResumeLayout(true); }
        }
        public void SetItemIndex(MyListItem item, int newIndex)
        {
            Controls.SetChildIndex(item, newIndex);
            PerformLayout();
        }
        public int GetItemIndex(MyListItem item) => Controls.GetChildIndex(item);
        public void InsertItem(MyListItem item, int index)
        {
            if(item == null) return;
            AddItem(item);
            SetItemIndex(item, index);
        }
        public virtual void ClearItems()
        {
            if(Controls.Count == 0) return;
            SuspendLayout();
            if(Owner != null && !Owner.IsDisposed) Owner.SuspendLayout();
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
            finally
            {
                ResumeLayout(true);
                if(Owner != null && !Owner.IsDisposed) Owner.ResumeLayout(true);
            }
        }
        public void SortItemByText()
        {
            List<MyListItem> items = new List<MyListItem>();
            foreach(MyListItem item in Controls) items.Add(item);
            items.Sort(new TextComparer());
            SuspendLayout();
            for(int i = 0; i < items.Count; i++) Controls.SetChildIndex(items[i], i);
            ResumeLayout(true);
        }
        public class TextComparer : IComparer<MyListItem>
        {
            public int Compare(MyListItem x, MyListItem y)
                => StringComparer.CurrentCultureIgnoreCase.Compare(x?.Text, y?.Text);
        }
    }

    /// <summary>
    /// 列表行：整个行只有一个窗口，背景/图标/文本/焦点环全部在 OnPaint 里自绘，
    /// 仅动作控件（开关/按钮）是子窗口。换行文本的测量与绘制结果按行缓存
    /// （MeasureText/DrawText 带 WordBreak 时单次 3–20ms，每帧重算会明显卡顿）。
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

        // ---- 换行文本的测量缓存 ----
        private string measuredText;
        private int measuredWidth = -1;
        private Font measuredFont;
        private int measuredHeight;

        private int MeasureWrappedHeight(int width)
        {
            string text = Text;
            if(measuredHeight > 0 && measuredWidth == width && measuredText == text && ReferenceEquals(measuredFont, Font))
                return measuredHeight;
            measuredText = text;
            measuredWidth = width;
            measuredFont = Font;
            measuredHeight = TextRenderer.MeasureText(text, Font, new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height;
            return measuredHeight;
        }

        // ---- 换行文本的离屏位图缓存（背景透明，悬停只换底色无需重排文字）----
        private Bitmap wrappedBitmap;
        private string wrappedText;
        private int wrappedWidth = -1;
        private Font wrappedFont;
        private Color wrappedColor;

        private void DrawWrappedText(Graphics g)
        {
            string text = Text;
            int width = textBounds.Width;
            if(wrappedBitmap == null || wrappedWidth != width || wrappedText != text
                || !ReferenceEquals(wrappedFont, Font) || wrappedColor != ForeColor)
            {
                wrappedBitmap?.Dispose();
                wrappedBitmap = null;
                wrappedText = text;
                wrappedWidth = width;
                wrappedFont = Font;
                wrappedColor = ForeColor;
                int height = Math.Max(1, MeasureWrappedHeight(width));
                var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
                using(Graphics bg = Graphics.FromImage(bitmap))
                    TextRenderer.DrawText(bg, text, Font, new Rectangle(0, 0, width, height), ForeColor,
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
                wrappedBitmap = bitmap;
            }
            if(wrappedBitmap == null) return;
            int top = textBounds.Top + Math.Max(0, (textBounds.Height - wrappedBitmap.Height) / 2);
            g.DrawImageUnscaled(wrappedBitmap, textBounds.Left, top);
        }

        // ---- 延迟菜单：菜单项在首次打开/查询时才构建 ----
        private bool contextMenuBuilt;
        /// <summary>首次访问菜单前调用：让子类在此时才把菜单项装进 ContextMenuStrip。</summary>
        internal void EnsureContextMenu()
        {
            if(contextMenuBuilt) return;
            contextMenuBuilt = true;
            if(ContextMenuStrip == null) return;
            BuildContextMenu();
        }
        /// <summary>子类重写：把构造期昂贵的菜单项装配移到这里。</summary>
        protected virtual void BuildContextMenu() { }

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
                int textHeight = WrapText ? MeasureWrappedHeight(textWidth) : Font.Height;
                int contentHeight = Math.Max(showImage ? iconSize : 0, textHeight);
                if(!stacked) contentHeight = Math.Max(contentHeight, actionHeight);
                int requiredHeight = Math.Max(52.DpiZoom(), contentHeight + 24.DpiZoom()
                    + (stacked ? actionHeight + gap : 0));
                if(!WrapText && stacked && !actionsStacked) unstackedHeight = Height;
                if(WrapText || stacked) { if(Height != requiredHeight) Height = requiredHeight; }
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
                    var location = new Point(Math.Max(0, cursor), Math.Max(0, top));
                    if(action.Location != location) action.Location = location;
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
                EnsureContextMenu();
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
            Color background = selected && hc ? SystemColors.Highlight : selected ? FluentTheme.Hover : FluentTheme.Surface;
            Color foreground = !Enabled ? FluentTheme.Muted
                : selected && hc ? SystemColors.HighlightText : FluentTheme.Foreground;
            if(BackColor != background) BackColor = background;
            if(ForeColor != foreground) ForeColor = foreground;
            foreach(Control action in actions)
                if(action.BackColor != background) action.BackColor = background;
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
                if(WrapText) DrawWrappedText(g);
                else TextRenderer.DrawText(g, Text, Font, textBounds, ForeColor,
                    TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.Left
                    | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            }
            if(FluentFocus.ShowRing(this))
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
                wrappedBitmap?.Dispose();
                wrappedBitmap = null;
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
