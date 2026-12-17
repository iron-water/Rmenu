using System;
using System.Windows.Forms;

namespace Rmemu.Ui
{
    /// <summary>
    /// 键盘/鼠标输入模式跟踪。WinUI 3 只在键盘导航时显示焦点视觉（Focus Visual），
    /// 鼠标点击不画焦点框；自绘控件若直接用 <see cref="Control.ShowFocusCues"/>，
    /// 线程的 UISF_HIDEFOCUS 状态对非标准窗口不一定会被系统更新，于是鼠标点过的导航项
    /// 会一直挂着一个白色焦点框——看起来就像 Win32 的焦点矩形残留。
    /// </summary>
    internal static class FluentFocus
    {
        private static bool keyboardMode;
        private static bool hooked;

        internal static void Initialize()
        {
            if(hooked) return;
            hooked = true;
            try { Application.AddMessageFilter(new InputFilter()); }
            catch(InvalidOperationException) { /* 非消息循环上下文（如单元测试）时忽略。 */ }
        }

        /// <summary>是否给该控件绘制焦点环：只有键盘操作后的聚焦才画；高对比度下保持传统可见性。</summary>
        internal static bool ShowRing(Control control)
            => control != null && control.Focused && (keyboardMode || SystemInformation.HighContrast);

        private sealed class InputFilter : IMessageFilter
        {
            private const int WmKeyDown = 0x0100, WmSysKeyDown = 0x0104;
            private const int WmLButtonDown = 0x0201, WmRButtonDown = 0x0204, WmMButtonDown = 0x0207, WmMouseWheel = 0x020A;

            public bool PreFilterMessage(ref Message m)
            {
                switch(m.Msg)
                {
                    case WmKeyDown:
                    case WmSysKeyDown:
                        keyboardMode = true;
                        break;
                    case WmLButtonDown:
                    case WmRButtonDown:
                    case WmMButtonDown:
                    case WmMouseWheel:
                        keyboardMode = false;
                        break;
                }
                return false;
            }
        }
    }
}
