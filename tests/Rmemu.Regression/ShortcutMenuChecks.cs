using Rmemu.Methods;
using Rmemu.Platform;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;

namespace Rmemu.Regression;

internal static class ShortcutMenuChecks
{
    private static void Check(bool result, string reason)
    {
        if(!result) throw new InvalidOperationException("Shortcut menu: " + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch(Exception ex) when(ex is InvalidOperationException or InvalidDataException or IOException or ArgumentException) { return; }
        throw new InvalidOperationException("Shortcut menu accepted " + reason);
    }

    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("Rmemu.Shortcut.");
        try
        {
            LabelsAndOrder();
            var fields = new ShortcutFields("示例", Path.Combine(root.FullName, "missing.exe"), "--arg \"示例\"", root.FullName,
                Path.Combine(root.FullName, "missing.ico"), -5, true);
            var image = ShortcutMenu.RenderLink(fields, false);
            Check(ShortcutMenu.ReadFields(image, fields.Name) == fields, "link stream lost fields");
            string path = Path.Combine(root.FullName, "readonly.lnk");
            File.WriteAllBytes(path, image);
            File.SetAttributes(path, FileAttributes.ReadOnly);
            try
            {
                using var link = new ShellLink();
                link.Load(path);
                Check(link.TargetPath == fields.TargetPath && link.RunAsAdministrator && !File.Exists(link.TargetPath)
                    && File.ReadAllBytes(path).SequenceEqual(image), "read-only inspection changed the link or followed its target");
            }
            finally { File.SetAttributes(path, FileAttributes.Normal); }
            var edited = fields with { Name = "新名称", IconPath = "", IconIndex = 0, RunAsAdministrator = false, Arguments = "" };
            var changed = ShortcutMenu.RenderLink(edited, false, image);
            Check(ShortcutMenu.ReadFields(changed, edited.Name) == edited, "cleared shortcut fields were lost");
            var named = ShortcutMenu.RenderLink(fields, true, image);
            using(var link = new ShellLink())
            {
                link.LoadImage(named);
                Check(link.Description == fields.Name && link.TargetPath == fields.TargetPath, "Win+X description was not synchronized");
            }
            Reject(() => ShortcutMenu.RenderLink(fields with { TargetPath = @"\\server\share\test.exe" }, false), "UNC target");
            Reject(() => ShortcutMenu.RenderLink(fields with { Arguments = "a\0b" }, false), "truncated argument");
            string sendTo = Directory.CreateDirectory(Path.Combine(root.FullName, "SendTo")).FullName;
            string winX = Directory.CreateDirectory(Path.Combine(root.FullName, "WinX")).FullName;
            string group = Directory.CreateDirectory(Path.Combine(winX, "Group1")).FullName;
            File.WriteAllBytes(Path.Combine(group, "02 - same.lnk"), named);
            File.WriteAllBytes(Path.Combine(group, "01 - same.lnk"), changed);
            File.WriteAllText(Path.Combine(group, "desktop.ini"), "[LocalizedFileNames]\r\n01 - same.lnk=乙\r\n02 - same.lnk=甲\r\n", Encoding.Unicode);
            File.WriteAllText(Path.Combine(sendTo, "sample.DeskLink"), "recipient");
            ShortcutTransaction.WithTestRoot(root.FullName, () =>
            {
                var rows = SpecialCatalog.Load("WinX", default);
                Check(rows.Count == 3 && rows[1].Title == fields.Name && rows[2].Title == "乙"
                    && rows.All(row => row.Source.StartsWith(winX + "\\", StringComparison.Ordinal)), "inventory order or title");
                Check(File.ReadAllBytes(rows[1].Source).SequenceEqual(named), "inventory rewrote the source");
                if(!ChangeHistory.IsElevated) return;
                Check(rows.All(row => !ShortcutMenu.CanManage(row)), "elevated rows editable");
                Reject(() => ShortcutMenu.PreviewCreate("SendTo", null, fields), "elevated creation");
                Reject(() => ShortcutMenu.PreviewDelete(rows[0]), "elevated deletion");
            });
            if(!ChangeHistory.IsElevated) RunJournal(root.FullName);
        }
        finally
        {
            // A Win+X group is deliberately read-only so the shell consults desktop.ini.
            foreach(string path in Directory.EnumerateFileSystemEntries(root.FullName, "*", SearchOption.AllDirectories))
                if(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, FileAttributes.Normal);
            root.Delete(true);
        }
    }

    private static void LabelsAndOrder()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("[.ShellClassInfo]\nKeep = yes\n[LocalizedFileNames]\n01 - same.lnk=甲\n;comment\n02 - same.lnk=@shell32.dll,-1\n[other]\nkey=1");
        var labels = new DesktopIni(bytes);
        Check(ReferenceEquals(labels.Image(), bytes), "read-only labels changed encoding");
        var moves = ShortcutMenu.OrderChanges(["01 - same.lnk", "02 - same.lnk"], labels);
        var saved = labels.Image();
        var actual = new DesktopIni(saved);
        Check(moves.Length == 2 && actual.Get("01 - SAME.lnk") == "@shell32.dll,-1" && actual.Get("02 - same.lnk") == "甲",
            "swapped labels were overwritten or translated");
        string text = Encoding.Unicode.GetString(saved);
        Check(text.StartsWith("\uFEFF[.ShellClassInfo]\nKeep = yes\n", StringComparison.Ordinal) && text.Contains(";comment\n")
            && text.EndsWith("[other]\nkey=1", StringComparison.Ordinal), "unrelated desktop.ini content changed");
        Reject(() => labels.Set("unsafe.lnk", "name\r\n[section]"), "INI section injection");
        Reject(() => new DesktopIni(Encoding.UTF8.GetBytes("[LocalizedFileNames]\nx=1\nX=2")), "duplicate name");
        var many = ShortcutMenu.OrderChanges(Enumerable.Range(0, 100).Select(i => $"name - {i}.lnk").ToArray(), new DesktopIni(null));
        Check(many[0].To == "100 - name - 0.lnk" && many[^1].To == "001 - name - 99.lnk", "wide numbering or nonnumeric prefix");
    }

    // Keep all fixture paths, including persisted undo entries, out of the regression host's journal cache.
    private static void RunJournal(string root)
    {
        var context = new AssemblyLoadContext("Shortcut menu journal", isCollectible: true);
        try
        {
            context.LoadFromAssemblyPath(typeof(ChangeHistory).Assembly.Location);
            var tests = context.LoadFromAssemblyPath(typeof(ShortcutMenuChecks).Assembly.Location);
            var type = tests.GetType(typeof(ShortcutMenuChecks).FullName, throwOnError: true);
            type.GetMethod(nameof(Journal), BindingFlags.Static | BindingFlags.NonPublic).CreateDelegate<Action<string>>()(root);
        }
        finally { context.Unload(); }
    }

    private static void Journal(string root)
    {
        AppConfig.BackupDir = root;
        Check(Path.GetDirectoryName(ChangeHistory.StoragePath) == root, "journal escaped fixture");
        bool previous = AppConfig.WinXSortable;
        try
        {
            ShortcutTransaction.WithTestRoot(root, () =>
            {
                Check(SpecialCatalog.MenuFolder("SendTo") == Path.Combine(root, "SendTo"), "SendTo escaped fixture");
                Check(SpecialCatalog.MenuFolder("WinX") == Path.Combine(root, "WinX"), "WinX escaped fixture");
                SendTo(root);
                WinX(root);
            });
        }
        finally { AppConfig.WinXSortable = previous; }
    }

    private static MenuEntry Row(string scene, string path) => SpecialCatalog.Load(scene, default).Single(row => row.Source == path);
    private static void Undo() => Check(ChangeHistory.TryUndoLast(out string reason), "undo " + reason);

    private static void SendTo(string root)
    {
        string folder = Path.Combine(root, "SendTo"), ini = Path.Combine(folder, "desktop.ini");
        var fields = new ShortcutFields("新名称", Path.Combine(root, "sample.exe"), "--example", root);
        var plan = ShortcutMenu.PreviewCreate("SendTo", null, fields);
        string path = plan.ResultPath;
        Check(plan.Preview.Contains(path) && !File.Exists(path) && !File.Exists(ini), "preview wrote a link or a label");
        File.WriteAllText(ini, "[keep]\r\nOther=1\r\n", Encoding.Unicode);
        Reject(plan.Apply, "stale desktop.ini");
        Check(!File.Exists(path) && File.ReadAllText(ini).Contains("Other=1"), "stale label overwrote external change");
        plan = ShortcutMenu.PreviewCreate("SendTo", null, fields);
        plan.Apply();
        Reject(plan.Apply, "replayed confirmation");
        var row = Row("SendTo", path);
        Check(ShortcutMenu.Inspect(row).Fields == fields && File.GetAttributes(ini).HasFlag(FileAttributes.Hidden | FileAttributes.System), "create and inspect");
        Reject(() => ShortcutMenu.PreviewRename(row with { Source = ini }, "错误"), "forged source");
        var next = fields with { Name = "更新", Arguments = "--changed", RunAsAdministrator = true };
        var edit = ShortcutMenu.PreviewEdit(row, next);
        byte[] original = File.ReadAllBytes(path), labels = File.ReadAllBytes(ini);
        using(var locked = File.Open(ChangeHistory.StoragePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Reject(edit.Apply, "locked journal");
        Check(original.SequenceEqual(File.ReadAllBytes(path)) && labels.SequenceEqual(File.ReadAllBytes(ini)), "failed save left a partial edit");
        ShortcutMenu.PreviewEdit(Row("SendTo", path), next).Apply();
        Check(ShortcutMenu.Inspect(Row("SendTo", path)).Fields == next, "edit lost fields");
        ShortcutMenu.PreviewDelete(Row("SendTo", path)).Apply();
        Check(!File.Exists(path) && DesktopIni.GetLocalizedFileNames(path) == "", "delete left a stale name");
        Undo();
        Check(ShortcutMenu.Inspect(Row("SendTo", path)).Fields == next, "undo did not restore link and label");
        string recipient = Path.Combine(folder, "sample.DeskLink");
        ShortcutMenu.PreviewRename(Row("SendTo", recipient), "桌面").Apply();
        Check(Row("SendTo", recipient).Title == "桌面" && File.ReadAllText(recipient) == "recipient", "recipient rename touched the original");
        string template = Directory.CreateDirectory(Path.Combine(root, @"Default\AppData\Roaming\Microsoft\Windows\SendTo")).FullName;
        File.WriteAllText(Path.Combine(template, "sample.DeskLink"), "do not overwrite");
        File.WriteAllText(Path.Combine(template, "zip.ZFSendToTarget"), "default");
        var restore = ShortcutMenu.PreviewRestore("SendTo");
        File.WriteAllText(Path.Combine(template, "zip.ZFSendToTarget"), "external");
        Reject(restore.Apply, "changed template");
        ShortcutMenu.PreviewRestore("SendTo").Apply();
        Check(!File.Exists(path) && File.ReadAllText(recipient) == "recipient" && File.ReadAllText(Path.Combine(folder, "zip.ZFSendToTarget")) == "external"
            && File.ReadAllText(ini).Contains("Other=1"), "restore changed unrelated settings or overwrote a recipient");
        Undo();
    }

    private static void WinX(string root)
    {
        string folder = Path.Combine(root, "WinX", "Group1"), a = Path.Combine(folder, "01 - same.lnk"), b = Path.Combine(folder, "02 - same.lnk");
        byte[] first = File.ReadAllBytes(a), second = File.ReadAllBytes(b);
        AppConfig.WinXSortable = false;
        Reject(() => ShortcutMenu.PreviewMove(Row("WinX", a), true), "disabled sorting");
        AppConfig.WinXSortable = true;
        Reject(() => ShortcutMenu.PreviewMove(Row("WinX", b), true), "upper bound");
        var plan = ShortcutMenu.PreviewMove(Row("WinX", a), true);
        string extra = Path.Combine(folder, "another.lnk");
        File.WriteAllBytes(extra, first);
        Reject(plan.Apply, "changed membership");
        File.Delete(extra);
        ShortcutMenu.PreviewMove(Row("WinX", a), true).Apply();
        Check(File.ReadAllBytes(a).SequenceEqual(second) && File.ReadAllBytes(b).SequenceEqual(first)
            && DesktopIni.GetLocalizedFileNames(a) == "甲" && DesktopIni.GetLocalizedFileNames(b) == "乙", "permutation did not move raw labels and files together");
        Undo();
        Reject(() => ShortcutMenu.PreviewCreateGroup(@"..\Outside"), "path traversal");
        var create = ShortcutMenu.PreviewCreateGroup("Group2");
        create.Apply();
        string group = create.ResultPath;
        Check(ShortcutMenu.Groups().Contains("Group2") && File.GetAttributes(group).HasFlag(FileAttributes.ReadOnly), "new group");
        var move = ShortcutMenu.PreviewChangeGroup(Row("WinX", a), "Group2");
        move.Apply();
        Check(!File.Exists(a) && DesktopIni.GetLocalizedFileNames(a) == "" && DesktopIni.GetLocalizedFileNames(move.ResultPath) == "乙", "cross-group names");
        ShortcutMenu.PreviewRename(Row("WinX", move.ResultPath), "组内名称").Apply();
        Check(Row("WinX", move.ResultPath).Title == "组内名称" && DesktopIni.GetLocalizedFileNames(move.ResultPath) == "组内名称", "Win+X description and name");
        var rename = ShortcutMenu.PreviewRename(Row("WinX", group), "Group3");
        rename.Apply();
        Check(!Directory.Exists(group) && Directory.Exists(rename.ResultPath), "rename group");
        ShortcutMenu.PreviewDelete(Row("WinX", rename.ResultPath)).Apply();
        Check(!Directory.Exists(rename.ResultPath), "group removal");
        Undo();
        Check(File.Exists(Path.Combine(rename.ResultPath, Path.GetFileName(move.ResultPath))), "group undo");
    }
}
