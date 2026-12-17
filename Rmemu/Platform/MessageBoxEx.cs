using Rmemu.Controls;
using Rmemu.Methods;
using Rmemu.Ui;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace Rmemu.Platform
{
    /// <summary>在窗体居中显示的MessageBox</summary>
    public static class MessageBoxEx
    {
        /// <summary>弹出一个消息框</summary>
        /// <param name="text">要在消息框中显示的文本</param>
        /// <param name="caption">要在消息框的标题栏中显示的文本</param>
        /// <param name="buttons">指定在消息框中显示哪些按钮</param>
        /// <param name="boxIcon">指定在消息框中显示哪个图标</param>
        /// <param name="owner">指定消息框的拥有者</param>
        /// <param name="defaultResult">指定默认结果，使对应按钮预先获取焦点</param>
        /// <param name="canMoveParent">能否移动父窗体</param>
        /// <returns>System.Windows.Forms.DialogResult 值之一</returns>
        public static DialogResult Show(string text, string caption = null,
            MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon boxIcon = MessageBoxIcon.None,
            IWin32Window owner = null, DialogResult defaultResult = DialogResult.None, bool canMoveParent = true)
        {
            using(MessageBoxForm frm = new MessageBoxForm(text, caption, buttons, boxIcon, defaultResult, canMoveParent))
            {
                return frm.ShowDialog(owner);
            }
        }

        /// <summary>弹出一个消息框</summary>
        /// <param name="text">要在消息框中显示的文本</param>
        /// <param name="caption">要在消息框的标题栏中显示的文本</param>
        /// <param name="buttonTexts">从右至左添加数组长度的个数的按钮，按钮文本为数组对应成员</param>
        /// <param name="boxImaage">指定在消息框中显示的图标图像</param>
        /// <param name="owner">指定消息框的拥有者</param>
        /// <param name="defaultResult">指定默认结果，使对应按钮预先获取焦点</param>
        /// <param name="canMoveParent">能否移动父窗体</param>
        /// <param name="closeBox">消息框关闭按钮是否可用</param>
        /// <returns>返回用户点击的按钮所显示的文本</returns>
        public static string Show(string text, string caption,
            string[] buttonTexts, Image boxImaage,
            IWin32Window owner = null, string defaultResult = null,
            bool canMoveParent = true, bool closeBox = true)
        {
            using(MessageBoxForm frm = new MessageBoxForm(text, caption, buttonTexts, boxImaage, defaultResult, canMoveParent, closeBox))
            {
                frm.ShowDialog(owner);
                return frm.Tag?.ToString();
            }
        }

        sealed class MessageBoxForm : FluentDialog
        {
            private MessageBoxForm(string text, string caption, bool canMoveParent)
            {
                lblText.Text = text;
                this.Text = caption;
                this.CanMoveParent = canMoveParent;
                //字体与无边框窗框由 FluentDialog 提供，不再改成 SystemFonts.MessageBoxFont，
                //否则主题接管字体后标签高度会变化，而下方算好的尺寸不会跟着变。
            }

            public MessageBoxForm(string text, string caption,
                string[] buttonTexts, Image boxImage,
                string defaultResult, bool canMoveParent, bool closeBox) : this(text, caption, canMoveParent)
            {
                this.CloseBox = closeBox;
                //默认/确认按钮画成强调色（旧消息框里就是预获焦点的那个按钮）。
                this.InitializeComponents(buttonTexts, boxImage, Array.IndexOf(buttonTexts, defaultResult));
                foreach(Button button in flpButtons.Controls)
                {
                    button.Click += (sender, e) =>
                    {
                        this.Tag = button.Text;
                        this.Close();
                    };
                    this.Shown += (sender, e) =>
                    {
                        if(button.Text == defaultResult) button.Focus();
                    };
                }
            }

            public MessageBoxForm(string text, string caption,
                MessageBoxButtons buttons, MessageBoxIcon boxIcon,
                DialogResult defaultResult, bool canMoveParent) : this(text, caption, canMoveParent)
            {
                string[] buttonTexts;
                DialogResult[] buttonResults;
                Image boxImage = null;
                switch(buttons)
                {
                    case MessageBoxButtons.OKCancel:
                        buttonTexts = new[] { AppString.W("ButtonCancel"), AppString.W("ButtonOk") };
                        buttonResults = new[] { DialogResult.Cancel, DialogResult.OK }; break;
                    case MessageBoxButtons.AbortRetryIgnore:
                        buttonTexts = new[] { AppString.W("ButtonIgnore"), AppString.W("ButtonRetry"), AppString.W("ButtonAbort") };
                        buttonResults = new[] { DialogResult.Ignore, DialogResult.Retry, DialogResult.Abort }; break;
                    case MessageBoxButtons.YesNoCancel:
                        buttonTexts = new[] { AppString.W("ButtonCancel"), AppString.W("ButtonNo"), AppString.W("ButtonYes") };
                        buttonResults = new[] { DialogResult.Cancel, DialogResult.No, DialogResult.Yes }; break;
                    case MessageBoxButtons.YesNo:
                        buttonTexts = new[] { AppString.W("ButtonNo"), AppString.W("ButtonYes") };
                        buttonResults = new[] { DialogResult.No, DialogResult.Yes }; break;
                    case MessageBoxButtons.RetryCancel:
                        buttonTexts = new[] { AppString.W("ButtonCancel"), AppString.W("ButtonRetry") };
                        buttonResults = new[] { DialogResult.Cancel, DialogResult.Retry }; break;
                    default:
                        buttonTexts = new[] { AppString.W("ButtonOk") };
                        buttonResults = new[] { DialogResult.OK }; break;
                }
                switch(boxIcon)
                {
                    case MessageBoxIcon.Question:
                        boxImage = MessageBoxImage.Question; break;
                    case MessageBoxIcon.Error:
                        boxImage = MessageBoxImage.Error; break;
                    case MessageBoxIcon.Warning:
                        boxImage = MessageBoxImage.Warning; break;
                    case MessageBoxIcon.Information:
                        boxImage = MessageBoxImage.Information; break;
                }
                //没指定默认按钮时，把确认类按钮（OK/Yes）画成强调色。
                int primary = Array.IndexOf(buttonResults, defaultResult);
                if(primary < 0) primary = Array.FindIndex(buttonResults, r => r == DialogResult.OK || r == DialogResult.Yes);
                this.InitializeComponents(buttonTexts, boxImage, primary);
                //按钮文案已本地化，语义靠下标对应的 DialogResult 而不是按文字匹配。
                int buttonIndex = 0;
                foreach(Button button in flpButtons.Controls)
                {
                    DialogResult result = buttonResults[buttonIndex++];
                    button.DialogResult = result;
                    if(result == DialogResult.Cancel)
                    {
                        this.CancelButton = button;
                    }
                    else if(result == DialogResult.OK && buttons == MessageBoxButtons.OK)
                    {
                        this.CancelButton = button;
                        //单 OK 的消息框：点关闭按钮也当作确认，不把返回值变成 Cancel。
                        this.FormClosing += (sender, e) => { if(this.DialogResult == DialogResult.None) this.DialogResult = DialogResult.OK; };
                    }
                    this.Shown += (sender, e) =>
                    {
                        if(button.DialogResult == defaultResult) button.Focus();
                    };
                }
                this.CloseBox = this.CancelButton != null;
            }

            private void InitializeComponents(string[] buttonTexts, Image boxImage, int primaryIndex)
            {
                this.SuspendLayout();
                int w1 = 36.DpiZoom();
                for(int i = 0; i < buttonTexts.Length; i++)
                {
                    //先把宽度定成 WinUI 的最小按钮宽度，AutoFit 再按文案把按钮撑到不截断。
                    var button = new FluentButton
                    {
                        Width = 88.DpiZoom(),
                        Height = 32.DpiZoom(),
                        Margin = new Padding(12, 0, 0, 0).DpiZoom(),
                        Text = buttonTexts[i],
                        Primary = i == primaryIndex,
                        Parent = flpButtons,
                    };
                    w1 += button.Width + button.Margin.Horizontal;
                }
                picIcon.Image = boxImage;
                if(boxImage == null)
                {
                    picIcon.Visible = false;
                    lblText.Left = picIcon.Left;
                }
                pnlInfo.Controls.AddRange(new Control[] { picIcon, lblText });
                this.Controls.AddRange(new Control[] { pnlInfo, flpButtons });
                pnlInfo.Height = lblText.Height + lblText.Top * 2;
                if(picIcon.Height > lblText.Height / 2)
                {
                    picIcon.Top = (pnlInfo.Height - picIcon.Height) / 2;
                }
                int w2 = lblText.Right + picIcon.Left;
                int w = Math.Max(w1, w2);
                int h = pnlInfo.Height + flpButtons.Height;
                //标题条和 1px 边框由 FluentDialog 占用，正文区要额外让出这段高度。
                this.ClientSize = new Size(w + Padding.Horizontal, h + CaptionHeight + Padding.Vertical);
                this.ResumeLayout();
            }

            readonly FlowLayoutPanel flpButtons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(12.DpiZoom()),
                Dock = DockStyle.Bottom,
                Height = 56.DpiZoom(),
                WrapContents = false,
            };
            readonly Panel pnlInfo = new Panel
            {
                BackColor = FluentTheme.Surface,//正文区用卡片底色，不写死亮色
                Dock = DockStyle.Top,
            };
            readonly PictureBox picIcon = new PictureBox
            {
                SizeMode = PictureBoxSizeMode.AutoSize,
                Location = new Point(32, 32).DpiZoom(),
            };
            readonly Label lblText = new Label
            {
                Location = new Point(68, 32).DpiZoom(),
                AutoSize = true,
            };

            readonly bool CanMoveParent = true;//可移动父窗体

            protected override void OnKeyDown(KeyEventArgs e)
            {
                //关闭按钮不可用时（CloseBox = false）Esc 也不关闭窗体，旧实现靠系统菜单的 CP_NOCLOSE_BUTTON 达到同样效果。
                if(e.KeyCode == Keys.Escape && !CloseBox)
                {
                    e.Handled = true;
                    return;
                }
                base.OnKeyDown(e);
            }

            protected override void OnLoad(EventArgs e)
            {
                if(this.Owner == null && Form.ActiveForm != this) this.Owner = Form.ActiveForm;
                if(this.Owner == null) this.StartPosition = FormStartPosition.CenterScreen;
                else
                {
                    this.TopMost = this.Owner.TopMost;
                    this.StartPosition = FormStartPosition.CenterParent;
                    if(this.CanMoveParent) this.MoveAsMove(this.Owner);
                }
                base.OnLoad(e);
            }
        }
    }

    public static class MessageBoxImage
    {
        // SystemIcons 里面的图标不是扁平的,❌、⚠️、❔、ℹ️
        public static readonly Image Error = GetImage(-98);
        public static readonly Image Warning = GetImage(-84);
        public static readonly Image Question = GetImage(-99);
        public static readonly Image Information = GetImage(-81);

        private static Image GetImage(int index)
        {
            using(Icon icon = ResourceIcon.GetIcon("imageres.dll", index))
            {
                return icon?.ToBitmap();
            }
        }
    }
}