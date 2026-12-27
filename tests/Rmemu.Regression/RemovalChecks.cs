using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Rmemu.Regression;

internal static class RemovalChecks
{
    private const string User = @"HKEY_CURRENT_USER\Software\Classes\";

    internal static void Run()
    {
        // 与 CommandEditorChecks 一致，专用随机后缀从未关联到真实文件。任何成功写入都必须只指向此 HKCU 夹具。
        string relative = @"SystemFileAssociations\.Rmemu.Regression.Removal." + Guid.NewGuid().ToString("N");
        string fixture = @"Software\Classes\" + relative;
        Check(ChangeHistory.CaptureSnapshot(@"HKEY_CLASSES_ROOT\" + relative) == null, "fixture already exists");
        // Program.RunIsolated 已将配置放进本轮独立的临时目录。管理员导出使用该配置对应的受信任目录。
        Check(Path.GetFullPath(AppConfig.BackupDir).Equals(Path.Combine(AppContext.BaseDirectory, "Config", "Backup"),
            StringComparison.OrdinalIgnoreCase), "unexpected backup directory");
        var initial = Exports();
        var userFiles = ChangeHistory.IsElevated
            ? Directory.EnumerateFileSystemEntries(AppConfig.BackupDir).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(fixture);
            StaticCommand(root);
            Handler(root, false);
            Handler(root, true);
            Unsupported(root);
            if(userFiles != null)
                Check(userFiles.SetEquals(Directory.EnumerateFileSystemEntries(AppConfig.BackupDir)),
                    "elevated export wrote to the user backup directory");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(fixture, false);
            // 日志保存失败时备份仍会保留。只清理新增且首个节名属于本次随机夹具的文件。
            foreach(string file in Exports().Except(initial, StringComparer.OrdinalIgnoreCase))
            {
                if(ChangeHistory.IsElevated) TrustedRecoveryStore.ValidateFileIfPresent(file);
                string first = File.ReadLines(file, Encoding.Unicode).FirstOrDefault(line => line.StartsWith('['));
                if(first?.StartsWith("[" + User + relative + "\\", StringComparison.OrdinalIgnoreCase) == true) File.Delete(file);
            }
        }
    }

    private static HashSet<string> Exports()
    {
        string directory = ChangeHistory.IsElevated
            ? Path.Combine(Path.GetDirectoryName(TrustedRecoveryStore.GetJournalPath(AppConfig.ConfigDir)), "Exports")
            : AppConfig.BackupDir;
        if(!Directory.Exists(directory)) return new(StringComparer.OrdinalIgnoreCase);
        if(ChangeHistory.IsElevated) TrustedRecoveryStore.ValidateDirectory(directory);
        return Directory.EnumerateFiles(directory, "Menu-*.reg").ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static MenuEntry Row(RegistryKey root, string child, bool visible, Guid? id = null)
    {
        string path = root.Name + "\\" + child;
        string canonical = id.HasValue && !visible ? ShellTarget.AlternatePath(path) : path;
        return new MenuEntry(@"shell:HKEY_CLASSES_ROOT\" + canonical[User.Length..], "Fixture", "", path,
            visible, Target: new ShellTarget(path, id));
    }

    private static void StaticCommand(RegistryKey root)
    {
        const string path = @"shell\Example";
        using(var key = root.CreateSubKey(path))
        {
            key.SetValue("MUIVerb", "Fixture");
            key.SetValue("LegacyDisable", "");
            key.SetValue("Binary", new byte[] { 1, 0, 255 });
            using var command = key.CreateSubKey("command");
            command.SetValue("", @"%TEMP%\fixture.exe", RegistryValueKind.ExpandString);
        }
        var row = Row(root, path, false);
        var before = ChangeHistory.CaptureSnapshot(row.Source);
        var previous = ChangeHistory.Entries.LastOrDefault();
        var originalExports = Exports();
        Refused(row);
        string question = RegistrationRemoval.Prepare(row);
        Check(question?.Contains(row.Source) == true && question.Contains(row.Title) && question.Contains(@"%TEMP%\fixture.exe")
            && question == RegistrationRemoval.Prepare(row),
            "confirmation must identify the selected key and remain stable");
        Refused(row with { });
        Check(ReferenceEquals(previous, ChangeHistory.Entries.LastOrDefault()) && ChangeHistory.SameRuleTemplate(before, ChangeHistory.CaptureSnapshot(row.Source))
            && originalExports.SetEquals(Exports()), "preparation changed data, history or backups");
        RegistrationRemoval.Apply(row);
        Removed(row);
        Refused(row);
        var added = Exports().Except(originalExports, StringComparer.OrdinalIgnoreCase).ToArray();
        Check(added.Length == (AppConfig.AutoBackup ? 1 : 0), "unexpected number of new backups");
        if(AppConfig.AutoBackup)
        {
            string backup = added.Single();
            if(ChangeHistory.IsElevated) TrustedRecoveryStore.ValidateFileIfPresent(backup);
            string contents = File.ReadAllText(backup, Encoding.Unicode);
            Check(contents.Contains("[" + row.Source + "]", StringComparison.OrdinalIgnoreCase)
                && contents.Contains("[" + row.Source + @"\command]", StringComparison.OrdinalIgnoreCase), "wrong backup key or missing command");
        }
        Undo(row, before);
        Refused(row);

        var changed = row with { };
        Check(RegistrationRemoval.Prepare(changed) != null, "cannot prepare metadata conflict");
        using(var key = root.OpenSubKey(path, true)) key.SetValue("Binary", 52);
        Check(RegistrationRemoval.Prepare(changed) == null, "reopening silently updated the baseline");
        Refused(changed);
        Check((int)Registry.GetValue(row.Source, "Binary", 0) == 52, "stale confirmation overwrote metadata");
        var retargeted = row with { };
        Check(RegistrationRemoval.Prepare(retargeted) != null, "cannot prepare command conflict");
        using(var command = root.OpenSubKey(path + @"\command", true)) command.SetValue("", "replacement.exe");
        Refused(retargeted);
        Check((string)Registry.GetValue(row.Source + @"\command", "", null) == "replacement.exe", "a replaced command was removed");
        var selected = row with { };
        Check(RegistrationRemoval.Prepare(selected) != null, "cannot prepare default conflict");
        using(var parent = root.OpenSubKey("shell", true)) parent.SetValue("", "Other, Example");
        Refused(selected);
        using(var parent = root.OpenSubKey("shell", true)) parent.DeleteValue("");
        if(AppConfig.AutoBackup) BackupFailure(root);
    }

    private static void BackupFailure(RegistryKey root)
    {
        // 方括号是合法的注册表键名，但不能安全拼入 .reg 节名。两种权限下导出都必须拒绝。
        const string path = @"shell\Unsafe[Section]";
        using(var command = root.CreateSubKey(path + @"\command")) command.SetValue("", "fixture.exe");
        var row = Row(root, path, true);
        var original = ChangeHistory.CaptureSnapshot(row.Source);
        var files = Exports();
        Check(!SourceInspection.Read(row, default).CanExport, "unsafe export fixture must be rejected");
        Check(RegistrationRemoval.Prepare(row) != null, "cannot prepare backup failure");
        Exception error = Refused(row);
        Check(error is IOException { InnerException: InvalidOperationException }
            && error.Message.StartsWith(AppString.W("BackupFailedNotDeleted"), StringComparison.Ordinal),
            "the export error was not reported to the caller");
        Check(files.SetEquals(Exports()) && ChangeHistory.SameRuleTemplate(original, ChangeHistory.CaptureSnapshot(row.Source)),
            "failed export changed the registration or produced a backup");
    }

    private static void Handler(RegistryKey root, bool disabled)
    {
        Guid id = Guid.NewGuid();
        string name = disabled ? id.ToString("B") : " Leading space";
        string on = @"shellex\ContextMenuHandlers\" + name, off = @"shellex\-ContextMenuHandlers\" + name;
        string path = disabled ? off : on, other = disabled ? on : off;
        using(var key = root.CreateSubKey(path))
        {
            key.SetValue("", disabled ? "Fixture" : id.ToString("B"));
            using var data = key.CreateSubKey("Metadata");
            data.SetValue("Items", new[] { "one", "two" }, RegistryValueKind.MultiString);
        }
        MenuEntry row = Row(root, path, !disabled, id);
        Check(RegistrationRemoval.Prepare(row)?.Contains(id.ToString("B")) == true, "missing handler identity");
        using(var key = root.OpenSubKey(path, true)) key.SetValue("", Guid.NewGuid().ToString("B"));
        Refused(row);
        using(var key = root.OpenSubKey(path, true)) key.SetValue("", disabled ? "Fixture" : id.ToString("B"));
        var conflict = row with { };
        Check(RegistrationRemoval.Prepare(conflict) != null, "cannot prepare conflict");
        using(var opposite = root.CreateSubKey(other)) opposite.SetValue("", Guid.NewGuid().ToString("B"));
        Refused(conflict);
        Check(RegistrationRemoval.Prepare(row with { }) == null, "duplicate registration was allowed");
        root.DeleteSubKeyTree(other);
        var before = ChangeHistory.CaptureSnapshot(row.Source);
        var locked = row with { };
        Check(RegistrationRemoval.Prepare(locked) != null, "cannot prepare journal conflict");
        using(var journal = File.Open(ChangeHistory.StoragePath, FileMode.Open, FileAccess.Read, FileShare.Read)) Refused(locked);
        Check(ChangeHistory.SameRuleTemplate(before, ChangeHistory.CaptureSnapshot(row.Source)), "journal failure lost registration data or ACLs");
        var valid = row with { };
        Check(RegistrationRemoval.Prepare(valid) != null, "restored handler cannot be selected");
        RegistrationRemoval.Apply(valid);
        Removed(valid);
        using(var opposite = root.CreateSubKey(other)) opposite.SetValue("", id.ToString("B"));
        Check(!ChangeHistory.TryUndoLast(out _) && ChangeHistory.CaptureSnapshot(row.Source) == null, "undo ignored the new opposite registration");
        root.DeleteSubKeyTree(other);
        Undo(valid, before);
    }

    private static void Unsupported(RegistryKey root)
    {
        var valid = Row(root, @"shell\Example", false);
        string merged = valid.Id["shell:".Length..];
        foreach(var row in new[]
        {
            valid with { Enabled = null }, valid with { Enabled = true }, valid with { Target = null },
            valid with { Target = new ShellTarget(merged), Source = merged },
            valid with { Action = "rule" }, valid with { Payload = new object() }, valid with { ReadOnlyReason = "protected" },
            valid with { Id = "shell:unrelated" }, valid with { Source = root.Name }, valid with { Target = valid.Target with { IsSubItem = true } },
            Row(root, @"shell\Missing", true), Row(root, @"shell\Example", false, Guid.NewGuid())
        }) Check(RegistrationRemoval.Prepare(row) == null, "accepted unknown, protected or forged row");
        foreach(string child in new[] { @"shell\OpEn", @"shell\Windows.BuiltIn", @"shell\Example\shell\Nested", @"Arbitrary\shell\Example" })
        {
            using var key = root.CreateSubKey(child);
            key.SetValue("LegacyDisable", "");
            using var command = key.CreateSubKey("command");
            command.SetValue("", "fixture.exe");
            Check(RegistrationRemoval.Prepare(Row(root, child, false)) == null, "unsafe static target " + child);
        }
        const string shortcut = @"shellex\-ContextMenuHandlers\Shortcut";
        using(var key = root.CreateSubKey(shortcut)) key.SetValue("", ShellTarget.LnkOpenGuid.ToString("B"));
        Check(RegistrationRemoval.Prepare(Row(root, shortcut, false, ShellTarget.LnkOpenGuid)) == null, "disabled shortcut bypassed protection");
        const string dynamicVerb = @"shell\Dynamic";
        using(var key = root.CreateSubKey(dynamicVerb))
        {
            key.SetValue("ExplorerCommandHandler", Guid.NewGuid().ToString("B"));
            using var command = key.CreateSubKey("command");
            command.SetValue("", "fixture.exe");
        }
        Check(RegistrationRemoval.Prepare(Row(root, dynamicVerb, true)) == null, "dynamic command treated as a static verb");
    }

    private static void Removed(MenuEntry row)
    {
        var entry = ChangeHistory.Entries.Last();
        Check(entry.Target == row.Source && entry.CanUndo && entry.RegistryChanges.Count(c => c.Before != null) == 1
            && entry.RegistryChanges.All(c => c.After == null && (c.Before == null || c.Path == row.Source && c.Path.StartsWith(User)))
            && entry.RegistryChanges.Any(c => c.Path == ShellTarget.OtherStorage(row.Source)) && ChangeHistory.CaptureSnapshot(row.Source) == null,
            "deletion did not record exactly one reversible user key and an absent machine counterpart");
    }

    private static void Undo(MenuEntry row, RegistryHistoryNode before)
    {
        Check(ChangeHistory.TryUndoLast(out string error), error);
        Check(ChangeHistory.SameRuleTemplate(before, ChangeHistory.CaptureSnapshot(row.Source)), "undo lost registration data or ACLs");
    }

    private static Exception Refused(MenuEntry row)
    {
        var latest = ChangeHistory.Entries.LastOrDefault();
        try { RegistrationRemoval.Apply(row); }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex))
        {
            Check(ReferenceEquals(latest, ChangeHistory.Entries.LastOrDefault()), "refused operation appended history");
            return ex;
        }
        throw new InvalidOperationException("Unexpected registration removal");
    }

    private static void Check(bool ok, string message)
    {
        if(!ok) throw new InvalidOperationException("Registration removal: " + message);
    }
}
