using System.Drawing;
using System.Windows.Forms;

namespace Rmemu.Platform
{
    public static class FormExtension
    {
        /// <summary>移动窗体时同时移动另一个窗体</summary>
        /// <param name="frm1">主动移动的窗体</param>
        /// <param name="frm2">同时被移动的窗体</param>
        public static void MoveAsMove(this Form frm1, Form frm2)
        {
            if(frm2 == null) return;
            Point pLast = Point.Empty;
            frm1.Load += (sender, e) => pLast = frm1.Location;
            frm1.LocationChanged += (sender, e) =>
            {
                if(pLast == Point.Empty) return;
                frm2.Left += frm1.Left - pLast.X;
                frm2.Top += frm1.Top - pLast.Y;
                pLast = frm1.Location;
            };
        }

        /// <summary>给窗体添加 ESC 键关闭功能（不再塞入隐藏的 Win32 Button）。</summary>
        /// <param name="frm">指定窗口</param>
        /// <param name="dr">关闭窗口时的对话框返回值</param>
        public static void AddEscapeButton(this Form frm, DialogResult dr = DialogResult.Cancel)
        {
            frm.KeyPreview = true;
            frm.KeyDown += (sender, e) =>
            {
                if(e.KeyCode != Keys.Escape) return;
                if(frm.CancelButton != null) return; // 已指定取消按钮时交给 WinForms 原生处理
                e.Handled = e.SuppressKeyPress = true;
                frm.DialogResult = dr;
                frm.Close();
            };
        }
    }
}