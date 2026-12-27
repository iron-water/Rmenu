using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Rmemu.Workspace;

/// <summary>删除只针对已解析到单一存储层的菜单登记。确认随行对象失效并且只能使用一次。</summary>
internal static class RegistrationRemoval
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly ConditionalWeakTable<MenuEntry, Confirmation> Pending = new();
    private sealed record Proposal(RegistryHistoryNode Before, bool Backup);
    private sealed class Confirmation
    {
        internal Proposal Plan;
        internal bool Expired;
    }

    internal static string Prepare(MenuEntry entry)
    {
        if(entry?.CanToggle != true || entry.Action != null || entry.Payload != null || entry.Target is not { IsSubItem: false }
            || string.IsNullOrWhiteSpace(entry.Title) || entry.Title.Any(char.IsControl)) return null;
        var confirmation = Pending.GetValue(entry, _ => new Confirmation());
        lock(confirmation)
        {
            if(confirmation.Expired) return null;
            try
            {
                var proposal = Inspect(entry);
                // 重开提示也不能将当前值替换为新的删除基线。
                if(proposal != null && (confirmation.Plan == null || Same(confirmation.Plan, proposal)))
                {
                    confirmation.Plan ??= proposal;
                    return Describe(entry, confirmation.Plan);
                }
            }
            catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { }
            confirmation.Expired = true;
            confirmation.Plan = null;
            return null;
        }
    }

    private static string Describe(MenuEntry entry, Proposal plan)
    {
        string language = AppConfig.Language;
        if(string.IsNullOrEmpty(language) || language == "default") language = CultureInfo.CurrentUICulture.Name;
        bool chinese = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        bool user = Names.Equals(RegistryEx.GetRootName(entry.Target.RegPath), RegistryEx.CURRENT_USER);
        string scope = chinese ? (user ? "当前用户" : "所有用户") : (user ? "Current user" : "All users");
        string identity = entry.Target.HandlerId is Guid id ? $"CLSID  {id:B}" : (string)plan.Before.Children["command"].Values.Single().GetData();
        string question = chinese ? $"确定删除“{entry.Title}”的菜单登记吗？" : $"Remove the menu registration for “{entry.Title}”?";
        string backup = !plan.Backup ? "" : chinese ? "删除前会先导出注册表备份。" : "A registry backup will be exported first. ";
        string undo = chinese ? "可在操作记录中撤销。不会删除程序文件或注销 COM 组件。"
            : "You can undo this in History. Program files and COM registrations will remain intact.";
        return $"{question}\n\n{scope}\n{entry.Target.RegPath}\n{identity}\n\n{backup}{undo}";
    }

    internal static void Apply(MenuEntry entry)
    {
        if(entry == null || !Pending.TryGetValue(entry, out var confirmation)) throw new InvalidOperationException(AppString.W("NoSafeRestore"));
        Proposal approved;
        lock(confirmation)
        {
            if(confirmation.Expired || confirmation.Plan == null) throw new InvalidOperationException(AppString.W("NoSafeRestore"));
            approved = confirmation.Plan;
            confirmation.Plan = null;
            confirmation.Expired = true;
        }
        if(!Same(approved, Inspect(entry))) throw new IOException(AppString.W("KeyChangedElsewhere"));
        string path = entry.Target.RegPath;
        if(approved.Backup)
        {
            Backup(entry);
            // 导出可能耗时。再次检查默认动词、权限和屏蔽策略等未包含在目标子树里的条件。
            if(!Same(approved, Inspect(entry))) throw new IOException(AppString.W("KeyChangedElsewhere"));
        }
        // 使用确认前的整树快照。另一层及扩展的另一个位置在写入、回读和撤销时均须为空。
        string other = ShellTarget.OtherStorage(path);
        var changes = new List<RegistryHistoryChange>
        {
            ChangeHistory.PlanChange(path, approved.Before, null),
            new() { Path = other }
        };
        if(entry.Target.HandlerId is Guid handler)
        {
            changes.Add(new() { Path = ShellTarget.AlternatePath(path) });
            changes.Add(new() { Path = ShellTarget.AlternatePath(other) });
            changes.Add(new() { Path = $@"HKEY_CLASSES_ROOT\PackagedCom\ClassIndex\{handler:B}" });
        }
        if(!ChangeHistory.TryApplyChanges(AppString.W("DeleteItemDesc", entry.Title), path, changes.ToArray(), out string error))
            throw new IOException(error);
    }

    private static bool Same(Proposal approved, Proposal current) => current != null && approved.Backup == current.Backup
        && ChangeHistory.SameRuleTemplate(approved.Before, current.Before);

    private static Proposal Inspect(MenuEntry entry)
    {
        ShellTarget target = entry.Target;
        string path = target.RegPath;
        if(string.IsNullOrWhiteSpace(path) || !Names.Equals(entry.Source, path) || ShellTarget.OtherStorage(path) == null
            || !GuardLocks.TryMapClassesSubPath(path, out string relative) || path.Any(char.IsControl)
            || target.RequiresConfirmation || target.HandlerId == ShellTarget.LnkOpenGuid) return null;
        // 禁用的扩展在列表中仍沿用启用位置的逻辑 ID。显示标题、源地址均不能指定删除位置。
        bool extension = target.HandlerId.HasValue;
        if(extension && !CommandEditorSession.AllowsHandlerRemoval(relative)) return null;
        bool inactive = extension && !entry.Enabled.Value;
        string canonical = inactive ? ShellTarget.AlternatePath(path) : path;
        if(!Names.Equals(entry.Id, "shell:" + canonical)
            && !Names.Equals(entry.Id, @"shell:HKEY_CLASSES_ROOT\" + (inactive ? ShellTarget.AlternatePath(relative) : relative))) return null;

        RegistryHistoryNode snapshot;
        if(extension)
        {
            var state = target.Resolve();
            if(!Names.Equals(state.Path, path) || state.Visible != entry.Enabled) return null;
            snapshot = ChangeHistory.CaptureSnapshot(path, shallow: false);
            if(snapshot == null || target.ReadVisibility(path, snapshot) != entry.Enabled) return null;
            target.EnsureCanToggle(path, state.Visible, false, snapshot);
        }
        else snapshot = CommandEditorSession.CaptureRemovableCommand(entry);

        // 删除前必须有重建子项的权限。权限探测不临时解除防劫持锁。
        using var parent = RegistryEx.GetRegistryKey(RegistryEx.GetParentPath(path), RegistryKeyPermissionCheck.ReadWriteSubTree,
            RegistryRights.ReadKey | RegistryRights.WriteKey);
        if(parent == null) return null;
        using var identity = WindowsIdentity.GetCurrent();
        if(!Restorable(path, snapshot, identity.User)) return null;
        return new Proposal(snapshot, AppConfig.AutoBackup);
    }

    private static bool Restorable(string path, RegistryHistoryNode node, SecurityIdentifier user)
    {
        if(node.Shallow || string.IsNullOrWhiteSpace(node.SecurityDescriptor)) return false;
        using var key = RegistryEx.GetRegistryKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl);
        if(key == null) return false;
        // 能删除不代表能把其他账户或系统服务的所有权还原。只接受当前用户或提升后的管理员组。
        var owner = new RawSecurityDescriptor(node.SecurityDescriptor).Owner;
        if(user == null || owner == null || !(owner.Equals(user) || ChangeHistory.IsElevated && owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)))
            return false;
        foreach(var (name, child) in node.Children)
        {
            if(!DictionarySafety.IsSafeKeyName(name) || name.Any(char.IsControl) || Names.Equals(name, "shell") || Names.Equals(name, "shellex")
                || !Restorable(path + "\\" + name, child, user)) return false;
        }
        return true;
    }

    private static void Backup(MenuEntry entry)
    {
        // 与手动导出共用存储范围、目标校验和落盘回读。任何失败都必须中止删除并交给窗口报告。
        try { SourceInspection.Read(entry, default).Export(default); }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex))
        {
            throw new IOException(AppString.W("BackupFailedNotDeleted") + ex.Message, ex);
        }
    }
}

// 共用命令编辑器的场景、默认动词、保留名称和静态命令结构检查。删除不扩展编辑器接受的路径。
internal sealed partial class CommandEditorSession
{
    internal static RegistryHistoryNode CaptureRemovableCommand(MenuEntry entry)
    {
        var editor = Open(entry);
        if(!Names.Equals(editor.StoragePath, entry.Target.RegPath)) throw new IOException(AppString.W("KeyChangedElsewhere"));
        CheckAccess(RegistryEx.GetParentPath(editor.StoragePath));
        return editor.before;
    }

    internal static bool AllowsHandlerRemoval(string relative)
    {
        string[] parts = relative.Split('\\');
        if(parts.Length is < 4 or > 5 || !Names.Equals(parts[^3], "shellex") || !DictionarySafety.IsSafeKeyName(parts[^1])) return false;
        string group = parts[^2];
        if(group.StartsWith('-')) group = group[1..];
        string root = string.Join("\\", parts[..^3]);
        if(Names.Equals(group, "DragDropHandlers"))
            return Names.Equals(root, "Folder") || Names.Equals(root, "Directory") || Names.Equals(root, "Drive") || Names.Equals(root, "AllFilesystemObjects");
        if(!Names.Equals(group, "ContextMenuHandlers") || IsNamespaceRoot(root)) return false;
        if(Scenes.Values.Contains(root, Names) || Names.Equals(root, "UserLibraryFolder") || Names.Equals(root, @"LibraryFolder\Background")) return true;
        if(!root.StartsWith(Associations, StringComparison.OrdinalIgnoreCase)) return false;
        string type = root[Associations.Length..];
        return IsExtension(type) || Perceived.Contains(type, Names) || Directories.Contains(type, Names);
    }
}
