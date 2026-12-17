using System;
using System.Drawing;
using System.Windows.Forms;

namespace Rmemu.Ui
{
    /// <summary>
    /// 无边框窗口的自定义边缘缩放。
    /// 为什么需要它：没有 WS_THICKFRAME 的窗口，DefWindowProc 收到 WM_NCLBUTTONDOWN(HTLEFT/HTRIGHT/…)
    /// 后不会进入系统缩放循环（实测：命中码收到了，窗口纹丝不动）。而**不能**为了缩放把 WS_THICKFRAME 加回去：
    ///   1) WinForms 会把「FormBorderStyle=None + WS_THICKFRAME」的窗体在显示时自动最大化；
    ///   2) 最大化状态下 Windows 会给它画出一整条老式原生标题栏（旧壳子“露馅”的根源）。
    /// 因此在 WM_NCLBUTTONDOWN 收到边缘命中码时自己设置鼠标捕获，拖动期间按屏幕坐标差调整 Bounds，
    /// 尊重窗体的 MinimumSize；Esc / 失去捕获（WM_CAPTURECHANGED）/ 取消模式时中止。
    /// </summary>
    internal sealed class WindowSizer
    {
        private const int WmKeyDown = 0x0100, WmCancelMode = 0x001F, WmMouseMove = 0x0200, WmLButtonUp = 0x0202, WmCaptureChanged = 0x0215;
        private const int HtLeft = 10, HtRight = 11, HtTop = 12, HtTopLeft = 13, HtTopRight = 14, HtBottom = 15, HtBottomLeft = 16, HtBottomRight = 17;

        private readonly Form form;
        private readonly Func<int, bool> allowEdge;
        private int edge;
        private Point startCursor;
        private Rectangle startBounds;

        /// <param name="form">目标窗体</param>
        /// <param name="allowEdge">过滤命中码（HTLEFT=10 .. HTBOTTOMRIGHT=17）；返回 false 表示该方向不允许缩放</param>
        internal WindowSizer(Form form, Func<int, bool> allowEdge = null)
        {
            this.form = form;
            this.allowEdge = allowEdge;
        }

        internal bool Active => edge != 0;

        /// <summary>在窗体 WndProc 里优先调用；返回 true 表示消息已被缩放逻辑吃掉，调用方应直接 return。</summary>
        internal bool PreProcessMessage(ref Message m)
        {
            if(edge == 0) return false;
            switch(m.Msg)
            {
                case WmMouseMove:
                    DragTo(Cursor.Position);
                    return true;
                case WmLButtonUp:
                case WmCancelMode:
                case WmCaptureChanged:
                    Release();
                    return true;
                case WmKeyDown:
                    if((Keys)unchecked((int)m.WParam.ToInt64()) == Keys.Escape) { Cancel(); return true; }
                    return false;
                default:
                    return false;
            }
        }

        /// <summary>WM_NCLBUTTONDOWN 收到边缘命中码时调用；返回 true 表示已接管为自定义缩放。</summary>
        /// <param name="hitTest">命中码（HTLEFT=10 .. HTBOTTOMRIGHT=17）</param>
        /// <param name="cursorScreen">起点屏幕坐标；默认取当前鼠标位置（测试可注入）</param>
        internal bool Begin(int hitTest, Point? cursorScreen = null)
        {
            if(hitTest < HtLeft || hitTest > HtBottomRight) return false;
            if(allowEdge != null && !allowEdge(hitTest)) return false;
            if(form.WindowState != FormWindowState.Normal) return false;
            // 先拿捕获（若原来捕获在本窗口上，WM_CAPTURECHANGED 会在 edge==0 时到达，忽略即可）。
            form.Capture = true;
            edge = hitTest;
            startCursor = cursorScreen ?? Cursor.Position;
            startBounds = form.Bounds;
            return true;
        }

        /// <summary>把鼠标位置更新为 <paramref name="cursor"/> 并按当前拖拽边调整窗体 Bounds（由捕获后的 WM_MOUSEMOVE 驱动；也供测试直接调用）。</summary>
        internal void DragTo(Point cursor)
        {
            if(edge == 0) return;
            int dx = cursor.X - startCursor.X, dy = cursor.Y - startCursor.Y;
            Rectangle bounds = startBounds;
            int minWidth = Math.Max(1, form.MinimumSize.Width), minHeight = Math.Max(1, form.MinimumSize.Height);
            bool left = edge == HtLeft || edge == HtTopLeft || edge == HtBottomLeft;
            bool right = edge == HtRight || edge == HtTopRight || edge == HtBottomRight;
            bool top = edge == HtTop || edge == HtTopLeft || edge == HtTopRight;
            bool bottom = edge == HtBottom || edge == HtBottomLeft || edge == HtBottomRight;
            if(left)
            {
                int x = Math.Min(startBounds.Right - minWidth, startBounds.Left + dx);
                bounds.X = x;
                bounds.Width = startBounds.Right - x;
            }
            if(right) bounds.Width = Math.Max(minWidth, startBounds.Width + dx);
            if(top)
            {
                int y = Math.Min(startBounds.Bottom - minHeight, startBounds.Top + dy);
                bounds.Y = y;
                bounds.Height = startBounds.Bottom - y;
            }
            if(bottom) bounds.Height = Math.Max(minHeight, startBounds.Height + dy);
            if(bounds != form.Bounds) form.Bounds = bounds;
        }

        /// <summary>结束拖拽（鼠标松开 / 失去捕获）；保留当前尺寸。</summary>
        internal void Release()
        {
            if(edge == 0) return;
            edge = 0;
            if(form.IsHandleCreated) form.Capture = false;
        }

        private void Cancel()
        {
            if(edge == 0) return;
            edge = 0;
            if(form.IsHandleCreated) form.Capture = false;
            form.Bounds = startBounds;
        }
    }
}
