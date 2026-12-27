using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Rmemu.Regression;

internal static class ShellNewOrderChecks
{
    internal static void Run()
    {
        Guid id = Guid.NewGuid();
        string branch = $@"Software\Rmemu.Regression.ShellNewOrder.{id:N}";
        ShellNewOrder Read() => ShellNewOrder.ReadFixture(id);
        using(var existing = Registry.CurrentUser.OpenSubKey(branch)) Check(existing == null, "fixture collision");
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(branch);
            int count = ChangeHistory.Entries.Count;
            Check(Read().ReadOnlyReason != null && root.SubKeyCount == 0, "missing key was created");
            root.CreateSubKey("Order").Dispose();
            using var key = root.OpenSubKey("Order", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl);
            using var child = key.CreateSubKey("Unrelated");
            child.SetValue("Keep", "subkey");
            key.SetValue("Other", 37);
            Check(Read().ReadOnlyReason != null && key.ValueCount == 1, "inspection created Classes");
            key.SetValue("Classes", ".invalid");
            Check(Read().ReadOnlyReason != null && key.GetValueKind("Classes") == RegistryValueKind.String, "wrong type was normalized");
            string[] original = ["Folder", ".library-ms", ".lnk", ".First", ".A", ".b", ".C"];
            void Write(string[] values) => key.SetValue("Classes", values, RegistryValueKind.MultiString);
            string[] Current() => (string[])key.GetValue("Classes");
            Write(original);
            var unlocked = Read();
            Check(unlocked.Locked == false && unlocked.ReadOnlyReason != null && unlocked.Items.SequenceEqual(original)
                && !unlocked.Move(4, 1), "unlocked cache must remain diagnostic only");
            Refuses<InvalidOperationException>(() => unlocked.Save(), "unlocked save");
            using var types = root.CreateSubKey("Types");
            using(var type = types.CreateSubKey("Fixture.Document")) type.SetValue("", "Sample");
            foreach(string item in original.Skip(2))
            {
                using var ext = types.CreateSubKey(item);
                ext.SetValue("", "Fixture.Document");
                using var template = ext.CreateSubKey(item == ".b" ? @"Fixture.Document\-ShellNew" : "ShellNew");
                template.SetValue("NullFile", "");
                if(item == ".First")
                {
                    using var config = template.CreateSubKey("Config");
                    config.SetValue("BeforeSeparator", "");
                }
            }
            // Only the random test key receives these fixture ACLs. Never touch Explorer's order key.
            const AccessControlSections access = AccessControlSections.Access;
            byte[] originalAcl = key.GetAccessControl(access).GetSecurityDescriptorBinaryForm();
            string Permissions() => key.GetAccessControl(access).GetSecurityDescriptorSddlForm(access);
            void FixtureLock(RegistryRights deny)
            {
                var security = new RegistrySecurity();
                security.SetSecurityDescriptorBinaryForm(originalAcl, access);
                if(deny != 0) security.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                    deny, AccessControlType.Deny));
                key.SetAccessControl(security);
            }
            try
            {
                FixtureLock(RegistryRights.WriteKey | RegistryRights.Delete);
                string legacyLock = Permissions();
                var legacy = Read();
                Check(legacy.Locked != false && legacy.ReadOnlyReason != null && legacy.Items.SequenceEqual(original)
                    && !legacy.Move(4, 1) && Permissions() == legacyLock, "legacy lock must never be removed or bypassed");
                FixtureLock(RegistryRights.SetValue | RegistryRights.Delete);
                string hardLock = Permissions();
                var blocked = Read();
                Check(blocked.Locked == true && blocked.ReadOnlyReason != null && blocked.Items.SequenceEqual(original)
                    && !blocked.CanMove(4, 1), "a write-denying lock must preserve the visible order");
                Refuses<InvalidOperationException>(() => blocked.Save(), "write-denying lock");
                Check(Permissions() == hardLock && Current().SequenceEqual(original), "diagnosis lifted a lock or changed data");

                // Legacy lock detection recognizes an Everyone deny on Delete alone. This still permits value writes.
                FixtureLock(RegistryRights.Delete);
                string writableLock = Permissions();
                foreach(string[] invalid in new string[][] { [], [".A"], [".A", ".a"], [".A", ".missing"],
                    [".A", @".b\ShellNew"], [".A", "", ".C"], ["Folder", ".library-ms", ".A"] })
                {
                    Write(invalid);
                    var bad = Read();
                    Check(bad.ReadOnlyReason != null && !bad.Move(0, 1), "accepted incomplete or unsupported order");
                }
                Write(original);
                var stale = Read();
                Check(stale.Move(4, 1), "could not prepare a move under a writable lock: " + stale.ReadOnlyReason);
                Write(original.Reverse().ToArray());
                Refuses<IOException>(() => stale.Save(), "stale Classes");
                Check(Current().SequenceEqual(original.Reverse()), "replaced a concurrent order");
                Write(original);
                var regrouped = Read();
                Check(regrouped.Move(4, 1), "prepare before separator change");
                using(var config = types.CreateSubKey(@".A\ShellNew\Config"))
                {
                    config.SetValue("BeforeSeparator", "");
                    Refuses<IOException>(() => regrouped.Save(), "separator changed after preview");
                }
                types.DeleteSubKeyTree(@".A\ShellNew\Config");
                var relocked = Read();
                Check(relocked.Move(4, 1), "prepare before lock change");
                FixtureLock(RegistryRights.SetValue | RegistryRights.Delete);
                Refuses<IOException>(() => relocked.Save(), "lock changed after preview");
                Check(Permissions() == hardLock && Current().SequenceEqual(original), "save lifted the new lock");
                FixtureLock(RegistryRights.Delete);
                var order = Read();
                Check(order.ReadOnlyReason == null && order.Locked == true && order.Items.SequenceEqual(original), "complete order");
                Check(!order.Move(-1, 1) && !order.Move(0, 1) && !order.Move(1, 1) && !order.Move(2, -1)
                    && !order.Move(3, 1) && !order.Move(4, -1) && !order.Move(6, 1) && !order.Move(5, 0)
                    && !order.Move(4, 2), "moved fixed rows, crossed a section, or accepted an invalid index");
                Check(order.Move(4, 1) && order.Move(5, -1) && !order.HasChanges && !order.Save(), "no-op created history");
                Check(order.Move(3, -1) && order.Move(6, -1) && order.Move(5, -1), "adjacent moves");
                string[] expected = ["Folder", ".library-ms", ".First", ".lnk", ".C", ".A", ".b"];
                Check(order.Items.SequenceEqual(expected) && Current().SequenceEqual(original) && ChangeHistory.Entries.Count == count,
                    "preview must not write or drop hidden or disabled entries");
                Check(order.Save() && !order.Save() && !order.Move(4, 1), "preview committed twice");
                var entry = ChangeHistory.Entries.Last();
                Check(ChangeHistory.Entries.Count == count + 1 && entry.CanUndo && entry.Target == key.Name
                    && entry.RegistryChanges.Single().Path == key.Name && entry.RegistryChanges.Single().After.Shallow,
                    "moves should be one shallow, undoable order change");
                Check(Current().SequenceEqual(expected) && key.GetValueKind("Classes") == RegistryValueKind.MultiString
                    && Permissions() == writableLock && key.GetValue("Other") is 37 && child.GetValue("Keep") is "subkey",
                    "save changed permissions, data type, spelling or unrelated values");
                Write(original.Reverse().ToArray());
                Check(!ChangeHistory.TryUndoLast(out _) && Current().SequenceEqual(original.Reverse()), "undo discarded a later edit");
                Write(expected);
                Check(ChangeHistory.TryUndoLast(out string error), "undo failed " + error);
                Check(entry.IsUndone && Current().SequenceEqual(original) && Permissions() == writableLock
                    && key.GetValue("Other") is 37 && child.GetValue("Keep") is "subkey", "undo did not restore the exact order");
            }
            finally { FixtureLock(0); }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(branch, false); }
    }

    private static void Check(bool ok, string message)
    {
        if(!ok) throw new InvalidOperationException("ShellNew order: " + message);
    }

    private static void Refuses<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch(T) { return; }
        throw new InvalidOperationException("ShellNew order accepted " + message);
    }
}
