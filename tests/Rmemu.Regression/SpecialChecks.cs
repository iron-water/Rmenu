using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;

namespace Rmemu.Regression;

internal static class SpecialChecks
{
    private static void Check(bool result, string message)
    {
        if(!result) throw new InvalidOperationException("Special catalog: " + message);
    }

    private static bool Absent(RegistryKey root, string path)
    {
        using var key = root.OpenSubKey(path);
        return key == null;
    }

    private static string Refuse(MenuEntry row, bool desired)
    {
        int count = ChangeHistory.Entries.Count;
        try { SpecialCatalog.Toggle(row, desired); }
        catch(Exception ex) when(ex is IOException or InvalidOperationException)
        {
            Check(ChangeHistory.Entries.Count == count, "a rejected operation added a history entry");
            return ex.Message;
        }
        throw new InvalidOperationException("Accepted a stale or protected " + row.Title);
    }

    private static void Apply(RegistryKey root, MenuEntry row, bool desired)
    {
        int count = ChangeHistory.Entries.Count;
        Check(row.CanToggle && row.Enabled == !desired, "unexpected initial state for " + row.Title);
        SpecialCatalog.Toggle(row, desired);
        var entry = ChangeHistory.Entries.Last();
        Check(ChangeHistory.Entries.Count == count + 1 && entry.Target == row.Source && entry.CanUndo,
            "expected exactly one undoable change");
        Check(entry.RegistryChanges.All(change => change.Path.StartsWith(root.Name + "\\", StringComparison.OrdinalIgnoreCase)),
            "snapshot escaped the fixture");
        if(!row.Id.StartsWith("special:policy:", StringComparison.Ordinal))
            Check(entry.RegistryChanges.All(change => change.Before?.Shallow != true && change.After?.Shallow != true),
                "registration moves and OpenWith require full snapshots");
        Check(entry.RegistryChanges.Any(change => change.Path.StartsWith(root.Name + @"\Machine\", StringComparison.OrdinalIgnoreCase)
            && ChangeHistory.SameRuleTemplate(change.Before, change.After)), "missing machine-side guard");
    }

    private static void Undo() => Check(ChangeHistory.TryUndoLast(out string error), error);

    internal static void Run()
    {
        Guid fixture = Guid.NewGuid();
        string relative = $@"Software\Rmemu.Regression\{fixture:N}";
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(relative);
            OpenWith(root, fixture);
            Move(root, fixture, "IE", @"MenuExt\Sample", @"-MenuExt\Sample");
            Move(root, fixture, "ShellNew", @".sample\ShellNew", @".sample\-ShellNew");
            Policies(root, fixture);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(relative, false); }
    }

    private static void OpenWith(RegistryKey root, Guid fixture)
    {
        const string app = @"User\Applications\Sample.exe";
        const string opposite = @"Machine\Applications\Sample.exe";
        using var key = root.CreateSubKey(app);
        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue("", "sample.exe \"%1\"");
        MenuEntry Read() => SpecialCatalog.ReadFixture(fixture, "OpenWith");
        var row = Read();
        int count = ChangeHistory.Entries.Count;
        SpecialCatalog.Toggle(row, true);
        Check(count == ChangeHistory.Entries.Count && key.ValueCount == 0, "no-op wrote data");
        Refuse(row with { Source = root.Name }, false);
        Refuse(row with { Id = "other" }, false);
        Refuse(row with { Enabled = false }, true);
        command.SetValue("Other", 7);
        Refuse(row, false);
        Refuse(row, true);
        Check(command.GetValue("Other") is 7 && key.ValueCount == 0, "changed command subtree was overwritten");
        row = Read();
        using(var external = root.CreateSubKey(opposite)) external.SetValue("External", 1);
        Refuse(row, false);
        Check(!Read().CanToggle && key.ValueCount == 0, "merged app was writable");
        root.DeleteSubKeyTree(opposite);
        Apply(root, Read(), false);
        Check(key.GetValue("NoOpenWith") is "" && key.GetValueKind("NoOpenWith") == RegistryValueKind.String,
            "NoOpenWith was not written as REG_SZ");
        Apply(root, Read(), true);
        Check(key.ValueCount == 0, "NoOpenWith was not removed");
        Undo();
        using(var external = root.CreateSubKey(opposite)) external.SetValue("External", 2);
        Check(!ChangeHistory.TryUndoLast(out _) && key.GetValue("NoOpenWith") is "", "undo ignored competing machine registration");
        root.DeleteSubKeyTree(opposite);
        Undo();
        Check(key.ValueCount == 0 && command.GetValue("Other") is 7, "open-with undo");
    }

    private static void Move(RegistryKey root, Guid fixture, string scene, string on, string off)
    {
        string source = @"User\" + on, destination = @"User\" + off;
        using(var item = root.CreateSubKey(source))
        {
            if(scene == "IE") item.SetValue("", "test.htm");
            else item.SetValue("NullFile", "");
            using var config = item.CreateSubKey("Config");
            config.SetValue("Original", new byte[] { 1, 2 }, RegistryValueKind.Binary);
        }
        using var extension = scene == "IE" ? null : root.OpenSubKey(@"User\.sample", true);
        extension?.SetValue("", "Sample.Document");
        MenuEntry Read() => SpecialCatalog.ReadFixture(fixture, scene);
        var row = Read();
        using(var child = root.OpenSubKey(source + @"\Config", true)) child.SetValue("Other", 42);
        Refuse(row, false);
        foreach(string conflict in new[] { @"Machine\" + on, @"Machine\" + off, destination })
        {
            row = Read();
            using(var external = root.CreateSubKey(conflict)) external.SetValue("Preserve", 1);
            Refuse(row, false);
            using(var external = root.OpenSubKey(conflict)) Check(external?.GetValue("Preserve") is 1, "destination was replaced");
            root.DeleteSubKeyTree(conflict);
        }
        if(extension != null)
        {
            // The association is outside the moved subtree. Only the in-transaction semantic readback can detect this.
            row = Read();
            extension.SetValue("", "Other.Document");
            string error = Refuse(row, false);
            Check(error.Contains(AppString.W("RolledBack"), StringComparison.Ordinal), "verification missed the rollback window");
            Check(Absent(root, destination) && extension.GetValue("") is "Other.Document", "rollback modified the association");
            extension.SetValue("", "Sample.Document");
        }
        Apply(root, Read(), false);
        Check(Absent(root, source) && !Absent(root, destination), "move did not disable the registration");
        Apply(root, Read(), true);
        Check(!Absent(root, source) && Absent(root, destination), "move did not enable the registration");
        Undo();
        Undo();
        using var restored = root.OpenSubKey(source + @"\Config");
        Check(Absent(root, destination) && restored?.GetValue("Other") is 42
            && restored.GetValue("Original") is byte[] data && data.SequenceEqual(new byte[] { 1, 2 }), "move lost child data");
    }

    private static void Policies(RegistryKey root, Guid fixture)
    {
        const string path = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        const string first = "NoCustomizeThisFolder", second = "NoCustomizeWebView";
        MenuEntry Read() => SpecialCatalog.ReadFixture(fixture, "Policy");
        var row = Read();
        using(var external = root.CreateSubKey(@"User\Software")) external.SetValue("Keep", 1);
        Refuse(row, false);
        Apply(root, Read(), false);
        Undo();
        Check(Absent(root, @"User\Software\Microsoft"), "undo left newly created ancestors");
        using var user = root.CreateSubKey(@"User\" + path);
        using var machine = root.CreateSubKey(@"Machine\" + path);
        user.SetValue(first, 0);
        machine.SetValue("Independent", 1);
        row = Read();
        using var userChild = user.CreateSubKey("PolicyChild");
        using var machineChild = machine.CreateSubKey("PolicyChild");
        userChild.SetValue("Preserve", 1);
        machineChild.SetValue("Preserve", 2);
        Apply(root, row, false);
        Check(ChangeHistory.Entries.Last().RegistryChanges.All(c =>
            c.Before is { Shallow: true, Children.Count: 0, SecurityDescriptor: not null }
            && c.After is { Shallow: true, Children.Count: 0, SecurityDescriptor: not null }),
            "policy snapshots must cover only the values and ACLs of both keys");
        userChild.SetValue("Preserve", 3);
        machineChild.SetValue("Preserve", 4);
        Undo();
        Check(userChild.GetValue("Preserve") is 3 && machineChild.GetValue("Preserve") is 4
            && user.GetValue(first) is 0 && user.GetValue(second) == null, "policy undo touched unrelated children");
        row = Read();
        user.SetValue("Other", 1);
        Refuse(row, false);
        user.DeleteValue("Other");
        row = Read();
        machine.SetValue("Independent", 2);
        Refuse(row, false);
        row = Read();
        machine.SetValue(second, 1);
        Refuse(row, false);
        Check(!Read().CanToggle && user.GetValue(first) is 0 && user.GetValue(second) == null, "machine policy was ignored");
        machine.DeleteValue(second);
        Apply(root, Read(), false);
        Check(user.GetValue(first) is 1 && user.GetValue(second) is 1, "paired flags did not change together");
        Apply(root, Read(), true);
        Check(user.ValueCount == 0, "paired flags did not clear together");
        Undo();
        Undo();
        Check(user.GetValue(first) is 0 && user.GetValue(second) == null && machine.GetValue("Independent") is 2,
            "undo lost the distinction between absent and zero");
        user.SetValue(second, "1");
        Check(!Read().CanToggle && Read().Enabled == null, "unexpected policy type was writable");
    }
}
