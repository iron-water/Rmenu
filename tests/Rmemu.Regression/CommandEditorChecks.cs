using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;

namespace Rmemu.Regression;

internal static class CommandEditorChecks
{
    private static void Check(bool condition, string message)
    {
        if(!condition) throw new InvalidOperationException("Command editor: " + message);
    }

    private static void Refuses<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch(T) { return; }
        throw new InvalidOperationException("Command editor accepted " + message);
    }

    private static MenuEntry Row(string path, bool visible = true)
        => new("shell:" + path, "List caption", "Shell", path, visible, Target: new ShellTarget(path));

    private static void Undo()
    {
        Check(ChangeHistory.TryUndoLast(out string error), "undo failed: " + error);
    }

    internal static void Run()
    {
        Check(CommandEditorSession.CanCreate("File", null) && CommandEditorSession.CanCreate("DirectoryType", "Image")
            && CommandEditorSession.CanCreate("CustomExtension", "txt"), "expected static locations");
        Check(CommandEditorSession.CanCreate("PerceivedType", "Application")
            && CommandEditorSession.CanCreate("CustomRegPath", @"HKCR\Directory\Background")
            && CommandEditorSession.CanCreate("CustomRegPath", @"HKEY_CURRENT_USER\Software\Classes\Folder"), "known scene aliases");
        foreach(string path in new[] { @"HKCR\Arbitrary", @"HKLM\Software\Classes\Folder", @"HKCR\Directory\shell",
            @"HKCU\Software\Test", @"HKCR\CLSID\{645FF040-5081-101B-9F08-00AA002F954E}", @"HKCR\Directory\..\Folder" })
            Check(!CommandEditorSession.CanCreate("CustomRegPath", path), "untrusted custom path");
        foreach(string scene in new[] { "DragDrop", "CommandStore", "Modern", "Analyze", "Global", "ShellNew" })
            Check(!CommandEditorSession.CanCreate(scene, @"HKEY_CLASSES_ROOT\*"), "unexpected creation in " + scene);
        foreach(string argument in new[] { null, "", ".", "..", @".txt\shell", "a/command", "*", "a\0b", new string('a', 255) })
            Check(!CommandEditorSession.CanCreate("CustomExtension", argument), "invalid extension");

        CheckLaunchTemplates();

        // A unique, otherwise unused test association. Even when running elevated no machine key may be written.
        string extension = ".Rmemu.Regression." + Guid.NewGuid().ToString("N");
        string fixture = @"Software\Classes\SystemFileAssociations\" + extension;
        string userRoot = @"HKEY_CURRENT_USER\" + fixture;
        string mergedRoot = @"HKEY_CLASSES_ROOT\SystemFileAssociations\" + extension;
        Check(ChangeHistory.CaptureSnapshot(mergedRoot) == null, "fixture must not pre-exist");
        try
        {
            var create = CommandEditorSession.New("CustomExtension", extension);
            string path = create.StoragePath;
            Check(create.PerUser && path.StartsWith(userRoot + @"\shell\Rmemu.", StringComparison.OrdinalIgnoreCase), "unsafe creation path");
            var fields = new CommandFields("测试 / Test", @"C:\Fixture\Test.exe,0", "\"C:\\Fixture\\Test.exe\" \"%1\"");
            int count = ChangeHistory.Entries.Count;
            Refuses<ArgumentException>(() => create.Save(fields with { Title = new string('x', 80) }), "an overlong title");
            Refuses<ArgumentException>(() => create.Save(fields with { Command = " " }), "an empty command");
            Refuses<ArgumentException>(() => create.Save(fields with { Icon = "a\0b" }), "a NUL value");
            Refuses<InvalidOperationException>(() => create.Delete(), "deleting from a creation session");
            Check(ChangeHistory.Entries.Count == count && ChangeHistory.CaptureSnapshot(userRoot) == null, "opening or validating created data");
            Check(create.Save(fields), "create failed");
            var created = ChangeHistory.Entries.Last();
            Check(created.CanUndo && created.Target == path && Registry.GetValue(path, "NeverDefault", null) != null
                && created.RegistryChanges.Any(c => c.Path == ShellTarget.OtherStorage(path) && c.Before == null && c.After == null)
                && created.RegistryChanges.All(c => c.Path.StartsWith(@"HKEY_CURRENT_USER\") || c.Before == null && c.After == null),
                "creation must be reversible, per-user and non-default");
            Refuses<IOException>(() => create.Save(fields), "replacing an existing key");
            string verb = RegistryEx.GetKeyName(path);
            var item = Row(mergedRoot + @"\shell\" + verb);
            var editor = CommandEditorSession.Open(item);
            Check(editor.PerUser && editor.Fields == fields && !editor.Save(fields) && ReferenceEquals(created, ChangeHistory.Entries.Last()),
                "merged view, raw fields or no-op history");
            var edited = fields with { Title = "修改", Command = "fixture.exe /edited", Icon = "" };
            Check(editor.Save(edited) && CommandEditorSession.Open(item).Fields == edited && Registry.GetValue(path, "Icon", null) == null,
                "title, command and icon must change together");
            Refuses<IOException>(() => editor.Delete(), "deleting a changed registration");
            Undo();
            Check(CommandEditorSession.Open(item).Fields == fields, "one undo must restore all three fields");
            Check(CommandEditorSession.Open(item).Delete() && ChangeHistory.CaptureSnapshot(path) == null, "delete failed");
            Undo();
            Check(CommandEditorSession.Open(item).Fields == fields, "delete undo lost command data");
            CheckNewOptions(extension, fields);
            CheckNewSubmenu(extension, fields);
            CheckExisting(fixture, mergedRoot);
            // Remove only temporary siblings before undoing the original creation, including any new ancestor keys.
            using(var shell = Registry.CurrentUser.OpenSubKey(fixture + @"\shell", true))
                foreach(string name in new[] { "Example", "OpEn", "runas", "Windows.Test", "properties" }) shell.DeleteSubKeyTree(name);
            Undo();
            Check(created.IsUndone && ChangeHistory.CaptureSnapshot(userRoot) == null, "creation undo left empty ancestors");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(fixture, false); }
    }

    private static void CheckLaunchTemplates()
    {
        string line = CommandEditorSession.ShellExecuteCommand(@"C:\My tools\editor.exe", "\"%1\"", "edit", 3);
        Check(line == "mshta vbscript:createobject(\"shell.application\").shellexecute(\"C:\\My tools\\editor.exe\",\"\"\"%1\"\"\",\"C:\\My tools\",\"edit\",3)(close)",
            "ShellExecute template or embedded double quotes");
        foreach(string verb in new[] { "open", "runas", "edit", "print", "find", "explore" })
            Check(CommandEditorSession.ShellExecuteCommand("tool", null, verb, 10, "").EndsWith($"\"{verb}\",10)(close)"), "verb " + verb);
        Refuses<ArgumentException>(() => CommandEditorSession.ShellExecuteCommand("tool", "", "unknown", 0), "an invalid ShellExecute verb");
        Refuses<ArgumentException>(() => CommandEditorSession.ShellExecuteCommand("tool", "", "open", 11), "an invalid window style");
        Refuses<ArgumentException>(() => CommandEditorSession.ShellExecuteCommand("tool", "\r\n", "open", 1), "multiline arguments");
    }

    private static void CheckNewSubmenu(string extension, CommandFields fields)
    {
        var session = CommandEditorSession.New("CustomExtension", extension);
        var row = Row(session.StoragePath);
        Check(session.CanCreateSubmenu && session.SuggestedArguments == "\"%1\"" && !CascadeCatalog.HasSubmenu(row), "new submenu source");
        Refuses<ArgumentException>(() => session.Save(fields, session.Options, true), "a submenu with a direct command");
        Check(session.Save(fields with { Command = "" }, session.Options, true), "creating an empty submenu");
        var rows = CascadeCatalog.Expand(row, default);
        var editor = CascadeCatalog.GetEditor(row, rows);
        Check(rows.Count == 0 && CascadeCatalog.HasSubmenu(row) && editor is { CanReference: true, IsPublic: false }
            && !CommandEditorSession.CanEdit(row) && Registry.GetValue(row.Source, "SubCommands", null) is ""
            && Registry.GetValue(row.Source, "NeverDefault", null) is "" && ChangeHistory.CaptureSnapshot(row.Source + @"\command") == null,
            "empty cascade must be discoverable without creating a command");
        var group = editor.Properties(default);
        Check(group.IsSubmenu && group.Fields.Title == fields.Title && group.Fields.Icon == fields.Icon, "parent properties were not loaded");
        Refuses<InvalidOperationException>(() => group.Save(fields, group.Options, false), "converting a cascade to a command");
        Check(group.Save(group.Fields with { Title = "Updated" }, group.Options with { OnlyWithShift = true })
            && Registry.GetValue(row.Source, "MUIVerb", null) is "Updated" && Registry.GetValue(row.Source, "Extended", null) is ""
            && Registry.GetValue(row.Source, "SubCommands", null) is "", "parent properties changed the submenu structure");
        Undo();
        Undo();
        Check(ChangeHistory.CaptureSnapshot(session.StoragePath) == null, "submenu creation undo left a key");
    }

    private static void CheckNewOptions(string extension, CommandFields fields)
    {
        var session = CommandEditorSession.New("CustomExtension", extension);
        var options = session.Options with
        {
            Position = CommandPosition.Top, OnlyWithShift = true, OnlyInExplorer = true,
            NoWorkingDirectory = true, HasLUAShield = true, SeparatorBefore = true, SeparatorAfter = true
        };
        Refuses<ArgumentException>(() => session.Save(fields, options with { NeverDefault = false }), "new implicit double-click command");
        Refuses<ArgumentException>(() => session.Save(fields, options with { Position = (CommandPosition)42 }), "invalid position");
        Check(ChangeHistory.CaptureSnapshot(session.StoragePath) == null && session.Save(fields, options), "create with advanced options");
        var row = Row(session.StoragePath);
        var opened = CommandEditorSession.Open(row);
        Check(opened.Fields == fields && opened.Options == options && opened.Options.NeverDefault == true,
            "new command options did not round-trip");
        using(var key = RegistryEx.GetRegistryKey(session.StoragePath))
        {
            foreach(string name in new[] { "Extended", "OnlyInBrowserWindow", "NoWorkingDirectory", "NeverDefault", "HasLUAShield" })
                Check(key.GetValueKind(name) == RegistryValueKind.String && key.GetValue(name) is "", "invalid marker " + name);
            Check(key.GetValue("Position") is "top" && key.GetValue("CommandFlags") is 0x60
                && key.GetValue("LUAShield") == null && (string)key.GetValue("Icon") == fields.Icon, "creation changed icon or flags");
        }
        var cleared = options with
        {
            Position = CommandPosition.Default, OnlyWithShift = false, OnlyInExplorer = false, NoWorkingDirectory = false,
            NeverDefault = false, HasLUAShield = false, SeparatorBefore = false, SeparatorAfter = false
        };
        Check(opened.Save(fields, cleared) && CommandEditorSession.Open(row).Options == cleared, "options-only transaction");
        using(var key = RegistryEx.GetRegistryKey(session.StoragePath))
            Check(key.ValueCount == 2 && key.GetValue("MUIVerb") != null && key.GetValue("Icon") != null, "clearing options left stray values");
        Undo();
        Check(CommandEditorSession.Open(row).Options == options, "undo did not restore every option");
        Undo();
        Check(ChangeHistory.CaptureSnapshot(session.StoragePath) == null, "undo of advanced creation left data");
    }

    private static void CheckExisting(string fixture, string mergedRoot)
    {
        using var shell = Registry.CurrentUser.CreateSubKey(fixture + @"\shell");
        using var key = shell.CreateSubKey("Example");
        using var command = key.CreateSubKey("command");
        const string original = @"%TEMP%\fixture.exe";
        key.SetValue("", "Default caption");
        key.SetValue("LegacyDisable", "");
        key.SetValue("Extra", new byte[] { 3, 2, 1 }, RegistryValueKind.Binary);
        command.SetValue("", original, RegistryValueKind.ExpandString);
        var row = Row(mergedRoot + @"\shell\Example", false);
        var session = CommandEditorSession.Open(row);
        Check(session.Fields.Title == "Default caption" && session.Fields.Command == original, "default caption or unexpanded command");
        var updated = session.Fields with { Command = original + " /new" };
        Check(session.Save(updated) && command.GetValueKind("") == RegistryValueKind.ExpandString
            && key.GetValue("MUIVerb") == null && key.GetValue("LegacyDisable") != null
            && ((byte[])key.GetValue("Extra")).SequenceEqual(new byte[] { 3, 2, 1 }), "edit lost flags, metadata, value type or default caption");
        Undo();
        Check(session.Save(session.Fields with { Title = "Updated caption" }) && (string)key.GetValue("") == "Updated caption"
            && key.GetValue("MUIVerb") == null, "editing the default caption created an unrelated value");
        Undo();
        Check(!CommandEditorSession.CanEdit(row with { ReadOnlyReason = "read-only" })
            && !CommandEditorSession.CanEdit(row with { Enabled = true })
            && !CommandEditorSession.CanEdit(row with { Target = new ShellTarget(row.Source, Guid.NewGuid()) })
            && !CommandEditorSession.CanEdit(row with { Target = new ShellTarget(row.Source) { IsSubItem = true } }), "row eligibility bypass");
        foreach(string verb in new[] { "OpEn", "runas", "Windows.Test", "properties" })
        {
            using var protectedCommand = shell.CreateSubKey(verb + @"\command");
            protectedCommand.SetValue("", "fixture.exe");
            Check(!CommandEditorSession.CanEdit(Row(mergedRoot + @"\shell\" + verb)), "protected verb " + verb);
        }
        shell.SetValue("", "Other, Example");
        Refuses<InvalidOperationException>(() => session.Delete(), "a newly selected default verb");
        shell.DeleteValue("");
        key.SetValue("SubCommands", "");
        Check(!CommandEditorSession.CanEdit(row), "cascade");
        key.DeleteValue("SubCommands");
        command.SetValue("DelegateExecute", Guid.NewGuid().ToString("B"));
        Check(!CommandEditorSession.CanEdit(row), "delegate");
        command.DeleteValue("DelegateExecute");
        var previous = ChangeHistory.Entries.Last();
        key.SetValue("Extra", 42);
        Refuses<IOException>(() => session.Save(updated), "overwriting an external metadata change");
        Refuses<IOException>(() => session.Delete(), "deleting an externally modified registration");
        Check((int)key.GetValue("Extra") == 42 && (string)command.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) == original
            && ReferenceEquals(previous, ChangeHistory.Entries.Last()), "a rejected operation changed data or history");
        CheckAdvanced(key, row);
    }

    private static void CheckAdvanced(RegistryKey key, MenuEntry row)
    {
        key.SetValue("pOsItIoN", "ToP");
        key.SetValue("CommandFlags", 0x220, RegistryValueKind.DWord);
        key.SetValue("ProgrammaticAccessOnly", "");
        key.SetValue("HasLUAShield", "");
        var editor = CommandEditorSession.Open(row);
        var before = ChangeHistory.CaptureSnapshot(key.Name);
        var baseline = ChangeHistory.Entries.Last();
        Check(editor.Options is { Position: CommandPosition.Top, SeparatorBefore: true, SeparatorAfter: false, HasLUAShield: true }
            && !editor.Save(editor.Fields, editor.Options) && ReferenceEquals(baseline, ChangeHistory.Entries.Last()), "options read or no-op");
        var updated = editor.Fields with { Title = "New caption", Icon = "fixture.exe,1", Command = @"%TEMP%\update.exe" };
        var options = editor.Options with
        {
            Position = CommandPosition.Bottom, SeparatorBefore = false, SeparatorAfter = true, OnlyWithShift = true,
            ShowAsDisabledIfHidden = WinOsVersion.Current >= WinOsVersion.Win10_1703 ? true : null
        };
        using(var journal = File.Open(ChangeHistory.StoragePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Refuses<IOException>(() => editor.Save(updated, options), "an unsaved journal entry");
        Check(ReferenceEquals(baseline, ChangeHistory.Entries.Last()) && ChangeHistory.SameRuleTemplate(before, ChangeHistory.CaptureSnapshot(key.Name)),
            "journal failure partially saved the command");
        Check(editor.Save(updated, options), "advanced command update");
        var after = CommandEditorSession.Open(row);
        Check(after.Options == options && after.Fields == updated && key.GetValue("Position") is "bottom"
            && key.GetValue("CommandFlags") is 0x240 && key.GetValue("Extra") is 42, "combined edit overwrote unrelated bits or values");
        if(options.ShowAsDisabledIfHidden == true)
            Check(key.GetValue("LegacyDisable") == null && key.GetValue("ProgrammaticAccessOnly") == null
                && key.GetValue("HideBasedOnVelocityId") != null && !row.Target.ReadVisibility(), "gray display changed visibility");
        Undo();
        Check(ChangeHistory.SameRuleTemplate(before, ChangeHistory.CaptureSnapshot(key.Name)), "one undo did not restore options and raw data");
        Check(editor.Save(editor.Fields with { Icon = "other.exe" }) && key.GetValue("Position") is "ToP"
            && key.GetValue("CommandFlags") is 0x220 && key.GetValue("HasLUAShield") is "", "legacy save normalized untouched options");
        Undo();

        key.SetValue("Position", "vendor");
        key.SetValue("Extended", 1, RegistryValueKind.DWord);
        key.SetValue("OnlyInBrowserWindow", "private");
        key.SetValue("CommandFlags", "32");
        key.SetValue("HasLUAShield", "", RegistryValueKind.ExpandString);
        var unusual = CommandEditorSession.Open(row);
        Check(unusual.Options is { Position: null, OnlyWithShift: null, OnlyInExplorer: null, SeparatorBefore: null,
            SeparatorAfter: null, HasLUAShield: null, ShowAsDisabledIfHidden: null }, "unknown values must be read-only");
        Refuses<ArgumentException>(() => unusual.Save(updated, unusual.Options with { Position = CommandPosition.Default }), "overwriting vendor position");
        Refuses<ArgumentException>(() => unusual.Save(updated, unusual.Options with { OnlyWithShift = false }), "overwriting DWORD marker");
        Refuses<ArgumentException>(() => unusual.Save(updated, unusual.Options with { SeparatorBefore = false }), "overwriting non-DWORD flags");
        Check(unusual.Save(unusual.Fields, unusual.Options with { NoWorkingDirectory = true }) && key.GetValue("Position") is "vendor"
            && key.GetValue("Extended") is 1 && key.GetValue("OnlyInBrowserWindow") is "private" && key.GetValue("CommandFlags") is "32"
            && key.GetValueKind("HasLUAShield") == RegistryValueKind.ExpandString, "editing a known option rewrote unknown values");
        Undo();
        var latest = ChangeHistory.Entries.Last();
        key.SetValue("Extended", 2, RegistryValueKind.DWord);
        Refuses<IOException>(() => unusual.Save(updated, unusual.Options with { NoWorkingDirectory = true }), "overwriting newer options");
        Check(key.GetValue("Extended") is 2 && key.GetValue("NoWorkingDirectory") == null && CommandEditorSession.Open(row).Fields == unusual.Fields
            && ReferenceEquals(latest, ChangeHistory.Entries.Last()), "a rejected edit changed the registry or history");
    }
}
