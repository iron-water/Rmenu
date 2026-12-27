using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rmemu.WinUI.Views;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI;

public sealed partial class MainWindow
{
    private async Task<bool> BrowseChildrenAsync(MenuEntry root, IReadOnlyList<MenuEntry> children)
    {
        var trail = new Stack<(MenuEntry Parent, IReadOnlyList<MenuEntry> Rows)>();
        var token = visit.Token;
        trail.Push((root, children));
        while(trail.Count > 0 && StillCurrent(root) && !token.IsCancellationRequested)
        {
            var (parent, rows) = trail.Peek();
            var list = new MenuListView { Height = Math.Clamp(Root.ActualHeight - 215, 110, 420) };
            list.SetRows(rows);
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = parent.Title, Content = list, DefaultButton = ContentDialogButton.Close,
                CloseButtonText = trail.Count > 1 ? Pick("返回上一级", "Back") : Pick("关闭", "Close")
            };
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
            await dialog.ShowInWindowAsync();
            if(selected == null) { trail.Pop(); continue; }
            if(toggle && selected.CanToggle && ReferenceEquals(parent, root))
            {
                string action = selected.Enabled.Value ? Pick("禁用", "Disable") : Pick("启用", "Enable");
                if(!await ConfirmAsync(action + " · " + selected.Title,
                    parent.Title + "\n" + selected.Subtitle + "\n\n" + selected.Source, action)) continue;
                if(!StillCurrent(root)) return false;
                await Task.Run(() => CascadeCatalog.Toggle(parent, selected, token), token);
                return true;
            }
            var next = await Task.Run(() => CascadeCatalog.Expand(selected, token), token);
            if(next.Count != 0) { trail.Push((selected, next)); continue; }
            await new ContentDialog
            {
                XamlRoot = Root.XamlRoot, Title = selected.Title,
                Content = new ScrollViewer { Content = Plain(string.Join("\n\n", selected.Subtitle, selected.Source, selected.ReadOnlyReason).Trim()), MaxHeight = 360 },
                CloseButtonText = Pick("返回", "Back")
            }.ShowInWindowAsync();
        }
        return false;
    }
}
