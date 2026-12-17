using Rmemu.Controls;
using Rmemu.Platform;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace Rmemu.Ui
{
    /// <summary>限制水平、竖直方向调整大小的无边框现代对话框</summary>
    public class ResizeLimitedForm : FluentDialog
    {
        protected override void OnLoad(EventArgs e)
        {
            FluentTheme.Apply(this);
            base.OnLoad(e);
        }
        /// <summary>水平方向可调整大小</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool HorizontalResizable { get; set; } = true;

        /// <summary>竖直方向可调整大小</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool VerticalResizable { get; set; } = true;

        protected override void WndProc(ref Message m)
        {
            if(m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
            {
                long position = m.LParam.ToInt64();
                Point point = PointToClient(new Point(unchecked((short)(position & 0xffff)), unchecked((short)((position >> 16) & 0xffff))));
                int grip = 5.DpiZoom();
                bool left = point.X < grip, right = point.X >= Width - grip, top = point.Y < grip, bottom = point.Y >= Height - grip;
                if(left || right || top || bottom)
                {
                    bool needsVertical = top || bottom;
                    bool needsHorizontal = left || right;
                    if((!needsHorizontal || HorizontalResizable) && (!needsVertical || VerticalResizable))
                    {
                        m.Result = new IntPtr(top ? left ? 13 : right ? 14 : 12 : bottom ? left ? 16 : right ? 17 : 15 : left ? 10 : 11);
                        return;
                    }
                    m.Result = new IntPtr(1); // HTCLIENT：禁止在受限方向拉伸
                    return;
                }
            }
            base.WndProc(ref m);
        }

        const int WM_NCHITTEST = 0x84;//光标移动或鼠标按下、释放时的消息
    }
}
