using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.IO;
using System.Windows.Forms;

namespace Rmemu.Controls
{
    sealed class SendToList : MyList
    {
        private static readonly string SendToPath = Environment.ExpandEnvironmentVariables(@"%AppData%\Microsoft\Windows\SendTo");
        private static readonly string DefaultSendToPath = Environment.ExpandEnvironmentVariables(@"%SystemDrive%\Users\Default\AppData\Roaming\Microsoft\Windows\SendTo");

        public void LoadItems()
        {
            if(Directory.Exists(SendToPath))
            foreach(string path in Directory.GetFileSystemEntries(SendToPath))
            {
                if(Path.GetFileName(path).ToLowerInvariant() == "desktop.ini") continue;
                this.AddItem(new SendToItem(path));
            }
            this.SortItemByText();
            this.AddNewItem();
            this.AddDirItem();
            this.AddItem(new VisibleRegRuleItem(VisibleRegRuleItem.SendToDrive));
            this.AddItem(new VisibleRegRuleItem(VisibleRegRuleItem.DeferBuildSendTo));
        }

        private void AddNewItem()
        {
            NewItem newItem = new NewItem();
            this.InsertItem(newItem, 0);
            newItem.AddNewItem += () =>
            {
                using(NewLnkFileDialog dlg = new NewLnkFileDialog())
                {
                    dlg.FileFilter = $"{AppString.Dialog.Program}|*.exe;*.bat;*.cmd;*.vbs;*.vbe;*.js;*.jse;*.wsf";
                    if(dlg.ShowDialog() != DialogResult.OK) return;
                    string lnkPath = $@"{SendToPath}\{ObjectPath.RemoveIllegalChars(dlg.ItemText)}.lnk";
                    lnkPath = ObjectPath.GetNewPathWithIndex(lnkPath, ObjectPath.PathType.File);
                    using(ShellLink shellLink = new ShellLink(lnkPath))
                    {
                        shellLink.TargetPath = dlg.ItemFilePath;
                        shellLink.WorkingDirectory = Path.GetDirectoryName(dlg.ItemFilePath);
                        shellLink.Arguments = dlg.Arguments;
                        shellLink.Save();
                    }
                    DesktopIni.SetLocalizedFileNames(lnkPath, dlg.ItemText);
                    this.InsertItem(new SendToItem(lnkPath), 2);
                }
            };
        }

        private void AddDirItem()
        {
            MyListItem item = new MyListItem
            {
                Text = Path.GetFileNameWithoutExtension(SendToPath),
                Image = (ResourceIcon.GetFolderIcon(SendToPath)?.ToBitmap()) ?? AppImage.NotFound
            };
            PictureButton btnPath = new PictureButton(AppImage.Open);
            ToolTipBox.SetToolTip(btnPath, AppString.Menu.FileLocation);
            btnPath.MouseDown += (sender, e) => ExternalProgram.OpenDirectory(SendToPath);
            item.AddCtr(btnPath);
            this.InsertItem(item, 1);
            item.ContextMenuStrip = new FluentMenu();
            ToolStripMenuItem tsiRestoreDefault = new ToolStripMenuItem(AppString.Menu.RestoreDefault);
            item.ContextMenuStrip.Items.Add(tsiRestoreDefault);
            tsiRestoreDefault.Enabled = Directory.Exists(DefaultSendToPath) && Directory.Exists(SendToPath);
            tsiRestoreDefault.Click += (sender, e) =>
            {
                if(AppMessageBox.Show(AppString.Message.RestoreDefault, MessageBoxButtons.OKCancel) == DialogResult.OK)
                {
                    //目录删除不可撤销：失败也不能把异常抛进点击事件里。
                    try
                    {
                        File.SetAttributes(SendToPath, FileAttributes.Normal);
                        Directory.Delete(SendToPath, true);
                        Directory.CreateDirectory(SendToPath);
                        //Default 目录带 ReadOnly/System，不能原样套到用户目录上，否则新建 lnk 会写入失败。
                        File.SetAttributes(SendToPath, File.GetAttributes(DefaultSendToPath) & FileAttributes.Hidden);
                        foreach(string srcPath in Directory.GetFiles(DefaultSendToPath))
                        {
                            string dstPath = $@"{SendToPath}\{Path.GetFileName(srcPath)}";
                            File.Copy(srcPath, dstPath, true);
                        }
                        ContextGuard.NoteOwnFiles(SendToPath);
                        this.ClearItems();
                        this.LoadItems();
                    }
                    catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException)
                    {
                        AppMessageBox.Show(ex.Message);
                    }
                }
            };
        }
    }
}