using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Rmemu.Controls
{
    sealed class AppSettingBox : MyList
    {
        private bool loading;

        public AppSettingBox()
        {
            this.SuspendLayout();
            mliConfigDir.AddCtrs(new Control[] { cmbConfigDir, btnConfigDir });
            mliBackup.AddCtrs(new Control[] { chkBackup, btnBackupDir });
            mliUpdate.AddCtrs(new Control[] { cmbUpdate, btnUpdate });
            mliTopMost.AddCtr(chkTopMost);
            mliProtect.AddCtr(chkProtect);
            mliEngine.AddCtr(cmbEngine);
            mliWinXSortable.AddCtr(chkWinXSortable);
            mliShowFilePath.AddCtr(chkShowFilePath);
            mliOpenMoreRegedit.AddCtr(chkOpenMoreRegedit);
            mliOpenMoreExplorer.AddCtr(chkOpenMoreExplorer);
            mliHideDisabledItems.AddCtr(chkHideDisabledItems);
            mliHideSysStoreItems.AddCtr(chkHideSysStoreItems);
            mliAdvanced.AddCtr(chkAdvanced);
            mliClassicMenu.AddCtr(chkClassicMenu);

            ToolTipBox.SetToolTip(btnUpdate, AppString.Tip.ImmediatelyCheck);
            ToolTipBox.SetToolTip(cmbConfigDir, AppString.Tip.ConfigPath);
            ToolTipBox.SetToolTip(btnConfigDir, AppString.Menu.FileLocation);
            ToolTipBox.SetToolTip(btnBackupDir, AppString.Menu.FileLocation);

            cmbConfigDir.Items.AddRange(new object[] { AppString.Other.AppDataDir, AppString.Other.AppDir });
            cmbEngine.Items.AddRange(AppConfig.EngineUrlsDic.Keys.Cast<object>().ToArray());
            cmbEngine.Items.Add(AppString.Other.CustomEngine);
            cmbUpdate.Items.AddRange(new object[] { AppString.Other.OnceAWeek, AppString.Other.OnceAMonth,
                AppString.Other.OnceASeason, AppString.Other.NeverCheck });

            cmbConfigDir.Width = cmbEngine.Width = cmbUpdate.Width = 168.DpiZoom();

            btnUpdate.MouseDown += (sender, e) =>
            {
                if(e.Button != MouseButtons.Left) return;
                this.Cursor = Cursors.WaitCursor;
                Updater.Update(true);
                this.Cursor = Cursors.Default;
            };
            btnConfigDir.MouseDown += (sender, e) => { if(e.Button == MouseButtons.Left) ExternalProgram.OpenDirectory(AppConfig.ConfigDir); };
            btnBackupDir.MouseDown += (sender, e) => { if(e.Button == MouseButtons.Left) ExternalProgram.OpenDirectory(AppConfig.BackupDir); };
            chkBackup.CheckChanged += () => AppConfig.AutoBackup = chkBackup.Checked;
            chkProtect.CheckChanged += () => AppConfig.ProtectOpenItem = chkProtect.Checked;
            chkWinXSortable.CheckChanged += () => AppConfig.WinXSortable = chkWinXSortable.Checked;
            chkOpenMoreRegedit.CheckChanged += () => AppConfig.OpenMoreRegedit = chkOpenMoreRegedit.Checked;
            chkTopMost.CheckChanged += () =>
            {
                AppConfig.TopMost = chkTopMost.Checked;
                if(this.FindForm() is Form host) host.TopMost = chkTopMost.Checked;
            };
            chkOpenMoreExplorer.CheckChanged += () => AppConfig.OpenMoreExplorer = chkOpenMoreExplorer.Checked;
            chkHideDisabledItems.CheckChanged += () => AppConfig.HideDisabledItems = chkHideDisabledItems.Checked;
            chkHideSysStoreItems.CheckChanged += () => AppConfig.HideSysStoreItems = chkHideSysStoreItems.Checked;
            chkAdvanced.CheckChanged += () => AppConfig.ShowAdvancedTools = chkAdvanced.Checked;
            chkClassicMenu.CheckChanged += () => ChangeClassicMenu();
            chkShowFilePath.CheckChanged += () => AppConfig.ShowFilePath = chkShowFilePath.Checked;
            cmbUpdate.SelectedIndexChanged += (sender, e) => { if(!loading) ChangeUpdateFrequency(); };
            cmbConfigDir.SelectedIndexChanged += (sender, e) => { if(!loading) ChangeConfigDir(); };
            cmbEngine.SelectedIndexChanged += (sender, e) => { if(!loading) ChangeEngineUrl(); };
            this.ResumeLayout();
        }

        readonly MyListItem mliConfigDir = new MyListItem
        {
            Text = AppString.Other.ConfigPath
        };
        readonly FluentSelect cmbConfigDir = new FluentSelect();
        readonly PictureButton btnConfigDir = new PictureButton(AppImage.Open);

        readonly MyListItem mliBackup = new MyListItem
        {
            Text = AppString.Other.AutoBackup
        };
        readonly MyCheckBox chkBackup = new MyCheckBox();
        readonly PictureButton btnBackupDir = new PictureButton(AppImage.Open);

        readonly MyListItem mliUpdate = new MyListItem
        {
            Text = AppString.Other.SetUpdateFrequency
        };
        readonly FluentSelect cmbUpdate = new FluentSelect();
        readonly PictureButton btnUpdate = new PictureButton(AppImage.CheckUpdate);

        readonly MyListItem mliTopMost = new MyListItem
        {
            Text = AppString.Other.TopMost
        };
        readonly MyCheckBox chkTopMost = new MyCheckBox();

        readonly MyListItem mliProtect = new MyListItem
        {
            Text = AppString.Other.ProtectOpenItem
        };
        readonly MyCheckBox chkProtect = new MyCheckBox();

        readonly MyListItem mliEngine = new MyListItem
        {
            Text = AppString.Other.WebSearchEngine
        };
        readonly FluentSelect cmbEngine = new FluentSelect();

        readonly MyListItem mliShowFilePath = new MyListItem
        {
            Text = AppString.Other.ShowFilePath
        };
        readonly MyCheckBox chkShowFilePath = new MyCheckBox();

        readonly MyListItem mliOpenMoreRegedit = new MyListItem
        {
            Text = AppString.Other.OpenMoreRegedit
        };
        readonly MyCheckBox chkOpenMoreRegedit = new MyCheckBox();

        readonly MyListItem mliOpenMoreExplorer = new MyListItem
        {
            Text = AppString.Other.OpenMoreExplorer
        };
        readonly MyCheckBox chkOpenMoreExplorer = new MyCheckBox();

        readonly MyListItem mliHideDisabledItems = new MyListItem
        {
            Text = AppString.Other.HideDisabledItems
        };
        readonly MyCheckBox chkHideDisabledItems = new MyCheckBox();

        readonly MyListItem mliWinXSortable = new MyListItem
        {
            Text = AppString.Other.WinXSortable,
            Visible = WinOsVersion.Current >= WinOsVersion.Win8
        };
        readonly MyCheckBox chkWinXSortable = new MyCheckBox();

        readonly MyListItem mliHideSysStoreItems = new MyListItem
        {
            Text = AppString.Other.HideSysStoreItems,
            Visible = WinOsVersion.Current >= WinOsVersion.Win7
        };
        readonly MyCheckBox chkHideSysStoreItems = new MyCheckBox();

        readonly MyListItem mliAdvanced = new MyListItem
        {
            Text = AppString.Other.ShowAdvancedTools
        };
        readonly MyCheckBox chkAdvanced = new MyCheckBox();

        readonly MyListItem mliClassicMenu = new MyListItem
        {
            Text = AppString.Other.ClassicMenu,
            Visible = Win11MenuMode.IsWindows11
        };
        readonly MyCheckBox chkClassicMenu = new MyCheckBox();

        public override void ClearItems()
        {
            //直接 Controls.Clear() 会跳过基类的 HoveredItem 清理，旧行会继续持有悬停态。
            this.HoveredItem = null;
            this.Controls.Clear();
        }

        public void LoadItems()
        {
            this.AddItems(new[] { mliConfigDir, mliUpdate, mliEngine, mliBackup, mliTopMost, mliProtect, mliShowFilePath,
                mliHideDisabledItems, mliHideSysStoreItems, mliAdvanced, mliClassicMenu,
                mliOpenMoreRegedit, mliOpenMoreExplorer, mliWinXSortable });
            foreach(MyListItem item in this.Controls) item.HasImage = false;
            loading = true;
            try
            {
                cmbConfigDir.SelectedIndex = AppConfig.SaveToAppDir ? 1 : 0;
                cmbUpdate.SelectedIndex = GetUpdateSelectIndex();
                cmbEngine.SelectedIndex = GetEngineSelectIndex();
            }
            finally { loading = false; }
            chkBackup.SetCheckedSilently(AppConfig.AutoBackup);
            chkTopMost.SetCheckedSilently(this.FindForm()?.TopMost ?? AppConfig.TopMost);
            chkProtect.SetCheckedSilently(AppConfig.ProtectOpenItem);
            chkWinXSortable.SetCheckedSilently(AppConfig.WinXSortable);
            chkShowFilePath.SetCheckedSilently(AppConfig.ShowFilePath);
            chkOpenMoreRegedit.SetCheckedSilently(AppConfig.OpenMoreRegedit);
            chkOpenMoreExplorer.SetCheckedSilently(AppConfig.OpenMoreExplorer);
            chkHideDisabledItems.SetCheckedSilently(AppConfig.HideDisabledItems);
            chkHideSysStoreItems.SetCheckedSilently(AppConfig.HideSysStoreItems);
            chkAdvanced.SetCheckedSilently(AppConfig.ShowAdvancedTools);
            chkClassicMenu.SetCheckedSilently(Win11MenuMode.ClassicMenuEnabled);
        }

        /// <summary>Windows 11 经典（完整）右键菜单开关：写注册表并提示重启资源管理器。</summary>
        private void ChangeClassicMenu()
        {
            if(Win11MenuMode.SetClassicMenu(chkClassicMenu.Checked, out string error))
            {
                ExplorerRestarter.Show();
            }
            else
            {
                chkClassicMenu.SetCheckedSilently(!chkClassicMenu.Checked);
                AppMessageBox.Show(error);
            }
        }

        private void ChangeConfigDir()
        {
            string newPath = (cmbConfigDir.SelectedIndex == 0) ? AppConfig.AppDataConfigDir : AppConfig.AppConfigDir;
            if(newPath == AppConfig.ConfigDir) return;
            if(AppMessageBox.Show(AppString.Message.RestartApp, MessageBoxButtons.OKCancel) != DialogResult.OK)
            {
                cmbConfigDir.SelectedIndex = AppConfig.SaveToAppDir ? 1 : 0;
            }
            else
            {
                try
                {
                    DirectoryEx.CopyTo(AppConfig.ConfigDir, newPath);
                    Directory.Delete(AppConfig.ConfigDir, true);
                    SingleInstance.Restart();
                }
                catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException)
                {
                    //配置目录同时装 Backup 与修改记录：搬家失败必须报错并回退选项，不能直接把进程带走。
                    cmbConfigDir.SelectedIndex = AppConfig.SaveToAppDir ? 1 : 0;
                    AppMessageBox.Show(AppString.W("ConfigDirChangeFailed", ex.Message));
                }
            }
        }

        private void ChangeEngineUrl()
        {
            if(cmbEngine.SelectedIndex < 0) return;
            if(cmbEngine.SelectedIndex < cmbEngine.Items.Count - 1)
            {
                AppConfig.EngineUrl = AppConfig.EngineUrlsDic[cmbEngine.Items[cmbEngine.SelectedIndex].ToString()];
            }
            else
            {
                using(InputDialog dlg = new InputDialog())
                {
                    dlg.Text = AppConfig.EngineUrl;
                    dlg.Title = AppString.Other.SetCustomEngine;
                    if(dlg.ShowDialog() == DialogResult.OK) AppConfig.EngineUrl = dlg.Text;
                    loading = true;
                    try { cmbEngine.SelectedIndex = GetEngineSelectIndex(); }
                    finally { loading = false; }
                }
            }
        }

        private void ChangeUpdateFrequency()
        {
            int day = 30;
            switch(cmbUpdate.SelectedIndex)
            {
                case 0:
                    day = 7; break;
                case 2:
                    day = 90; break;
                case 3:
                    day = -1; break;
            }
            AppConfig.UpdateFrequency = day;
        }

        private int GetUpdateSelectIndex()
        {
            int index = 1;
            switch(AppConfig.UpdateFrequency)
            {
                case 7:
                    index = 0; break;
                case 90:
                    index = 2; break;
                case -1:
                    index = 3; break;
            }
            return index;
        }

        private int GetEngineSelectIndex()
        {
            string[] urls = AppConfig.EngineUrlsDic.Values.ToArray();
            for(int i = 0; i < urls.Length; i++)
            {
                if(AppConfig.EngineUrl.Equals(urls[i])) return i;
            }
            return cmbEngine.Items.Count - 1;
        }
    }
}
