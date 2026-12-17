using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Controls.Interfaces;
using Rmemu.Methods;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows.Forms;
using System.Xml;

namespace Rmemu.Controls
{
    sealed class ShellNewList : MyList
    {
        public const string ShellNewPath = @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Discardable\PostSetup\ShellNew";

        public ShellNewSeparator Separator;

        public void LoadItems()
        {
            this.AddNewItem();
            this.AddItem(new ShellNewLockItem(this));
            Separator = new ShellNewSeparator();
            this.AddItem(Separator);
            if(ShellNewLockItem.IsLocked) this.LoadLockItems();
            else this.LoadUnlockItems();
        }

        /// <summary>直接扫描所有扩展名</summary>
        private void LoadUnlockItems()
        {
            List<string> extensions = new List<string> { "Folder" };//文件夹
            using(RegistryKey root = Registry.ClassesRoot)
            {
                extensions.AddRange(Array.FindAll(root.GetSubKeyNames(), keyName => keyName.StartsWith(".")));
                if(WinOsVersion.Current < WinOsVersion.Win10) extensions.Add("Briefcase");//公文包(Win10没有)
                this.LoadItems(extensions);
            }
        }

        /// <summary>根据ShellNewPath的Classes键值扫描</summary>
        private void LoadLockItems()
        {
            string[] extensions = (string[])Registry.GetValue(ShellNewPath, "Classes", null);
            this.LoadItems(extensions.ToList());
        }

        private void LoadItems(List<string> extensions)
        {
            foreach(string extension in ShellNewItem.UnableSortExtensions)
            {
                if(extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                {
                    extensions.Remove(extension);
                    extensions.Insert(0, extension);
                }
            }
            using(RegistryKey root = Registry.ClassesRoot)
            {
                foreach(string extension in extensions)
                {
                    using(RegistryKey extKey = root.OpenSubKey(extension))
                    {
                        string defalutOpenMode = extKey?.GetValue("")?.ToString();
                        if(string.IsNullOrEmpty(defalutOpenMode) || defalutOpenMode.Length > 255) continue;
                        using(RegistryKey openModeKey = root.OpenSubKey(defalutOpenMode))
                        {
                            if(openModeKey == null) continue;
                            string value1 = openModeKey.GetValue("FriendlyTypeName")?.ToString();
                            string value2 = openModeKey.GetValue("")?.ToString();
                            value1 = ResourceString.GetDirectString(value1);
                            if(value1.IsNullOrWhiteSpace() && value2.IsNullOrWhiteSpace()) continue;
                        }
                        using(RegistryKey tKey = extKey.OpenSubKey(defalutOpenMode))
                        {
                            foreach(string part in ShellNewItem.SnParts)
                            {
                                string snPart = part;
                                if(tKey != null) snPart = $@"{defalutOpenMode}\{snPart}";
                                using(RegistryKey snKey = extKey.OpenSubKey(snPart))
                                {
                                    if(ShellNewItem.EffectValueNames.Any(valueName => snKey?.GetValue(valueName) != null))
                                    {
                                        ShellNewItem item = new ShellNewItem(this, snKey.Name);
                                        if(item.BeforeSeparator)
                                        {
                                            int index2 = this.GetItemIndex(Separator);
                                            this.InsertItem(item, index2);
                                        }
                                        else
                                        {
                                            this.AddItem(item);
                                        }
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        public void MoveItem(ShellNewItem shellNewItem, bool isUp)
        {
            int index = this.GetItemIndex(shellNewItem);
            index += isUp ? -1 : 1;
            if(index == this.Controls.Count) return;
            Control ctr = this.Controls[index];
            if(ctr is ShellNewItem item && item.CanSort)
            {
                this.SetItemIndex(shellNewItem, index);
                this.SaveSorting();
            }
        }

        public void SaveSorting()
        {
            List<string> extensions = new List<string>();
            for(int i = 2; i < this.Controls.Count; i++)
            {
                if(Controls[i] is ShellNewItem item)
                {
                    extensions.Add(item.Extension);
                }
            }
            ShellNewLockItem.UnLock();
            RegistryEx.SetValue(ShellNewPath, "Classes", extensions.ToArray(), RegistryValueKind.MultiString);
            ShellNewLockItem.Lock();
        }

        private void AddNewItem()
        {
            NewItem newItem = new NewItem();
            this.AddItem(newItem);
            newItem.AddNewItem += () =>
            {
                using(FileExtensionDialog dlg = new FileExtensionDialog())
                {
                    if(dlg.ShowDialog() != DialogResult.OK) return;
                    string extension = dlg.Extension;
                    if(extension == ".") return;
                    string openMode = FileExtension.GetOpenMode(extension);
                    if(string.IsNullOrEmpty(openMode))
                    {
                        if(AppMessageBox.Show(AppString.Message.NoOpenModeExtension,
                            MessageBoxButtons.OKCancel) == DialogResult.OK)
                        {
                            ExternalProgram.ShowOpenWithDialog(extension);
                        }
                        return;
                    }
                    foreach(Control ctr in this.Controls)
                    {
                        if(ctr is ShellNewItem item)
                        {
                            if(item.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase))
                            {
                                AppMessageBox.Show(AppString.Message.HasBeenAdded);
                                return;
                            }
                        }
                    }

                    using(RegistryKey root = Registry.ClassesRoot)
                    using(RegistryKey exKey = root.OpenSubKey(extension, true))
                    using(RegistryKey snKey = exKey.CreateSubKey("ShellNew", true))
                    {
                        string defaultOpenMode = exKey.GetValue("")?.ToString();
                        if(string.IsNullOrEmpty(defaultOpenMode)) exKey.SetValue("", openMode);

                        byte[] bytes = GetWebShellNewData(extension);
                        if(bytes != null) snKey.SetValue("Data", bytes, RegistryValueKind.Binary);
                        else snKey.SetValue("NullFile", "", RegistryValueKind.String);

                        ShellNewItem item = new ShellNewItem(this, snKey.Name);
                        this.AddItem(item);
                        item.Focus();
                        if(item.ItemText.IsNullOrWhiteSpace())
                        {
                            item.ItemText = FileExtension.GetExtentionInfo(FileExtension.AssocStr.FriendlyDocName, extension);
                        }
                        if(ShellNewLockItem.IsLocked) this.SaveSorting();
                    }
                }
            };
        }

        private static byte[] GetWebShellNewData(string extension)
        {
            string apiUrl = AppConfig.GithubShellNewApi;
            using(UAWebClient client = new UAWebClient())
            {
                XmlDocument doc = client.GetWebJsonToXml(apiUrl);
                if(doc == null) return null;
                foreach(XmlNode node in doc.FirstChild.ChildNodes)
                {
                    XmlNode nameXN = node.SelectSingleNode("name");
                    string str = Path.GetExtension(nameXN.InnerText);
                    if(string.Equals(str, extension, StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            string dirUrl = AppConfig.GithubShellNewRawDir;
                            string fileUrl = $"{dirUrl}/{nameXN.InnerText}";
                            return client.DownloadData(fileUrl);
                        }
                        catch { return null; }
                    }
                }
                return null;
            }
        }

        public sealed class ShellNewLockItem : MyListItem, IChkVisibleItem, IBtnShowMenuItem, ITsiWebSearchItem, ITsiRegPathItem
        {
            public ShellNewLockItem(ShellNewList list)
            {
                this.Owner = list;
                this.Image = AppImage.Lock;
                this.Text = AppString.Other.LockNewMenu;
                BtnShowMenu = new MenuButton(this);
                ChkVisible = new VisibleCheckBox(this) { Checked = IsLocked };
                ToolTipBox.SetToolTip(ChkVisible, AppString.Tip.LockNewMenu);
                TsiSearch = new WebSearchMenuItem(this);
                TsiRegLocation = new RegLocationMenuItem(this);
            }

            protected override void BuildContextMenu()
            {
                this.ContextMenuStrip.Items.AddRange(new ToolStripItem[]
                    { TsiSearch, new ToolStripSeparator(), TsiRegLocation });
            }

            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public MenuButton BtnShowMenu { get; set; }
            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public WebSearchMenuItem TsiSearch { get; set; }
            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public RegLocationMenuItem TsiRegLocation { get; set; }
            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public VisibleCheckBox ChkVisible { get; set; }
            public ShellNewList Owner { get; private set; }

            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public bool ItemVisible
            {
                get => IsLocked;
                set
                {
                    if(value) Owner.SaveSorting();
                    else UnLock();
                    foreach(Control ctr in Owner.Controls)
                    {
                        if(ctr is ShellNewItem item)
                        {
                            item.SetSortabled(value);
                        }
                    }
                }
            }

            public string SearchText => Text;
            public string RegPath => ShellNewPath;
            public string ValueName => "Classes";

            private static readonly SecurityIdentifier Everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);

            public static bool IsLocked
            {
                get
                {
                    using(RegistryKey key = RegistryEx.GetRegistryKey(ShellNewPath))
                    {
                        if(key == null) return false;
                        RegistrySecurity rs = key.GetAccessControl();
                        // 按 SID 判定，不按本地化显示名（德语/法语系统的 Everyone 不是 "Everyone"）。
                        foreach(RegistryAccessRule rar in rs.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                        {
                            if(rar.AccessControlType == AccessControlType.Deny && Everyone.Equals(rar.IdentityReference)) return true;
                        }
                    }
                    return false;
                }
            }

            public static void Lock()
            {
                using(RegistryKey key = RegistryEx.GetRegistryKey(ShellNewPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions))
                {
                    if(key == null) return;
                    // SetAccessControl 是整份替换语义：必须在现有 DACL 上追加 Deny，
                    // 否则会把用户/Administrators/SYSTEM 的允许规则全部抹掉，之后连自己都读不回这个键。
                    RegistrySecurity rs = key.GetAccessControl();
                    foreach(RegistryAccessRule existing in rs.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                    {
                        if(existing.AccessControlType == AccessControlType.Deny && Everyone.Equals(existing.IdentityReference)) return;
                    }
                    rs.AddAccessRule(new RegistryAccessRule(Everyone, RegistryRights.Delete | RegistryRights.WriteKey, AccessControlType.Deny));
                    key.SetAccessControl(rs);
                }
            }

            public static void UnLock()
            {
                using(RegistryKey key = RegistryEx.GetRegistryKey(ShellNewPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions))
                {
                    if(key == null) return;
                    RegistrySecurity rs = key.GetAccessControl();
                    foreach(RegistryAccessRule rar in rs.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                    {
                        if(rar.AccessControlType == AccessControlType.Deny && Everyone.Equals(rar.IdentityReference))
                        {
                            rs.RemoveAccessRule(rar);
                        }
                    }
                    key.SetAccessControl(rs);
                }
            }
        }

        public sealed class ShellNewSeparator : MyListItem
        {
            public ShellNewSeparator()
            {
                this.Text = AppString.Other.Separator;
                this.HasImage = false;
            }
        }
    }
}