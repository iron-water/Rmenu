using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Rmemu.Workspace;

internal static partial class CascadeCatalog
{
    internal sealed record Choice(string Name, string Title, string Command)
    {
        public override string ToString() => Title == Name ? Name : $"{Title}  ({Name})";
    }

    internal sealed partial class Editor
    {
        private sealed record Source(string Path, bool Reference, RegistryHistoryNode Snapshot);
        private readonly Dictionary<Choice, Source> choices = new(ReferenceEqualityComparer.Instance);

        // Only catalogued objects can be submitted. A display name, a text search or a stale picker cannot select a path.
        internal IReadOnlyList<Choice> Choices(bool reference, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(reference ? !CanReference : IsPublic) throw Unsupported();
            choices.Clear();
            string source = reference ? ReferenceStore(Path) : RegistryEx.GetParentPath(Path);
            using var menu = RegistryEx.GetRegistryKey(source);
            if(menu == null) return [];
            bool hideSystem = reference && AppConfig.HideSysStoreItems;
            foreach(string name in menu.GetSubKeyNames().OrderBy(name => name, Names))
            {
                token.ThrowIfCancellationRequested();
                if(!SafeName(name) || hideSystem && name.StartsWith("Windows.", StringComparison.OrdinalIgnoreCase)) continue;
                string path = source + "\\" + name;
                if(!reference && (!Ordinary(name) || Names.Equals(path, Path))) continue;
                try
                {
                    var snapshot = ChangeHistory.CaptureSnapshot(path, false);
                    if(snapshot == null || snapshot.Values.Any(v => Names.Equals(v.Name, "SubCommands") || Names.Equals(v.Name, "ExtendedSubCommandsKey"))
                        || snapshot.Children.ContainsKey("shell") || Value(snapshot, "CommandFlags")?.GetData() is int flags && (flags & 8) != 0) continue;
                    string title, command;
                    if(reference)
                    {
                        title = Value(snapshot, "MUIVerb")?.GetData() as string ?? Value(snapshot, "")?.GetData() as string;
                        if(string.IsNullOrWhiteSpace(title) || title.StartsWith('@')) title = name;
                        command = Value(snapshot.Children.GetValueOrDefault("command"), "")?.GetData() as string;
                        if(string.IsNullOrWhiteSpace(command) && !snapshot.Children.ContainsKey("DropTarget")
                            && Value(snapshot.Children.GetValueOrDefault("command"), "DelegateExecute") == null
                            && Value(snapshot, "ExplorerCommandHandler") == null) continue;
                    }
                    else
                    {
                        var target = new ShellTarget(path);
                        var state = target.Resolve();
                        if(!Names.Equals(path, state.Path) || !state.Visible || !target.ReadVisibility(path, snapshot)
                            || Value(snapshot, "HideBasedOnVelocityId") != null
                            || Value(snapshot, "CommandFlags")?.GetData() is not (null or 0 or 0x20 or 0x40 or 0x60)) continue;
                        if(path.StartsWith(UserClasses, StringComparison.OrdinalIgnoreCase)) CommandEditorSession.CheckParent(path[UserClasses.Length..]);
                        var fields = CommandEditorSession.ReadFields(snapshot, name);
                        title = fields.Title;
                        command = fields.Command;
                    }
                    choices.Add(new Choice(name, title, command), new Source(path, reference, snapshot));
                }
                catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { /* An inaccessible source is not a candidate. */ }
            }
            return choices.Keys.ToArray();
        }

        internal bool AddExisting(IReadOnlyList<Choice> selected, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(selected == null || selected.Count == 0 || selected.Count > Remaining) throw Unsupported();
            var after = ChangeHistory.CloneNode(before);
            var sources = new List<RegistryHistoryChange>();
            var paths = new HashSet<string>(Names);
            var references = new List<string>();
            foreach(var choice in selected)
            {
                if(choice == null || !choices.TryGetValue(choice, out var source) || !paths.Add(source.Path)) throw Stale();
                sources.Add(ChangeHistory.PlanChange(source.Path, source.Snapshot, source.Snapshot));
                if(source.Reference) references.Add(choice.Name);
                else
                {
                    if(ShellTarget.OtherStorage(source.Path) is string other)
                    {
                        CommandEditorSession.CheckParent(source.Path[UserClasses.Length..]);
                        sources.Add(new() { Path = other });
                    }
                    var group = Group(after);
                    group.Children.Add(NextName(group.Children.Keys), Relocate(source.Snapshot, choice.Name, null));
                }
            }
            if(references.Count != 0)
            {
                if(references.Count != selected.Count || !CanReference) throw Unsupported();
                SetList(after, (IsPublic ? rawList + ";" : "") + string.Join(';', references));
            }
            return Commit(AppString.W("AddItem") + " · " + Parent.Title, after, token, sources);
        }
    }
}
