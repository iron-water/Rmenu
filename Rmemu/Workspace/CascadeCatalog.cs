using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rmemu.Workspace;

/// <summary>Read one level of a static cascade. Never activate a handler or load a provider's icon or string DLL.</summary>
internal static class CascadeCatalog
{
    private const string UserClasses = @"HKEY_CURRENT_USER\Software\Classes\";
    private const string MachineClasses = @"HKEY_LOCAL_MACHINE\Software\Classes\";
    private const string Isolated = @"HKEY_CURRENT_USER\Software\Rmemu.Regression\";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> WritableRoots = new(Names)
    {
        "*", "Folder", "Directory", @"Directory\Background", "DesktopBackground", "Drive", "AllFilesystemObjects",
        "LibraryFolder", @"LibraryFolder\Background", "UserLibraryFolder", "Unknown", "lnkfile", "exefile"
    };
    private static readonly HashSet<string> Protected = new(Names)
    {
        "open", "openas", "openwith", "opennewwindow", "opennewprocess", "opennewtab", "explore", "edit", "print", "printto",
        "find", "runas", "runasuser", "properties", "play", "preview", "copy", "cut", "paste", "rename", "delete", "new",
        "link", "eject", "mount", "format", "empty", "cmd", "powershell", "autorun"
    };
    private static readonly HashSet<string> UnsafeRoots = new(Names)
    {
        "HKCR", "HKCU", "HKLM", "HKU", "HKCC", "SOFTWARE", "SYSTEM", "CLSID", "AppID", "Interface", "TypeLib",
        "PackagedCom", "Wow6432Node", "Local Settings", "Installer", "Applications", "AppX", "Protocols"
    };
    private static readonly HashSet<string> Dynamic = new(Names)
    {
        "ExplorerCommandHandler", "DelegateExecute", "DropTarget", "CommandStateHandler", "VerbHandler", "CommandHandler"
    };
    // A read-only branch can be inspected further without exposing a write target. Track ancestry across repeated Expand calls.
    private sealed record Branch(string Path, string[] Ancestors);

    internal static IReadOnlyList<MenuEntry> Expand(MenuEntry parent, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(parent == null || parent.Action != null) return [];
        try
        {
            string path;
            string[] ancestors;
            bool local = false;
            if(parent.Payload is Branch branch)
            {
                path = branch.Path;
                ancestors = branch.Ancestors;
                if(ancestors.Length >= 24 || ancestors.Contains(path, Names)) return [];
            }
            else
            {
                // Only a validated shell registration can start expansion. Source, title and search text are display data.
                if(parent.Payload != null || parent.Target is not { HandlerId: null, IsSubItem: false } target
                    || string.IsNullOrWhiteSpace(target.RegPath)) return [];
                string requested = RegistryScope.TryGetClassesSubPath(target.RegPath, out string relative)
                    ? UserClasses + relative : target.RegPath;
                if(!SafeParent(requested, out _)) return [];
                var state = target.Resolve();
                path = state.Path;
                ancestors = [];
                if(!SafeParent(path, out bool user)) return [];
                local = user && parent.CanToggle && parent.Enabled == state.Visible && Names.Equals(parent.Source, target.RegPath)
                    && Ordinary(RegistryEx.GetKeyName(path));
            }
            token.ThrowIfCancellationRequested();
            using var key = RegistryEx.GetRegistryKey(path);
            if(key == null) return [];
            object references = Raw(key, "SubCommands"), extended = Raw(key, "ExtendedSubCommandsKey");
            if(references is not (null or string) || extended is not (null or string)) return [];
            string[] trail = [.. ancestors, path];
            var rows = new List<MenuEntry>();
            if(references is string list && !string.IsNullOrWhiteSpace(list))
            {
                // Preserve the command store's order, separators, repeats and broken references. It is shared by multiple menus.
                using var store = RegistryEx.GetRegistryKey(ShellTarget.CommandStorePath);
                foreach(string name in list.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    token.ThrowIfCancellationRequested();
                    if(name == "|") rows.Add(Separator(path, rows.Count));
                    else ReadChild(rows, store, ShellTarget.CommandStorePath, name, false, trail, token);
                }
            }
            else
            {
                string shell = path + @"\shell";
                if(extended is string relative && relative.Length != 0)
                {
                    if(!SafeClassPath(relative)) return [];
                    shell = @"HKEY_CLASSES_ROOT\" + relative + @"\shell";
                    local = false; // A different registration may use the same extended key.
                }
                using var group = RegistryEx.GetRegistryKey(shell);
                if(group == null) return [];
                local = local && key.SubKeyCount == 1 && !key.GetValueNames().Any(Dynamic.Contains)
                    && Raw(group, "") is null or "" && parent.Target.CanToggle(out _);
                foreach(string name in group.GetSubKeyNames())
                {
                    token.ThrowIfCancellationRequested();
                    ReadChild(rows, group, shell, name, local, trail, token);
                }
            }
            token.ThrowIfCancellationRequested();
            return rows;
        }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex))
        {
            token.ThrowIfCancellationRequested();
            return [new MenuEntry("cascade:error:" + parent.Id, AppString.W("CannotRead"), ex.Message,
                parent.Source, ReadOnlyReason: ex.Message)];
        }
    }

    internal static void Toggle(MenuEntry parent, MenuEntry child, CancellationToken token)
    {
        // The parent and branch selection are part of the operation. Journal the complete parent so that
        // changing a default command or redirecting the submenu invalidates the operation and its undo.
        token.ThrowIfCancellationRequested();
        if(parent?.Target is not { IsSubItem: false, HandlerId: null } root || !parent.CanToggle
            || child?.Target is not { IsSubItem: true, HandlerId: null } target || !child.CanToggle
            || !SafeParent(root.RegPath, out bool user) || !user)
            throw new InvalidOperationException(AppString.W("NoSafeRestore"));
        var before = ChangeHistory.CaptureSnapshot(root.RegPath, shallow: false);
        string name = RegistryEx.GetKeyName(target.RegPath);
        if(before == null || !before.Children.TryGetValue("shell", out var group) || !group.Children.TryGetValue(name, out var verb)
            || !Names.Equals(root.RegPath + @"\shell\" + name, target.RegPath)
            || !Expand(parent, token).Any(candidate => candidate == child)
            || target.ReadVisibility(target.RegPath, verb) != child.Enabled.Value)
            throw new IOException(AppString.W("KeyChangedElsewhere"));
        target.EnsureCanToggle(target.RegPath, child.Enabled.Value, false, verb);
        var after = ChangeHistory.CloneNode(before);
        after.Children["shell"].Children[name] = target.CreateVisibilitySnapshot(verb, !child.Enabled.Value);
        var plan = new List<RegistryHistoryChange> { ChangeHistory.PlanChange(root.RegPath, before, after) };
        if(ShellTarget.OtherStorage(root.RegPath) is string other) plan.Add(new RegistryHistoryChange { Path = other });
        token.ThrowIfCancellationRequested();
        if(!ChangeHistory.TryApplyChanges(AppString.W(child.Enabled.Value ? "HistoryDisable" : "HistoryEnable", child.Title),
            target.RegPath, plan.ToArray(), out string error)) throw new IOException(error);
    }

    private static object Raw(RegistryKey key, string name) => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);

    private static bool SafeName(string value) => DictionarySafety.IsSafeKeyName(value) && value.Length <= 255
        && value == value.Trim() && !value.Any(char.IsControl) && value.IndexOfAny([':', ';', '|']) < 0 && value != ".";

    private static bool SafeClassPath(string relative)
    {
        string[] parts = relative.Split('\\');
        return parts.Length <= 24 && parts.All(SafeName) && !UnsafeRoots.Contains(parts[0])
            && !parts[0].StartsWith("HKEY_", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SafeParent(string path, out bool user)
    {
        user = false;
        if(!path.Contains('\\') || !SafeName(RegistryEx.GetKeyName(path))) return false;
        string shell = RegistryEx.GetParentPath(path);
        if(Names.Equals(shell, ShellTarget.CommandStorePath)) return true;
        if(!shell.EndsWith(@"\shell", StringComparison.OrdinalIgnoreCase)) return false;
        string root = RegistryEx.GetParentPath(shell);
        if(root.StartsWith(Isolated, StringComparison.OrdinalIgnoreCase))
            return user = Guid.TryParseExact(root[Isolated.Length..], "N", out _);
        bool current = root.StartsWith(UserClasses, StringComparison.OrdinalIgnoreCase);
        if(!current && !root.StartsWith(MachineClasses, StringComparison.OrdinalIgnoreCase)) return false;
        string relative = root[(current ? UserClasses.Length : MachineClasses.Length)..];
        if(!SafeClassPath(relative)) return false;
        string[] parts = relative.Split('\\');
        user = current && (WritableRoots.Contains(relative) || parts.Length == 2 && Names.Equals(parts[0], "SystemFileAssociations")
            && parts[1].StartsWith('.') && parts[1].Length > 1);
        return true;
    }

    private static bool Ordinary(string name) => !Protected.Contains(name) && !Guid.TryParse(name, out _)
        && !name.StartsWith("Windows.", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase);

    private static MenuEntry Separator(string source, int position)
        => new($"cascade:separator:{position}:{source}", AppString.Other.Separator ?? "—", "", source,
            ReadOnlyReason: AppString.Other.Separator ?? "—");

    private static void ReadChild(List<MenuEntry> rows, RegistryKey group, string shell, string name, bool local,
        string[] trail, CancellationToken token)
    {
        string id = $"cascade:{rows.Count}:{shell}\\{name}";
        if(!SafeName(name))
        {
            rows.Add(new MenuEntry(id, name, AppString.W("RecordPathInvalid"), shell, ReadOnlyReason: AppString.W("RecordPathInvalid")));
            return;
        }
        string path = shell + "\\" + name;
        try
        {
            using var key = group?.OpenSubKey(name);
            if(key == null) throw new IOException(AppString.W("SourceKeyDeletedAt", path));
            object flags = Raw(key, "CommandFlags");
            if(flags is int bits && (bits & 8) != 0)
            {
                rows.Add(Separator(path, rows.Count));
                return;
            }
            using var nested = key.OpenSubKey("shell");
            bool branch = nested != null || Raw(key, "SubCommands") != null || Raw(key, "ExtendedSubCommandsKey") != null;
            string label = Raw(key, "MUIVerb") as string;
            if(string.IsNullOrWhiteSpace(label) && !branch) label = Raw(key, "") as string;
            string title = string.IsNullOrWhiteSpace(label) || label.StartsWith('@') ? name : ShellLabels.Caption(label, verb: true);
            using var command = key.OpenSubKey("command");
            string line = command == null ? null : Raw(command, "") as string;
            string detail = branch ? AppString.Dialog.MultiMenu ?? "Submenu" : line ?? name;
            token.ThrowIfCancellationRequested();
            ShellTarget target = null;
            bool? enabled = null;
            string reason = AppString.W("NoSafeRestore");
            if(local && !branch && Ordinary(name) && flags is null or 0 && key.SubKeyCount == 1
                && !string.IsNullOrWhiteSpace(line) && command.ValueCount == 1 && command.SubKeyCount == 0
                && command.GetValueKind("") is RegistryValueKind.String or RegistryValueKind.ExpandString
                && !key.GetValueNames().Any(Dynamic.Contains) && Raw(key, "HideBasedOnVelocityId") is null or 0x639bc8
                && Raw(key, "LegacyDisable") == null && Raw(key, "ProgrammaticAccessOnly") == null)
            {
                var candidate = new ShellTarget(key.Name) { IsSubItem = true };
                var state = candidate.Resolve();
                if(Names.Equals(state.Path, path) && candidate.CanToggle(out reason))
                {
                    target = candidate;
                    enabled = state.Visible;
                }
                else reason ??= AppString.W("KeyChangedElsewhere");
            }
            rows.Add(new MenuEntry(id, title, detail, key.Name, enabled, reason, target,
                string.Join(" ", name, label, line, path), Payload: branch ? new Branch(key.Name, trail) : null));
        }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex))
        {
            rows.Add(new MenuEntry(id, name, ex.Message, path, ReadOnlyReason: ex.Message));
        }
    }
}
