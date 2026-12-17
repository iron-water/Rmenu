using Rmemu.Controls;
using Rmemu.Platform;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace Rmemu.Ui
{
    public sealed class InputDialog : CommonDialog
    {
        /// <summary>输入对话框标题</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Title { get; set; } = Application.ProductName;
        /// <summary>输入对话框文本框文本</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Text { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Size Size { get; set; }

        public override void Reset() { }

        protected override bool RunDialog(IntPtr hwndOwner)
        {
            using(InputBox frm = new InputBox())
            {
                frm.Text = Title;
                frm.InputedText = this.Text;
                if(!this.Size.IsEmpty) frm.Size = this.Size;
                Form owner = Control.FromHandle(hwndOwner)?.FindForm();
                if(owner != null) frm.TopMost = owner.TopMost;
                bool flag = frm.ShowDialog(owner) == DialogResult.OK;
                this.Text = flag ? frm.InputedText : null;
                return flag;
            }
        }

        sealed class InputBox : FluentDialog
        {
            public InputBox()
            {
                this.AcceptButton = btnOK;
                this.CancelButton = btnCancel;
                txtInput.CanResizeFont();
                InitializeComponents();
            }

            protected override void OnLoad(EventArgs e)
            {
                FluentTheme.Apply(this);
                base.OnLoad(e);
            }

            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public string InputedText
            {
                get => txtInput.Text;
                set => txtInput.Text = value;
            }

            readonly FluentTextBox txtInput = new FluentTextBox
            {
                ScrollBars = ScrollBars.Vertical,
                Multiline = true,
                AcceptsReturn = true,
                BorderStyle = BorderStyle.None,
                BackColor = FluentTheme.Surface,
                Dock = DockStyle.Fill,
                TabIndex = 0
            };
            readonly FluentButton btnOK = new FluentButton
            {
                TabIndex = 1,
                DialogResult = DialogResult.OK,
                Text = ResourceString.OK,
                Primary = true,
                AutoFit = false,
                Width = 88.DpiZoom(),
                Height = 32.DpiZoom()
            };
            readonly FluentButton btnCancel = new FluentButton
            {
                TabIndex = 2,
                DialogResult = DialogResult.Cancel,
                Text = ResourceString.Cancel,
                AutoFit = false,
                Width = 88.DpiZoom(),
                Height = 32.DpiZoom()
            };

            private void InitializeComponents()
            {
                SuspendLayout();
                int inset = 20.DpiZoom();
                var layout = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill, Padding = new Padding(inset), ColumnCount = 1, RowCount = 2
                };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var actions = new FlowLayoutPanel
                {
                    Dock = DockStyle.Fill, AutoSize = true, WrapContents = false,
                    FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, 16.DpiZoom(), 0, 0)
                };
                foreach(Button button in new[] { btnCancel, btnOK })
                {
                    button.MinimumSize = new Size(88, 32).DpiZoom();
                    button.Margin = new Padding(8.DpiZoom(), 0, 0, 0);
                    actions.Controls.Add(button);
                }
                txtInput.Margin = Padding.Empty;
                layout.Controls.Add(txtInput, 0, 0);
                layout.Controls.Add(actions, 0, 1);
                Controls.Add(layout);
                //标题条与 1px 窗框由 FluentDialog 占用，正文高度要额外让出这段。
                ClientSize = new Size(440.DpiZoom(), 230.DpiZoom() + CaptionHeight);
                MinimumSize = Size;
                ResumeLayout();
            }
        }
    }
}