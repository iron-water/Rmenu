using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Rmemu.Workspace;

internal sealed record CommandFields(string Title, string Icon, string Command)
{
    internal string ValidationError(bool submenu = false)
    {
        if(string.IsNullOrWhiteSpace(Title)) return AppString.Message.TextCannotBeEmpty ?? AppString.W("SnapshotValuesBad");
        if(Title.Length >= 80) return AppString.Message.TextLengthCannotExceed80 ?? AppString.W("SnapshotValuesBad");
        if(submenu && Command != "") return AppString.W("SnapshotValuesBad");
        if(!submenu && string.IsNullOrWhiteSpace(Command)) return AppString.Message.CommandCannotBeEmpty ?? AppString.W("SnapshotValuesBad");
        if(Icon == null || Command.Length > 32767 || Icon.Length > 32767 || Title.Any(char.IsControl)
            || Icon.Any(char.IsControl) || Command.Any(char.IsControl)) return AppString.W("SnapshotValuesBad");
        return null;
    }
}

/// <summary>The dialog owns one immutable baseline. Neither a list caption nor a submitted field chooses a registry path.</summary>
internal sealed partial class CommandEditorSession
{
    private const string CurrentUser = @"HKEY_CURRENT_USER\Software\Classes\";
    private const string Machine = @"HKEY_LOCAL_MACHINE\Software\Classes\";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> Reserved = new(Names)
    {
        "open", "openas", "openwith", "opennewwindow", "opennewprocess", "opennewtab", "runas", "runasuser",
        "explore", "edit", "find", "print", "printto", "play", "preview", "properties", "delete", "rename",
        "copy", "cut", "paste", "link", "new", "format", "eject", "empty", "mount", "autorun", "cmd", "powershell"
    };
    private static readonly HashSet<string> DynamicValues = new(Names)
    {
        "SubCommands", "ExtendedSubCommandsKey", "ExplorerCommandHandler", "DelegateExecute", "CommandStateHandler",
        "DropTarget", "VerbHandler", "CommandHandler", "ExtendedSubCommands", "ProgrammaticID"
    };

    private readonly MenuEntry entry;
    private readonly RegistryHistoryNode before;
    private readonly string subPath;
    internal string StoragePath { get; }
    internal bool IsNew => entry == null;
    internal bool PerUser => StoragePath.StartsWith(@"HKEY_CURRENT_USER\", StringComparison.OrdinalIgnoreCase);
    internal bool IsChild { get; }
    internal bool IsSubmenu { get; }
    private readonly Func<string, RegistryHistoryNode, bool> saveInParent;
    internal bool CanCreateSubmenu => IsNew && !IsChild && !IsNamespaceVerb(subPath);
    internal CommandFields Fields { get; }

    private CommandEditorSession(string path, string relative, MenuEntry original = null, RegistryHistoryNode snapshot = null,
        Func<string, RegistryHistoryNode, bool> saveInParent = null, bool child = false)
    {
        this.saveInParent = saveInParent;
        IsChild = child;
        IsSubmenu = saveInParent != null && !child;
        StoragePath = path;
        subPath = relative;
        entry = original;
        before = snapshot;
        Fields = IsNew ? new CommandFields("", "", "") : IsSubmenu
            ? new CommandFields(ReadString(snapshot, "MUIVerb") ?? RegistryEx.GetKeyName(path), ReadString(snapshot, "Icon") ?? "", "")
            : ReadFields(snapshot, RegistryEx.GetKeyName(path));
        Options = ReadOptions();
    }

    // A child editor has no independent commit route. Only the original cascade can validate and save its subtree.
    internal static CommandEditorSession ForCascade(string path, MenuEntry original, RegistryHistoryNode snapshot,
        Func<string, RegistryHistoryNode, bool> commit, bool child)
        => new(path, null, original, snapshot, commit ?? throw new ArgumentNullException(nameof(commit)), child);

    internal static CommandEditorSession New(string scene, string argument)
    {
        string root = SceneRoot(scene, argument) ?? throw new InvalidOperationException(AppString.W("NoSafeRestore"));
        // Even an elevated instance creates a per-user verb. Never derive the verb from display text.
        string relative = $@"{root}\shell\Rmemu.{Guid.NewGuid():N}";
        var editor = new CommandEditorSession(CurrentUser + relative, relative);
        editor.CheckCreation();
        return editor;
    }

    private void CheckCreation()
    {
        using var user = RegistryEx.GetRegistryKey(StoragePath);
        using var machine = RegistryEx.GetRegistryKey(Machine + subPath);
        if(user != null || machine != null) throw new IOException(AppString.W("TargetExists", StoragePath));
        CheckParent(subPath);
    }

    internal static bool CanEdit(MenuEntry item)
    {
        try { Open(item); return true; }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { return false; }
    }

    internal static CommandEditorSession Open(MenuEntry item)
    {
        if(item?.CanToggle != true || item.Action != null || item.Payload != null
            || item.Target is not { HandlerId: null, IsSubItem: false } target
            || !GuardLocks.TryMapClassesSubPath(target.RegPath, out string relative) || !IsSupportedVerb(relative))
            throw new InvalidOperationException(item?.ReadOnlyReason ?? AppString.W("NoSafeRestore"));
        string path = Resolve(item, relative);
        RegistryHistoryNode snapshot = ChangeHistory.CaptureSnapshot(path, shallow: false) ?? throw new IOException(AppString.W("MenuKeyDeleted"));
        if(target.ReadVisibility(path, snapshot) != item.Enabled) throw new IOException(AppString.W("KeyChangedElsewhere"));
        return new CommandEditorSession(path, relative, item, snapshot);
    }

    private static string Resolve(MenuEntry item, string relative)
    {
        var target = item.Target;
        var (path, visible) = target.Resolve();
        if(visible != item.Enabled || !(Names.Equals(path, CurrentUser + relative) || Names.Equals(path, Machine + relative)))
            throw new IOException(AppString.W("KeyChangedElsewhere"));
        if(IsNamespaceVerb(relative) && !path.StartsWith(CurrentUser, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(AppString.W("NoSafeRestore"));
        target.EnsureCanToggle(path, visible, false);
        if(path.StartsWith(Machine, StringComparison.OrdinalIgnoreCase)) CheckAccess(path);
        CheckAccess(path + @"\command");
        CheckParent(relative);
        return path;
    }

    // The regular writable overload temporarily lifts Rmemu locks. Never do that while inspecting a row.
    private static void CheckAccess(string path)
    {
        bool machine = path.StartsWith(Machine, StringComparison.OrdinalIgnoreCase);
        if(!machine && GuardLocks.RootOf(path) != null && GuardLocks.IsLocked(path)) return;
        using var key = RegistryEx.GetRegistryKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree,
            RegistryRights.ReadKey | RegistryRights.WriteKey);
        if(key == null) throw new UnauthorizedAccessException(AppString.W("WriteAccessDenied", path));
        if(!machine) return;
        var owner = key.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if(owner == null || owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.Value.StartsWith("S-1-5-80-", StringComparison.Ordinal))
            throw new UnauthorizedAccessException(AppString.W("WriteAccessDenied", path));
    }

    internal static void CheckParent(string relative)
    {
        string parent = RegistryEx.GetParentPath(relative);
        CheckNamespaceParent(RegistryEx.GetParentPath(parent));
        if(Names.Equals(parent, @"lnkfile\shell") && LinkRoot() == null) throw new IOException(AppString.W("KeyChangedElsewhere"));
        string verb = RegistryEx.GetKeyName(relative);
        // A non-canonical name can still be the default verb. Check both stores, even when HKCR masks one.
        foreach(string prefix in new[] { CurrentUser, Machine })
        {
            using var shell = RegistryEx.GetRegistryKey(prefix + parent);
            object value = shell?.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if(value != null && (value is not string verbs || verbs.Split(',', StringSplitOptions.TrimEntries).Contains(verb, Names)))
                throw new InvalidOperationException(AppString.W("NoSafeRestore"));
        }
    }

    private static string ReadString(RegistryHistoryNode node, string name)
    {
        var value = node.Values.Find(candidate => Names.Equals(candidate.Name, name));
        if(value == null) return null;
        if(value.Kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
            throw new InvalidDataException(AppString.W("SnapshotValuesBad"));
        return (string)value.GetData();
    }

    internal static CommandFields ReadFields(RegistryHistoryNode node, string verb)
    {
        // A delegate, nested menu, DDE command or installer command cannot be edited as a static command line.
        if(node.Shallow || node.SecurityDescriptor == null || node.Values.Any(value => DynamicValues.Contains(value.Name))
            || node.Children.Count != 1 || !node.Children.TryGetValue("command", out var command)
            || command.Shallow || command.SecurityDescriptor == null || command.Children.Count != 0 || command.Values.Count != 1)
            throw new InvalidOperationException(AppString.W("NoSafeRestore"));
        string title = ReadString(node, "MUIVerb");
        if(string.IsNullOrWhiteSpace(title)) title = ReadString(node, "");
        var fields = new CommandFields(string.IsNullOrWhiteSpace(title) ? verb : title, ReadString(node, "Icon") ?? "", ReadString(command, ""));
        if(fields.ValidationError() is string error) throw new InvalidDataException(error);
        return fields;
    }

    private static void SetString(RegistryHistoryNode node, string name, string data)
    {
        var value = node.Values.Find(candidate => Names.Equals(candidate.Name, name));
        if(value != null) node.Values.Remove(value);
        if(!string.IsNullOrEmpty(data)) node.Values.Add(ChangeHistory.EncodeValue(value?.Name ?? name,
            value?.Kind ?? RegistryValueKind.String, data));
    }

    internal bool Save(CommandFields fields) => Save(fields, Options);

    internal bool Save(CommandFields fields, CommandEditorOptions options) => Save(fields, options, IsSubmenu);

    internal bool Save(CommandFields fields, CommandEditorOptions options, bool submenu)
    {
        if(submenu != IsSubmenu && !CanCreateSubmenu) throw new InvalidOperationException(AppString.W("NoSafeRestore"));
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(options);
        if(fields.ValidationError(submenu) is string error) throw new ArgumentException(error);
        if(fields == Fields && options == Options) return false;
        RegistryHistoryNode desired = ChangeHistory.CloneNode(before) ?? new RegistryHistoryNode();
        if(IsNew && submenu) desired.Values.Add(ChangeHistory.EncodeValue("SubCommands", RegistryValueKind.String, ""));
        else if(IsNew) desired.Children.Add("command", new RegistryHistoryNode());
        if(fields.Title != Fields.Title)
        {
            string name = !submenu && ReadString(desired, "MUIVerb") == null && ReadString(desired, "") != null ? "" : "MUIVerb";
            SetString(desired, name, fields.Title);
        }
        if(fields.Icon != Fields.Icon) SetString(desired, "Icon", fields.Icon);
        if(!submenu && fields.Command != Fields.Command) SetString(desired.Children["command"], "", fields.Command);
        string description = IsNew ? AppString.W("AddItem") + " · " + fields.Title : AppString.W("ChangeSetting", fields.Title);
        return Commit(description, ApplyOptions(desired, options));
    }

    internal bool Delete()
    {
        if(IsNew || saveInParent != null) throw new InvalidOperationException(AppString.W("NoSafeRestore"));
        // Undo needs the parent to permit recreation. The journal preflights full access to both deleted keys.
        CheckAccess(RegistryEx.GetParentPath(StoragePath));
        return Commit(AppString.W("DeleteItemDesc", Fields.Title), null);
    }

    private bool Commit(string description, RegistryHistoryNode desired)
    {
        if(saveInParent != null) return saveInParent(description, desired);
        if(IsNew) CheckCreation();
        else if(!Names.Equals(Resolve(entry, subPath), StoragePath)) throw new IOException(AppString.W("KeyChangedElsewhere"));
        // The opposite store must remain absent through apply, verification and undo. It is never a write target.
        var opposite = new RegistryHistoryChange { Path = ShellTarget.OtherStorage(StoragePath) };
        var change = ChangeHistory.PlanChange(StoragePath, before, desired);
        if(!Names.Equals(change.Path, StoragePath) && IsNamespaceVerb(subPath))
            throw new IOException(AppString.W("KeyChangedElsewhere"));
        if(!ChangeHistory.TryApplyChanges(description, StoragePath, new[] { change, opposite }, out string error))
            throw new IOException(error);
        return true;
    }
}
