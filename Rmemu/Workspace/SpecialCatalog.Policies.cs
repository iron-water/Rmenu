using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System.Collections.Generic;
using System.Linq;

namespace Rmemu.Workspace;

internal static partial class SpecialCatalog
{
    private const string ExplorerPolicies = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

    internal static IReadOnlyList<MenuEntry> Policies(string scene)
    {
        var rows = new List<MenuEntry>(1);
        switch(scene?.ToLowerInvariant())
        {
            case "background":
                AddPolicy(rows, AppString.Other.CustomFolder?.Replace("(&F)", "") ?? "自定义文件夹",
                    ExplorerPolicies, "NoCustomizeThisFolder", "NoCustomizeWebView");
                break;
            case "computer":
                string connect = ShellLabels.Resolve("@AppResolver.dll,-8556") ?? "映射网络驱动器";
                string disconnect = ShellLabels.Resolve("@AppResolver.dll,-8557") ?? "断开网络驱动器";
                AddPolicy(rows, connect + " / " + disconnect, ExplorerPolicies, "NoNetConnectDisconnect");
                break;
            case "recyclebin":
                AddPolicy(rows, ShellLabels.Resolve("@AppResolver.dll,-8553") ?? "回收站属性",
                    ExplorerPolicies, "NoPropertiesRecycleBin");
                break;
        }
        return rows;
    }

    private static void AddPolicy(List<MenuEntry> rows, string title, string subKey, params string[] names)
    {
        ReadItem(rows, subKey + "\\" + names[0], () => rows.Add(PolicyRow(title, subKey, names,
            RegistryEx.CURRENT_USER + "\\" + subKey, RegistryEx.LOCAL_MACHINE + "\\" + subKey)));
    }

    private static MenuEntry PolicyRow(string title, string subKey, string[] names, string userPath, string machinePath)
    {
        string id = "policy:" + names[0];
        string subtitle = string.Join(" · ", names);
        // Policies own values and ACLs on these two keys only. Explorer descendants are unrelated.
        var machine = ChangeHistory.CaptureSnapshot(machinePath, shallow: true);
        var before = ChangeHistory.CaptureSnapshot(userPath, shallow: true);
        bool? enabled = PolicyState(before, machine, names, out string reason);
        if(reason != null)
        {
            bool managed = machine?.Values.Any(value => names.Contains(value.Name, Names)) == true;
            return Row(id, title, subtitle, managed ? machinePath : userPath, enabled, reason: reason);
        }
        subtitle = "当前用户 · " + subtitle;
        if(subKey == ExplorerPolicies) subtitle += " · " + AppString.W("NeedsExplorerRestart");
        if(names[0] == "NoCustomizeThisFolder")
            subtitle += " · " + (AppString.Tip.CustomFolder?.Replace("\r\n", " ") ?? "停用也会隐藏属性中的自定义选项卡");

        var after = ChangeHistory.CloneNode(before) ?? new RegistryHistoryNode { Shallow = true };
        foreach(string name in names)
        {
            after.Values.RemoveAll(value => Names.Equals(value.Name, name));
            if(enabled.Value) after.Values.Add(ChangeHistory.EncodeValue(name, RegistryValueKind.DWord, 1));
        }
        bool Read()
        {
            var current = ChangeHistory.CaptureSnapshot(userPath, shallow: true);
            var system = ChangeHistory.CaptureSnapshot(machinePath, shallow: true);
            bool? state = PolicyState(current, system, names, out string error);
            if(error != null || !state.HasValue) throw Changed();
            return state.Value;
        }
        var plan = new RegistryPlan(id, userPath, enabled.Value,
            [ChangeHistory.PlanChange(userPath, before, after), ChangeHistory.PlanChange(machinePath, machine, machine)], Read);
        return Row(id, title, subtitle, userPath, enabled, new UserPolicy(plan));
    }

    private static bool? PolicyState(RegistryHistoryNode user, RegistryHistoryNode machine, string[] names, out string reason)
    {
        reason = null;
        bool enabled = true;
        foreach(string name in names)
        {
            var system = machine?.Values.Find(candidate => Names.Equals(candidate.Name, name));
            if(system != null) reason = "计算机级已有此设置，当前用户的更改可能不会生效。";
            var value = system ?? user?.Values.Find(candidate => Names.Equals(candidate.Name, name));
            if(value == null) continue;
            if(value.Kind != RegistryValueKind.DWord || value.GetData() is not int data || data is not (0 or 1))
            {
                reason = $"{name} 不是预期的 DWORD 0 或 1，已保留原值。";
                return null;
            }
            enabled &= data == 0;
        }
        return enabled;
    }
}
