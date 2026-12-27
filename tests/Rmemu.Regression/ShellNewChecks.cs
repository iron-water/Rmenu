using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Rmemu.Regression;

internal static class ShellNewChecks
{
    internal static void Run()
    {
        // Both simulated Classes stores and the Explorer order key live under a disposable HKCU branch.
        Guid id = Guid.NewGuid();
        string fixture = $@"Software\Rmemu.Regression.ShellNew.{id:N}";
        const string extension = ".sample";
        const string type = "Fixture.Document.1";
        const string target = @"User\.sample\ShellNew";
        ShellNewRegistration Inspect(string value = extension) => ShellNewRegistration.InspectFixture(value, id);
        using(var existing = Registry.CurrentUser.OpenSubKey(fixture)) Check(existing == null, "fixture collision");
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(fixture);
            using var user = root.CreateSubKey("User");
            using var machine = root.CreateSubKey("Machine");
            using var ext = user.CreateSubKey(extension);
            int count = ChangeHistory.Entries.Count;
            foreach(string bad in new[] { null, "", ".", "..", "a.b", @".txt\ShellNew", "foo/bar", "a\0b", " *", "a:",
                "file.txt", ".txt ", ".LNK", ".library-ms", ".url", "CMD", ".exe", new string('x', 255) })
                Refuses<ArgumentException>(() => Inspect(bad), "invalid extension " + bad);
            Refuses<InvalidOperationException>(() => Inspect("missing"), "unregistered extension");
            Refuses<InvalidOperationException>(() => Inspect(), "missing association");
            foreach(string bad in new[] { "", "..", "Folder", "lnkfile", @"Applications\fixture.exe", "App/Path", ".other" })
            {
                ext.SetValue("", bad);
                Refuses<InvalidOperationException>(() => Inspect(), "invalid ProgID");
            }
            ext.SetValue("", 7);
            Refuses<InvalidOperationException>(() => Inspect(), "non-string ProgID");
            ext.SetValue("", type);
            Refuses<InvalidOperationException>(() => Inspect(), "absent ProgID registration");
            using var document = user.CreateSubKey(type);
            Refuses<InvalidOperationException>(() => Inspect(), "missing menu caption");
            document.SetValue("FriendlyTypeName", "Sample document");
            ext.SetValue("Keep", 42);
            var preview = Inspect("sample");
            Check(preview.Extension == extension && preview.ProgId == type && preview.Title == "Sample document"
                && preview.StoragePath == root.Name + "\\" + target, "preview data or storage path");
            Check(ChangeHistory.CaptureSnapshot(preview.StoragePath) == null && ChangeHistory.Entries.Count == count,
                "inspection or rejection wrote data");

            using(var choice = root.CreateSubKey(@"Explorer\FileExts\.sample\UserChoice"))
            {
                choice.SetValue("ProgId", "Fixture.Alternate");
                Refuses<IOException>(() => preview.Create(), "changed user choice");
            }
            root.DeleteSubKeyTree(@"Explorer\FileExts");
            using(var conflicting = machine.CreateSubKey(extension))
            {
                conflicting.SetValue("", "Other.ProgId");
                Refuses<IOException>(() => Inspect(), "ambiguous physical association");
            }
            machine.DeleteSubKeyTree(extension);
            foreach(string duplicate in new[] { @"User\.sample\ShellNew", @"User\.sample\-ShellNew",
                @"User\.sample\Fixture.Document.1\-ShellNew", @"Machine\.sample\ShellNew",
                @"Machine\.sample\Old.ProgId\ShellNew", @"User\Fixture.Document.1\ShellNew" })
            {
                using(var other = root.CreateSubKey(duplicate))
                {
                    other.SetValue("Keep", "original");
                    Refuses<InvalidOperationException>(() => preview.Create(), "duplicate " + duplicate);
                    Check(other.ValueCount == 1 && other.GetValue("Keep") is "original", "existing template modified");
                }
                root.DeleteSubKeyTree(duplicate);
            }
            document.SetValue("FriendlyTypeName", "Changed document");
            Refuses<IOException>(() => preview.Create(), "stale preview");
            document.SetValue("FriendlyTypeName", "Sample document");
            const string orderPath = @"Explorer\Discardable\PostSetup\ShellNew";
            root.CreateSubKey(orderPath).Dispose();
            using(var order = root.OpenSubKey(orderPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl))
            {
                order.SetValue("Classes", new[] { ".other" }, RegistryValueKind.MultiString);
                RegistrySecurity before = order.GetAccessControl(AccessControlSections.Access);
                var locked = order.GetAccessControl(AccessControlSections.Access);
                locked.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                    RegistryRights.SetValue, AccessControlType.Deny));
                try
                {
                    order.SetAccessControl(locked);
                    Refuses<InvalidOperationException>(() => preview.Create(), "locked sorting");
                    Check(order.GetValue("Classes") is string[] values && values.SequenceEqual(new[] { ".other" }), "order changed");
                }
                finally
                {
                    var restore = new RegistrySecurity();
                    restore.SetSecurityDescriptorBinaryForm(before.GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
                    order.SetAccessControl(restore);
                }
            }
            // The parent allows creation, but an inherited restriction prevents the journal's undo preflight.
            // The newly written template must be rolled back before any history entry is accepted.
            user.CreateSubKey(".restricted").Dispose();
            using(var restricted = user.OpenSubKey(".restricted", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.FullControl))
            {
                restricted.SetValue("", type);
                var acl = restricted.GetAccessControl(AccessControlSections.Access);
                acl.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                    RegistryRights.TakeOwnership, InheritanceFlags.ContainerInherit, PropagationFlags.InheritOnly, AccessControlType.Deny));
                restricted.SetAccessControl(acl);
                var denied = Inspect(".restricted");
                Refuses<IOException>(() => denied.Create(), "creation that cannot be undone");
                Check(restricted.SubKeyCount == 0 && restricted.GetValue("") is type, "undo preflight did not roll back");
            }
            Check(ChangeHistory.Entries.Count == count && ChangeHistory.CaptureSnapshot(preview.StoragePath) == null,
                "rejected creation left a template or a journal entry");
            Check(preview.Create(), "creation failed");
            var entry = ChangeHistory.Entries.Last();
            Check(entry.CanUndo && entry.Target == preview.StoragePath && entry.RegistryChanges.Count(c => c.After != null) == 1
                && entry.RegistryChanges.All(c => c.Path.StartsWith(root.Name + "\\", StringComparison.OrdinalIgnoreCase))
                && entry.RegistryChanges.Any(c => c.Path == machine.Name + @"\.sample\ShellNew" && c.Before == null && c.After == null),
                "journal must guard the other store and only change the user template");
            using(var created = root.OpenSubKey(target, true))
            {
                Check(created != null && created.ValueCount == 1 && created.SubKeyCount == 0 && created.GetValue("NullFile") is ""
                    && created.GetValueKind("NullFile") == RegistryValueKind.String, "expected only an empty REG_SZ NullFile");
                Refuses<InvalidOperationException>(() => preview.Create(), "duplicate after creation");
                created.SetValue("External", "later");
                Check(!ChangeHistory.TryUndoLast(out _) && created.GetValue("External") is "later", "undo overwrote a later edit");
                created.DeleteValue("External");
            }
            Check(ChangeHistory.TryUndoLast(out string error), "undo failed " + error);
            Check(entry.IsUndone && ChangeHistory.CaptureSnapshot(preview.StoragePath) == null && ext.GetValue("") is type
                && ext.GetValue("Keep") is 42, "undo changed the association or left the template");

            // Machine-only associations need a new user container, with no per-user ProgID override.
            using var systemExt = machine.CreateSubKey(".blank");
            systemExt.SetValue("", type);
            var blank = Inspect(".blank");
            Check(blank.Create(), "machine association could not create a current-user template");
            using(var container = user.OpenSubKey(".blank"))
                Check(container != null && container.ValueCount == 0 && container.GetSubKeyNames().SequenceEqual(new[] { "ShellNew" })
                    && systemExt.GetValue("") is type && systemExt.SubKeyCount == 0, "machine registration or user association changed");
            Check(ChangeHistory.TryUndoLast(out error), "container undo failed " + error);
            using var removed = user.OpenSubKey(".blank");
            Check(removed == null && systemExt.GetValue("") is type, "new container survived undo");

            foreach(string suffix in new[] { ".c", ".html", ".rar", ".rtf", ".xlsx", ".xml", ".zip" })
            {
                using var association = user.CreateSubKey(suffix);
                association.SetValue("", type);
                var template = Inspect(suffix.ToUpperInvariant());
                Check(template.TemplateLength > 0 && template.Create(), "embedded template not installed for " + suffix);
                using(var data = association.OpenSubKey("ShellNew"))
                    Check(data.GetValue("Data") is byte[] bytes && bytes.Length == template.TemplateLength
                        && data.GetValue("NullFile") == null, "wrong template image for " + suffix);
                Check(ChangeHistory.TryUndoLast(out error) && association.SubKeyCount == 0, "binary template undo: " + error);
                Check(ShellNewRegistration.InspectFixture(suffix, id, false).TemplateLength == 0, "explicit blank file ignored");
            }
            Refuses<ArgumentException>(() => Inspect(".reg"), "import template");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(fixture, false); }
    }

    private static void Check(bool ok, string message)
    {
        if(!ok) throw new InvalidOperationException("ShellNew: " + message);
    }

    private static void Refuses<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch(T) { return; }
        throw new InvalidOperationException("ShellNew accepted " + message);
    }
}
