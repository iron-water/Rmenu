using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Rmemu.Workspace;

/// <summary>Blocking affects a whole CLSID. It requires a separate confirmation, independent of verb visibility.</summary>
internal sealed class BlockedCatalog
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly BlockedCatalog Live = new(null);
    private readonly string userPath;
    private readonly string machinePath;
    private readonly string classes;
    private readonly string userClasses;
    private readonly string machineClasses;
    private readonly ConditionalWeakTable<MenuEntry, Proposal> pending = new();

    private sealed record Existing(Guid Id);
    private sealed record Operation(Guid Id, bool Unblock, string Verb, string ServerKey, string Server);
    private static Guid ParseId(RegistryHistoryValue value) => Guid.TryParse(value.Name, out Guid id) ? id : Guid.Empty;
    private sealed record Proposal(Operation Action, RegistryHistoryNode User, RegistryHistoryNode Machine);

    // The regression scope redirects all three roots together. No registry path is accepted from the caller.
    private BlockedCatalog(Guid? fixture)
    {
        string root = fixture.HasValue ? $@"HKEY_CURRENT_USER\Software\Rmemu.Regression\{fixture:N}\" : null;
        userPath = (root == null ? @"HKEY_CURRENT_USER\" : root + @"User\") + ModernExtensionCatalog.BlockedKey;
        machinePath = (root == null ? @"HKEY_LOCAL_MACHINE\" : root + @"Machine\") + ModernExtensionCatalog.BlockedKey;
        classes = root == null ? @"HKEY_CLASSES_ROOT\" : root + @"Classes\";
        userClasses = root == null ? @"HKEY_CURRENT_USER\Software\Classes\" : classes;
        machineClasses = root == null ? @"HKEY_LOCAL_MACHINE\Software\Classes\" : root + @"Machine\Software\Classes\";
    }

    internal static BlockedCatalog ForRegression(Guid fixture) => new(fixture);
    internal static string Prepare(MenuEntry row) => Live.PrepareChange(row);
    internal static void Apply(MenuEntry row) => Live.ApplyChange(row);
    internal static IReadOnlyList<MenuEntry> Load(CancellationToken token, Func<Guid, string> label) => Live.ReadRows(token, label);

    internal IReadOnlyList<MenuEntry> ReadRows(CancellationToken token, Func<Guid, string> label = null)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<MenuEntry>();
        string error = null;
        RegistryHistoryNode Read(string path)
        {
            try { return ChangeHistory.CaptureSnapshot(path, shallow: true); }
            catch(Exception ex) when(ShellCatalog.IsReadError(ex))
            {
                error = AppString.W("BlockedKeyUnreadable", ex.Message);
                rows.Add(new MenuEntry("special:error:" + path, AppString.W("BlockReadFailed"), ex.Message, path, ReadOnlyReason: error));
                return null;
            }
        }
        var machine = Read(machinePath);
        var user = Read(userPath);
        var machineIds = (machine?.Values ?? []).ToLookup(ParseId);
        var userIds = (user?.Values ?? []).ToLookup(ParseId);
        var machineNames = new HashSet<string>(machine?.Values.Select(v => v.Name) ?? [], Names);
        var userNames = new HashSet<string>(user?.Values.Select(v => v.Name) ?? [], Names);
        foreach(string name in machineNames.Union(userNames, Names))
        {
            token.ThrowIfCancellationRequested();
            bool system = machineNames.Contains(name);
            bool both = system && userNames.Contains(name);
            string source = both ? machinePath + " · " + userPath : system ? machinePath : userPath;
            string scope = both ? "计算机和当前用户" : system ? "计算机" : "当前用户";
            bool valid = Guid.TryParse(name, out Guid id) && id != Guid.Empty && Names.Equals(name, id.ToString("B"));
            string title = valid ? name : AppString.Message.MalformedGuid ?? "无效的 GUID";
            string reason = error;
            if(valid)
            {
                try { title = label?.Invoke(id) ?? name; }
                catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { }
                try
                {
                    reason ??= Restriction(id, userIds[id], machineIds.Contains(id), out _);
                }
                catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { reason = ex.Message; }
            }
            else reason = title;
            rows.Add(new MenuEntry("special:blocked:" + name, title, scope + " · " + name, source,
                ReadOnlyReason: reason, Action: reason == null ? "blocked" : null, Payload: reason == null ? new Existing(id) : null));
        }
        return rows;
    }

    private string PackageIndex(Guid id) => classes + $@"PackagedCom\ClassIndex\{id:B}";

    private string Restriction(Guid id, IEnumerable<RegistryHistoryValue> user, bool machine, out bool blocked)
    {
        blocked = false;
        if(machine) return AppString.W("MachineBlocked");
        using var package = RegistryEx.GetRegistryKey(PackageIndex(id));
        if(package != null) return AppString.W("PackagedNote");
        var matches = user.ToArray();
        if(matches.Length == 0) return null;
        if(matches.Length != 1 || !Names.Equals(matches[0].Name, id.ToString("B")))
            return "存在重复或非标准的 CLSID 屏蔽记录，无法确定要更改的值。";
        if(matches[0].Kind != RegistryValueKind.String || matches[0].GetData() is not "")
            return "屏蔽记录不是空的 REG_SZ，已保留原始数据。";
        blocked = true;
        return null;
    }

    // The modern scanner caches its results. Re-read the handler and registration for every confirmation and commit.
    private Proposal Inspect(MenuEntry row)
    {
        if(!string.IsNullOrEmpty(row.ReadOnlyReason)) return null;
        Guid id;
        string verb = null, serverKey = null, server = null;
        if(row is { Action: "blocked", Payload: Existing existing, Enabled: null, Target: null })
        {
            id = existing.Id;
            if(!Names.Equals(row.Source, userPath) || !Names.Equals(row.Id, $"special:blocked:{id:B}")) return null;
        }
        else if(row is { Action: null, Payload: ModernExtensionEntry { IsPackaged: false, CanBlock: true } item,
            Target: { HandlerId: null } target } && row.Enabled.HasValue)
        {
            id = item.ClassId;
            // The scan reports HKCR, while ShellCatalog pins the row to the actual backing hive.
            verb = target.RegPath;
            if(id == Guid.Empty || !Names.Equals(row.Id, "shell:" + item.RegistryPath)
                || !Names.Equals(verb, row.Source) || !SupportedVerb(item.RegistryPath, verb)
                || target.RequiresConfirmation || (id == ShellTarget.LnkOpenGuid && AppConfig.ProtectOpenItem)
                || target.ReadVisibility() != row.Enabled.Value) return null;
            using var key = RegistryEx.GetRegistryKey(verb);
            if(!Guid.TryParse(key?.GetValue("ExplorerCommandHandler") as string, out Guid current) || id != current) return null;
            string inProc = $@"CLSID\{id:B}\InprocServer32";
            using var userCom = RegistryEx.GetRegistryKey(userClasses + inProc);
            using var machineCom = RegistryEx.GetRegistryKey(machineClasses + inProc);
            if((userCom == null) == (machineCom == null)) return null;
            RegistryKey registration = userCom ?? machineCom;
            serverKey = registration.Name;
            server = registration.GetValue("") as string;
            using var effective = RegistryEx.GetRegistryKey(classes + inProc);
            if(string.IsNullOrWhiteSpace(server) || (effective?.GetValue("") as string) != server) return null;
        }
        else return null;

        var machine = ChangeHistory.CaptureSnapshot(machinePath, shallow: true);
        var user = ChangeHistory.CaptureSnapshot(userPath, shallow: true);
        bool system = machine?.Values.Any(value => ParseId(value) == id) == true;
        var matches = (user?.Values ?? []).Where(value => ParseId(value) == id);
        if(Restriction(id, matches, system, out bool blocked) != null || (verb == null && !blocked)) return null;
        return new Proposal(new Operation(id, blocked, verb, serverKey, server), user, machine);
    }

    private bool SupportedVerb(string logical, string storage)
    {
        if(!RegistryScope.TryGetClassesSubPath(logical, out string relative)
            || !(Names.Equals(storage, userClasses + relative) || Names.Equals(storage, machineClasses + relative))) return false;
        string[] parts = relative.Split('\\');
        if(parts.Length < 3 || parts.Any(p => string.IsNullOrWhiteSpace(p) || p is "." or ".." || p.Contains('/') || p.Contains('\0'))) return false;
        int root = parts[0].ToLowerInvariant() switch
        {
            "*" or "allfilesystemobjects" or "folder" or "drive" or "desktopbackground" => 1,
            "directory" or "libraryfolder" => Names.Equals(parts[1], "Background") ? 2 : 1,
            "systemfileassociations" => 2,
            _ => 0
        };
        if(root == 0 || (parts.Length - root) % 2 != 0) return false;
        for(int i = root; i < parts.Length; i += 2)
            if(!Names.Equals(parts[i], "shell")) return false;
        return true;
    }

    internal string PrepareChange(MenuEntry row)
    {
        if(row == null) return null;
        lock(pending)
        {
            pending.TryGetValue(row, out Proposal previous);
            pending.Remove(row);
            try
            {
                Proposal plan = Inspect(row);
                if(plan == null || (previous != null && previous.Action != plan.Action)) return null;
                // Reopening the same confirmation cannot replace its original concurrency checks.
                plan = previous ?? plan;
                string action = AppString.W(plan.Action.Unblock ? "Unblock" : "BlockClsid");
                string note = (plan.Action.Unblock ? "将删除当前用户的这一条 CLSID 屏蔽值。" : "将为当前用户添加这一条 CLSID 屏蔽值。")
                    + "\n" + AppString.W("BlockableNote");
                string question = AppString.W("BlockConfirm", action, row.Title, plan.Action.Id.ToString("B"), note, ModernExtensionCatalog.BlockedKey);
                pending.Add(row, plan);
                return question;
            }
            catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { return null; }
        }
    }

    internal void ApplyChange(MenuEntry row)
    {
        Proposal plan;
        lock(pending)
        {
            if(row == null || !pending.TryGetValue(row, out plan)) throw new InvalidOperationException(AppString.W("NoSafeRestore"));
            pending.Remove(row);
        }
        // A changed registration or policy invalidates the confirmation. Never infer the reverse operation at commit.
        if(Inspect(row)?.Action != plan.Action) throw new IOException(AppString.W("KeyChangedElsewhere"));
        string name = plan.Action.Id.ToString("B");
        RegistryHistoryNode after = ChangeHistory.CloneNode(plan.User) ?? new RegistryHistoryNode { Shallow = true };
        if(plan.Action.Unblock) after.Values.RemoveAll(value => Names.Equals(value.Name, name));
        else after.Values.Add(ChangeHistory.EncodeRuleValue(name, RegistryValueKind.String, ""));

        // Only HKCU changes. The two unchanged guards also participate in the journal's before/after checks.
        var changes = new[]
        {
            ChangeHistory.PlanChange(userPath, plan.User, after),
            new RegistryHistoryChange { Path = machinePath, Before = plan.Machine, After = plan.Machine },
            new RegistryHistoryChange { Path = PackageIndex(plan.Action.Id) }
        };
        string action = AppString.W(plan.Action.Unblock ? "Unblock" : "BlockClsid");
        if(!ChangeHistory.TryApplyChanges(AppString.W("BlockHistory", action, row.Title + " · " + name), userPath, changes, out string error))
            throw new IOException(error);
    }
}
