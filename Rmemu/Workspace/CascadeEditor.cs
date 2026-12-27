using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Rmemu.Workspace;

internal static partial class CascadeCatalog
{
    private static readonly ConditionalWeakTable<MenuEntry, Editor> Owners = new();
    private sealed class ChildRows(MenuEntry[] rows, Editor editor) : ReadOnlyCollection<MenuEntry>(rows)
    {
        internal Editor Owner => editor;
    }

    internal static Editor GetEditor(MenuEntry parent, IReadOnlyList<MenuEntry> rows)
        => rows is ChildRows list && ReferenceEquals(parent, list.Owner.Parent) ? list.Owner : null;

    internal static bool HasSubmenu(MenuEntry parent)
    {
        if(parent?.Target is not { HandlerId: null, IsSubItem: false } target || parent.Payload != null
            || parent.Action != null || !Names.Equals(target.RegPath, parent.Source)) return false;
        try
        {
            string path = target.Resolve().Path;
            if(!SafeParent(path, out _)) return false;
            using var key = RegistryEx.GetRegistryKey(path);
            if(key == null) return false;
            using var group = key.OpenSubKey("shell");
            return group != null || Raw(key, "SubCommands") is string || Raw(key, "ExtendedSubCommandsKey") is string { Length: > 0 };
        }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { return false; }
    }

    private static RegistryHistoryValue Value(RegistryHistoryNode node, string name)
        => node?.Values.Find(value => Names.Equals(value.Name, name));

    private static IOException Stale() => new(AppString.W("KeyChangedElsewhere"));
    private static InvalidOperationException Unsupported() => new(AppString.W("NoSafeRestore"));

    private static void ValidateParent(MenuEntry parent, RegistryHistoryNode before)
    {
        var target = parent.Target;
        string path = target.RegPath;
        var state = target.Resolve();
        if(!Names.Equals(path, state.Path) || state.Visible != parent.Enabled || target.ReadVisibility(path, before) != parent.Enabled)
            throw Stale();
        target.EnsureCanToggle(path, state.Visible, false, before);
        if(path.StartsWith(UserClasses, StringComparison.OrdinalIgnoreCase)) CommandEditorSession.CheckParent(path[UserClasses.Length..]);
        else
        {
            using var shell = RegistryEx.GetRegistryKey(RegistryEx.GetParentPath(path));
            if(shell == null || Raw(shell, "") is not (null or "")) throw Unsupported();
        }
    }

    // Only direct user-owned cascades are writable. No writes through HKCR, extended keys, shared
    // CommandStore entries, or a hybrid registration with two competing sources of children.
    private static Editor TryOpen(MenuEntry parent, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(parent?.CanToggle != true || parent.Target is not { HandlerId: null, IsSubItem: false } root
            || parent.Action != null || parent.Payload != null || string.IsNullOrWhiteSpace(root.RegPath)
            || !Names.Equals(parent.Source, root.RegPath) || !SafeParent(root.RegPath, out bool user) || !user
            || !Ordinary(RegistryEx.GetKeyName(root.RegPath)) || !HasSubmenu(parent)) return null;
        try
        {
            string path = root.RegPath;
            var before = ChangeHistory.CaptureSnapshot(path, false);
            if(before == null || before.Shallow || before.SecurityDescriptor == null || before.Values.Any(v => Dynamic.Contains(v.Name))
                || Value(before, "ExtendedSubCommandsKey") != null || before.Children.Keys.Any(k => !Names.Equals(k, "shell"))) return null;
            var marker = Value(before, "SubCommands");
            if(marker != null && marker.Kind != RegistryValueKind.String) return null;
            string list = marker?.GetData() as string;
            before.Children.TryGetValue("shell", out var group);
            if(group == null && list == null || group != null && !string.IsNullOrEmpty(list)
                || Value(group, "")?.GetData() is not (null or "") || list != null && list.Any(char.IsControl)) return null;
            ValidateParent(parent, before);
            var rows = ExpandCore(parent, true, token);
            if(rows.Count != (group?.Children.Count ?? References(list).Length) || rows.Any(r => r.Id.StartsWith("cascade:error:", StringComparison.Ordinal))
                || !ChangeHistory.SameRuleTemplate(before, ChangeHistory.CaptureSnapshot(path, false))) return null;
            return new Editor(parent, before, rows, list);
        }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { return null; }
    }

    private static string[] References(string list) => (list ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    internal sealed partial class Editor
    {
        private readonly RegistryHistoryNode before;
        private readonly string[] names;
        private readonly string rawList;
        internal MenuEntry Parent { get; }
        internal IReadOnlyList<MenuEntry> Rows { get; }
        private string Path => Parent.Target.RegPath;
        internal bool IsPublic => !string.IsNullOrEmpty(rawList);
        internal bool CanReference => IsPublic || !before.Children.ContainsKey("shell");
        internal bool CanAddSeparator => Rows.Count != 0 && !SeparatorAt(Rows.Count - 1);
        internal int Remaining => Math.Max(0, 16 - Enumerable.Range(0, Rows.Count).Count(i => !SeparatorAt(i)));

        internal Editor(MenuEntry parent, RegistryHistoryNode snapshot, IReadOnlyList<MenuEntry> rows, string list)
        {
            Parent = parent;
            before = snapshot;
            rawList = list;
            names = before.Children.TryGetValue("shell", out var group) ? group.Children.Keys.ToArray() : References(list);
            Rows = new ChildRows(rows.ToArray(), this);
            foreach(var row in Rows) if(row.CanToggle) Owners.Add(row, this);
        }

        private int Index(MenuEntry child)
        {
            for(int i = 0; i < Rows.Count; i++) if(ReferenceEquals(Rows[i], child)) return i;
            throw Stale();
        }

        private RegistryHistoryNode Node(int i) => before.Children["shell"].Children[names[i]];
        private bool SeparatorAt(int i) => IsPublic ? names[i] == "|" : Value(Node(i), "CommandFlags")?.GetData() is int flags && (flags & 8) != 0;

        private bool CanChange(int i)
        {
            if(i < 0 || i >= Rows.Count) return false;
            if(IsPublic) return true; // The operation can only change the reference, never its target.
            string name = names[i];
            if(!SafeName(name) || !Ordinary(name)) return false;
            var node = Node(i);
            if(SeparatorAt(i)) return node.Children.Count == 0 && node.Values.Count == 1 && node.Values[0].GetData() is 8;
            if(Rows[i].Target is not { IsSubItem: true } target || !Rows[i].CanToggle || !Names.Equals(target.RegPath, Path + @"\shell\" + name)) return false;
            try
            {
                var fields = CommandEditorSession.ReadFields(node, name);
                return fields.Command == Rows[i].Subtitle && target.ReadVisibility(target.RegPath, node) == Rows[i].Enabled;
            }
            catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { return false; }
        }

        internal bool CanRemove(MenuEntry child) => CanChange(Index(child));
        internal bool CanEdit(MenuEntry child) => !IsPublic && child.CanToggle && CanChange(Index(child));
        internal bool CanMove(MenuEntry child, int step)
        {
            int i = Index(child);
            return step is -1 or 1 && CanChange(i) && CanChange(i + step)
                && !(IsPublic && names[i] == names[i + step]);
        }

        internal CommandEditorSession Properties(CancellationToken token)
            => CommandEditorSession.ForCascade(Path, Parent, before, (description, desired) => Commit(description, desired, token), false);

        internal CommandEditorSession Edit(MenuEntry child, CancellationToken token)
        {
            if(!CanEdit(child)) throw Unsupported();
            int i = Index(child);
            return CommandEditorSession.ForCascade(child.Target.RegPath, child, Node(i), (description, desired) =>
            {
                var after = ChangeHistory.CloneNode(before);
                after.Children["shell"].Children[names[i]] = desired;
                return Commit(description, after, token);
            }, true);
        }

        internal CommandEditorSession NewCommand(CancellationToken token)
        {
            if(IsPublic || Remaining == 0) throw Unsupported();
            string name = NextName(names);
            return CommandEditorSession.ForCascade(Path + @"\shell\" + name, null, null, (description, desired) =>
            {
                var after = ChangeHistory.CloneNode(before);
                Group(after).Children.Add(name, desired);
                return Commit(description, after, token);
            }, true);
        }

        private static RegistryHistoryNode Group(RegistryHistoryNode after)
        {
            if(!after.Children.TryGetValue("shell", out var group)) after.Children.Add("shell", group = new RegistryHistoryNode());
            return group;
        }

        private static string NextName(IEnumerable<string> existing)
        {
            var keys = existing.ToArray();
            string last = keys.LastOrDefault();
            string name = $"Rmemu.{keys.Length + 1:D4}";
            if(last != null && Names.Compare(name, last) <= 0) name = "zz." + name;
            if(last != null && Names.Compare(name, last) <= 0) name = last + "_1";
            if(!SafeName(name) || !Ordinary(name)) throw Unsupported();
            return name;
        }

        internal void Toggle(MenuEntry child, CancellationToken token)
        {
            if(!CanEdit(child)) throw Unsupported();
            int i = Index(child);
            var target = child.Target;
            target.EnsureCanToggle(target.RegPath, child.Enabled.Value, false, Node(i));
            var after = ChangeHistory.CloneNode(before);
            after.Children["shell"].Children[names[i]] = target.CreateVisibilitySnapshot(Node(i), !child.Enabled.Value);
            Commit(AppString.W(child.Enabled.Value ? "HistoryDisable" : "HistoryEnable", child.Title), after, token);
        }

        internal bool AddSeparator(CancellationToken token)
        {
            if(!CanAddSeparator) throw Unsupported();
            var after = ChangeHistory.CloneNode(before);
            if(IsPublic) SetList(after, rawList + ";|");
            else
            {
                var separator = new RegistryHistoryNode();
                separator.Values.Add(ChangeHistory.EncodeValue("CommandFlags", RegistryValueKind.DWord, 8));
                Group(after).Children.Add(NextName(names), separator);
            }
            return Commit(AppString.W("AddItem") + " · " + AppString.Other.Separator, after, token);
        }

        internal bool Remove(MenuEntry child, CancellationToken token)
        {
            if(!CanRemove(child)) throw Unsupported();
            var after = ChangeHistory.CloneNode(before);
            int i = Index(child);
            if(IsPublic) ChangeList(after, i, null);
            else after.Children["shell"].Children.Remove(names[i]);
            return Commit(AppString.W("DeleteItemDesc", child.Title), after, token);
        }

        internal bool Move(MenuEntry child, int step, CancellationToken token)
        {
            if(!CanMove(child, step)) throw Unsupported();
            int i = Index(child), j = i + step;
            var after = ChangeHistory.CloneNode(before);
            if(IsPublic) ChangeList(after, i, j);
            else
            {
                var slots = after.Children["shell"].Children;
                slots[names[i]] = Relocate(Node(j), names[j], Node(i));
                slots[names[j]] = Relocate(Node(i), names[i], Node(j));
            }
            return Commit(AppString.W("HistorySwap", child.Title, Rows[j].Title), after, token);
        }

        // Preserve the destination's ACL. New keys inherit from their destination, never from the source.
        private static RegistryHistoryNode Relocate(RegistryHistoryNode source, string name, RegistryHistoryNode destination)
        {
            var item = ChangeHistory.CloneNode(source);
            item.SecurityDescriptor = destination?.SecurityDescriptor;
            if(item.Children.TryGetValue("command", out var command))
            {
                command.SecurityDescriptor = destination?.Children.GetValueOrDefault("command")?.SecurityDescriptor;
                if(string.IsNullOrWhiteSpace(Value(item, "MUIVerb")?.GetData() as string) && string.IsNullOrWhiteSpace(Value(item, "")?.GetData() as string))
                {
                    item.Values.RemoveAll(v => Names.Equals(v.Name, "MUIVerb"));
                    item.Values.Add(ChangeHistory.EncodeValue("MUIVerb", RegistryValueKind.String, name));
                }
            }
            return item;
        }

        private static void SetList(RegistryHistoryNode after, string text)
        {
            var value = Value(after, "SubCommands") ?? throw Unsupported();
            value.Data = [text];
        }

        private void ChangeList(RegistryHistoryNode after, int i, int? j)
        {
            // Only the selected occurrences move. Preserve case, whitespace, empty slots and broken references.
            var tokens = rawList.Split(';').ToList();
            var positions = Enumerable.Range(0, tokens.Count).Where(k => !string.IsNullOrWhiteSpace(tokens[k])).ToArray();
            int first = positions[i];
            if(j is int other)
            {
                int second = positions[other];
                (tokens[first], tokens[second]) = (tokens[second], tokens[first]);
            }
            else tokens.RemoveAt(first);
            SetList(after, positions.Length == 1 && !j.HasValue ? "" : string.Join(';', tokens));
        }

        private bool Commit(string description, RegistryHistoryNode after, CancellationToken token,
            IEnumerable<RegistryHistoryChange> sources = null)
        {
            token.ThrowIfCancellationRequested();
            ValidateParent(Parent, before);
            if(ChangeHistory.SameRuleTemplate(before, after)) return false;
            var changes = new List<RegistryHistoryChange> { ChangeHistory.PlanChange(Path, before, after) };
            if(ShellTarget.OtherStorage(Path) is string other) changes.Add(new() { Path = other });
            if(sources != null) changes.AddRange(sources);
            token.ThrowIfCancellationRequested();
            if(!ChangeHistory.TryApplyChanges(description, Path, changes.ToArray(), out string error)) throw new IOException(error);
            return true;
        }
    }
}
