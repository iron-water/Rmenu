using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;

namespace Rmemu.Workspace;

internal static partial class RuleCatalog
{
    private sealed record Setting(string Path, string Name, RegistryValueKind Kind, bool KeyExists,
        RegistryHistoryValue Current, RegistryHistoryValue On, RegistryHistoryValue Off);
    private sealed record EditRule(Setting Setting, EditorInfo Info);

    internal sealed record EditorInfo(string Value, int? Minimum = null, int? Maximum = null, int? DefaultValue = null)
    {
        internal bool Accepts(string text) => text != null && !text.Contains('\0') && (!Minimum.HasValue
            || int.TryParse(text, NumberStyles.Integer, Invariant, out int number)
                && number >= Minimum.Value && number <= Maximum.Value);
    }

    private static MenuEntry Detail(XmlElement group, XmlElement item, string id, string title, string subtitle)
    {
        bool number = item["IsNumberItem"] != null;
        bool text = item["IsStringItem"] != null;
        XmlElement[] rules = item.SelectNodes("Rule").Cast<XmlElement>().ToArray();
        if(rules.Length == 0 || number && text || (number || text || group["IsIniGroup"] != null) && rules.Length != 1)
            throw new InvalidDataException(Pick("规则数量或类型无效。", "Invalid rule count or type."));
        XmlElement first = rules[0];
        if(group["IsIniGroup"] != null) return IniDetail(group, first, id, title, subtitle, number || text);

        var settings = new List<Setting>();
        foreach(XmlElement rule in rules)
        {
            string path = rule.GetAttribute("RegPath");
            if(path.Length == 0 || path.StartsWith('\\')) path = RegistryPath(group["RegPath"]?.InnerText) + path;
            path = RegistryPath(path);
            string name = rule.GetAttribute("ValueName");
            if(string.IsNullOrEmpty(title)) title = name.Length == 0 ? RegistryEx.GetKeyName(path) : name;
            if(!Applies(rule)) return Limited(id, title, subtitle, path, Pick("此设置的部分条件不满足。", "Not all setting conditions are met."));
            // A value rule must not provide a second route around ShellTarget's verb and handler protections.
            if(path.Split('\\').Any(part => Names.Equals(part, "shell") || Names.Equals(part, "shellex") || Names.Equals(part, "PackagedCom"))
                || Names.Equals(RegistryEx.GetPathWithoutRoot(path), ModernExtensionCatalog.BlockedKey))
                return Limited(id, title, subtitle, path, Pick("请在对应菜单中管理注册项。", "Manage this registration in its menu scene."));
            string storage = Storage(path);
            if(settings.Any(s => Names.Equals(s.Path, storage) && Names.Equals(s.Name, name)))
                throw new InvalidDataException(Pick("规则重复设置同一个值。", "Duplicate setting in this rule."));
            if(settings.Any(s => s.Path.StartsWith(storage + "\\", StringComparison.OrdinalIgnoreCase)
                || storage.StartsWith(s.Path + "\\", StringComparison.OrdinalIgnoreCase)))
                return Limited(id, title, subtitle, path, Pick("规则同时修改父键和子键，无法作为一次操作安全撤销。",
                    "Parent and child keys cannot be updated together in one undoable change."));

            RegistryValueKind kind = rule.HasAttribute("ValueKind")
                ? XmlDicHelper.GetValueKind(rule.GetAttribute("ValueKind"), RegistryValueKind.Unknown)
                : text ? RegistryValueKind.String : RegistryValueKind.DWord;
            if(kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString or RegistryValueKind.DWord
                or RegistryValueKind.QWord or RegistryValueKind.Binary) || text && kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString)
                || number && kind == RegistryValueKind.Binary)
                throw new InvalidDataException(AppString.W("UnsupportedValueKind", rule.GetAttribute("ValueKind")));

            using RegistryKey key = RegistryEx.GetRegistryKey(storage);
            object data = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if(data != null && key.GetValueKind(name) != kind)
                return Limited(id, title, subtitle, Join(path, name), Pick("现有值的类型与字典不一致。", "The stored type differs from the dictionary."));
            RegistryHistoryValue current = data == null ? null : ChangeHistory.EncodeValue(name, kind, data);
            RegistryHistoryValue Option(string attribute) => number || text || !rule.HasAttribute(attribute)
                ? null : ParseValue(name, kind, rule.GetAttribute(attribute));
            var setting = new Setting(storage, name, kind, key != null, current, Option("On"), Option("Off"));
            if(!number && !text && SameValue(setting.On, setting.Off, true))
                throw new InvalidDataException(Pick("开关两侧的值相同。", "Both switch states have the same value."));
            settings.Add(setting);
        }

        string source = string.Join(Environment.NewLine, settings.Select(s => Join(s.Path, s.Name)));
        if(!number && !text)
        {
            bool enabled = IsOn(settings);
            if(settings.Any(s => IsMachine(s.Path) && !SameValue(s.Current, enabled ? s.Off : s.On)) && !ChangeHistory.IsElevated)
                return Limited(id, title, subtitle, source, Pick("此规则需修改计算机级设置，请以管理员身份重新打开。",
                    "This rule changes machine settings. Reopen as administrator."), enabled);
            return new MenuEntry(id, title, subtitle, source, Enabled: enabled, Action: "rule", Payload: settings.ToArray());
        }

        Setting target = settings[0];
        string value = target.Current?.Data[0];
        EditorInfo info;
        if(number)
        {
            int Limit(string attr, int fallback) => first.HasAttribute(attr) ? int.Parse(first.GetAttribute(attr), Invariant) : fallback;
            int min = Limit("Min", int.MinValue), max = Limit("Max", int.MaxValue);
            if(min > max) throw new InvalidDataException(Pick("数字范围无效。", "Invalid numeric range."));
            int defaultValue = Limit("Default", Math.Clamp(0, min, max));
            if(defaultValue < min || defaultValue > max) throw new InvalidDataException(Pick("默认值超出范围。", "Default value is out of range."));
            // Keep an out-of-range stored value visible. Only a user-supplied replacement is range checked.
            value ??= defaultValue.ToString(Invariant);
            info = new EditorInfo(value, min, max, defaultValue);
        }
        else info = new EditorInfo(value ?? "");
        string preview = string.IsNullOrEmpty(value) ? Pick("空文本", "Empty text") : value;
        if(IsMachine(target.Path) && !ChangeHistory.IsElevated)
            return Limited(id, title, Join(subtitle, preview), source, Pick("请以管理员身份重新打开以编辑此计算机级设置。",
                "Reopen as administrator to edit this machine setting."));
        return new MenuEntry(id, title, Join(subtitle, preview), source, Action: "rule-edit", Payload: new EditRule(target, info));
    }

    private static MenuEntry IniDetail(XmlElement group, XmlElement rule, string id, string title, string subtitle, bool scalar)
    {
        string path = rule.GetAttribute("FilePath");
        if(string.IsNullOrWhiteSpace(path)) path = group["FilePath"]?.InnerText;
        string section = rule.GetAttribute("Section"), name = rule.GetAttribute("KeyName");
        if(string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(section) || string.IsNullOrWhiteSpace(name))
            throw new InvalidDataException(Pick("INI 路径、节或键名缺失。", "Missing INI path, section or key."));
        path = Environment.ExpandEnvironmentVariables(path);
        string source = Join(path, $"[{section}]", name);
        string reason = Pick("操作记录无法撤销 INI 文件更改，请在软件内编辑。", "INI file changes cannot be undone here. Edit this setting in the application.");
        if(!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || !Names.Equals(Path.GetExtension(path), ".ini") || !File.Exists(path))
            return Limited(id, title, subtitle, source, Pick("未找到可读取的本地 INI 文件。", "No readable local INI file found."));
        var ini = new IniReader(path);
        string current = ini.GetSectionKeys(section)?.Contains(name, Names) == true ? ini.GetValue(section, name) : null;
        bool? enabled = scalar ? null : current == rule.GetAttributeNode("On")?.Value;
        return Limited(id, title, Join(subtitle, current), source, reason, enabled);
    }

    private static bool IsMachine(string path) => path.StartsWith(RegistryEx.LOCAL_MACHINE + "\\", StringComparison.OrdinalIgnoreCase);

    private static string Storage(string path)
    {
        if(!RegistryScope.TryGetClassesSubPath(path, out string relative)) return path;
        // A missing Settings key belongs in the same physical store as its owning registration.
        string parent = relative;
        while(true)
        {
            using var user = RegistryEx.GetRegistryKey(UserClasses + parent);
            using var machine = RegistryEx.GetRegistryKey(MachineClasses + parent);
            if(user != null && machine != null) throw new InvalidDataException(Pick("用户和系统都注册了该项，无法安全编辑合并视图。",
                "Both user and machine registrations exist. The merged view cannot be edited safely."));
            if(user != null || machine != null) return (user != null ? UserClasses : MachineClasses) + relative;
            if(!parent.Contains('\\')) throw new InvalidDataException(AppString.W("MenuKeyDeleted"));
            parent = RegistryEx.GetParentPath(parent);
        }
    }

    private static RegistryHistoryValue ParseValue(string name, RegistryValueKind kind, string raw)
    {
        object data = kind switch
        {
            RegistryValueKind.DWord => raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt32(raw, 16) : int.Parse(raw, Invariant),
            RegistryValueKind.QWord => raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt64(raw, 16) : long.Parse(raw, Invariant),
            RegistryValueKind.Binary => XmlDicHelper.ConvertToBinary(raw) ?? throw new InvalidDataException(Pick("二进制值无效。", "Invalid binary value.")),
            RegistryValueKind.String or RegistryValueKind.ExpandString => raw,
            _ => throw new InvalidDataException(AppString.W("UnsupportedValueKind", kind))
        };
        return ChangeHistory.EncodeValue(name, kind, data);
    }

    private static bool SameValue(RegistryHistoryValue a, RegistryHistoryValue b, bool ignoreCase = false)
        => a == null || b == null ? a == b : a.Kind == b.Kind && a.Data.SequenceEqual(b.Data,
            ignoreCase && a.Kind is RegistryValueKind.String or RegistryValueKind.ExpandString ? Names : StringComparer.Ordinal);

    private static bool IsOn(List<Setting> settings)
    {
        // Earlier missing values defer to the next rule. The final rule can explicitly map absence to On or Off.
        for(int i = 0; i < settings.Count; i++)
        {
            Setting row = settings[i];
            if(row.Current == null && i + 1 < settings.Count) continue;
            if(SameValue(row.Current, row.On, true)) return true;
            if(SameValue(row.Current, row.Off, true)) return false;
        }
        return true;
    }

    private static EditRule Editable(MenuEntry entry) => entry is { Action: "rule-edit", ReadOnlyReason: null, Payload: EditRule rule }
        ? rule : throw new InvalidOperationException(entry?.ReadOnlyReason ?? AppString.W("NoSafeRestore"));

    internal static EditorInfo GetEditor(MenuEntry entry) => Editable(entry).Info;

    internal static bool Save(MenuEntry entry, string value)
    {
        var rule = Editable(entry);
        if(!rule.Info.Accepts(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if(rule.Info.Minimum.HasValue) value = int.Parse(value, Invariant).ToString(Invariant);
        if(value == rule.Info.Value) return false;
        ApplySettings(entry.Title, rule.Setting.Path, PlanSettings(new[] { rule.Setting }, s => ParseValue(s.Name, s.Kind, value)));
        return true;
    }

    // Pure planning lets reviewers inspect grouped writes without opening a journal or a writable key.
    internal static RegistryHistoryChange[] PlanSettings(MenuEntry entry, bool desired)
    {
        if(entry?.Action != "rule" || !entry.CanToggle || entry.Payload is not Setting[] settings)
            throw new InvalidOperationException(entry?.ReadOnlyReason ?? AppString.W("NoSafeRestore"));
        return PlanSettings(settings, setting => desired ? setting.On : setting.Off);
    }

    private static void ApplySettings(string title, string path, RegistryHistoryChange[] changes)
    {
        if(!ChangeHistory.TryApplyChanges(AppString.W("ChangeSetting", title), path, changes, out string error))
            throw new IOException(error);
    }

    private static RegistryHistoryChange[] PlanSettings(Setting[] settings, Func<Setting, RegistryHistoryValue> select)
    {
        // Group by key before planning. Every value of a combined rule belongs to the same journal entry.
        var changes = new List<RegistryHistoryChange>();
        foreach(var group in settings.GroupBy(setting => setting.Path, Names))
        {
            RegistryHistoryNode before = ChangeHistory.CaptureSnapshot(group.Key, shallow: true);
            RegistryHistoryNode after = ChangeHistory.CloneNode(before) ?? new RegistryHistoryNode { Shallow = true };
            foreach(Setting setting in group)
            {
                var current = before?.Values.Find(value => Names.Equals(value.Name, setting.Name));
                if(setting.KeyExists != (before != null) || !SameValue(current, setting.Current))
                    throw new IOException(AppString.W("KeyChangedElsewhere"));
                after.Values.RemoveAll(value => Names.Equals(value.Name, setting.Name));
                if(select(setting) is { } replacement)
                    after.Values.Add(ChangeHistory.EncodeValue(setting.Name, setting.Kind, replacement.GetData()));
            }
            var change = ChangeHistory.PlanChange(group.Key, before, before == null && after.Values.Count == 0 ? null : after);
            // PlanChange expands a new path up to its first absent ancestor. Two sibling edits may create
            // the same container. Merge only newly created branches, never combine existing snapshots.
            var shared = changes.Find(other => Names.Equals(other.Path, change.Path));
            if(shared == null) changes.Add(change);
            else if(shared.Before == null && change.Before == null && shared.After != null && change.After != null)
                MergeNewBranches(shared.After, change.After);
            else throw new IOException(AppString.W("ChangePathsOverlap"));
            if(ShellTarget.OtherStorage(group.Key) is string opposite) changes.Add(new() { Path = opposite });
        }
        return changes.ToArray();
    }

    private static void MergeNewBranches(RegistryHistoryNode target, RegistryHistoryNode next)
    {
        if(target.Shallow || next.Shallow || target.Values.Count != 0 || next.Values.Count != 0)
            throw new IOException(AppString.W("ChangePathsOverlap"));
        foreach(var child in next.Children)
        {
            if(target.Children.TryGetValue(child.Key, out var existing)) MergeNewBranches(existing, child.Value);
            else target.Children.Add(child.Key, child.Value);
        }
    }
}
