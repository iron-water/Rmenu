using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Rmemu.Regression;

internal static class SceneOptionChecks
{
    private const string Drop = "DefaultDropEffect";
    private const string Type = "PerceivedType";
    private static readonly string[] Roots = ["*", "AllFilesystemObjects", "Folder", "Directory"];

    internal static void Run()
    {
        Guid fixture = Guid.NewGuid();
        string relative = $@"Software\Rmemu.Regression\{fixture:N}";
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(relative);
            using var user = root.CreateSubKey("User");
            using var machine = root.CreateSubKey("Machine");
            DragDrop(fixture, user, machine);
            PerceivedType(fixture, user, machine);
            Denied(fixture, user);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(relative, false); }
    }

    private static void DragDrop(Guid fixture, RegistryKey user, RegistryKey machine)
    {
        SceneOption Read() => SceneOption.ReadFixture(fixture, "DragDrop");
        object Value(string leaf) => Registry.GetValue(user.Name + "\\" + leaf, Drop, null);
        using var existing = user.CreateSubKey("*");
        existing.SetValue("Other", 123, RegistryValueKind.DWord);
        using var child = existing.CreateSubKey(@"shell\test");
        child.SetValue("", "untouched");
        using var unrelated = machine.CreateSubKey("*");
        unrelated.SetValue("Other", "machine");
        int count = ChangeHistory.Entries.Count;
        var option = Read();
        Check(option.Labels.Length == 4 && option.SelectedIndex == 0 && option.ReadOnlyReason == null,
            "Missing drop values should show the default action.");
        option.Apply(0);
        Reject(() => option.Apply(-1));
        Reject(() => option.Apply(4));
        Check(ChangeHistory.Entries.Count == count && user.SubKeyCount == 1 && Value("*") == null,
            "Opening and reselecting the default must not create keys or history.");

        option.Apply(3);
        Check(Roots.All(leaf => Value(leaf) is 4) && Read().SelectedIndex == 3,
            "Create link must write DWORD 4 to all four original locations.");
        var entry = ChangeHistory.Entries.Last();
        Check(ChangeHistory.Entries.Count == count + 1 && entry.CanUndo && entry.RegistryChanges
            .All(change => change.Path.StartsWith(user.Name + "\\") || change.Path.StartsWith(machine.Name + "\\")),
            "All four locations and their scope checks must share one isolated undo entry.");
        Read().Apply(0);
        Check(Roots.All(leaf => Value(leaf) is 0), "Resetting a configured drop action writes explicit DWORD zero.");
        Undo();
        Check(Roots.All(leaf => Value(leaf) is 4), "Undo of reset must restore all four link actions.");
        Undo();
        Check(user.SubKeyCount == 1 && Value("*") == null && existing.GetValue("Other") is 123
            && child.GetValue("") is "untouched" && unrelated.GetValue("Other") is "machine" && unrelated.GetValue(Drop) == null,
            "Undo removes only created keys and preserves unrelated values and children on both sides.");

        count = ChangeHistory.Entries.Count;
        using(var locked = File.Open(ChangeHistory.StoragePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject(() => Read().Apply(2));
        Check(user.SubKeyCount == 1 && Value("*") == null && ChangeHistory.Entries.Count == count,
            "Journal failure must roll back every drop value and created class key together.");
        var stale = Read();
        using var last = user.CreateSubKey("Directory");
        last.SetValue(Drop, 2, RegistryValueKind.DWord);
        Reject(() => stale.Apply(1));
        Check(Value("Directory") is 2 && Value("*") == null && Read().SelectedIndex == 2,
            "An external change in the final location must abort the entire edit. Missing values defer to a configured location.");
        existing.SetValue(Drop, 1, RegistryValueKind.DWord);
        CheckReadOnly(Read(), "Conflicting drop locations must not be reported as one action.");
        last.SetValue(Drop, 1, RegistryValueKind.DWord);
        Check(Read().SelectedIndex == 1, "Copy uses DWORD one.");
        unrelated.SetValue(Drop, 1, RegistryValueKind.DWord);
        CheckReadOnly(Read(), "Both stores own the same drop setting.");
        unrelated.DeleteValue(Drop);
        existing.SetValue(Drop, 3, RegistryValueKind.DWord);
        CheckReadOnly(Read(), "An unsupported bit combination must be preserved.");
        existing.SetValue(Drop, "1", RegistryValueKind.String);
        CheckReadOnly(Read(), "A string must not be treated as a drop DWORD.");
        Check(ChangeHistory.Entries.Count == count && Value("*") is "1", "Rejected edits must not normalize invalid data.");
    }

    private static void PerceivedType(Guid fixture, RegistryKey user, RegistryKey machine)
    {
        SceneOption Read(string extension = ".test") => SceneOption.ReadFixture(fixture, "CustomExtension", extension);
        int count = ChangeHistory.Entries.Count;
        foreach(string invalid in new[] { null, "", ".", "..", "a/b", @"txt\shell", ".*", ".x:", new string('x', 255) })
            CheckReadOnly(Read(invalid), "Invalid extension must not be interpreted as a registry path.");
        var option = Read("test");
        Check(option.SelectedIndex == 0 && option.Labels.Length == 8, "Absent perceived type must select None.");
        option.Apply(0);
        Check(!user.GetSubKeyNames().Contains(".test") && ChangeHistory.Entries.Count == count,
            "The default selection must not register an unknown extension.");
        option.Apply(3);
        Check(Registry.GetValue(user.Name + @"\.test", Type, null) is "Image" && Read().SelectedIndex == 3,
            "A new perceived type must use the normalized extension and REG_SZ.");
        Undo();
        Check(!user.GetSubKeyNames().Contains(".test"), "Undo of a new type must remove its new key.");
        using var original = machine.CreateSubKey(".test");
        original.SetValue(Type, "tExT", RegistryValueKind.String);
        original.SetValue("", "testfile");
        var current = Read();
        Check(current.SelectedIndex == 1, "Known type strings must match ignoring case.");
        current.Apply(0);
        Check(original.GetValue(Type) == null && original.GetValue("") is "testfile" && !user.GetSubKeyNames().Contains(".test"),
            "None deletes only the owning store's PerceivedType value.");
        Undo();
        Check(original.GetValue(Type) is "tExT", "Undo must preserve the exact original type spelling.");
        var stale = Read();
        using var shadow = user.CreateSubKey(".test");
        shadow.SetValue(Type, "Audio");
        Reject(() => stale.Apply(2));
        CheckReadOnly(Read(), "An overlapping user registration must prevent edits.");
        Check(original.GetValue(Type) is "tExT" && shadow.GetValue(Type) is "Audio", "Conflicting type values remain untouched.");
        shadow.DeleteValue(Type);
        original.SetValue(Type, "custom");
        CheckReadOnly(Read(), "An unknown type must not silently become None.");
        original.SetValue(Type, "Text", RegistryValueKind.ExpandString);
        CheckReadOnly(Read(), "An expandable string must not be coerced to REG_SZ.");
    }

    private static void Denied(Guid fixture, RegistryKey user)
    {
        using var key = user.CreateSubKey(".denied", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.None);
        key.SetValue(Type, "Video");
        using var permissions = user.OpenSubKey(".denied", RegistryKeyPermissionCheck.ReadWriteSubTree,
            RegistryRights.ReadPermissions | RegistryRights.ChangePermissions);
        using var identity = WindowsIdentity.GetCurrent();
        var original = permissions.GetAccessControl(AccessControlSections.Access);
        var restricted = permissions.GetAccessControl(AccessControlSections.Access);
        restricted.AddAccessRule(new RegistryAccessRule(identity.User, RegistryRights.SetValue, AccessControlType.Deny));
        try
        {
            permissions.SetAccessControl(restricted);
            var denied = SceneOption.ReadFixture(fixture, "CustomExtension", ".denied");
            CheckReadOnly(denied, "Denied write access must disable editing before applying a change.");
            Check(denied.SelectedIndex == 4 && key.GetValue(Type) is "Video", "Denied access must not mask the readable setting.");
        }
        finally
        {
            var restore = new RegistrySecurity();
            restore.SetSecurityDescriptorBinaryForm(original.GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
            permissions.SetAccessControl(restore);
        }
    }

    private static void CheckReadOnly(SceneOption option, string message)
    {
        Check(!string.IsNullOrWhiteSpace(option.ReadOnlyReason), message);
        Reject(() => option.Apply(1));
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch(Exception ex) when(ex is IOException or InvalidOperationException or ArgumentOutOfRangeException) { return; }
        throw new InvalidOperationException("Unsafe or stale scene option change was accepted.");
    }

    private static void Undo() => Check(ChangeHistory.TryUndoLast(out string error), "Scene option undo failed. " + error);
    private static void Check(bool condition, string message)
    {
        if(!condition) throw new InvalidOperationException(message);
    }
}
