using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rmemu.Regression;

internal static class CascadeChecks
{
    private static void Check(bool condition, string message)
    {
        if(!condition) throw new InvalidOperationException("Cascade: " + message);
    }

    private static MenuEntry Parent(RegistryKey key) => new("shell:" + key.Name, "Fixture", "Shell", key.Name,
        true, Target: new ShellTarget(key.Name));

    private static void AddVerb(RegistryKey group, string name, string title = null)
    {
        using var key = group.CreateSubKey(name);
        if(title != null) key.SetValue("MUIVerb", title);
        using var command = key.CreateSubKey("command");
        command.SetValue("", @"%TEMP%\fixture.exe ""%1""", RegistryValueKind.ExpandString);
    }

    private static void Undo() => Check(ChangeHistory.TryUndoLast(out string error), error);

    private static void Reject<T>(Action operation) where T : Exception
    {
        int count = ChangeHistory.Entries.Count;
        try { operation(); }
        catch(T) { Check(count == ChangeHistory.Entries.Count, "rejected operation wrote history"); return; }
        throw new InvalidOperationException("Cascade accepted an unsafe change");
    }

    private static void CheckEditor(RegistryKey root)
    {
        using var shell = root.OpenSubKey("shell", true);
        using var parent = shell.CreateSubKey("Editable");
        parent.SetValue("SubCommands", "");
        var entry = Parent(parent);
        CascadeCatalog.Editor Open() => CascadeCatalog.GetEditor(entry, CascadeCatalog.Expand(entry, default));
        var editor = Open();
        Check(editor is { CanReference: true, Remaining: 16 } && !editor.CanAddSeparator, "empty submenu unavailable");
        var fields = new CommandFields("First", "fixture.ico", "fixture.exe");
        var creation = editor.NewCommand(default);
        Check(creation.IsNew && creation.IsChild && !creation.CanCreateSubmenu && creation.Options.OnlyWithShift == null,
            "child editor exposed parent-only attributes");
        Reject<ArgumentException>(() => creation.Save(fields, creation.Options with { OnlyWithShift = true }));
        Reject<OperationCanceledException>(() => editor.NewCommand(new CancellationToken(true)).Save(fields));
        Check(creation.Save(fields, creation.Options with { NoWorkingDirectory = true, SeparatorBefore = true }), "new child failed");
        Reject<IOException>(() => creation.Save(fields));
        var privateMenu = Open();
        var child = privateMenu.Rows.Single();
        Check(privateMenu.CanEdit(child) && !privateMenu.CanReference && privateMenu.Remaining == 15, "incorrect private menu capabilities");
        Reject<IOException>(() => privateMenu.Remove(child with { }, default));
        Reject<InvalidOperationException>(() => privateMenu.Move(child, -1, default));
        var edit = privateMenu.Edit(child, default);
        var options = edit.Options with { HasLUAShield = true, SeparatorBefore = false, SeparatorAfter = true };
        Check(edit.Fields == fields && edit.Options.NoWorkingDirectory == true && edit.Save(fields with { Title = "Renamed", Icon = "" }, options),
            "child options or fields did not round-trip");
        var changed = Open();
        Check(changed.Rows.Single().Title == "Renamed" && changed.Edit(changed.Rows.Single(), default).Options == options,
            "combined child edit was not applied");
        Undo();
        Check(privateMenu.AddSeparator(default), "adding private separator");
        var ordered = Open();
        Check(ordered.Rows.Count == 2 && !ordered.CanAddSeparator && ordered.CanMove(ordered.Rows[1], -1), "private separator state");
        Reject<InvalidOperationException>(() => ordered.AddSeparator(default));
        Check(ordered.Move(ordered.Rows[1], -1, default) && Open().Rows[1].Title == fields.Title, "private swap failed");
        Undo();
        Check(ordered.Remove(ordered.Rows[1], default) && Open().Rows.Single().Title == fields.Title, "separator deletion failed");
        Undo();
        Undo();
        parent.SetValue("Vendor", 7);
        Reject<IOException>(() => privateMenu.Remove(child, default));
        Reject<IOException>(() => CascadeCatalog.Toggle(entry, child, default));
        parent.DeleteValue("Vendor");
        parent.SetValue("SubCommands", "Other.Command");
        Check(Open() == null, "mixed private and public menu is writable");
        parent.SetValue("SubCommands", "");
        parent.SetValue("ExtendedSubCommandsKey", "Other.Menu");
        Check(Open() == null, "extended submenu became writable");
        parent.DeleteValue("ExtendedSubCommandsKey");
        Check(privateMenu.Remove(child, default) && Open().Rows.Count == 0, "private command deletion");
        Undo();
        Undo();
        Check(parent.SubKeyCount == 0, "undo of first private command left a shell key");

        AddVerb(shell, "CopyOne");
        AddVerb(shell, "CopyTwo", "Source two");
        AddVerb(shell, "open");
        var choices = editor.Choices(false, default);
        Check(choices.Count == 2 && choices.All(c => c.Name.StartsWith("Copy")), "unsafe parent copy candidate");
        Reject<IOException>(() => editor.AddExisting([choices[0] with { Name = "Other" }], default));
        using(var source = shell.OpenSubKey("CopyOne", true))
        {
            source.SetValue("Vendor", 9);
            Reject<IOException>(() => editor.AddExisting(choices, default));
            source.DeleteValue("Vendor");
        }
        Check(editor.AddExisting(choices, default) && Open().Rows.Select(r => r.Title).SequenceEqual(["CopyOne", "Source two"]),
            "batch copy lost fallback captions or order");
        Check(ChangeHistory.Entries.Last().RegistryChanges.Count(c => !ChangeHistory.SameRuleTemplate(c.Before, c.After)) == 1,
            "copy wrote more than one registration");
        Undo();
        Check(parent.SubKeyCount == 0, "batch copy undo left private data");

        using var store = root.CreateSubKey(@"CommandStore\shell");
        AddVerb(store, "Shared.One", "One");
        AddVerb(store, "Shared.Two", "Two");
        var sourceBefore = ChangeHistory.CaptureSnapshot(store.Name);
        var refs = editor.Choices(true, default);
        Reject<IOException>(() => editor.AddExisting(choices, default));
        Check(refs.Count == 2 && editor.AddExisting(refs, default) && parent.GetValue("SubCommands") is "Shared.One;Shared.Two",
            "multi-select references lost their store order");
        var shared = Open();
        Check(shared.IsPublic && shared.Rows.All(r => !shared.CanEdit(r) && !r.CanToggle) && shared.AddSeparator(default)
            && parent.GetValue("SubCommands") is "Shared.One;Shared.Two;|", "shared item was edited instead of the reference list");
        Undo();
        Undo();
        const string original = "Shared.One; | ;Shared.One;;Missing";
        parent.SetValue("SubCommands", original);
        shared = Open();
        Check(shared.Move(shared.Rows[2], 1, default) && parent.GetValue("SubCommands") is "Shared.One; | ;Missing;;Shared.One",
            "reference move lost raw tokens");
        Undo();
        Check(shared.Remove(shared.Rows[2], default) && parent.GetValue("SubCommands") is "Shared.One; | ;;Missing",
            "removal did not target the exact repeated occurrence");
        Undo();
        Check(shared.Remove(shared.Rows[3], default) && parent.GetValue("SubCommands") is "Shared.One; | ;Shared.One;",
            "missing reference could not be removed");
        Undo();
        Check(parent.GetValue("SubCommands") is original && ChangeHistory.SameRuleTemplate(sourceBefore, ChangeHistory.CaptureSnapshot(store.Name)),
            "shared command store changed or undo lost original formatting");
        parent.SetValue("SubCommands", string.Join(';', Enumerable.Repeat("Shared.One", 16)));
        var full = Open();
        Check(full.Remaining == 0, "overfilled menu");
        Reject<InvalidOperationException>(() => full.AddExisting(full.Choices(true, default), default));
    }

    internal static void Run()
    {
        string id = Guid.NewGuid().ToString("N");
        string relative = @"Software\Rmemu.Regression\" + id;
        string extended = "Rmemu.Regression.Cascade." + id;
        string shared = @"Software\Classes\" + extended;
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(relative);
            using var parent = root.CreateSubKey(@"shell\Group");
            var entry = Parent(parent);
            int before = ChangeHistory.Entries.Count;
            Check(CascadeCatalog.Expand(entry, default).Count == 0 && parent.SubKeyCount == 0 && parent.ValueCount == 0,
                "an empty parent must not acquire a shell key");
            Check(CascadeCatalog.Expand(entry with { Target = null }, default).Count == 0
                && CascadeCatalog.Expand(entry with { Target = new ShellTarget(parent.Name, Guid.NewGuid()) }, default).Count == 0,
                "display paths and extension targets cannot supply a static parent");
            bool cancelled = false;
            try { CascadeCatalog.Expand(entry, new CancellationToken(true)); }
            catch(OperationCanceledException) { cancelled = true; }
            Check(cancelled, "pre-cancelled expansion must stop");

            using var group = parent.CreateSubKey("shell");
            AddVerb(group, "Example", "Test && tools(&T)");
            AddVerb(group, "OPEN");
            AddVerb(group, "Windows.Protected");
            AddVerb(group, "Delegate", "@Untrusted.dll,-1");
            using(var handler = group.OpenSubKey(@"Delegate\command", true)) handler.SetValue("DelegateExecute", Guid.NewGuid().ToString("B"));
            using(var separator = group.CreateSubKey("Break")) separator.SetValue("CommandFlags", 0x28);
            using(var branch = group.CreateSubKey(@"More\shell")) AddVerb(branch, "Grandchild");
            Check(CascadeCatalog.Expand(entry, default).Count == 6, "a direct shell group needs no marker");
            parent.SetValue("SubCommands", "");
            var items = CascadeCatalog.Expand(entry, default);
            var child = items.Single(row => row.Title == "Test & tools");
            Check(child.CanToggle && child.Target is { IsSubItem: true, HandlerId: null }
                && child.Target.RegPath == group.Name + @"\Example" && child.Subtitle.Contains("%TEMP%"),
                "only an existing raw command should expose its real per-user subitem target");
            Check(items.Count == 6 && items.Where(row => row != child).All(row => row.Target == null && !row.CanToggle
                && !string.IsNullOrWhiteSpace(row.ReadOnlyReason)), "protected, nested, delegated and separator items must stay read-only");
            Check(items.Any(row => row.Title == "Delegate") && items.Any(row => row.Id.StartsWith("cascade:separator:")),
                "do not resolve third-party resource strings or treat separators as commands");
            Check(CascadeCatalog.Expand(items.Single(row => row.Title == "More"), default).Single().Title == "Grandchild",
                "nested branches expand one level at a time");
            foreach(var blocked in new[] { entry with { ReadOnlyReason = "blocked" }, entry with { Enabled = false }, entry with { Source = "different" } })
                Check(CascadeCatalog.Expand(blocked, default).All(row => !row.CanToggle), "parent restrictions must flow down");
            group.SetValue("", "Example");
            Check(CascadeCatalog.Expand(entry, default).All(row => !row.CanToggle), "a default subcommand must be protected");
            group.DeleteValue("");
            using(var example = group.OpenSubKey("Example", true))
            {
                example.SetValue("HideBasedOnVelocityId", 17);
                Check(CascadeCatalog.Expand(entry, default).All(row => !row.CanToggle), "an unfamiliar visibility value must not be overwritten");
                example.DeleteValue("HideBasedOnVelocityId");
            }
            Check(ChangeHistory.Entries.Count == before && parent.SubKeyCount == 1 && group.SubKeyCount == 6,
                "expansion changed the fixture or journal");

            using(var command = group.OpenSubKey(@"Example\command", true))
            {
                string original = child.Subtitle;
                command.SetValue("", "changed");
                bool rejected = false;
                try { CascadeCatalog.Toggle(entry, child, default); }
                catch(System.IO.IOException) { rejected = true; }
                Check(rejected && ChangeHistory.Entries.Count == before && child.Target.ReadVisibility(), "stale command accepted");
                command.SetValue("", original, RegistryValueKind.ExpandString);
            }
            CascadeCatalog.Toggle(entry, child, default);
            using(var changed = group.OpenSubKey("Example"))
                Check((int)changed.GetValue("HideBasedOnVelocityId", 0) == 0x639bc8 && changed.GetValue("LegacyDisable") == null
                    && changed.GetValue("ProgrammaticAccessOnly") == null && entry.Target.ReadVisibility(), "subitem visibility must not disable the parent");
            Check(CascadeCatalog.Expand(entry, default).Single(row => row.Id == child.Id).Enabled == false,
                "reread did not reflect the subitem change");
            Check(ChangeHistory.TryUndoLast(out string error), error);
            Check(child.Target.ReadVisibility(), "journal did not restore the isolated subitem");
            before = ChangeHistory.Entries.Count;

            string missing = "Rmemu.Missing." + id;
            parent.SetValue("SubCommands", $" {missing}; | ;{missing};;..\\unsafe");
            var references = CascadeCatalog.Expand(entry, default);
            Check(references.Count == 4 && references.Select(row => row.Id).Distinct().Count() == 4
                && references[0].Source == ShellTarget.CommandStorePath + "\\" + missing
                && references[1].Id.StartsWith("cascade:separator:") && references[2].Source == references[0].Source
                && references[3].Source == ShellTarget.CommandStorePath && references.All(row => !row.CanToggle && row.Target == null),
                "public references lost order, repeated identifiers, invalid items or scope constraints");
            parent.SetValue("SubCommands", "");
            using(var linked = Registry.CurrentUser.CreateSubKey(shared + @"\shell"))
            {
                AddVerb(linked, "Shared", "Shared command");
                using var loop = linked.CreateSubKey("Loop");
                loop.SetValue("ExtendedSubCommandsKey", extended);
            }
            parent.SetValue("ExtendedSubCommandsKey", extended);
            var external = CascadeCatalog.Expand(entry, default);
            Check(external.Count == 2 && external.Any(row => row.Title == "Shared command") && external.All(row => !row.CanToggle),
                "HKCR extended menu references must remain read-only");
            var loopRow = external.Single(row => row.Title == "Loop");
            var repeated = CascadeCatalog.Expand(loopRow, default).Single(row => row.Title == "Loop");
            Check(CascadeCatalog.Expand(repeated, default).Count == 0, "a repeated indirect reference must terminate");
            foreach(string invalid in new[] { " ", @"..\escape", @"HKCU\Software", @"HKEY_LOCAL_MACHINE\Software", @"CLSID\{id}",
                @"\absolute", @"Folder\\Nested", "https://example.invalid", "a/b" })
            {
                parent.SetValue("ExtendedSubCommandsKey", invalid);
                Check(CascadeCatalog.Expand(entry, default).Count == 0, "invalid reference fell back to the private group");
            }
            parent.SetValue("ExtendedSubCommandsKey", 42);
            Check(CascadeCatalog.Expand(entry, default).Count == 0 && ChangeHistory.Entries.Count == before,
                "invalid typed reference was followed or expansion created journal entries");
            CheckEditor(root);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(relative, false);
            Registry.CurrentUser.DeleteSubKeyTree(shared, false);
        }
    }
}
