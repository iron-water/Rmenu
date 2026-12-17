using Rmemu.Controls;
using Rmemu.Platform;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace Rmemu.Ui
{
    public class SelectDialog : CommonDialog
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Title { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Selected { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int SelectedIndex { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string[] Items { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool CanEdit { get; set; }

        public override void Reset() { }

        protected override bool RunDialog(IntPtr hwndOwner)
        {
            using(SelectForm frm = new SelectForm())
            {
                frm.Text = this.Title;
                frm.CanEdit = this.CanEdit;
                frm.Items = this.Items;
                if(this.Selected != null) frm.Selected = this.Selected;
                else frm.SelectedIndex = this.SelectedIndex;
                Form owner = Control.FromHandle(hwndOwner)?.FindForm();
                if(owner != null) frm.TopMost = owner.TopMost;
                bool flag = frm.ShowDialog(owner) == DialogResult.OK;
                if(flag)
                {
                    this.Selected = frm.Selected;
                    this.SelectedIndex = frm.SelectedIndex;
                }
                return flag;
            }
        }

        sealed class SelectForm : FluentDialog
        {
            public SelectForm()
            {
                this.SuspendLayout();
                this.AcceptButton = btnOK;
                this.CancelButton = btnCancel;
                this.InitializeComponents();
                this.ResumeLayout();
            }

            protected override void OnLoad(EventArgs e)
            {
                FluentTheme.Apply(this);
                base.OnLoad(e);
            }

            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public string Selected
            {
                //可编辑时以输入框为准（既能从列表选，也能直接敲新值）；不可编辑时就是列表选中项。
                get => canEdit ? txtEdit.Text : SelectedItemText;
                set
                {
                    cmbItems.SelectedIndex = value == null ? -1 : IndexOfItem(value);
                    if(canEdit) txtEdit.Text = value ?? string.Empty;
                }
            }

            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public string[] Items
            {
                get
                {
                    string[] value = new string[cmbItems.Items.Count];
                    for(int i = 0; i < value.Length; i++) value[i] = cmbItems.Items[i]?.ToString() ?? string.Empty;
                    return value;
                }
                set
                {
                    //FluentSelect.SelectedIndex 不能超出列表长度，换列表前先清掉选中项。
                    cmbItems.SelectedIndex = -1;
                    cmbItems.Items.Clear();
                    if(value != null) cmbItems.Items.AddRange(value);
                }
            }

            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public bool CanEdit
            {
                get => canEdit;
                set
                {
                    if(canEdit == value) return;
                    canEdit = value;
                    txtEdit.Visible = value;
                    //FluentSelect 只能选不能输入，可编辑时多出一行文本框，窗体高度相应长/缩短。
                    ClientSize = new Size(ClientSize.Width, ClientSize.Height + (value ? EditRowHeight : -EditRowHeight));
                }
            }

            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public int SelectedIndex
            {
                get => cmbItems.SelectedIndex;
                set
                {
                    cmbItems.SelectedIndex = value >= 0 && value < cmbItems.Items.Count ? value : -1;
                    if(canEdit) txtEdit.Text = SelectedItemText;
                }
            }

            private bool canEdit;
            private int EditRowHeight => txtEdit.PreferredHeight + EditMargin;
            private static int EditMargin => 12.DpiZoom();

            /// <summary>当前列表选中项的文本，无选中时为空串（与旧 ComboBox.Text 一致）。</summary>
            private string SelectedItemText
            {
                get
                {
                    int index = cmbItems.SelectedIndex;
                    if(index < 0 || index >= cmbItems.Items.Count) return string.Empty;
                    return cmbItems.Items[index]?.ToString() ?? string.Empty;
                }
            }

            private int IndexOfItem(string text)
            {
                for(int i = 0; i < cmbItems.Items.Count; i++)
                {
                    if(string.Equals(cmbItems.Items[i]?.ToString(), text, StringComparison.OrdinalIgnoreCase)) return i;
                }
                return -1;
            }

            readonly FluentButton btnOK = new FluentButton
            {
                DialogResult = DialogResult.OK,
                Text = ResourceString.OK,
                Primary = true,
                AutoFit = false,
                Width = 88.DpiZoom(),
                Height = 32.DpiZoom()
            };
            readonly FluentButton btnCancel = new FluentButton
            {
                DialogResult = DialogResult.Cancel,
                Text = ResourceString.Cancel,
                AutoFit = false,
                Width = 88.DpiZoom(),
                Height = 32.DpiZoom()
            };
            readonly FluentSelect cmbItems = new FluentSelect
            {
                Dock = DockStyle.Top,
                TabIndex = 0
            };
            readonly TextBox txtEdit = new FluentTextBox
            {
                Dock = DockStyle.Top,
                TabIndex = 1,
                Visible = false
            };

            private void InitializeComponents()
            {
                cmbItems.SelectedIndexChanged += (sender, e) =>
                {
                    //只有从列表里选的时候才把文本同步给输入框（代码赋值的大小写以调用方为准）。
                    if(canEdit && cmbItems.SelectedIndex >= 0) txtEdit.Text = SelectedItemText;
                };
                int inset = 20.DpiZoom();
                var layout = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill, Padding = new Padding(inset), ColumnCount = 1, RowCount = 3
                };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var actions = new FlowLayoutPanel
                {
                    Dock = DockStyle.Fill, AutoSize = true, WrapContents = false,
                    FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, 20.DpiZoom(), 0, 0)
                };
                foreach(Button button in new[] { btnCancel, btnOK })
                {
                    button.MinimumSize = new Size(88, 32).DpiZoom();
                    button.Margin = new Padding(8.DpiZoom(), 0, 0, 0);
                    actions.Controls.Add(button);
                }
                btnOK.TabIndex = 0;
                btnCancel.TabIndex = 1;
                cmbItems.Margin = Padding.Empty;
                //txtEdit 默认不可见，AutoSize 行会收缩为 0，布局与之前一致。
                txtEdit.Margin = new Padding(0, EditMargin, 0, 0);
                layout.Controls.Add(cmbItems, 0, 0);
                layout.Controls.Add(txtEdit, 0, 1);
                layout.Controls.Add(actions, 0, 2);
                Controls.Add(layout);
                //标题条与 1px 窗框由 FluentDialog 占用，正文高度要额外让出这段。
                ClientSize = new Size(440.DpiZoom(), 142.DpiZoom() + CaptionHeight);
            }
        }
    }
}