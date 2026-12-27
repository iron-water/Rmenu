using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rmemu.WinUI.Views;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI;

public sealed partial class MainWindow
{
    private async Task<bool> BrowseChildrenAsync(MenuEntry root, IReadOnlyList<MenuEntry> children)
    {
        var trail = new Stack<(MenuEntry Parent, IReadOnlyList<MenuEntry> Rows)>();
        var token = visit.Token;
        bool Current() => !token.IsCancellationRequested && StillCurrent(root);
        trail.Push((root, children));
        while(trail.Count > 0 && Current())
        {
            var (parent, rows) = trail.Peek();
            var editor = CascadeCatalog.GetEditor(parent, rows);
            var list = new MenuListView { Height = Math.Clamp(Root.ActualHeight - 240, 110, 420) };
            list.SetRows(rows);
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, Title = parent.Title,
                Content = rows.Count != 0 ? list : Plain(editor != null
                    ? Pick("这个子菜单还是空的。可添加命令或公共引用。", "This submenu is empty. Add a command or a shared reference.")
                    : Pick("没有可显示的子项。", "No items to show.")),
                DefaultButton = ContentDialogButton.Close,
                CloseButtonText = trail.Count > 1 ? Pick("返回上一级", "Back") : Pick("关闭", "Close")
            };
            if(editor != null)
            {
                dialog.PrimaryButtonText = Pick("添加…", "Add…");
                dialog.SecondaryButtonText = Pick("子菜单属性", "Properties");
            }
            MenuEntry selected = null;
            bool toggle = false;
            void Select(MenuEntry item, bool change)
            {
                if(selected != null) return;
                selected = item;
                toggle = change;
                dialog.Hide();
            }
            list.DetailsRequested += item => Select(item, false);
            list.ToggleRequested += item => Select(item, true);
            var result = await dialog.ShowInWindowAsync();
            if(!Current()) return false;
            if(editor != null && result == ContentDialogResult.Primary)
            {
                if(await AddChildAsync(editor, Current, token)) return true;
                continue;
            }
            if(editor != null && result == ContentDialogResult.Secondary)
            {
                if(await CommandEditor.ShowAsync(Root.XamlRoot, () => editor.Properties(token), Current)) return true;
                continue;
            }
            if(selected == null) { trail.Pop(); continue; }
            if(toggle && selected.CanToggle && editor != null)
            {
                string action = selected.Enabled.Value ? Pick("禁用", "Disable") : Pick("启用", "Enable");
                if(!await ConfirmAsync(action + " · " + selected.Title,
                    parent.Title + "\n" + selected.Subtitle + "\n\n" + selected.Source, action)) continue;
                if(!Current()) return false;
                await Task.Run(() => CascadeCatalog.Toggle(parent, selected, token), token);
                return true;
            }
            var next = await Task.Run(() => CascadeCatalog.Expand(selected, token), token);
            if(next.Count != 0 && editor?.IsPublic != true) { trail.Push((selected, next)); continue; }
            bool expand = false;
            if(await ChildActionsAsync(editor, selected, next.Count > 0 ? () => expand = true : null, Current, token)) return true;
            if(expand) trail.Push((selected, next));
        }
        return false;
    }

    private async Task<bool> AddChildAsync(CascadeCatalog.Editor editor, Func<bool> current, CancellationToken token)
    {
        var panel = new StackPanel { Spacing = 8 };
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = editor.Parent.Title, Content = panel,
            CloseButtonText = Pick("返回", "Back"), DefaultButton = ContentDialogButton.Close
        };
        Func<Task<bool>> selected = null;
        void Add(string label, Func<Task<bool>> command)
        {
            var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) => { selected = command; dialog.Hide(); };
            panel.Children.Add(button);
        }
        async Task<bool> Existing(bool reference)
        {
            var choices = await CascadePicker.SelectAsync(Root.XamlRoot, editor, reference, token);
            if(choices.Count == 0 || !current()) return false;
            string summary = string.Join("\n\n", choices.Select(c => (c + "\n" + c.Command).Trim()));
            string note = reference ? Pick("仅添加引用。原命令的更改会影响此菜单。", "References follow changes to the shared commands.")
                : Pick("复制为独立子项，源命令保持不变。", "Copies are independent. Source commands will stay unchanged.");
            if(!await ConfirmAsync(editor.Parent.Title, summary + "\n\n" + editor.Parent.Source + "\n\n" + note,
                Pick("确认添加", "Confirm addition")) || !current()) return false;
            return await Task.Run(() => editor.AddExisting(choices, token), token);
        }
        if(editor.Remaining == 0) panel.Children.Add(Plain(Pick("一个子菜单最多可有 16 条命令。", "A submenu can contain up to 16 commands.")));
        else
        {
            if(!editor.IsPublic)
            {
                Add(Pick("新建命令", "New command"), () => CommandEditor.ShowAsync(Root.XamlRoot, () => editor.NewCommand(token), current));
                Add(Pick("从上一级复制…", "Copy from parent…"), () => Existing(false));
            }
            if(editor.CanReference) Add(Pick("添加公共引用…", "Add shared references…"), () => Existing(true));
        }
        if(editor.CanAddSeparator) Add(Pick("添加分隔线", "Add separator"), async () =>
        {
            if(!await ConfirmAsync(editor.Parent.Title, Pick("在末尾添加一条分隔线。", "Append a separator.") + "\n\n" + editor.Parent.Source,
                Pick("添加", "Add")) || !current()) return false;
            return await Task.Run(() => editor.AddSeparator(token), token);
        });
        await dialog.ShowInWindowAsync();
        return selected != null && current() && await selected();
    }

    private async Task<bool> ChildActionsAsync(CascadeCatalog.Editor editor, MenuEntry child, Action expand,
        Func<bool> current, CancellationToken token)
    {
        var panel = new StackPanel { Spacing = 10 };
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = child.Title, Content = new ScrollViewer { Content = panel, MaxHeight = 410 },
            CloseButtonText = Pick("返回", "Back"), DefaultButton = ContentDialogButton.Close
        };
        panel.Children.Add(Plain(string.Join("\n\n", child.Subtitle, child.Source).Trim()));
        Func<Task<bool>> selected = null;
        void ActionButton(string text, Func<Task<bool>> action)
        {
            var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) => { selected = action; dialog.Hide(); };
            panel.Children.Add(button);
        }
        if(expand != null) ActionButton(Pick("查看子项", "View children"), () => { expand(); return Task.FromResult(false); });
        if(editor?.CanEdit(child) == true)
            ActionButton(Pick("编辑命令", "Edit command"), () => CommandEditor.ShowAsync(Root.XamlRoot, () => editor.Edit(child, token), current));
        if(editor?.CanRemove(child) == true)
        {
            int index = editor.Rows.TakeWhile(row => !ReferenceEquals(row, child)).Count();
            string destination = $"{editor.Parent.Title} · #{index + 1}   {child.Title}\n{child.Subtitle}\n\n{editor.Parent.Source}";
            foreach(int step in new[] { -1, 1 })
            {
                if(!editor.CanMove(child, step)) continue;
                string label = step < 0 ? Pick("上移", "Move up") : Pick("下移", "Move down");
                var neighbor = editor.Rows[index + step];
                ActionButton(label, async () =>
                {
                    string text = destination + "\n\n" + Pick("交换位置", "Swap with") + $" · #{index + step + 1}   {neighbor.Title}";
                    if(!await ConfirmAsync(label, text, label) || !current()) return false;
                    return await Task.Run(() => editor.Move(child, step, token), token);
                });
            }
            string remove = editor.IsPublic ? Pick("移除此引用", "Remove this reference") : Pick("删除此子项", "Delete this item");
            ActionButton(remove, async () =>
            {
                string note = editor.IsPublic ? Pick("公共命令和其他引用会保留。", "The shared command and other references will remain.")
                    : Pick("可在操作历史中撤销。", "You can undo this in History.");
                if(!await ConfirmAsync(remove, destination + "\n\n" + note, remove) || !current()) return false;
                return await Task.Run(() => editor.Remove(child, token), token);
            });
        }
        else if(!string.IsNullOrEmpty(child.ReadOnlyReason)) panel.Children.Add(Plain(child.ReadOnlyReason));
        panel.Children.Add(WebSearchButton(child.Title));
        await SourceActions.AppendAsync(panel, child, token);
        if(!current()) return false;
        await dialog.ShowInWindowAsync();
        return selected != null && current() && await selected();
    }
}
