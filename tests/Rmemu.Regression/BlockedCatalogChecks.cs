using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;

namespace Rmemu.Regression;

internal static class BlockedCatalogChecks
{
    private const string User = @"User\" + ModernExtensionCatalog.BlockedKey;
    private const string Machine = @"Machine\" + ModernExtensionCatalog.BlockedKey;
    private const string Verb = @"Classes\*\shell\Fixture";

    private static void Check(bool condition, string message)
    {
        if(!condition) throw new InvalidOperationException("Blocked catalog: " + message);
    }

    private static void Refused(BlockedCatalog catalog, MenuEntry row)
    {
        int count = ChangeHistory.Entries.Count;
        try { catalog.ApplyChange(row); }
        catch(Exception ex) when(ex is InvalidOperationException or IOException)
        {
            Check(ChangeHistory.Entries.Count == count, "a refused operation was journalled");
            return;
        }
        throw new InvalidOperationException("Blocked catalog accepted an unconfirmed or stale operation");
    }

    private static void Undo() => Check(ChangeHistory.TryUndoLast(out string error), error);

    internal static void Run()
    {
        Guid fixture = Guid.NewGuid(), id = Guid.NewGuid();
        string relative = $@"Software\Rmemu.Regression\{fixture:N}";
        var catalog = BlockedCatalog.ForRegression(fixture);
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(relative);
            using var key = root.CreateSubKey(Verb);
            using var com = root.CreateSubKey($@"Classes\CLSID\{id:B}\InprocServer32");
            key.SetValue("ExplorerCommandHandler", id.ToString("B"));
            com.SetValue("", "fixture.dll");
            // The scanner supplies a logical HKCR name. The row's actual target must stay under the fixture.
            var item = new ModernExtensionEntry { RegistryPath = @"HKEY_CLASSES_ROOT\*\shell\Fixture", ClassId = id, CanBlock = true };
            var row = new MenuEntry("shell:" + item.RegistryPath, "Test command", "", key.Name, true,
                Target: new ShellTarget(key.Name), Payload: item);
            int initial = ChangeHistory.Entries.Count;
            Refused(catalog, row);
            Check(catalog.ReadRows(default).Count == 0, "empty fixture");
            Check(catalog.PrepareChange(row)?.Contains(id.ToString("B"), StringComparison.OrdinalIgnoreCase) == true,
                "the confirmation must identify the CLSID");
            using(var missing = root.OpenSubKey("User")) Check(missing == null, "prepare created a key");
            Refused(catalog, row with { });
            catalog.ApplyChange(row);
            Refused(catalog, row);
            using(var blocked = root.OpenSubKey(User))
                Check(blocked?.GetValue(id.ToString("B")) is "" && blocked.GetValueKind(id.ToString("B")) == RegistryValueKind.String,
                    "block must create an empty REG_SZ in the user fixture");
            var entry = ChangeHistory.Entries.Last();
            Check(ChangeHistory.Entries.Count == initial + 1 && entry.CanUndo && entry.Target == root.Name + "\\" + User
                && entry.RegistryChanges.All(c => c.Path.StartsWith(root.Name + "\\", StringComparison.OrdinalIgnoreCase)),
                "all observations and writes must remain in the fixture");
            Undo();
            using(var missing = root.OpenSubKey("User")) Check(missing == null, "undo left newly created ancestors");

            using var user = root.CreateSubKey(User);
            using var machine = root.CreateSubKey(Machine);
            string name = id.ToString("B").ToUpperInvariant();
            user.SetValue(name, "");
            user.SetValue("Other", 42, RegistryValueKind.DWord);
            user.SetValue(Guid.Empty.ToString("B"), "");
            using var child = user.CreateSubKey("Independent");
            child.SetValue("Original", 1);
            MenuEntry existing = catalog.ReadRows(default).Single(r => r.Action == "blocked");
            Check(!existing.CanToggle && existing.ReadOnlyReason == null && catalog.PrepareChange(existing) != null,
                "unblock requires a separate confirmation");
            child.SetValue("Original", 2);
            catalog.ApplyChange(existing);
            Check(user.GetValue(name) == null && user.GetValue("Other") is 42 && child.GetValue("Original") is 2,
                "unblocking changed unrelated data");
            var change = ChangeHistory.Entries.Last().RegistryChanges.Single(c => c.Path == user.Name);
            Check(change.Before.Shallow && change.After.Shallow && change.After.Children.Count == 0, "expected a shallow value change");
            Check(catalog.PrepareChange(existing) == null, "a removed exclusion must never turn into a new block");
            Undo();
            Check(user.GetValue(name) is "" && child.GetValue("Original") is 2, "undo of unblock");

            Check(catalog.PrepareChange(row)?.Contains(AppString.W("Unblock"), StringComparison.Ordinal) == true,
                "an existing block must be identified explicitly");
            catalog.ApplyChange(row);
            Check(user.GetValue(name) == null && user.GetValue(Guid.Empty.ToString("B")) is "", "unblock removed another value");
            Undo();
            VerifyConflicts(catalog, user, machine, existing, row, id);
            VerifyModernScope(catalog, root, key, com, row, item);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(relative, false); }
    }

    private static void VerifyConflicts(BlockedCatalog catalog, RegistryKey user, RegistryKey machine,
        MenuEntry existing, MenuEntry modern, Guid id)
    {
        string name = id.ToString("B");
        Check(catalog.PrepareChange(existing) != null, "unblock proposal");
        user.SetValue("Other", 43);
        Refused(catalog, existing);
        Check(user.GetValue(name) is "" && user.GetValue("Other") is 43, "shallow baseline must not be replaced at commit");
        Check(catalog.PrepareChange(existing) != null, "prepare before machine change");
        machine.SetValue("Unrelated", 1);
        Refused(catalog, existing);
        Check(user.GetValue(name) is "" && machine.GetValue("Unrelated") is 1, "machine-side snapshot changed during confirmation");
        Check(catalog.PrepareChange(existing) != null, "prepare before type change");
        user.SetValue(name, 1, RegistryValueKind.DWord);
        Refused(catalog, existing);
        Check(catalog.PrepareChange(existing) == null && catalog.PrepareChange(modern) == null && user.GetValue(name) is 1,
            "unknown value kind");
        user.SetValue(name, "descriptive data");
        Check(catalog.PrepareChange(existing) == null, "unknown string value");
        user.SetValue(name, "");
        user.SetValue(id.ToString("D"), "");
        Check(catalog.ReadRows(default).All(r => r.ReadOnlyReason != null) && catalog.PrepareChange(modern) == null,
            "alias of the same CLSID must make both values read-only");
        user.DeleteValue(id.ToString("D"));
        Check(catalog.PrepareChange(existing) != null, "prepare before machine policy");
        machine.SetValue(name, "");
        Refused(catalog, existing);
        Check(catalog.PrepareChange(existing) == null && catalog.PrepareChange(modern) == null
            && catalog.ReadRows(default).All(r => r.ReadOnlyReason != null), "conflicting scopes");
        user.DeleteValue(name);
        Check(catalog.PrepareChange(modern) == null && machine.GetValue(name) is "", "machine-only policy");
        machine.DeleteValue(name);
        Check(catalog.PrepareChange(modern) != null, "prepare a new block");
        user.SetValue(name, "");
        Refused(catalog, modern);
        Check(user.GetValue(name) is "", "a new user block was implicitly removed");
        user.DeleteValue(name);
    }

    private static void VerifyModernScope(BlockedCatalog catalog, RegistryKey root, RegistryKey verb,
        RegistryKey com, MenuEntry row, ModernExtensionEntry item)
    {
        Check(catalog.PrepareChange(row with { ReadOnlyReason = "protected" }) == null
            && catalog.PrepareChange(row with { Payload = null }) == null
            && catalog.PrepareChange(row with { Source = root.Name }) == null
            && catalog.PrepareChange(row with { Enabled = false }) == null, "read-only, stale or unrelated row");
        item.CanBlock = false;
        Check(catalog.PrepareChange(row) == null, "the scanner disallowed this command");
        item.CanBlock = true;
        item.IsPackaged = true;
        Check(catalog.PrepareChange(row) == null, "packaged command");
        item.IsPackaged = false;
        com.SetValue("", "");
        Check(catalog.PrepareChange(row) == null, "missing in-process server");
        com.SetValue("", "fixture.dll");
        string second = $@"Machine\Software\Classes\CLSID\{item.ClassId:B}\InprocServer32";
        using(var duplicate = root.CreateSubKey(second)) duplicate.SetValue("", "other.dll");
        Check(catalog.PrepareChange(row) == null, "two backing servers for one CLSID");
        root.DeleteSubKeyTree(second);
        Check(catalog.PrepareChange(row) != null, "prepare before COM replacement");
        com.SetValue("", "replacement.dll");
        Refused(catalog, row);
        Check(catalog.PrepareChange(row) != null, "prepare before handler replacement");
        verb.SetValue("ExplorerCommandHandler", Guid.NewGuid().ToString("B"));
        Refused(catalog, row);
        verb.SetValue("ExplorerCommandHandler", item.ClassId.ToString("B"));
        Check(catalog.PrepareChange(row) != null, "prepare before package registration");
        using var package = root.CreateSubKey($@"Classes\PackagedCom\ClassIndex\{item.ClassId:B}");
        Refused(catalog, row);
        Check(catalog.PrepareChange(row) == null, "new packaged class index overrides cached scanner eligibility");
    }
}
