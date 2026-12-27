using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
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
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(relative, false);
            Registry.CurrentUser.DeleteSubKeyTree(shared, false);
        }
    }
}
