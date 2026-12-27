using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml;

namespace Rmemu.Workspace;

internal static partial class RuleCatalog
{
    private const string UserClasses = @"HKEY_CURRENT_USER\Software\Classes\";
    private const string MachineClasses = @"HKEY_LOCAL_MACHINE\Software\Classes\";
    private sealed record EnhancementRule(string Relative, Guid? Handler, RegistryHistoryNode Template, ShellTarget Existing);

    private static MenuEntry Enhancement(XmlElement group, XmlElement item, string id, string title, string subtitle, CancellationToken token)
    {
        string path = RegistryPath(group["RegPath"]?.InnerText);
        if(!RegistryScope.TryGetClassesSubPath(path, out string scene) || scene.Split('\\').Any(part => Names.Equals(part, "shell") || Names.Equals(part, "shellex") || Names.Equals(part, "PackagedCom")))
            throw new InvalidDataException(AppString.W("RecordPathInvalid"));
        Guid? handler = null;
        string key = item.GetAttribute("KeyName");
        var template = new RegistryHistoryNode();
        if(item.ParentNode.Name == "ShellEx")
        {
            if(!GuidEx.TryParse(item["Guid"]?.InnerText, out Guid guid) || guid == Guid.Empty)
                throw new InvalidDataException(AppString.W("InvalidClsid"));
            handler = guid;
            key = item["KeyName"]?.InnerText ?? guid.ToString("B");
            Set(template, ParseValue("", RegistryValueKind.String, guid.ToString("B")));
        }
        CheckName(key);
        if(string.IsNullOrWhiteSpace(title)) title = key;
        string relative = scene + (handler.HasValue ? @"\ShellEx\ContextMenuHandlers\" : @"\shell\") + key;
        string source = UserClasses + relative;
        if(Names.Equals(key, "open") || handler == ShellTarget.LnkOpenGuid
            || handler.HasValue && Guid.TryParse(key, out Guid keyId) && keyId != handler.Value)
            return Limited(id, title, subtitle, source, Pick("请在原菜单中管理受保护的打开操作。", "Manage protected Open actions in the original menu."));
        if(!handler.HasValue)
        {
            // Command files and INI files cannot participate in the registry journal's rollback.
            foreach(XmlElement file in item.SelectNodes(".//CreateFile"))
            {
                if(!DictionarySafety.TryResolveContainedFile(AppConfig.ProgramsDir, file.GetAttribute("FileName"), out _))
                    return Limited(id, title, subtitle, source, Pick("字典中的命令文件名不安全。", "Unsafe dictionary command file name."));
                if(file.AncestorsApply(item))
                    return Limited(id, title, subtitle, source, Pick("需要创建脚本文件，操作记录无法同时撤销脚本和菜单。",
                        "This command requires a script file. The file and menu cannot be undone together."));
            }
            BuildTemplate(item, template, 0, token);
            if(template.Values.Count == 0 && template.Children.Count == 0)
                throw new InvalidDataException(Pick("没有适用的注册内容。", "No applicable registration data."));
            if(!new ShellTarget(source).ReadVisibility(source, template))
                throw new InvalidDataException(Pick("该模板会创建隐藏菜单。", "This template would create a hidden menu."));
        }

        CheckHandlers(template, handler);
        var existing = FindRegistration(relative, handler, token);
        bool enabled = false;
        if(existing != null)
        {
            source = existing.RegPath;
            enabled = existing.ReadVisibility();
            if(!handler.HasValue && !MatchesTemplate(ChangeHistory.CaptureSnapshot(source), template))
                return Limited(id, title, subtitle, source, Pick("同名菜单与字典内容不同，请在原菜单中管理。",
                    "An existing menu with this name differs from the dictionary. Manage it in its original scene."), enabled);
            if(!existing.CanToggle(out string reason)) return Limited(id, title, subtitle, source, reason, enabled);
        }
        else
        {
            CheckCreationParent(relative);
            subtitle = Join(subtitle, Pick("仅当前用户", "Current user only"));
        }
        var rule = new EnhancementRule(relative, handler, template, existing);
        string preview = handler?.ToString("B") ?? string.Join(" · ", Commands(template));
        return new MenuEntry(id, title, Join(subtitle, preview), source, enabled,
            SearchText: Join(key, path, preview), Action: "rule", Payload: rule);
    }

    private static bool AncestorsApply(this XmlElement element, XmlElement item)
    {
        for(var current = element; current != item; current = current.ParentNode as XmlElement)
            if(current == null || !Applies(current)) return false;
        return true;
    }

    private static IEnumerable<string> Commands(RegistryHistoryNode node)
    {
        foreach(var child in node.Children)
        {
            if(Names.Equals(child.Key, "command"))
            {
                var command = child.Value.Values.Find(v => v.Name == "" || Names.Equals(v.Name, "DelegateExecute"));
                if(command?.GetData() is string text && text.Length != 0) yield return text;
            }
            else foreach(string text in Commands(child.Value)) yield return text;
        }
    }

    private static void Set(RegistryHistoryNode node, RegistryHistoryValue value)
    {
        node.Values.RemoveAll(old => Names.Equals(old.Name, value.Name));
        node.Values.Add(value);
    }

    private static void BuildTemplate(XmlElement element, RegistryHistoryNode node, int depth, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(depth > 24) throw new InvalidDataException(AppString.W("SnapshotTooDeep"));
        string value = element.GetAttribute("Default");
        if(!string.IsNullOrWhiteSpace(value))
            Set(node, ParseValue("", RegistryValueKind.String, Environment.ExpandEnvironmentVariables(value)));
        else if(Names.Equals(element.Name, "Command") && element["FileName"] != null)
            Set(node, ParseValue("", RegistryValueKind.String, Command(element)));

        if(element["Value"] is { } values && Applies(values))
        {
            foreach(XmlElement group in values.ChildNodes.OfType<XmlElement>())
            {
                if(group.Name is "Culture" or "OSVersion" or "FileExists" || !Applies(group)) continue;
                RegistryValueKind kind = XmlDicHelper.GetValueKind(group.Name, RegistryValueKind.Unknown);
                foreach(XmlAttribute attribute in group.Attributes)
                {
                    string raw = kind == RegistryValueKind.String ? Environment.ExpandEnvironmentVariables(attribute.Value) : attribute.Value;
                    Set(node, ParseValue(attribute.Name, kind, raw));
                }
            }
        }
        foreach(XmlElement child in element.SelectNodes("SubKey/*"))
        {
            if(!Applies(child)) continue;
            CheckName(child.Name);
            // Alternative definitions for the same command are conditional and applied in dictionary order.
            if(!node.Children.TryGetValue(child.Name, out var nested)) node.Children.Add(child.Name, nested = new RegistryHistoryNode());
            BuildTemplate(child, nested, depth + 1, token);
        }
    }

    private static string Command(XmlElement element)
    {
        string file = Environment.ExpandEnvironmentVariables(element["FileName"].InnerText.Trim());
        if(string.IsNullOrWhiteSpace(file)) throw new InvalidDataException(Pick("未指定命令文件。", "Missing command file."));
        XmlElement args = element["Arguments"];
        string arguments = args?.GetAttribute("Prefix") + Environment.ExpandEnvironmentVariables(args?.InnerText.Trim() ?? "") + args?.GetAttribute("Suffix");
        if(element["ShellExecute"] is not { } execute) return arguments.Length == 0 ? file : file + " " + arguments;
        string verb = execute.GetAttributeNode("Verb")?.Value ?? "open";
        int style = execute.HasAttribute("WindowStyle") ? int.Parse(execute.GetAttribute("WindowStyle"), Invariant) : 1;
        // Use the existing pure quotation helper. No dialog is constructed and no command is executed.
        return CommandEditorSession.ShellExecuteCommand(file, arguments, verb, style,
            Environment.ExpandEnvironmentVariables(execute.GetAttribute("Directory")));
    }

    private static bool MatchesTemplate(RegistryHistoryNode current, RegistryHistoryNode template)
    {
        if(current == null || current.Children.Count != template.Children.Count) return false;
        foreach(var value in template.Values)
        {
            if(Names.Equals(value.Name, "MUIVerb")) continue; // The language can change between visits.
            if(!SameValue(current.Values.Find(v => Names.Equals(v.Name, value.Name)), value)) return false;
        }
        return template.Children.All(pair => current.Children.TryGetValue(pair.Key, out var node) && MatchesTemplate(node, pair.Value));
    }

    private static void CheckHandlers(RegistryHistoryNode template, Guid? handler)
    {
        if(handler.HasValue) Check(handler.Value);
        foreach(var value in template.Values)
        {
            if(!Names.Equals(value.Name, "ExplorerCommandHandler") && !Names.Equals(value.Name, "DelegateExecute")) continue;
            if(!Guid.TryParse(value.GetData() as string, out Guid guid) || guid == Guid.Empty)
                throw new InvalidDataException(AppString.W("InvalidClsid"));
            Check(guid);
        }
        foreach(var node in template.Children.Values) CheckHandlers(node, null);

        static void Check(Guid guid)
        {
            if(guid == ShellTarget.LnkOpenGuid) throw new InvalidOperationException(AppString.W("NoSafeRestore"));
            using var packaged = Registry.ClassesRoot.OpenSubKey($@"PackagedCom\ClassIndex\{guid:B}");
            if(packaged != null) throw new InvalidOperationException(AppString.W("PackagedNote"));
            foreach(var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var blocked = root.OpenSubKey(ModernExtensionCatalog.BlockedKey);
                if(blocked?.GetValueNames().Any(name => Guid.TryParse(name, out Guid id) && id == guid) == true)
                    throw new InvalidOperationException(Pick("此处理程序在屏蔽列表中。", "This handler is blocked."));
            }
        }
    }

    private static void CheckCreationParent(string relative)
    {
        // Never create a per-user COM override or redirect the shell's default action through a dictionary.
        string parent = RegistryEx.GetParentPath(relative);
        if(relative.StartsWith(@"CLSID\", StringComparison.OrdinalIgnoreCase))
        {
            using var existing = RegistryEx.GetRegistryKey(UserClasses + parent);
            if(existing == null) throw new InvalidOperationException(Pick("不能为系统组件新建当前用户的 COM 覆盖项。",
                "Cannot create a per-user COM override for a system component."));
        }
        if(!Names.Equals(RegistryEx.GetKeyName(parent), "shell")) return;
        foreach(string prefix in new[] { UserClasses, MachineClasses })
        {
            using var shell = RegistryEx.GetRegistryKey(prefix + parent);
            object value = shell?.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if(value != null && (value is not string verbs || verbs.Split(',', StringSplitOptions.TrimEntries)
                .Contains(RegistryEx.GetKeyName(relative), Names))) throw new InvalidOperationException(AppString.W("NoSafeRestore"));
        }
    }

    private static ShellTarget FindRegistration(string relative, Guid? handler, CancellationToken token)
    {
        ShellTarget found = null;
        foreach(string prefix in new[] { UserClasses, MachineClasses })
        {
            if(!handler.HasValue)
            {
                using var key = RegistryEx.GetRegistryKey(prefix + relative);
                if(key != null) Add(key.Name);
                continue;
            }
            foreach(string candidate in new[] { prefix + relative, ShellTarget.AlternatePath(prefix + relative) })
            {
                using var group = RegistryEx.GetRegistryKey(RegistryEx.GetParentPath(candidate));
                if(group == null) continue;
                foreach(string name in group.GetSubKeyNames())
                {
                    token.ThrowIfCancellationRequested();
                    using var key = group.OpenSubKey(name) ?? throw new IOException(AppString.W("KeyChangedElsewhere"));
                    if(!Guid.TryParse(key.GetValue("") as string, out Guid guid)) Guid.TryParse(name, out guid);
                    if(guid == handler) Add(key.Name);
                    else if(Names.Equals(name, RegistryEx.GetKeyName(relative))) throw new IOException(AppString.W("ExtensionClassChanged"));
                }
            }
        }
        return found;

        void Add(string path)
        {
            if(found != null) throw new IOException(AppString.W("BothLocations"));
            found = new ShellTarget(path, handler);
        }
    }

    private static void ToggleEnhancement(MenuEntry entry, EnhancementRule rule, bool desired)
    {
        CheckHandlers(rule.Template, rule.Handler);
        ShellTarget current = FindRegistration(rule.Relative, rule.Handler, CancellationToken.None);
        if(current != rule.Existing) throw new IOException(AppString.W("KeyChangedElsewhere"));
        if(current != null)
        {
            if(!rule.Handler.HasValue && !MatchesTemplate(ChangeHistory.CaptureSnapshot(current.RegPath), rule.Template))
                throw new IOException(AppString.W("KeyChangedElsewhere"));
            // Preserve registered data, including vendor-specific values, using the protected visibility path.
            current.SetVisibility(entry.Enabled.Value, desired);
            return;
        }
        if(!desired) throw new IOException(AppString.W("MenuKeyDeleted"));
        CheckCreationParent(rule.Relative);
        string path = UserClasses + rule.Relative;
        var creation = ChangeHistory.PlanChange(path, null, rule.Template);
        var plan = new List<RegistryHistoryChange> { creation, new() { Path = MachineClasses + rule.Relative } };
        if(rule.Handler.HasValue)
        {
            string alternate = ShellTarget.AlternatePath(path);
            if(!alternate.StartsWith(creation.Path + "\\", StringComparison.OrdinalIgnoreCase)) plan.Add(new() { Path = alternate });
            plan.Add(new() { Path = ShellTarget.AlternatePath(MachineClasses + rule.Relative) });
        }
        if(!ChangeHistory.TryApplyChanges(AppString.W("HistoryEnable", entry.Title), path, plan.ToArray(), out string error))
            throw new IOException(error);
    }
}
