using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.System;
using Windows.UI.Core;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

internal static partial class ShortcutEditor
{
    private static async Task<Request> ChooseAsync(XamlRoot root, Inventory source, string selectedPath, string status)
    {
        bool winX = source.WinX;
        bool checking = WindowDialog.InspectAndDismiss != null;
        string title = winX ? Pick("管理 Win + X 菜单", "Manage Win + X") : Pick("管理发送到菜单", "Manage Send to");
        var rows = source.Rows;
        string Label(MenuEntry item)
        {
            string label = source.IsGroup(item) ? $"[ {item.Title} ]" : (winX ? "    " : "") + item.Title;
            if(item.Enabled == false) label += Pick(" · 已隐藏", " · Hidden");
            if(!ShortcutMenu.CanManage(item)) label += Pick(" · 只读", " · Read-only");
            return label;
        }
        var list = new ListView
        {
            ItemsSource = rows.Select(Label).ToArray(), SelectionMode = ListViewSelectionMode.Single,
            MaxHeight = Math.Clamp(root.Size.Height - 385, 108, 250),
            Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible
        };
        AutomationProperties.SetName(list, title);
        AutomationProperties.SetHelpText(list, Pick("按 F2 编辑，按 Alt + Enter 打开系统属性。", "Press F2 to edit or Alt + Enter for Windows properties."));
        var panel = new StackPanel { Spacing = 8 };
        var dialog = Dialog(root, title, panel);
        var detail = Detail("");
        var actions = new Dictionary<Operation, Control>();
        var menu = new MenuFlyout();
        Request request = null;
        MenuEntry Selected() => list.SelectedIndex >= 0 ? rows[list.SelectedIndex] : null;
        void Select(Operation action)
        {
            if(checking || request != null || !actions.TryGetValue(action, out var control) || !control.IsEnabled) return;
            var row = Selected();
            request = new Request(action, row, source.GroupOf(row));
            dialog.Hide();
        }
        Button ActionButton(Operation action, string text, string key)
        {
            var button = Command(text);
            ToolTipService.SetToolTip(button, text + "  " + key);
            AutomationProperties.SetAcceleratorKey(button, key);
            button.Click += (_, _) => Select(action);
            actions.Add(action, button);
            return button;
        }
        MenuFlyoutItem AddAction(Operation action, string text, string key = "")
        {
            var item = new MenuFlyoutItem { Text = text, KeyboardAcceleratorTextOverride = key };
            item.Click += (_, _) => Select(action);
            menu.Items.Add(item);
            actions.Add(action, item);
            return item;
        }
        var add = ActionButton(Operation.Add, Pick("添加快捷方式…", "Add shortcut…"), "Ctrl+N");
        var edit = ActionButton(Operation.Edit, Pick("编辑…", "Edit…"), "F2");
        var more = Command(Pick("更多操作…", "More actions…"));
        more.Flyout = menu;
        if(!string.IsNullOrEmpty(status)) panel.Children.Add(Detail(status));
        if(source.Restriction != null) panel.Children.Add(Detail(source.Restriction));
        if(winX)
        {
            var newGroup = ActionButton(Operation.NewGroup, Pick("新建分组…", "New group…"), "Ctrl+Shift+N");
            panel.Children.Add(Pair(add, newGroup));
            if(source.Groups.Length == 0 && source.Restriction == null)
                panel.Children.Add(Detail(Pick("请先新建分组。", "Create a group first.")));
        }
        else panel.Children.Add(add);
        panel.Children.Add(list);
        panel.Children.Add(Pair(edit, more));
        if(source.Sortable)
        {
            var up = ActionButton(Operation.MoveUp, Pick("上移", "Move up"), "Alt+↑");
            var down = ActionButton(Operation.MoveDown, Pick("下移", "Move down"), "Alt+↓");
            panel.Children.Add(Pair(up, down));
        }
        else if(winX && source.Restriction == null)
            panel.Children.Add(Detail(Pick("可在设置中允许调整 Win + X 菜单顺序。", "Enable Win + X reordering in Settings to move items.")));
        panel.Children.Add(detail);
        if(winX)
        {
            AddAction(Operation.ChangeGroup, Pick("移到其他分组…", "Move to another group…"));
            if(source.Sortable) AddAction(Operation.Sort, Pick("为此分组重新编号…", "Renumber this group…"));
        }
        AddAction(Operation.Rename, Pick("重命名…", "Rename…"));
        var toggle = AddAction(Operation.Toggle, "");
        AddAction(Operation.Properties, Pick("系统属性", "Windows properties"), "Alt+Enter");
        AddAction(Operation.Locate, Pick("在资源管理器中选中", "Select in File Explorer"));
        menu.Items.Add(new MenuFlyoutSeparator());
        AddAction(Operation.Restore, winX ? Pick("还原此分组…", "Restore this group…") : Pick("还原发送到默认项…", "Restore Send to defaults…"));
        AddAction(Operation.Delete, Pick("删除…", "Delete…"), "Del");

        void Refresh()
        {
            var row = Selected();
            bool writable = !checking && source.Restriction == null;
            bool managed = writable && row != null && ShortcutMenu.CanManage(row);
            bool group = source.IsGroup(row);
            string name = source.GroupOf(row);
            bool knownGroup = managed && winX && source.Groups.Contains(name, Names);
            bool Neighbor(int direction)
            {
                int index = list.SelectedIndex + direction;
                return knownGroup && !group && index >= 0 && index < rows.Length && !source.IsGroup(rows[index])
                    && Names.Equals(source.GroupOf(rows[index]), name) && ShortcutMenu.CanManage(rows[index]);
            }
            foreach(var (action, control) in actions)
            {
                control.IsEnabled = action switch
                {
                    Operation.Add => writable && (!winX || source.Groups.Length != 0),
                    Operation.NewGroup => writable && winX,
                    Operation.ChangeGroup => knownGroup && !group && source.Groups.Length > 1,
                    Operation.MoveUp => Neighbor(-1),
                    Operation.MoveDown => Neighbor(1),
                    Operation.Sort => knownGroup,
                    Operation.Restore => winX ? knownGroup && group : writable,
                    Operation.Toggle => managed && row.CanToggle,
                    Operation.Delete => managed && (winX || Names.Equals(Path.GetExtension(row.Source), ".lnk") || FileVisibility.IsRecipient(row.Source)),
                    _ => managed
                };
            }
            toggle.Text = row?.Enabled == false ? Pick("显示…", "Show…") : Pick("隐藏…", "Hide…");
            more.IsEnabled = menu.Items.OfType<MenuFlyoutItem>().Any(item => item.IsEnabled);
            detail.Text = row == null ? rows.Length == 0 ? Pick("此菜单中还没有项目。", "This menu is empty.")
                : Pick("请选择一个项目。", "Select an item.") : row.Source;
            if(row != null && source.Restriction == null && !ShortcutMenu.CanManage(row))
                detail.Text += "\n" + (row.ReadOnlyReason ?? Pick("无法安全地修改此项目。", "This item cannot be changed safely."));
        }
        list.SelectionChanged += (_, _) => Refresh();
        if(rows.Length != 0)
            list.SelectedIndex = selectedPath == null ? 0 : Array.FindIndex(rows, item => Names.Equals(item.Source, selectedPath));
        Refresh();
        dialog.Opened += (_, _) =>
        {
            if(checking || rows.Length == 0) return;
            if(list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
            list.Focus(FocusState.Programmatic);
        };
        static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
        // Creation is available even when the list is empty. Restrict item commands to the list's focus scope.
        panel.PreviewKeyDown += (_, args) =>
        {
            if(checking || args.Handled || args.Key != VirtualKey.N || !Down(VirtualKey.Control) || Down(VirtualKey.Menu)) return;
            bool createGroup = Down(VirtualKey.Shift);
            if(createGroup && !winX) return;
            args.Handled = true;
            if(!args.KeyStatus.WasKeyDown) Select(createGroup ? Operation.NewGroup : Operation.Add);
        };
        list.PreviewKeyDown += (_, args) =>
        {
            if(checking || args.Handled || Down(VirtualKey.Control) || Down(VirtualKey.Shift)) return;
            bool alt = Down(VirtualKey.Menu);
            Operation? action = args.Key switch
            {
                VirtualKey.F2 when !alt => Operation.Edit,
                VirtualKey.Up when alt => Operation.MoveUp,
                VirtualKey.Down when alt => Operation.MoveDown,
                VirtualKey.Enter => alt ? Operation.Properties : Operation.Edit,
                VirtualKey.Delete when !alt => Operation.Delete,
                _ => null
            };
            if(action == null) return;
            args.Handled = true;
            if(!args.KeyStatus.WasKeyDown) Select(action.Value);
        };
        await dialog.ShowInWindowAsync();
        return request;
    }
}
