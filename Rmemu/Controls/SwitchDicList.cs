using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace Rmemu.Controls
{
    class SwitchDicList : MyList
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool UseUserDic { get; set; }

        public virtual void LoadItems()
        {
            this.AddSwitchItem();
        }

        public void AddSwitchItem()
        {
            SwitchDicItem item = new SwitchDicItem { UseUserDic = this.UseUserDic };
            item.UseDicChanged += () =>
            {
                this.UseUserDic = item.UseUserDic;
                this.ClearItems();
                this.LoadItems();
            };
            this.AddItem(item);
        }
    }

    sealed class SwitchDicItem : MyListItem
    {
        private bool synchronizing;

        public SwitchDicItem()
        {
            this.Text = AppString.Other.SwitchDictionaries;
            this.AddCtr(cmbDic);
            cmbDic.Items.AddRange(new object[] { AppString.Other.WebDictionaries, AppString.Other.UserDictionaries });
            cmbDic.SelectedIndexChanged += (sender, e) =>
            {
                if(synchronizing) return;
                this.Focus();
                this.UseUserDic = cmbDic.SelectedIndex == 1;
            };
        }

        private bool? useUserDic = null;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool UseUserDic
        {
            get => useUserDic == true;
            set
            {
                if(useUserDic == value) return;
                bool flag = useUserDic == null;
                useUserDic = value;
                this.Image = this.UseUserDic ? AppImage.User : AppImage.Web;
                synchronizing = true;
                try { cmbDic.SelectedIndex = value ? 1 : 0; }
                finally { synchronizing = false; }
                if(!flag) UseDicChanged?.Invoke();
            }
        }

        public Action UseDicChanged;

        readonly FluentSelect cmbDic = new FluentSelect
        {
            Width = 132.DpiZoom()
        };
    }
}
