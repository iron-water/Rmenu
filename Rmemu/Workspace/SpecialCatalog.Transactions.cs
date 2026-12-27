using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.IO;
using System.Linq;

namespace Rmemu.Workspace;

internal static partial class SpecialCatalog
{
    // Capture at inventory time. Neither confirmation nor commit is allowed to replace this baseline.
    private sealed record RegistryPlan(string Id, string Storage, bool Enabled, RegistryHistoryChange[] Changes, Func<bool> ReadState);
    private abstract record RegistryTarget(RegistryPlan Plan) : SpecialTarget;
    private sealed record ApplicationTarget(RegistryPlan Plan, string Command) : RegistryTarget(Plan);
    private sealed record MoveTarget(RegistryPlan Plan) : RegistryTarget(Plan);
    private sealed record UserPolicy(RegistryPlan Plan) : RegistryTarget(Plan);

    // Effective is the view the list reads. Only one of the two physical paths may be a write target.
    private sealed record Stores(string Effective, string User, string Machine)
    {
        internal static Stores Registration(string path)
        {
            if(RegistryScope.TryGetClassesSubPath(path, out string subKey))
                return new Stores(path, @"HKEY_CURRENT_USER\Software\Classes\" + subKey, @"HKEY_LOCAL_MACHINE\Software\Classes\" + subKey);
            if(!path.StartsWith(InternetExplorer + "\\", StringComparison.OrdinalIgnoreCase)) throw Changed();
            return new Stores(path, path, RegistryEx.LOCAL_MACHINE + path[RegistryEx.CURRENT_USER.Length..]);
        }

        internal string Storage()
        {
            using var user = RegistryEx.GetRegistryKey(User);
            using var machine = RegistryEx.GetRegistryKey(Machine);
            if(user != null && machine != null) return null;
            if(user != null) return User;
            if(machine != null && !Names.Equals(Effective, User)) return Machine;
            throw Changed();
        }

        internal string Path(bool personal) => personal ? User : Machine;
    }

    // Exercise the production planners and verifier using two private HKCU branches. No configurable live paths.
    internal static MenuEntry ReadFixture(Guid fixture, string scene)
    {
        string root = $@"HKEY_CURRENT_USER\Software\Rmemu.Regression\{fixture:N}\";
        Stores Paths(string part) => new(root + @"User\" + part, root + @"User\" + part, root + @"Machine\" + part);
        if(scene == "Policy")
        {
            var stores = Paths(ExplorerPolicies);
            return PolicyRow(scene, ExplorerPolicies, ["NoCustomizeThisFolder", "NoCustomizeWebView"], stores.User, stores.Machine);
        }
        if(scene == "OpenWith")
        {
            var paths = Paths(@"Applications\Sample.exe");
            using var key = RegistryEx.GetRegistryKey(paths.User) ?? throw Changed();
            return ApplicationRow(scene, OpenCommand(key) ?? throw Changed(), paths, !HasValue(key, "NoOpenWith"));
        }
        if(scene is not ("IE" or "ShellNew")) throw new ArgumentOutOfRangeException(nameof(scene));
        bool ie = scene == "IE";
        var on = Paths(ie ? @"MenuExt\Sample" : @".sample\ShellNew");
        var off = Paths(ie ? @"-MenuExt\Sample" : @".sample\-ShellNew");
        using var active = RegistryEx.GetRegistryKey(on.User);
        using var inactive = RegistryEx.GetRegistryKey(off.User);
        using var extension = ie ? null : RegistryEx.GetRegistryKey(Paths(".sample").User);
        string expected = (ie ? active ?? inactive : extension)?.GetValue("") as string ?? throw Changed();
        return RegistrationRow(scene, expected, on, off, active != null, expected, extension?.Name);
    }

    private static IOException Changed() => new(AppString.W("KeyChangedElsewhere"));

    private static RegistryHistoryChange Absent(string path)
    {
        using var key = RegistryEx.GetRegistryKey(path);
        if(key != null) throw new IOException(AppString.W("TargetExists", path));
        return new RegistryHistoryChange { Path = path };
    }

    private static void ApplyRegistration(MenuEntry entry, RegistryTarget target, bool desired)
    {
        var plan = target.Plan;
        if(entry.Id != "special:" + plan.Id || entry.Source != plan.Storage || entry.Enabled != plan.Enabled) throw Changed();
        var changes = plan.Changes;
        if(plan.Enabled == desired)
        {
            // Even a no-op must reject a stale row and must not produce an undo entry.
            changes = changes.Select(c => new RegistryHistoryChange { Path = c.Path, Before = c.Before, After = c.Before }).ToArray();
        }
        else
        {
            // A missing parent would silently enlarge the creation and undo boundary.
            foreach(var creation in changes.Where(c => c.Before == null && c.After != null))
            {
                using var parent = RegistryEx.GetRegistryKey(RegistryEx.GetParentPath(creation.Path));
                if(parent == null) throw Changed();
            }
        }
        string label = target is UserPolicy ? "ChangeSetting" : desired ? "HistoryEnable" : "HistoryDisable";
        void Verify()
        {
            if(plan.ReadState() != desired) throw new IOException(AppString.W("VerifyFailed"));
        }
        if(!ChangeHistory.TryApplyChanges(AppString.W(label, entry.Title), plan.Storage, changes, out string error, Verify))
            throw new IOException(error);
    }

    private static MenuEntry ApplicationRow(string title, string command, Stores paths, bool enabled)
    {
        string storage = paths.Storage();
        string reason = StorageRestriction(storage);
        if(reason != null) return Row(paths.Effective, title, command, storage ?? paths.Effective, enabled, reason: reason);
        var before = ChangeHistory.CaptureSnapshot(storage, shallow: false) ?? throw Changed();
        var after = ChangeHistory.CloneNode(before);
        var flag = after.Values.Find(v => Names.Equals(v.Name, "NoOpenWith"));
        if(enabled != (flag == null)) throw Changed();
        if(enabled) after.Values.Add(ChangeHistory.EncodeValue("NoOpenWith", RegistryValueKind.String, ""));
        else after.Values.Remove(flag);
        bool Read()
        {
            using var key = RegistryEx.GetRegistryKey(paths.Effective);
            if(key == null || !Names.Equals(paths.Storage(), storage) || OpenCommand(key) != command) throw Changed();
            return !HasValue(key, "NoOpenWith");
        }
        if(Read() != enabled) throw Changed();
        var plan = new RegistryPlan(paths.Effective, storage, enabled,
            [ChangeHistory.PlanChange(storage, before, after), Absent(paths.Path(!Names.Equals(storage, paths.User)))], Read);
        return Row(plan.Id, title, command, storage, enabled, new ApplicationTarget(plan, command));
    }

    private static MenuEntry RegistrationRow(string title, string subtitle, Stores on, Stores off, bool enabled,
        string expectedValue, string extensionPath)
    {
        var source = enabled ? on : off;
        var destination = enabled ? off : on;
        string storage = source.Storage();
        string reason = StorageRestriction(storage);
        if(reason != null) return Row(on.Effective, title, subtitle, storage ?? source.Effective, enabled, reason: reason);
        bool personal = Names.Equals(storage, source.User);
        string to = destination.Path(personal);
        var before = ChangeHistory.CaptureSnapshot(storage, shallow: false) ?? throw Changed();
        using(var existing = RegistryEx.GetRegistryKey(to))
            if(existing != null) throw new IOException(AppString.W("BothLocations"));
        var move = ChangeHistory.PlanChange(to, null, ChangeHistory.CloneNode(before));
        // A new MenuExt / -MenuExt parent may be needed. Moving a template must never create a new class or extension.
        if(!Names.Equals(move.Path, to) && (extensionPath != null || !Names.Equals(move.Path, RegistryEx.GetParentPath(to))))
            throw Changed();
        bool Read()
        {
            using var active = RegistryEx.GetRegistryKey(on.Effective);
            using var inactive = RegistryEx.GetRegistryKey(off.Effective);
            if((active == null) == (inactive == null)) throw Changed();
            var current = active ?? inactive;
            var paths = active != null ? on : off;
            if(!Names.Equals(paths.Storage(), paths.Path(personal))) throw Changed();
            if(extensionPath == null)
            {
                if((current.GetValue("") as string) != expectedValue) throw Changed();
            }
            else
            {
                using var extension = RegistryEx.GetRegistryKey(extensionPath);
                if(!HasTemplate(current) || !Names.Equals(extension?.GetValue("") as string, expectedValue)) throw Changed();
            }
            return active != null;
        }
        if(Read() != enabled) throw Changed();
        var plan = new RegistryPlan(on.Effective, storage, enabled,
            [ChangeHistory.PlanChange(storage, before, null), move, Absent(on.Path(!personal)), Absent(off.Path(!personal))], Read);
        return Row(plan.Id, title, subtitle, storage, enabled, new MoveTarget(plan));
    }
}
