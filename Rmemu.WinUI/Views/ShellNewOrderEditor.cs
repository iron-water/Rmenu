using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Workspace;
using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

internal static class ShellNewOrderEditor
{
    internal static async Task<bool> ShowAsync(XamlRoot root)
    {
        var order = await Task.Run(ShellNewOrder.Read);
        bool editable = order.ReadOnlyReason == null;
        string status = order.Locked switch
        {
            true => Pick("已锁定", "Locked"),
            false => Pick("未锁定", "Unlocked"),
            _ => Pick("无法确定锁定状态", "Lock status unavailable")
        };
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = status + " · " + Pick($"当前用户 · {order.Items.Count} 项", $"Current user · {order.Items.Count} items"),
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = order.ReadOnlyReason ?? Pick("选择项目后可在同一分隔区内上下移动。文件夹与库固定。保存后可在修改记录中一次撤销所有移动。",
                "Select an item to move it within its section. Folders and libraries stay fixed. Undo all moves together in Change history."),
            TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
        });
        var items = new ObservableCollection<string>(order.Items);
        var list = new ListView
        {
            ItemsSource = items, MaxHeight = 260, SelectionMode = ListViewSelectionMode.Single,
            Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible
        };
        AutomationProperties.SetName(list, Pick("已保存的新建菜单顺序", "Saved New menu order"));
        content.Children.Add(list);
        var up = new Button { Content = Pick("上移", "Move up"), IsEnabled = false };
        var down = new Button { Content = Pick("下移", "Move down"), IsEnabled = false };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(up);
        buttons.Children.Add(down);
        if(editable) content.Children.Add(buttons);
        content.Children.Add(new TextBlock
        {
            Text = order.Path + " · Classes", TextWrapping = TextWrapping.Wrap, FontSize = 12, IsTextSelectionEnabled = true
        });
        var notice = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        content.Children.Add(notice);
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = Pick("新建菜单顺序", "New menu order"),
            Content = new ScrollViewer { Content = content, MaxHeight = 490 },
            PrimaryButtonText = editable ? Pick("保存顺序", "Save order") : "",
            IsPrimaryButtonEnabled = false, CloseButtonText = editable ? Pick("取消", "Cancel") : Pick("关闭", "Close"),
            DefaultButton = ContentDialogButton.Close
        };
        void Refresh()
        {
            up.IsEnabled = order.CanMove(list.SelectedIndex, -1);
            down.IsEnabled = order.CanMove(list.SelectedIndex, 1);
            dialog.IsPrimaryButtonEnabled = order.HasChanges;
        }
        void Move(int direction)
        {
            int index = list.SelectedIndex;
            if(!order.Move(index, direction)) return;
            items.Move(index, index + direction);
            list.SelectedIndex = index + direction;
            list.ScrollIntoView(items[list.SelectedIndex]);
            Refresh();
        }
        if(editable)
        {
            list.SelectionChanged += (_, _) => Refresh();
            up.Click += (_, _) => Move(-1);
            down.Click += (_, _) => Move(1);
        }
        bool saved = false;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if(!editable || !order.HasChanges) { args.Cancel = true; return; }
            var deferral = args.GetDeferral();
            try
            {
                list.IsEnabled = up.IsEnabled = down.IsEnabled = false;
                saved = await Task.Run(order.Save);
            }
            catch(Exception ex)
            {
                args.Cancel = true;
                notice.Message = ex.Message;
                notice.IsOpen = true;
            }
            finally
            {
                list.IsEnabled = true;
                Refresh();
                deferral.Complete();
            }
        };
        await dialog.ShowInWindowAsync();
        return saved;
    }
}
