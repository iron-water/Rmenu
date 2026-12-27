using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Methods;
using Rmemu.Platform;
using Rmemu.WinUI.Views;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI;

public sealed partial class MainWindow
{
    private async Task WithActionAsync(Func<Task<bool>> command)
    {
        if(Busy || !pages.Owns(visit) || checking) return;
        bool committed = false;
        string error = null;
        var turn = visit;
        working = true;
        Tools.IsHitTestVisible = Rows.IsEnabled = false;
        try { committed = await command(); }
        catch(Exception ex) { error = ex.Message; }
        finally
        {
            working = false;
            Tools.IsHitTestVisible = Rows.IsEnabled = true;
        }
        if(!pages.Owns(turn) || restarting) return;
        if(!committed && error == null) return;
        var refreshed = ReloadAsync();
        var refreshedTurn = visit;
        await refreshed;
        if(!pages.Owns(refreshedTurn)) return;
        if(error != null) Tell(error, InfoBarSeverity.Error);
        else if(lastLoadError == null) Tell(Pick("更改已回读验证。可在操作历史中查看。", "Change verified. Review it in History."), InfoBarSeverity.Success);
    }

    private bool StillCurrent(MenuEntry row) => visibleRows.Any(candidate => ReferenceEquals(candidate, row));

    private static TextBlock Plain(string text) => new()
    {
        Text = text ?? "", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
    };

    private async Task<bool> ConfirmAsync(string title, string text, string action)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = title,
            Content = new ScrollViewer { Content = Plain(text), MaxHeight = 360 },
            PrimaryButtonText = action, CloseButtonText = Pick("取消", "Cancel"), DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowInWindowAsync() == ContentDialogResult.Primary;
    }

    private async Task<bool> UndoAsync()
    {
        var historyState = await Task.Run(ChangeHistory.ReadProtectionHistory);
        if(historyState.Error != null) throw new IOException(historyState.Error);
        if(historyState.Next is not { } entry) { Tell(AppString.W("NothingToUndo")); return false; }
        if(!await ConfirmAsync(Pick("撤销此操作？", "Undo this change?"),
            $"{entry.Timestamp.ToLocalTime():g}  {entry.Description}\n\n{entry.Target}", AppString.W("Undo"))) return false;
        var token = visit.Token;
        await Task.Run(() =>
        {
            if(!ChangeHistory.TryUndoConfirmed(entry, out string error, token)) throw new IOException(error);
        }, token);
        return true;
    }

    private async Task<bool> ToggleAsync(MenuEntry entry)
    {
        if(!StillCurrent(entry) || !entry.CanToggle) return false;
        string verb = entry.Enabled == true ? Pick("禁用", "Disable") : Pick("启用", "Enable");
        string scope = entry.Action == "special" && Path.IsPathFullyQualified(entry.Source)
            ? Pick("只切换此项目的隐藏属性。不会打开或改写快捷方式。", "Only the Hidden attribute changes. The shortcut will not be opened or rewritten.")
            : Pick("更改会应用到这个注册位置，可能影响其他使用它的菜单。", "This changes the registration and may affect other menus that share it.");
        if(!await ConfirmAsync(verb + " · " + entry.Title, entry.Subtitle + "\n\n" + entry.Source + "\n\n" + scope, verb)) return false;
        if(!StillCurrent(entry)) throw new InvalidOperationException(AppString.W("KeyChangedElsewhere"));
        await Task.Run(() => MenuWorkspace.Toggle(entry));
        return true;
    }

    private async Task<bool> DetailsAsync(MenuEntry entry)
    {
        if(!StillCurrent(entry)) return false;
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Plain(entry.Subtitle));
        panel.Children.Add(Plain(entry.Source));
        if(entry.Payload is ModernExtensionEntry modern)
        {
            panel.Children.Add(Plain(string.Join("\n", new[] { modern.Package, modern.Provider, modern.ItemTypes, modern.ClassId.ToString("B") }.Where(t => !string.IsNullOrEmpty(t)))));
        }
        if(!string.IsNullOrWhiteSpace(entry.ReadOnlyReason))
            panel.Children.Add(Plain(Pick("状态说明\n", "Status\n") + entry.ReadOnlyReason));
        var copy = new Button { Content = Pick("复制来源", "Copy source"), IsEnabled = !string.IsNullOrWhiteSpace(entry.Source) };
        copy.Click += (_, _) =>
        {
            try
            {
                var data = new DataPackage();
                data.SetText(entry.Source);
                Clipboard.SetContent(data);
                copy.Content = Pick("已复制", "Copied");
            }
            catch(Exception ex) { copy.Content = ex.Message; }
        };
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        links.Children.Add(copy);
        links.Children.Add(WebSearchButton(entry.Title));
        panel.Children.Add(links);
        var token = visit.Token;
        await SourceActions.AppendAsync(panel, entry, token);
        bool managesBlocks = current.Scene is "GuidBlocked" or "Modern";
        var (children, editable, block, removal) = await Task.Run(() => (
            CascadeCatalog.Expand(entry, token),
            string.IsNullOrEmpty(entry.ReadOnlyReason) && (entry.Action == "rule-edit" || CommandEditor.CanEdit(entry)),
            managesBlocks ? BlockedCatalog.Prepare(entry) : null,
            RegistrationRemoval.Prepare(entry)), token);
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = entry.Title,
            Content = new ScrollViewer { Content = panel, MaxHeight = 420 },
            CloseButtonText = Pick("关闭", "Close"), DefaultButton = ContentDialogButton.Close
        };
        if(children.Count > 0) dialog.PrimaryButtonText = Pick($"子菜单 ({children.Count})", $"Submenu ({children.Count})");
        else if(editable) dialog.PrimaryButtonText = Pick("编辑", "Edit");
        if(!string.IsNullOrEmpty(block)) dialog.SecondaryButtonText = Pick("管理屏蔽", "Manage block");
        else if(removal != null) dialog.SecondaryButtonText = Pick("删除登记…", "Remove…");
        var answer = await dialog.ShowInWindowAsync();
        if(!StillCurrent(entry)) return false;
        if(answer == ContentDialogResult.Secondary && !string.IsNullOrEmpty(block))
        {
            if(!await ConfirmAsync(entry.Title, block, Pick("确认更改", "Confirm change"))) return false;
            await Task.Run(() => BlockedCatalog.Apply(entry));
            return true;
        }
        if(answer == ContentDialogResult.Secondary && removal != null)
        {
            if(!await ConfirmAsync(entry.Title, removal, Pick("删除登记", "Remove registration")) || !StillCurrent(entry)) return false;
            await Task.Run(() => RegistrationRemoval.Apply(entry));
            return true;
        }
        if(answer != ContentDialogResult.Primary) return false;
        if(children.Count > 0) return await BrowseChildrenAsync(entry, children);
        if(!editable) return false;
        return entry.Action == "rule-edit" ? await RuleEditor.EditAsync(Root.XamlRoot, entry) : await CommandEditor.EditAsync(Root.XamlRoot, entry);
    }

    private Button WebSearchButton(string title)
    {
        var button = new Button { Content = Pick("网上搜索…", "Search online…") };
        var query = new TextBox { Header = Pick("搜索词", "Search terms"), MaxLength = 512 };
        var info = Plain("");
        var open = new Button { Content = Pick("用浏览器搜索", "Search in browser") };
        void Preview()
        {
            bool valid = MenuWorkspace.TrySearchAddress(AppConfig.EngineUrl, query.Text, out var address);
            open.IsEnabled = valid && !checking;
            info.Text = valid ? Pick($"搜索词将发送至 {address.IdnHost}。", $"Send search terms to {address.IdnHost}.")
                : Pick("请检查搜索词或设置中的搜索引擎地址。", "Check the query and the search engine URL in Settings.");
            open.Tag = address;
        }
        var panel = new StackPanel { Spacing = 10, Width = 260 };
        panel.Children.Add(query);
        panel.Children.Add(info);
        panel.Children.Add(open);
        var flyout = new Flyout { Content = panel };
        flyout.Opening += (_, _) =>
        {
            query.Text = title is { Length: <= 512 } ? title : string.Empty;
            Preview();
        };
        query.TextChanged += (_, _) => Preview();
        open.Click += (_, _) =>
        {
            if(checking || open.Tag is not Uri address) return;
            try { ExternalProgram.OpenWebUrl(address.AbsoluteUri); flyout.Hide(); }
            catch(Exception ex) { info.Text = ex.Message; }
        };
        button.Flyout = flyout;
        return button;
    }

    private void CreateClick(object sender, RoutedEventArgs args) => _ = WithActionAsync(CreateAsync);

    private Task<bool> CreateAsync() => current.Scene switch
    {
        "OpenWith" or "IE" => ApplicationRegistrationEditor.CreateAsync(Root.XamlRoot, current.Scene),
        "ShellNew" => ShellNewEditor.CreateAsync(Root.XamlRoot),
        _ => CommandEditor.CreateAsync(Root.XamlRoot, current.Scene, current.Argument)
    };
    private void MenuFolderClick(object sender, RoutedEventArgs args)
    {
        if(Busy || checking || current.Scene is not ("WinX" or "SendTo")) return;
        try
        {
            string directory = SpecialCatalog.MenuFolder(current.Scene);
            if(!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
            ExternalProgram.OpenDirectory(directory);
        }
        catch(Exception ex) { Tell(ex.Message, InfoBarSeverity.Error); }
    }

    private void AdjustClick(object sender, RoutedEventArgs args) => _ = WithActionAsync(AdjustAsync);

    private async Task<bool> AdjustAsync()
    {
        if(current.Scene == "ShellNew") return await ShellNewOrderEditor.ShowAsync(Root.XamlRoot);
        var request = current;
        var option = await Task.Run(() => SceneOption.Read(request.Scene, request.Argument));
        var panel = new StackPanel { Spacing = 10 };
        var combo = new ComboBox { ItemsSource = option.Labels, SelectedIndex = option.SelectedIndex, HorizontalAlignment = HorizontalAlignment.Stretch };
        panel.Children.Add(Plain(option.Description));
        panel.Children.Add(combo);
        if(!string.IsNullOrEmpty(option.ReadOnlyReason)) panel.Children.Add(Plain(option.ReadOnlyReason));
        var dialog = new ContentDialog
        {
            Title = current.Scene == "DragDrop" ? Pick("默认拖放动作", "Default drop action") : Pick("感知类型", "Perceived type"),
            XamlRoot = Root.XamlRoot, Content = panel, PrimaryButtonText = Pick("保存更改", "Save changes"),
            IsPrimaryButtonEnabled = false, CloseButtonText = Pick("取消", "Cancel"), DefaultButton = ContentDialogButton.Close
        };
        combo.IsEnabled = string.IsNullOrEmpty(option.ReadOnlyReason);
        combo.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = combo.IsEnabled && combo.SelectedIndex >= 0 && combo.SelectedIndex != option.SelectedIndex;
        if(await dialog.ShowInWindowAsync() != ContentDialogResult.Primary) return false;
        int index = combo.SelectedIndex;
        await Task.Run(() => option.Apply(index));
        return true;
    }

    private void Restart(bool classic, bool elevated)
    {
        if(checking || restarting) return;
        var route = routes[current.Scene];
        var args = classic && route.ClassicGroup != -1 ? new[] { route.ClassicGroup.ToString(CultureInfo.InvariantCulture), route.ClassicIndex.ToString(CultureInfo.InvariantCulture) } : Array.Empty<string>();
        if(!SingleInstance.StartSibling(classic, elevated, args)) throw new IOException(Pick("无法启动目标窗口。", "Could not start the requested window."));
        restarting = true;
        Close();
    }

    private void RestartShellClick(object sender, RoutedEventArgs args) => _ = WithActionAsync(async () =>
    {
        if(await ConfirmAsync(Pick("重启资源管理器？", "Restart File Explorer?"),
            Pick("资源管理器窗口将关闭，正在进行的文件操作可能被中断。请先保存工作。",
                 "Explorer windows will close and ongoing file operations may be interrupted. Save your work first."),
            Pick("重启", "Restart")))
        {
            await Task.Run(ExternalProgram.RestartExplorer);
            Tell(Pick("已请求重启资源管理器。", "File Explorer restart requested."));
        }
        return false;
    });

    private void ClassicClick(object sender, RoutedEventArgs args) => _ = SwitchHostAsync(true);
    private void ElevateClick(object sender, RoutedEventArgs args) => _ = SwitchHostAsync(false);

    private async Task SwitchHostAsync(bool classic)
    {
        if(Busy || checking || restarting) return;
        if(Updater.IsUpdating) { Tell(AppString.W("UpdateBusy")); return; }
        try
        {
            working = true;
            if(await ConfirmAsync(classic ? Classic.Text : Elevate.Text,
                classic ? Pick("当前窗口将关闭，兼容入口使用同一配置目录。", "Close this window and continue with the same configuration in compatibility mode.")
                        : Pick("Windows 将请求管理员权限。提升权限后使用受保护的恢复记录。", "Windows will request administrator permission. Elevated operations use the protected journal."),
                Pick("继续", "Continue"))) Restart(classic, !classic);
        }
        catch(Win32Exception ex) when(ex.NativeErrorCode == 1223) { }
        catch(Exception ex) { Tell(ex.Message, InfoBarSeverity.Error); }
        finally { working = false; }
    }
}
