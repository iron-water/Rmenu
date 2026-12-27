using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace Rmemu.Regression;

internal static class ShortcutTransactionChecks
{
    private static void Check(bool condition, string message)
    {
        if(!condition) throw new InvalidOperationException("Shortcut transaction: " + message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException) { return; }
        throw new InvalidOperationException("Shortcut transaction accepted " + message);
    }

    private static void Commit(ShortcutTransaction plan, string label)
        => Check(plan.TryCommit(label, out string error) && error == null, label + " " + error);

    private static void Undo(string label)
        => Check(ChangeHistory.TryUndoLast(out string error) && error == null, "undo " + label + " " + error);

    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("Rmemu.Shortcut.");
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "WinX", "Group1"));
            Directory.CreateDirectory(Path.Combine(root.FullName, "SendTo"));
            Isolated(root.FullName, 0);
            if(ChangeHistory.IsElevated) return;
            Isolated(root.FullName, 1);
            Isolated(root.FullName, 2);
        }
        finally
        {
            foreach(string path in Directory.EnumerateFiles(root.FullName, "*", SearchOption.AllDirectories))
                File.SetAttributes(path, FileAttributes.Normal);
            root.Delete(true);
        }
    }

    // A new reader must see the same v3 journal without leaking temporary paths into the regression host's journal.
    private static void Isolated(string root, int phase)
    {
        var context = new AssemblyLoadContext("Shortcut transaction", isCollectible: true);
        try
        {
            context.LoadFromAssemblyPath(typeof(ChangeHistory).Assembly.Location);
            var tests = context.LoadFromAssemblyPath(typeof(ShortcutTransactionChecks).Assembly.Location);
            var type = tests.GetType(typeof(ShortcutTransactionChecks).FullName, throwOnError: true);
            type.GetMethod(nameof(Phase), BindingFlags.Static | BindingFlags.NonPublic).CreateDelegate<Action<string, int>>()(root, phase);
        }
        finally { context.Unload(); }
    }

    private static void Phase(string root, int phase) => ShortcutTransaction.WithTestRoot(root, () =>
    {
        string send = ShortcutTransaction.MenuFolder("SendTo");
        string group = Path.Combine(ShortcutTransaction.MenuFolder("WinX"), "Group1");
        string file = Path.Combine(send, "sample.lnk");
        if(ChangeHistory.IsElevated)
        {
            Reject(() => new ShortcutTransaction().Write(file, [1]), "elevated write");
            Check(!File.Exists(file), "elevated write escaped");
            return;
        }
        AppConfig.BackupDir = root;
        string journal = Path.Combine(root, "ChangeHistory.json");
        Check(ChangeHistory.StoragePath == journal, "journal outside fixture");
        if(phase == 2)
        {
            var original = File.ReadAllBytes(journal);
            Check(ChangeHistory.Entries.Count == 0 && ChangeHistory.LastError != null && !ChangeHistory.CanUndo,
                "v2 accepted a v3 payload");
            var refused = new ShortcutTransaction();
            refused.Write(Path.Combine(send, "refused.lnk"), [1]);
            Check(!refused.TryCommit("invalid journal", out _) && original.SequenceEqual(File.ReadAllBytes(journal))
                && !File.Exists(Path.Combine(send, "refused.lnk")), "invalid journal overwritten");
            return;
        }
        if(phase == 1)
        {
            Check(ChangeHistory.Entries[^1].Description == "delete" && ChangeHistory.CanUndo, "v3 reload");
            Undo("delete");
            Check(File.ReadAllText(file) == "second", "delete restored wrong content");
            Undo("edit");
            Check(File.ReadAllText(file) == "first" && File.GetAttributes(file).HasFlag(FileAttributes.Hidden), "edit restore");
            Undo("visibility");
            Check(!File.GetAttributes(file).HasFlag(FileAttributes.Hidden) && !ChangeHistory.CanUndo, "v2 undo after recreated file");
            string text = File.ReadAllText(journal);
            Check(text.Contains("\"Version\":3"), "v3 marker missing");
            File.WriteAllText(journal, text.Replace("\"Version\":3", "\"Version\":2"));
            return;
        }

        File.WriteAllText(journal, "{\"Version\":1,\"Entries\":[]}");
        Boundaries(root, send, group);
        BatchChecks(group, journal);
        GroupChecks(group);
        File.WriteAllText(file, "first");
        Check(ChangeHistory.TryToggleFile(FileVisibility.Capture(file), "visibility", out string error), "toggle " + error);
        var edit = new ShortcutTransaction();
        edit.Read(file);
        edit.Write(file, "second"u8.ToArray());
        Commit(edit, "edit");
        var delete = new ShortcutTransaction();
        delete.Delete(file);
        Commit(delete, "delete");
        Check(!File.Exists(file) && !Directory.EnumerateFiles(send, ".Rmemu-*").Any(), "delete staging leaked");
        using var document = JsonDocument.Parse(File.ReadAllBytes(journal));
        Check(document.RootElement.GetProperty("Version").GetInt32() == 3, "missing v3");
    });

    private static void Boundaries(string root, string send, string group)
    {
        string link = Path.Combine(send, "item.lnk");
        File.WriteAllBytes(link, [1]);
        foreach(string invalid in new[]
        {
            Path.Combine(root, "outside.lnk"), Path.Combine(send, "..", "SendTo", "escape.lnk"), link + ":stream",
            link + ".", Path.Combine(send, "NUL.lnk"), Path.Combine(send, "other.exe"), Path.Combine(group, "app.DeskLink"),
            Path.Combine(group, "child", "nested.lnk"), Path.Combine(send, "folder", "nested.lnk"), @"\\?\" + link,
            @"\\server\share\item.lnk", "relative.lnk"
        }) Reject(() => new ShortcutTransaction().Read(invalid), invalid);
        Reject(() => new ShortcutTransaction().Write(link, [2]), "unread existing file");
        Reject(() => new ShortcutTransaction().Write(Path.Combine(group, "large.lnk"), new byte[1024 * 1024 + 1]), "size limit");
        string other = Path.Combine(root, "outside.lnk");
        File.CreateHardLink(other, link);
        Reject(() => new ShortcutTransaction().Read(link), "hard link");
        File.Delete(other);
        var stale = new ShortcutTransaction();
        var copy = stale.Read(link);
        copy[0] = 9;
        stale.Write(link, [2]);
        File.WriteAllBytes(link, [3]);
        Check(!stale.TryCommit("stale", out _) && File.ReadAllBytes(link)[0] == 3, "stale edit overwrote external change");
        var moved = new ShortcutTransaction();
        string destination = Path.Combine(send, "destination.lnk");
        moved.Move(link, destination);
        File.WriteAllBytes(destination, [4]);
        Check(!moved.TryCommit("collision", out _) && File.ReadAllBytes(destination)[0] == 4 && File.Exists(link), "late collision");
        var duplicate = new ShortcutTransaction();
        duplicate.Move(link, destination);
        Check(!duplicate.TryCommit("occupied", out _), "occupied target");
        foreach(string extension in new[] { ".DeskLink", ".ZFSendToTarget", ".MAPIMail", ".Bluetooth" })
        {
            string path = Path.Combine(send, "recipient" + extension);
            var add = new ShortcutTransaction();
            add.Write(path, []);
            Commit(add, "recipient");
            var replace = new ShortcutTransaction();
            replace.Read(path);
            Reject(() => replace.Write(path, [7]), "recipient overwrite");
            Undo("recipient");
            Check(!File.Exists(path), "recipient creation undo");
        }
    }

    private static void BatchChecks(string group, string journal)
    {
        string first = Path.Combine(group, "01 - Name.lnk"), second = Path.Combine(group, "02 - Name.lnk");
        string ini = Path.Combine(group, "desktop.ini");
        File.WriteAllText(first, "A");
        File.WriteAllText(second, "B");
        File.WriteAllBytes(ini, [1, 2]);
        var identity = FileVisibility.Capture(first);
        ShortcutTransaction Plan()
        {
            var plan = new ShortcutTransaction();
            Check(plan.Links(group).Length == 2, "link listing");
            plan.Move(first, second);
            plan.Move(second, first);
            plan.Read(ini);
            plan.Write(ini, [3, 4]);
            return plan;
        }
        void Original()
        {
            Check(identity.Matches(true) && File.ReadAllText(first) == "A" && File.ReadAllText(second) == "B"
                && File.ReadAllBytes(ini)[0] == 1 && !Directory.EnumerateFiles(group, ".Rmemu-*").Any(), "permutation rollback");
        }
        var stale = Plan();
        string intervening = Path.Combine(group, "intervening.lnk");
        File.WriteAllText(intervening, "x");
        Check(!stale.TryCommit("stale order", out _), "stale order accepted");
        File.Delete(intervening);
        var plan = Plan();
        bool reached = false;
        Check(!plan.TryCommit("callback", out _, () => { reached = true; throw new IOException("injected"); }) && reached,
            "verification did not run");
        Original();
        using(var locked = File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Check(!Plan().TryCommit("locked", out _), "locked journal accepted");
            var deletion = new ShortcutTransaction();
            deletion.Delete(first);
            Check(!deletion.TryCommit("locked delete", out _), "locked delete accepted");
        }
        Original();
        Commit(Plan(), "swap");
        Check(File.ReadAllText(first) == "B" && File.ReadAllText(second) == "A" && File.ReadAllBytes(ini)[0] == 3
            && File.GetAttributes(ini).HasFlag(FileAttributes.Hidden | FileAttributes.System), "swap or label missing");
        using(var locked = File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.Read))
            Check(!ChangeHistory.TryUndoLast(out _) && File.ReadAllText(first) == "B" && ChangeHistory.CanUndo, "locked undo");
        var saved = File.GetAttributes(ini);
        File.SetAttributes(ini, saved | FileAttributes.NotContentIndexed);
        Check(!ChangeHistory.TryUndoLast(out _) && File.ReadAllText(first) == "B", "external attribute overwritten");
        File.SetAttributes(ini, saved);
        Undo("swap");
        Original();
    }

    private static void GroupChecks(string group)
    {
        string other = Path.Combine(Path.GetDirectoryName(group), "Group2");
        var create = new ShortcutTransaction();
        create.CreateGroup(other);
        Commit(create, "create group");
        string ini = Path.Combine(other, "desktop.ini");
        Check(File.GetAttributes(other).HasFlag(FileAttributes.ReadOnly) && File.ReadAllBytes(ini).SequenceEqual(new byte[] { 0xff, 0xfe })
            && File.GetAttributes(ini).HasFlag(FileAttributes.Hidden | FileAttributes.System), "new group defaults");
        string extra = Path.Combine(other, "other.txt");
        File.WriteAllText(extra, "external");
        Reject(() => new ShortcutTransaction().Delete(other), "unrelated files in group");
        Check(!ChangeHistory.TryUndoLast(out _) && File.ReadAllText(extra) == "external", "unexpected group content lost");
        File.Delete(extra);
        Undo("create group");
        Check(!Directory.Exists(other), "group creation undo");
        var rename = new ShortcutTransaction();
        rename.Move(group, other);
        Commit(rename, "rename group");
        var remove = new ShortcutTransaction();
        remove.Delete(other);
        Commit(remove, "delete group");
        Check(!Directory.Exists(other), "group not deleted");
        Undo("delete group");
        Undo("rename group");
        Check(File.ReadAllText(Path.Combine(group, "01 - Name.lnk")) == "A" && !Directory.Exists(other), "group round trip");
    }
}
