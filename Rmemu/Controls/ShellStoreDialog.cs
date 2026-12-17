using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Rmemu.Controls
{
    sealed class ShellStoreDialog : CommonDialog
    {
        public string[] SelectedKeyNames { get; private set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Func<string, bool> Filter { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string ShellPath { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool IsReference { get; set; }

        public override void Reset() { }

        protected override bool RunDialog(IntPtr hwndOwner)
        {
            using(ShellStoreForm frm = new ShellStoreForm(this.ShellPath, this.Filter, this.IsReference))
            {
                frm.TopMost = AppConfig.TopMost;
                bool flag = frm.ShowDialog() == DialogResult.OK;
                if(flag) this.SelectedKeyNames = frm.SelectedKeyNames;
                return flag;
            }
        }

        public sealed class ShellStoreForm : FluentDialog
        {
            public string ShellPath { get; private set; }
            public Func<string, bool> Filter { get; private set; }
            public string[] SelectedKeyNames { get; private set; }

            public ShellStoreForm(string shellPath, Func<string, bool> filter, bool isReference)
            {
                this.SuspendLayout();
                this.Filter = filter;
                this.ShellPath = shellPath;
                this.AcceptButton = btnOK;
                this.CancelButton = btnCancel;
                this.MinimumSize = this.Size = new Size(652.DpiZoom(), 422.DpiZoom() + CaptionHeight);
                this.Text = isReference ? AppString.Dialog.CheckReference : AppString.Dialog.CheckCopy;
                btnOK.Click += (sender, e) => GetSelectedItems();
                chkSelectAll.Click += (sender, e) =>
                {
                    bool flag = chkSelectAll.Checked;
                    foreach(StoreShellItem item in list.Controls)
                    {
                        item.IsSelected = flag;
                    }
                };
                list.Owner = listBox;
                InitializeComponents();
                LoadItems(isReference);
                this.ResumeLayout();
            }

            readonly MyList list = new MyList();
            readonly MyListBox listBox = new MyListBox();
            readonly Panel pnlBorder = new Panel
            {
                BackColor = Color.FromArgb(200, 200, 200)
            };
            readonly FluentButton btnOK = new FluentButton
            {
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                DialogResult = DialogResult.OK,
                Text = ResourceString.OK,
                Primary = true,
                AutoFit = false,
                Width = 88.DpiZoom(),
                Height = 32.DpiZoom()
            };
            readonly FluentButton btnCancel = new FluentButton
            {
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                DialogResult = DialogResult.Cancel,
                Text = ResourceString.Cancel,
                AutoFit = false,
                Width = 88.DpiZoom(),
                Height = 32.DpiZoom()
            };
            readonly FluentCheckBox chkSelectAll = new FluentCheckBox
            {
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
                Text = AppString.Dialog.SelectAll,
                Cursor = Cursors.Hand
            };

            private void InitializeComponents()
            {
                this.Controls.AddRange(new Control[] { listBox, pnlBorder, btnOK, btnCancel, chkSelectAll });
                int a = 20.DpiZoom();
                listBox.Location = new Point(a, a + CaptionHeight);//正文从标题条下方开始
                pnlBorder.Location = new Point(a - 1, a - 1 + CaptionHeight);
                btnOK.Top = btnCancel.Top = this.ClientSize.Height - btnCancel.Height - a;
                chkSelectAll.Top = btnCancel.Top + (btnCancel.Height - chkSelectAll.Height) / 2;
                btnCancel.Left = this.ClientSize.Width - btnCancel.Width - a;
                btnOK.Left = btnCancel.Left - btnOK.Width - a;
                chkSelectAll.Left = a;
                this.OnResize(null);
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                listBox.Width = ClientSize.Width - 2 * listBox.Left;
                //下方间距与左右一致（listBox.Left == a），标题条占位不算在间距里。
                listBox.Height = btnOK.Top - listBox.Top - listBox.Left;
                pnlBorder.Width = listBox.Width + 2;
                pnlBorder.Height = listBox.Height + 2;
            }

            private void LoadItems(bool isReference)
            {
                using(var shellKey = RegistryEx.GetRegistryKey(ShellPath))
                {
                    if(shellKey == null) return;
                    foreach(string itemName in shellKey.GetSubKeyNames())
                    {
                        if(Filter != null && !Filter(itemName)) continue;
                        string regPath = $@"{ShellPath}\{itemName}";
                        StoreShellItem item = new StoreShellItem(regPath, isReference);
                        item.SelectedChanged += () =>
                        {
                            foreach(StoreShellItem shellItem in list.Controls)
                            {
                                if(!shellItem.IsSelected)
                                {
                                    chkSelectAll.Checked = false;
                                    return;
                                }
                            }
                            chkSelectAll.Checked = true;
                        };
                        list.AddItem(item);
                    }
                }
            }

            private void GetSelectedItems()
            {
                List<string> names = new List<string>();
                foreach(StoreShellItem item in list.Controls)
                    if(item.IsSelected) names.Add(item.KeyName);
                this.SelectedKeyNames = names.ToArray();
            }
        }
    }

    sealed class StoreShellItem : ShellItem
    {
        public StoreShellItem(string regPath, bool isPublic, bool isSelect = true) : base(regPath)
        {
            this.IsPublic = isPublic;
            if(isSelect)
            {
                this.ContextMenuStrip = null;
                this.AddCtr(chkSelected);
                ChkVisible.Visible = BtnShowMenu.Visible = BtnSubItems.Visible = false;
                this.MouseClick += (sender, e) => chkSelected.Checked = !chkSelected.Checked;
                chkSelected.CheckedChanged += (sender, e) => SelectedChanged?.Invoke();
            }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool IsPublic { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool IsSelected
        {
            get => chkSelected.Checked;
            set => chkSelected.Checked = value;
        }

        readonly CheckBox chkSelected = new FluentCheckBox
        {
            Cursor = Cursors.Hand
        };

        public Action SelectedChanged;

        public override void DeleteMe()
        {
            if(IsPublic && AppMessageBox.Show(AppString.Message.ConfirmDeleteReferenced,
                MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            base.DeleteMe();
        }
    }
}