using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

internal static class CascadePicker
{
    internal static async Task<IReadOnlyList<CascadeCatalog.Choice>> SelectAsync(XamlRoot root,
        CascadeCatalog.Editor editor, bool reference, CancellationToken token)
    {
        var candidates = await Task.Run(() => editor.Choices(reference, token), token);
        token.ThrowIfCancellationRequested();
        string title = reference ? Pick("添加公共引用", "Add shared references") : Pick("从上一级复制命令", "Copy commands from the parent menu");
        var search = new TextBox { PlaceholderText = Pick("搜索名称或命令", "Search names or commands"), IsSpellCheckEnabled = false };
        AutomationProperties.SetName(search, search.PlaceholderText);
        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Multiple, IsMultiSelectCheckBoxEnabled = true,
            Height = Math.Clamp(root.Size.Height - 350, 100, 330), ItemsSource = candidates
        };
        AutomationProperties.SetName(list, title);
        var selectAll = new CheckBox { Content = Pick("全选当前结果", "Select all results") };
        var count = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(search);
        panel.Children.Add(list);
        panel.Children.Add(selectAll);
        panel.Children.Add(count);
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = title, Content = panel, PrimaryButtonText = Pick("检查更改", "Review changes"),
            IsPrimaryButtonEnabled = false, DefaultButton = ContentDialogButton.Close, CloseButtonText = Pick("取消", "Cancel")
        };
        var selected = new HashSet<CascadeCatalog.Choice>();
        bool updating = false;
        void Refresh()
        {
            int n = selected.Count, limit = editor.Remaining;
            count.Text = candidates.Count == 0 ? Pick("没有可添加的命令。", "No commands are available.")
                : Pick($"已选 {n} 项，最多可添加 {limit} 项。", $"{n} selected. You can add up to {limit}.");
            dialog.IsPrimaryButtonEnabled = n > 0 && n <= limit;
            selectAll.IsEnabled = list.Items.Count > 0;
            selectAll.IsChecked = list.Items.Count > 0 && list.SelectedItems.Count == list.Items.Count;
        }
        list.SelectionChanged += (_, e) =>
        {
            if(updating) return;
            foreach(var item in e.RemovedItems.OfType<CascadeCatalog.Choice>()) selected.Remove(item);
            foreach(var item in e.AddedItems.OfType<CascadeCatalog.Choice>()) selected.Add(item);
            Refresh();
        };
        selectAll.Click += (_, _) =>
        {
            if(selectAll.IsChecked == true) list.SelectAll();
            else list.SelectedItems.Clear();
        };
        search.TextChanged += (_, _) =>
        {
            updating = true;
            string text = search.Text.Trim();
            var matches = candidates.Where(c => c.ToString().Contains(text, StringComparison.OrdinalIgnoreCase)
                || c.Command?.Contains(text, StringComparison.OrdinalIgnoreCase) == true).ToArray();
            list.ItemsSource = matches;
            foreach(var match in matches.Where(selected.Contains)) list.SelectedItems.Add(match);
            updating = false;
            Refresh();
        };
        Refresh();
        if(await dialog.ShowInWindowAsync() != ContentDialogResult.Primary) return [];
        return candidates.Where(selected.Contains).ToArray();
    }
}
