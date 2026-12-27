using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

internal static partial class ShortcutEditor
{
    private enum Operation
    {
        Add, NewGroup, Edit, Rename, MoveUp, MoveDown, ChangeGroup, Sort, Toggle, Delete, Restore, Properties, Locate
    }

    private sealed record Request(Operation Action, MenuEntry Row, string Group);
    private sealed record Inventory(string Scene, string Folder, MenuEntry[] Rows, string[] Groups, string Restriction, bool Sortable)
    {
        internal bool WinX => Scene == "WinX";
        internal bool IsGroup(MenuEntry row) => WinX && row != null && Names.Equals(Path.GetDirectoryName(row.Source), Folder);
        internal string GroupOf(MenuEntry row) => !WinX || row == null ? null
            : Path.GetFileName(IsGroup(row) ? row.Source : Path.GetDirectoryName(row.Source));
    }

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    private static async Task<Inventory> LoadAsync(string scene)
    {
        if(scene is not ("WinX" or "SendTo")) throw new ArgumentOutOfRangeException(nameof(scene));
        var rows = await MenuWorkspace.LoadAsync(new MenuRequest(scene), default);
        return await Task.Run(() =>
        {
            string folder = SpecialCatalog.MenuFolder(scene);
            string reason = null;
            string[] groups = [];
            if(ChangeHistory.IsElevated)
                reason = Pick("请在普通权限窗口管理个人菜单。", "Use a non-elevated window to manage your personal menu.");
            else if(scene == "WinX")
            {
                try { groups = ShortcutMenu.Groups().ToArray(); }
                catch(Exception ex) { reason = ex.Message; }
            }
            // SendTo also contains Explorer policy rows. Keep only the file inventory, including diagnostics.
            return new Inventory(scene, folder, rows.Where(row => row.Source != null && Path.IsPathFullyQualified(row.Source)).ToArray(),
                groups, reason, scene == "WinX" && AppConfig.WinXSortable);
        });
    }

    internal static async Task<bool> ShowAsync(XamlRoot root, string scene, string selectedPath = null)
    {
        bool changed = false;
        string status = null;
        while(true)
        {
            var source = await LoadAsync(scene);
            var request = await ChooseAsync(root, source, selectedPath, status);
            if(request == null || WindowDialog.InspectAndDismiss != null || source.Restriction != null) return changed;
            var row = request.Row;
            selectedPath = row?.Source;
            status = null;
            try
            {
                if(request.Action is Operation.Properties or Operation.Locate)
                {
                    // Only the selected source can reach a native verb. Never resolve a link's target.
                    var path = await Task.Run(() => SpecialCatalog.MenuFile(row).File.Path);
                    if(request.Action == Operation.Properties) NativeFileActions.ShowProperties(path);
                    else NativeFileActions.SelectInExplorer(path);
                    return changed;
                }
                if(request.Action == Operation.Toggle)
                {
                    string action = row.Enabled == true ? Pick("隐藏", "Hide") : Pick("显示", "Show");
                    string scope = Pick("只更改此项目的隐藏属性。", "Only the Hidden attribute of this item changes.");
                    if(!await ConfirmAsync(root, action, $"{row.Title}\n{row.Source}\n\n{scope}")) continue;
                    await Task.Run(() => MenuWorkspace.Toggle(row));
                }
                else
                {
                    var plan = await PrepareAsync(root, source, request);
                    if(plan == null || WindowDialog.InspectAndDismiss != null) continue;
                    await Task.Run(plan.Apply);
                    selectedPath = plan.ResultPath;
                }
                changed = true;
                status = source.WinX ? Pick("更改已保存。重启资源管理器后可能才会显示。", "Saved. You may need to restart File Explorer to see the changes.")
                    : Pick("更改已保存。", "Changes saved.");
            }
            catch(Exception ex)
            {
                await Dialog(root, Pick("无法完成操作", "Could not complete the action"), Detail(ex.Message)).ShowInWindowAsync();
            }
        }
    }

    // Two real dialogs, no mutation dispatcher or native command. The check host dismisses both on Opened.
    internal static async Task CheckAsync(XamlRoot root, string scene, string selectedPath = null)
    {
        if(WindowDialog.InspectAndDismiss == null) throw new InvalidOperationException(nameof(WindowDialog.InspectAndDismiss));
        var source = await LoadAsync(scene);
        await ChooseAsync(root, source, selectedPath, null);
        await LinkAsync(root, source, null, null, source.Groups.FirstOrDefault());
    }

    private static async Task<ShortcutMenuPlan> PrepareAsync(XamlRoot root, Inventory source, Request request)
    {
        var (action, row, group) = request;
        if(action == Operation.Add) return await LinkAsync(root, source, null, null, group);
        if(action == Operation.NewGroup) return await NameAsync(root, null, null);
        if(action is Operation.Edit or Operation.Rename or Operation.ChangeGroup)
        {
            var info = await Task.Run(() => ShortcutMenu.Inspect(row));
            if(action == Operation.ChangeGroup) return await ChangeGroupAsync(root, source, row, info);
            if(action == Operation.Edit && info.IsLink && info.Fields != null)
                return await LinkAsync(root, source, row, info.Fields, info.Group);
            return await NameAsync(root, row, info);
        }

        var plan = await Task.Run(() => action switch
        {
            Operation.MoveUp or Operation.MoveDown => ShortcutMenu.PreviewMove(row, action == Operation.MoveUp),
            Operation.Sort => ShortcutMenu.PreviewSort(group),
            Operation.Delete => ShortcutMenu.PreviewDelete(row),
            Operation.Restore => ShortcutMenu.PreviewRestore(source.Scene, group),
            _ => throw new InvalidOperationException()
        });
        string caption = action switch
        {
            Operation.Delete => source.IsGroup(row) ? Pick("删除分组", "Delete group") : Pick("删除项目", "Delete item"),
            Operation.Restore => Pick("还原默认值", "Restore defaults"),
            Operation.Sort => Pick("重新编号", "Renumber"),
            Operation.MoveUp => Pick("上移", "Move up"),
            _ => Pick("下移", "Move down")
        };
        string preview = plan.Preview;
        if(action == Operation.Delete && source.IsGroup(row))
            preview = Pick("此分组及其中的快捷方式都会被删除。", "This group and its shortcuts will be deleted.") + "\n\n" + preview;
        if(action == Operation.Restore)
            preview = Pick("还原会删除自定义快捷方式，也可能替换现有快捷方式。请检查下方清单。",
                "Restoring removes custom shortcuts and may replace existing ones. Review the list below.") + "\n\n" + preview;
        return await ConfirmAsync(root, caption, preview) ? plan : null;
    }

    private static async Task<bool> ConfirmAsync(XamlRoot root, string action, string preview)
    {
        var dialog = Dialog(root, Pick("确认更改", "Confirm changes"), Detail(preview), action);
        return await dialog.ShowInWindowAsync() == ContentDialogResult.Primary && WindowDialog.InspectAndDismiss == null;
    }
}
