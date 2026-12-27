using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace Rmemu.Workspace;

internal sealed record ProtectionRoot(string Path, bool Recorded, bool Locked);

internal sealed record ProtectionState(DateTimeOffset? Baseline, string BaselineError, bool Watch,
    GuardLockRecord[] Locks, ProtectionRoot[] Roots, bool InvalidLocks)
{
    internal int GlobalCount => Locks.Count(item => string.IsNullOrEmpty(item.AppName));
    internal bool HasConflicts => Roots.Any(root => root.Recorded != root.Locked);
}

internal sealed record ProtectionFinding(GuardChange Change, string Root, string Storage, RegistryHistoryNode Before, string Stamp, string ReadOnlyReason)
{
    internal bool CanRestore => Stamp != null && ReadOnlyReason == null;
    internal bool CanBlock => CanRestore && Change.Kind == GuardChangeKind.Added && Change.PerUser;
    internal string App => string.IsNullOrWhiteSpace(Change.SourceApp) ? Change.Name : Change.SourceApp;
}

internal sealed record ProtectionScan(DateTimeOffset Baseline, DateTimeOffset CheckedAt, ProtectionFinding[] Findings);

/// <summary>Keep observation separate from baseline creation, ACL repair and journalled changes.</summary>
internal static class ProtectionService
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    private static string Pick(string zh, string en)
    {
        string language = AppConfig.Language;
        if(string.IsNullOrEmpty(language) || language == "default") language = CultureInfo.CurrentUICulture.Name;
        return language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? zh : en;
    }

    private static string StoreFor(string root)
    {
        if(!GuardLocks.TryMapClassesSubPath(root, out string sub)) throw new InvalidDataException(root);
        return (GuardLocks.StoreRootOverride ?? @"HKEY_CURRENT_USER\Software\Classes") + "\\" + sub;
    }

    internal static ProtectionState ReadState(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DateTimeOffset? baseline = ContextGuard.BaselineTime;
        string error = baseline == null ? ContextGuard.LastError : null;
        GuardLockRecord[] records = GuardLocks.List().ToArray();
        // A record must name a known root and its exact per-user backing key before it can be unlocked.
        bool invalid = records.Any(item => !ContextGuard.RegistryRoots.Contains(item.Path, Paths)
            || !Paths.Equals(StoreFor(item.Path), item.StorePath));
        var roots = new List<ProtectionRoot>();
        foreach(string root in ContextGuard.RegistryRoots)
        {
            token.ThrowIfCancellationRequested();
            roots.Add(new ProtectionRoot(root, records.Any(item => Paths.Equals(item.Path, root)),
                GuardLocks.HasContainerLock(StoreFor(root))));
        }
        return new ProtectionState(baseline, error, AppConfig.GuardAutoWatch, records, roots.ToArray(), invalid);
    }

    internal static ProtectionScan Inspect(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DateTimeOffset baseline = ContextGuard.BaselineTime
            ?? throw new InvalidOperationException(ContextGuard.LastError ?? AppString.W("GuardCardNoBaseline"));
        var findings = new List<ProtectionFinding>();
        foreach(GuardChange change in ContextGuard.Check())
        {
            token.ThrowIfCancellationRequested();
            findings.Add(Describe(change));
        }
        if(ContextGuard.BaselineTime != baseline) throw new InvalidOperationException(Pick("检查期间基线已更换，请重新检查。", "The baseline changed during the check. Check again."));
        return new ProtectionScan(baseline, DateTimeOffset.Now, findings.ToArray());
    }

    private static bool Complete(RegistryHistoryNode node) => node is { Shallow: false, SecurityDescriptor: not null, Children: not null, Values: not null }
        && node.Values.All(item => item is { Name: not null, Data: not null } && item.Data.All(value => value != null)
            && (item.Kind == Microsoft.Win32.RegistryValueKind.MultiString || item.Data.Length == 1))
        && node.Children.Values.All(Complete);

    private static string Fingerprint<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private static ProtectionFinding Describe(GuardChange change)
    {
        ProtectionFinding ReadOnly(string reason) => new(change, null, null, null, null, reason);
        if(change.Kind is GuardChangeKind.FileAdded or GuardChangeKind.FileChanged or GuardChangeKind.FileRemoved)
            return ReadOnly(Pick("文件内容的还原暂不支持撤销，仅显示差异。", "File content changes are shown for review. Restoring file contents cannot be undone."));
        string root = GuardLocks.RootOf(change.Path);
        if(root == null || string.IsNullOrWhiteSpace(change.Name) || change.Name is "." or ".." || change.Name.IndexOfAny(['\\', '/', '\0']) >= 0
            || !Paths.Equals(change.Path, root + "\\" + change.Name) || !RegistryScope.TryGetClassesSubPath(change.Path, out string sub))
            return ReadOnly(AppString.W("RecordPathInvalid"));
        if(change.Kind == GuardChangeKind.Added ? change.Snapshot != null : !Complete(change.Snapshot))
            return ReadOnly(AppString.W("SnapshotIncomplete"));
        try
        {
            // HKCR is a merged view. Undo must operate on the exact backing key, even if the key is currently absent.
            string user = @"HKEY_CURRENT_USER\Software\Classes\" + sub;
            string machine = @"HKEY_LOCAL_MACHINE\Software\Classes\" + sub;
            string storage = change.PerUser ? user : machine;
            if(ChangeHistory.CaptureSnapshot(change.PerUser ? machine : user, true) != null)
                return ReadOnly(Pick("注册位置重叠或已变化，无法安全还原。", "The registration overlaps another scope or has moved."));
            RegistryHistoryNode current = ChangeHistory.CaptureSnapshot(storage);
            if((change.Kind == GuardChangeKind.Removed) != (current == null)) return ReadOnly(AppString.W("KeyChangedElsewhere"));
            if(!change.PerUser && !ChangeHistory.IsElevated) return ReadOnly(AppString.W("WriteAccessDenied", storage));
            if(!change.PerUser && change.Snapshot != null)
                return ReadOnly(Pick("用户基线不能用于恢复计算机范围的注册。", "A user baseline cannot restore a machine-wide registration."));
            // Apply the same protected-verb, packaged-handler, block-list and access checks as the menu editor.
            string accessPath = current == null ? StoreFor(root) : storage;
            if(current != null) CheckMenu(change, storage, accessPath, current);
            if(change.Snapshot != null) CheckMenu(change, storage, accessPath, change.Snapshot);
            return new ProtectionFinding(change, root, storage, current, Fingerprint(new { change, storage, current }), null);
        }
        catch(Exception ex) when(ex is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException
            or System.Security.SecurityException or ArgumentException or JsonException or InvalidCastException or FormatException or OverflowException)
        {
            return ReadOnly(ex.Message);
        }
    }

    private static void CheckMenu(GuardChange change, string storage, string accessPath, RegistryHistoryNode snapshot)
    {
        Guid? handler = null;
        if(change.Path.Contains(@"\shellex\", StringComparison.OrdinalIgnoreCase))
        {
            string value = snapshot.Values?.FirstOrDefault(item => item?.Name == "")?.Data?.FirstOrDefault();
            if(!Guid.TryParse(value, out Guid id) && !Guid.TryParse(change.Name, out id) || id == Guid.Empty)
                throw new InvalidDataException(AppString.W("InvalidClsid"));
            handler = id;
            if(ChangeHistory.CaptureSnapshot(ShellTarget.AlternatePath(change.Path), true) != null)
                throw new InvalidOperationException(AppString.W("BothLocations"));
        }
        var target = new ShellTarget(storage, handler);
        _ = target.ReadVisibility(storage, snapshot);
        if(target.RequiresConfirmation)
            throw new InvalidOperationException(Pick("请在原菜单中管理受保护的打开操作。", "Manage protected Open actions in the original menu."));
        target.EnsureCanToggle(accessPath, true, false, snapshot);
    }

    internal static void SetWatch(bool enabled)
    {
        AppConfig.GuardAutoWatch = enabled;
        if(AppConfig.GuardAutoWatch != enabled) throw new IOException(Pick("监测设置未能保存。", "Monitoring settings could not be saved."));
    }

    internal static void BuildBaseline(DateTimeOffset? expected)
    {
        if(ContextGuard.BaselineTime != expected) throw new InvalidOperationException(Pick("基线已更换，请刷新后重试。", "The baseline has changed. Refresh and try again."));
        if(!ContextGuard.BuildBaseline(out string error)) throw new IOException(error);
        if(!ContextGuard.HasBaseline) throw new IOException(ContextGuard.LastError ?? AppString.W("GuardBaselineUnreadable"));
    }

    private static ProtectionState VerifyLocks(ProtectionState expected, CancellationToken token)
    {
        ProtectionState actual = ReadState(token);
        if(actual.InvalidLocks) throw new InvalidDataException(Pick("锁记录与菜单根不匹配，已停止更改。请检查锁记录文件。", "Lock records and menu roots differ. Review the lock records before continuing."));
        if(!actual.Roots.SequenceEqual(expected.Roots) || Fingerprint(actual.Locks) != Fingerprint(expected.Locks))
            throw new InvalidOperationException(Pick("锁状态已变化，请刷新后重新确认。", "Lock state changed. Refresh and confirm again."));
        token.ThrowIfCancellationRequested();
        return actual;
    }

    internal static void ChangeLocks(ProtectionState expected, bool? global, GuardLockRecord unlock, CancellationToken token)
    {
        ProtectionState actual = VerifyLocks(expected, token);
        if(unlock != null)
        {
            if(!expected.Locks.Contains(unlock) || string.IsNullOrEmpty(unlock.AppName)) throw new InvalidOperationException(Pick("请选择应用锁记录。", "Select an app lock."));
            if(!GuardLocks.Unlock(unlock, out string error)) throw new IOException(error);
        }
        else if(global == true)
        {
            if(!GuardLocks.EnableProtection(out string error)) throw new IOException(error);
        }
        else if(global == false)
        {
            if(!GuardLocks.DisableProtection(out string error)) throw new IOException(error);
        }
        else if(actual.HasConflicts) GuardLocks.ReconcileFromRegistry();

        // ReconcileFromRegistry can swallow an ACL error. Verify the resulting records and root ACLs.
        ProtectionState after = ReadState(token);
        if(after.InvalidLocks || after.HasConflicts || global == true && after.GlobalCount != after.Roots.Length
            || global == false && after.GlobalCount != 0 || unlock != null && after.Locks.Any(item => Paths.Equals(item.Path, unlock.Path)
                && Paths.Equals(item.AppName, unlock.AppName) && Paths.Equals(item.AppPath, unlock.AppPath)))
            throw new IOException(Pick("部分锁记录与当前权限不一致，请查看锁诊断。", "Some lock records and permissions differ. Review the lock diagnostics."));
    }

    internal static void Restore(ProtectionState state, ProtectionFinding[] selected, bool block, CancellationToken token)
    {
        if(selected.Length == 0 || selected.Any(item => !item.CanRestore) || block && (selected.Length != 1 || !selected[0].CanBlock))
            throw new InvalidOperationException(Pick("请重新检查并选择可还原的菜单项。", "Check again and select a restorable item."));
        VerifyLocks(state, token);
        ProtectionScan fresh = Inspect(token);
        var currentStamps = fresh.Findings.Where(item => item.CanRestore).Select(item => item.Stamp).ToHashSet();
        if(state.Baseline != fresh.Baseline || selected.Any(item => !currentStamps.Remove(item.Stamp)))
            throw new InvalidOperationException(Pick("基线或菜单已变化，请重新检查后确认。", "The baseline or menu changed. Check again before confirming."));
        int completed = 0;
        foreach(ProtectionFinding item in selected)
        {
            token.ThrowIfCancellationRequested();
            GuardChange change = item.Change;
            if(ContextGuard.BaselineTime != fresh.Baseline || Describe(change).Stamp != item.Stamp)
                throw new InvalidOperationException(Pick($"已处理 {completed} 项。{change.Name} 已变化，后续操作已停止。", $"{change.Name} changed. Stopped after {completed} changes."));
            try { ChangeHistory.RestoreGuardEntry(change, item.Storage, item.Before, token); }
            catch(Exception ex) when(ex is not OperationCanceledException)
            {
                throw new IOException(Pick($"已处理 {completed} 项，后续操作已停止。", $"Stopped after {completed} changes.") + "\n" + ex.Message, ex);
            }
            completed++;
        }
        if(!block) return;
        token.ThrowIfCancellationRequested();
        ProtectionFinding source = selected[0];
        try
        {
            if(!GuardLocks.LockRoot(source.Root, source.App, source.Change.SourcePath, out string error)) throw new IOException(error);
            if(!GuardLocks.HasContainerLock(StoreFor(source.Root))) throw new IOException(Pick("未能确认菜单根的锁定权限。", "Could not verify the menu root lock."));
        }
        catch(Exception ex)
        {
            throw new IOException(Pick("菜单项已移除，可在操作历史中撤销。锁定未能确认。", "Menu entry removed. You can undo the removal in history. Could not confirm the lock.") + "\n" + ex.Message, ex);
        }
    }
}
