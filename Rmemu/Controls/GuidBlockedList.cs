using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Methods;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace Rmemu.Controls
{
    sealed class GuidBlockedList : MyList
    {
        public const string HKLMBLOCKED = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";
        public const string HKCUBLOCKED = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";
        public static readonly string[] BlockedPaths = { HKLMBLOCKED, HKCUBLOCKED };

        public void LoadItems()
        {
            this.AddNewItem();
            this.LoadBlockedItems();
        }

        private void LoadBlockedItems()
        {
            List<string> values = new List<string>();
            foreach(string path in BlockedPaths)
            {
                using(RegistryKey key = RegistryEx.GetRegistryKey(path))
                {
                    if(key == null) continue;
                    foreach(string value in key.GetValueNames())
                    {
                        if(values.Contains(value, StringComparer.OrdinalIgnoreCase)) continue;
                        this.AddItem(new GuidBlockedItem(value));
                        values.Add(value);
                    }
                }
            }
        }

        private void AddNewItem()
        {
            NewItem newItem = new NewItem(AppString.Other.AddGuidBlockedItem);
            this.AddItem(newItem);
            newItem.AddNewItem += () =>
            {
                using(InputDialog dlg = new InputDialog { Title = AppString.Dialog.InputGuid })
                {
                    if(GuidEx.TryParse(Clipboard.GetText(), out Guid guid)) dlg.Text = guid.ToString();
                    if(dlg.ShowDialog() != DialogResult.OK) return;
                    if(GuidEx.TryParse(dlg.Text, out guid))
                    {
                        string value = guid.ToString("B");
                        for(int i = 1; i < Controls.Count; i++)
                        {
                            if(((GuidBlockedItem)Controls[i]).Guid.Equals(guid))
                            {
                                AppMessageBox.Show(AppString.Message.HasBeenAdded);
                                return;
                            }
                        }
                        //先写当前用户（不需要管理员）；系统级写入只作为尽力而为。
                        string error = null;
                        if(!ChangeHistory.TrySetRegistryValue(AppString.W("BlockGuidDesc", value), HKCUBLOCKED, value, "", RegistryValueKind.String, out error))
                        {
                            AppMessageBox.Show(error);
                            return;
                        }
                        bool machine = ChangeHistory.TrySetRegistryValue(AppString.W("BlockGuidDesc", value), HKLMBLOCKED, value, "", RegistryValueKind.String, out _);
                        this.InsertItem(new GuidBlockedItem(value), 1);
                        ExplorerRestarter.Show();
                        if(!machine) AppMessageBox.Show(AppString.W("BlockedForCurrentUser"));
                    }
                    else AppMessageBox.Show(AppString.Message.MalformedGuid);
                }
            };
        }
    }
}