using Rmemu.Ui;
using System;
using System.Drawing;
using System.Windows.Forms;

internal static partial class Program
{
    /// <summary>
    /// 无边框窗口的自定义边缘缩放（WindowSizer）：无 WS_THICKFRAME 时 DefWindowProc 不进入缩放循环，
    /// 由 WindowSizer 接管；验证四边/四角、最小尺寸约束与非法命中码拒绝。
    /// </summary>
    private static void WindowSizerResizesBorderlessForms()
    {
        using var form = new Form
        {
            AutoScaleMode = AutoScaleMode.None,
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(200, 200, 600, 400),
            MinimumSize = new Size(300, 250),
            ShowInTaskbar = false
        };
        IntPtr handle = form.Handle; // 创建窗口句柄（不显示窗口）
        Check(handle != IntPtr.Zero, "borderless test form exposes a window handle");
        var sizer = new WindowSizer(form);
        Check(!sizer.Begin(1, new Point(0, 0)), "sizer ignores a client-area hit code");
        Check(!sizer.Begin(9, new Point(0, 0)), "sizer ignores the maximize-button hit code");
        Check(sizer.Begin(11, new Point(800, 400)), "sizer accepts a right-edge hit test");
        sizer.DragTo(new Point(860, 400));
        Check(form.Bounds == new Rectangle(200, 200, 660, 400), "right-edge drag grows width only: " + form.Bounds);
        sizer.DragTo(new Point(100, 400));
        Check(form.Bounds == new Rectangle(200, 200, 300, 400), "right-edge drag stops at MinimumSize width: " + form.Bounds);
        sizer.Release();
        Check(!sizer.Active, "releasing ends the drag");

        form.Bounds = new Rectangle(200, 200, 600, 400);
        Check(sizer.Begin(13, new Point(200, 200)), "sizer accepts a top-left corner hit test");
        sizer.DragTo(new Point(150, 170));
        Check(form.Bounds == new Rectangle(150, 170, 650, 430), "top-left drag moves the origin and grows the size: " + form.Bounds);
        sizer.DragTo(new Point(900, 900));
        Check(form.Bounds == new Rectangle(500, 350, 300, 250), "top-left drag respects MinimumSize and keeps the bottom-right corner anchored: " + form.Bounds);
        sizer.Release();

        form.Bounds = new Rectangle(200, 200, 600, 400);
        Check(sizer.Begin(15, new Point(500, 600)), "sizer accepts a bottom-edge hit test");
        sizer.DragTo(new Point(500, 660));
        Check(form.Bounds == new Rectangle(200, 200, 600, 460), "bottom-edge drag grows height only: " + form.Bounds);
        sizer.Release();

        // 受限方向过滤（ResizeLimitedForm 用）：顶部/底部不允许时拒绝竖直边。
        var limited = new WindowSizer(form, hit => hit == 11);
        form.Bounds = new Rectangle(200, 200, 600, 400);
        Check(!limited.Begin(15, new Point(500, 600)), "a restricted sizer refuses a disallowed edge");
        Check(limited.Begin(11, new Point(800, 400)), "a restricted sizer accepts an allowed edge");
        limited.DragTo(new Point(830, 400));
        Check(form.Bounds.Width == 630, "restricted sizer still resizes along the allowed edge: " + form.Bounds);
        limited.Release();
    }
}
