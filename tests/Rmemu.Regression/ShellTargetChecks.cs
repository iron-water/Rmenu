using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.IO;
using System.Linq;

namespace Rmemu.Regression;

internal static class ShellTargetChecks
{
    internal static void Run()
    {
        string relative = @"Software\Rmemu.Regression\" + Guid.NewGuid().ToString("N");
        try
        {
            using RegistryKey root = Registry.CurrentUser.CreateSubKey(relative);
            StaticVerb(root);
            ChangedExplorerCommand(root);
            Extension(root, "ContextMenuHandlers");
            Extension(root, "DragDropHandlers");
            RejectUnsafeTargets(root);
            PerUserStorage();
            GuardedRollback(root);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(relative, false); }
    }

    private static void StaticVerb(RegistryKey root)
    {
        using var key = root.CreateSubKey(@"shell\Test");
        key.SetValue("CommandFlags", 0x38, RegistryValueKind.DWord);
        using var command = key.CreateSubKey("command");
        command.SetValue("", @"%TEMP%\fixture.exe", RegistryValueKind.ExpandString);
        var target = new ShellTarget(key.Name);
        int before = ChangeHistory.Entries.Count;
        int notifications = 0;
        void OnChanged(object sender, EventArgs args) => notifications++;
        ChangeHistory.Changed += OnChanged;
        try
        {
            Check(!target.ReadVisibility() && target.CanToggle(out _), "CommandFlags hides the verb");
            target.SetVisibility(false, false);
            Refused(target, true, false);
            Check(notifications == 0 && before == ChangeHistory.Entries.Count, "reads, no-op and stale state have no side effects");
            target.SetVisibility(false, true);
            Check(target.ReadVisibility() && (int)key.GetValue("CommandFlags") == 0x30, "only the hidden bit is cleared");
            Check(notifications == 1 && ChangeHistory.Entries.Last().CanUndo, "one reversible change is announced");
            Check((string)command.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) == @"%TEMP%\fixture.exe",
                "nested command remains unexpanded");
            Undo();
            Check(!target.ReadVisibility() && (int)key.GetValue("CommandFlags") == 0x38, "undo restores the original flags");
        }
        finally { ChangeHistory.Changed -= OnChanged; }
    }

    private static void ChangedExplorerCommand(RegistryKey root)
    {
        using var key = root.CreateSubKey(@"shell\Declared");
        int before = ChangeHistory.Entries.Count;
        var original = new ShellTarget(key.Name) { ExpectedCommandHandler = Guid.Empty };
        var replacement = original with { ExpectedCommandHandler = Guid.NewGuid() };
        key.SetValue("ExplorerCommandHandler", replacement.ExpectedCommandHandler.Value.ToString("B"));
        Refused(original, true, false);
        Check(replacement.ReadVisibility(), "a matching ExplorerCommandHandler is accepted");
        key.SetValue("ExplorerCommandHandler", Guid.NewGuid().ToString("B"));
        Refused(replacement, true, false);
        key.DeleteValue("ExplorerCommandHandler");
        Refused(replacement, true, false);
        Check(original.ReadVisibility() && ChangeHistory.Entries.Count == before, "a stale static or modern verb is never toggled");
    }

    private static void Extension(RegistryKey root, string group)
    {
        Guid id = Guid.NewGuid();
        bool namedById = group == "DragDropHandlers";
        string name = namedById ? id.ToString("B") : "Fixture";
        string on = $@"shellex\{group}\{name}";
        string off = $@"shellex\-{group}\{name}";
        using(var key = root.CreateSubKey(on))
        {
            key.SetValue("", namedById ? "Fixture" : id.ToString("B"));
            using var extra = key.CreateSubKey("extra");
            extra.SetValue("Data", 42, RegistryValueKind.DWord);
        }
        var target = new ShellTarget(root.Name + "\\" + on, id);
        Check(target.ReadVisibility() && target.CanToggle(out _), "enabled handler is identified by CLSID");
        using(var locked = File.Open(ChangeHistory.StoragePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Refused(target, true, false);
        Check(target.ReadVisibility() && (int)Registry.GetValue(target.RegPath + @"\extra", "Data", 0) == 42,
            "journal failure restores the source tree without a disabled duplicate");
        target.SetVisibility(true, false);
        var disabled = new ShellTarget(root.Name + "\\" + off, id);
        Check(!target.ReadVisibility() && !disabled.ReadVisibility() && (int)Registry.GetValue(disabled.RegPath + @"\extra", "Data", 0) == 42,
            "both paths follow the same disabled registration and preserve children");
        Refused(target, true, false);
        disabled.SetVisibility(false, true);
        Check(target.ReadVisibility(), "restoring an extension moves it back to its enabled group");
        Undo();
        Check(!target.ReadVisibility(), "undo of enable restores the disabled handler");
        using(var conflict = root.CreateSubKey(on)) conflict.SetValue("", id.ToString("B"));
        Check(!target.CanToggle(out string reason) && !string.IsNullOrWhiteSpace(reason), "duplicate positions are read-only");
        Refused(disabled, false, true);
        root.DeleteSubKeyTree(on);
        Undo();
        Check(target.ReadVisibility(), "undo restores the enabled location");
        Guid replacementId = Guid.NewGuid();
        using(var replacement = root.OpenSubKey(on, true)) replacement.SetValue("", replacementId.ToString("B"));
        Check(!target.CanToggle(out _), "replaced handler becomes read-only");
        Refused(target, true, false);
        if(namedById) Refused(new ShellTarget(target.RegPath, replacementId), true, false);
    }

    private static void RejectUnsafeTargets(RegistryKey root)
    {
        using var verb = root.CreateSubKey(@"shell\OPEN");
        using var shortcut = root.CreateSubKey(@"shellex\ContextMenuHandlers\Shortcut");
        shortcut.SetValue("", ShellTarget.LnkOpenGuid.ToString("B"));
        using var outside = root.CreateSubKey(@"unrelated\Values");
        using var malformed = root.CreateSubKey(@"shell\MalformedHandler");
        malformed.SetValue("ExplorerCommandHandler", "not a CLSID");
        using var unknown = root.CreateSubKey(@"shellex\OtherHandlers\Item");
        Guid id = Guid.NewGuid();
        unknown.SetValue("", id.ToString("B"));
        foreach(var target in new[]
        {
            new ShellTarget(verb.Name), new ShellTarget(shortcut.Name, ShellTarget.LnkOpenGuid),
            new ShellTarget(shortcut.Name), new ShellTarget(shortcut.Name, Guid.Empty),
            new ShellTarget(unknown.Name, id), new ShellTarget(malformed.Name), new ShellTarget(outside.Name),
            new ShellTarget(root.Name + @"\shell\Missing")
        })
        {
            Check(!target.CanToggle(out string reason) && !string.IsNullOrWhiteSpace(reason), "unsafe target has a reason: " + target.RegPath);
            Refused(target, true, false);
        }
        Check(verb.ValueCount == 0 && outside.ValueCount == 0 && shortcut.ValueCount == 1, "protected and unrelated keys stay unchanged");
        using var missing = root.OpenSubKey(@"shell\Missing");
        Check(missing == null, "a deleted verb is never recreated");
    }

    private static void PerUserStorage()
    {
        string leaf = "Rmemu.Regression-" + Guid.NewGuid().ToString("N");
        string relative = @"Software\Classes\" + leaf;
        string subPath = @"\shellex\ContextMenuHandlers\ Fixture";
        var id = Guid.NewGuid();
        try
        {
            using(var fixture = Registry.CurrentUser.CreateSubKey(relative + subPath)) fixture.SetValue("", id.ToString("B"));
            var target = new ShellTarget(@"HKEY_CLASSES_ROOT\" + leaf + subPath, id);
            target.SetVisibility(true, false);
            var entry = ChangeHistory.Entries.Last();
            Check(entry.Target == @"HKEY_CURRENT_USER\" + relative + subPath && entry.RegistryChanges.All(c =>
                c.Path.StartsWith(@"HKEY_CURRENT_USER\", StringComparison.OrdinalIgnoreCase) || c.Before == null && c.After == null),
                "merged registration writes stay in the current user store, including the leading space");
            Check(!target.ReadVisibility(), "the merged view follows the user registration");
            Undo();
            Check(target.ReadVisibility(), "undo restores the per-user registration");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(relative, false); }
    }

    private static void GuardedRollback(RegistryKey root)
    {
        using var key = root.CreateSubKey(@"*\shell\Guarded");
        var target = new ShellTarget(key.Name);
        string store = GuardLocks.StoreRootOverride, locks = GuardLocks.LocksPathOverride;
        string isolated = Path.Combine(AppConfig.ConfigDir, "shell-target-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            GuardLocks.StoreRootOverride = root.Name;
            GuardLocks.LocksPathOverride = isolated;
            GuardLocks.Invalidate();
            string container = RegistryEx.GetParentPath(key.Name);
            Check(GuardLocks.LockRoot(container, null, null, out string error), error);
            Check(target.CanToggle(out _) && GuardLocks.HasContainerLock(container), "probing preserves the lock");
            using(var locked = File.Open(ChangeHistory.StoragePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                Refused(target, true, false);
            Check(target.ReadVisibility() && GuardLocks.HasContainerLock(container), "failed save restores visibility and lock");
            target.SetVisibility(true, false);
            Check(!target.ReadVisibility() && GuardLocks.HasContainerLock(container), "the root is relocked after a write");
            using(var locked = File.Open(ChangeHistory.StoragePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(!ChangeHistory.TryUndoLast(out _), "locked journal refuses undo");
            Check(!target.ReadVisibility() && GuardLocks.HasContainerLock(container), "failed undo restores visibility and lock");
            Undo();
            Check(target.ReadVisibility() && GuardLocks.HasContainerLock(container), "successful undo preserves the lock");
        }
        finally
        {
            try { GuardLocks.DisableProtection(out _); }
            finally
            {
                GuardLocks.StoreRootOverride = store;
                GuardLocks.LocksPathOverride = locks;
                GuardLocks.Invalidate();
                File.Delete(isolated);
            }
        }
    }

    private static void Refused(ShellTarget target, bool expected, bool desired)
    {
        int before = ChangeHistory.Entries.Count;
        try { target.SetVisibility(expected, desired); }
        catch(IOException ex) when(!string.IsNullOrWhiteSpace(ex.Message))
        {
            Check(ChangeHistory.Entries.Count == before, "failed change leaves history untouched");
            return;
        }
        throw new InvalidOperationException("Unexpected visibility success for " + target.RegPath);
    }

    private static void Undo() => Check(ChangeHistory.TryUndoLast(out string error), error);

    private static void Check(bool condition, string message)
    {
        if(!condition) throw new InvalidOperationException("ShellTarget: " + message);
    }
}
