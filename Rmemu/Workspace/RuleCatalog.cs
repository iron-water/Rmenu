using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Xml;

namespace Rmemu.Workspace;

/// <summary>Dictionary snapshots for the workspace. Only explicit Toggle and Save requests may write.</summary>
internal static partial class RuleCatalog
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static string Pick(string zh, string en)
    {
        string language = AppConfig.Language;
        if(string.IsNullOrEmpty(language) || language == "default") language = CultureInfo.CurrentUICulture.Name;
        return language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? zh : en;
    }

    internal static IReadOnlyList<MenuEntry> Load(string scene, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool enhance;
        switch(scene?.ToLowerInvariant())
        {
            case "enhance":
            case "enhancemenu": enhance = true; break;
            case "detailed":
            case "detailededit":
            case "softwarerules": enhance = false; break;
            default: return Array.Empty<MenuEntry>();
        }

        var entries = new List<MenuEntry>();
        var targets = new Dictionary<string, int>(Names);
        var labels = enhance ? null : new ShellLabels((source, error) =>
            entries.Add(Limited($"detailed:guid:{entries.Count}", Path.GetFileName(source), null, source, error.Message)));
        LoadDictionary(enhance ? AppConfig.WebEnhanceMenusDic : AppConfig.WebDetailedEditDic, false);
        LoadDictionary(enhance ? AppConfig.UserEnhanceMenusDic : AppConfig.UserDetailedEditDic, true);
        token.ThrowIfCancellationRequested();
        return entries;

        void AddRule(MenuEntry entry, bool user)
        {
            // Same label, different locations are independent. Only collapse matching physical targets.
            if(entry.Payload == null || targets.TryAdd(entry.Source, entries.Count))
            {
                entries.Add(entry);
                return;
            }
            int index = targets[entry.Source];
            MenuEntry previous = entries[index];
            string search = Join(previous.Title, previous.Subtitle, previous.SearchText, entry.Title, entry.Subtitle, entry.SearchText);
            if(SameRule(previous, entry))
                entries[index] = (user ? entry : previous) with { SearchText = search };
            else
                entries[index] = previous with
                {
                    Enabled = null, Action = null, Payload = null, SearchText = search,
                    ReadOnlyReason = Pick("字典对同一目标的定义不一致，请先核对规则。",
                        "Conflicting rules for the same target. Review the dictionaries before editing.")
                };
        }

        void LoadDictionary(string path, bool user)
        {
            token.ThrowIfCancellationRequested();
            string id = (enhance ? "enhance:" : "detailed:") + (user ? "user" : "web");
            try
            {
                // ReloadDics seeds missing files and opens WinForms error dialogs. Read independent documents
                // so a refresh never changes the dictionaries or retains shared mutable XML in the rows.
                bool exists = File.Exists(path);
                if(!exists && user) return;
                string origin = user ? Pick("用户字典", "User dictionary") : exists
                    ? Pick("网络字典", "Web dictionary") : Pick("内置字典", "Built-in dictionary");
                const int maxSize = 4 * 1024 * 1024;
                if(exists && new FileInfo(path).Length > maxSize) throw new InvalidDataException(Pick("字典超过 4 MB。", "Dictionary exceeds 4 MB."));
                string xml = exists ? File.ReadAllText(path, EncodingType.GetType(path))
                    : enhance ? Properties.Resources.EnhanceMenusDic : Properties.Resources.DetailedEditDic;
                using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = maxSize
                });
                var doc = new XmlDocument { XmlResolver = null };
                doc.Load(reader);
                if(doc.DocumentElement?.Name != "Data") throw new InvalidDataException(Pick("缺少 Data 根节点。", "Missing Data root element."));
                int groupIndex = 0;
                foreach(XmlElement group in doc.DocumentElement.SelectNodes("Group"))
                {
                    token.ThrowIfCancellationRequested();
                    string groupId = $"{id}:{groupIndex++}";
                    string label = origin;
                    try
                    {
                        if(!Applies(group)) continue;
                        string title = Text(group, "Text");
                        if(!enhance && !Installed(group, labels, ref title, token)) continue;
                        label = Join(title ?? group["RegPath"]?.InnerText ?? group["FilePath"]?.InnerText, origin);
                        int index = 0;
                        foreach(XmlElement item in group.SelectNodes(enhance ? "Shell/Item | ShellEx/Item" : "Item"))
                        {
                            token.ThrowIfCancellationRequested();
                            string itemId = $"{groupId}:{index++}";
                            string name = item.GetAttribute("KeyName");
                            try
                            {
                                if(!Applies(item)) continue;
                                name = Text(item, "Text") ?? Text(item, "Value/REG_SZ[@MUIVerb]", "MUIVerb")
                                    ?? item["KeyName"]?.InnerText ?? name;
                                string subtitle = Join(label, Text(item, "Tip"), item["RestartExplorer"] == null ? null
                                    : Pick("更改后需重启资源管理器", "Restart Explorer after changing this setting"));
                                MenuEntry entry = enhance ? Enhancement(group, item, itemId, name, subtitle, token)
                                    : Detail(group, item, itemId, name, subtitle);
                                AddRule(entry, user);
                            }
                            catch(Exception ex) when(IsRuleError(ex))
                            {
                                entries.Add(Limited(itemId, name, label, path, ex.Message));
                            }
                        }
                    }
                    catch(Exception ex) when(IsRuleError(ex)) { entries.Add(Limited(groupId, label, origin, path, ex.Message)); }
                }
            }
            catch(Exception ex) when(IsRuleError(ex)) { entries.Add(Limited(id, Path.GetFileName(path), null, path, ex.Message)); }
        }
    }

    private static bool SameRule(MenuEntry left, MenuEntry right)
    {
        if(left.Enabled != right.Enabled) return false;
        return (left.Payload, right.Payload) switch
        {
            (EnhancementRule a, EnhancementRule b) => Names.Equals(a.Relative, b.Relative) && a.Handler == b.Handler
                && a.Existing == b.Existing && ChangeHistory.SameRuleTemplate(a.Template, b.Template),
            (EditRule a, EditRule b) => a.Info == b.Info && SameSetting(a.Setting, b.Setting),
            (Setting[] a, Setting[] b) => a.Length == b.Length && a.Zip(b).All(pair => SameSetting(pair.First, pair.Second)),
            _ => false
        };

        static bool SameSetting(Setting a, Setting b) => Names.Equals(a.Path, b.Path) && Names.Equals(a.Name, b.Name)
            && a.Kind == b.Kind && a.KeyExists == b.KeyExists && SameValue(a.Current, b.Current)
            && SameValue(a.On, b.On) && SameValue(a.Off, b.Off);
    }

    private static bool IsRuleError(Exception error) => error is IOException or InvalidDataException or XmlException
        or UnauthorizedAccessException or SecurityException or ArgumentException or InvalidOperationException
        or FormatException or InvalidCastException or OverflowException or NotSupportedException;

    private static bool Applies(XmlElement element) => XmlDicHelper.JudgeCulture(element)
        && XmlDicHelper.JudgeOSVersion(element) && XmlDicHelper.FileExists(element);

    private static bool Installed(XmlElement group, ShellLabels labels, ref string title, CancellationToken token)
    {
        var guids = group.SelectNodes("Guid");
        foreach(XmlElement node in guids)
        {
            token.ThrowIfCancellationRequested();
            if(!GuidEx.TryParse(node.InnerText, out Guid guid) || guid == Guid.Empty) continue;
            var package = UwpHelper.Resolve(labels.UwpName(guid), guid, token);
            string file = package?.FilePath ?? ShellLabels.ServerFile(guid);
            if(!File.Exists(file)) continue;
            title ??= labels.Handler(guid, file, package?.PackageName);
            return true;
        }
        return guids.Count == 0;
    }

    private static string Text(XmlElement parent, string selector, string attribute = "Value")
    {
        string result = null;
        foreach(XmlElement element in parent.SelectNodes(selector))
        {
            if(!Applies(element)) continue;
            string value = element.GetAttributeNode(attribute)?.Value ?? element.GetAttributeNode("Text")?.Value
                ?? element.ChildNodes.OfType<XmlText>().FirstOrDefault()?.Value?.Trim();
            if(string.IsNullOrWhiteSpace(value)) continue;
            result = ShellLabels.Resolve(value) ?? result;
        }
        return result;
    }

    private static string Join(params string[] parts) => string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));

    private static MenuEntry Limited(string id, string title, string subtitle, string source, string reason, bool? enabled = null)
        => new(id, string.IsNullOrWhiteSpace(title) ? Pick("无法读取规则", "Unavailable rule") : title,
            subtitle ?? "", source, enabled, reason, SearchText: Join(title, subtitle, source, reason));

    private static void CheckName(string name)
    {
        if(!DictionarySafety.IsSafeKeyName(name) || name == "." || name.Length > 255 || name.Any(char.IsControl))
            throw new InvalidDataException(AppString.W("UnsafeDictKey"));
    }

    private static string RegistryPath(string path)
    {
        string[] parts = path?.Split('\\');
        if(parts == null || parts.Length < 2 || parts[0].ToUpperInvariant() is not
            (RegistryEx.CLASSES_ROOT or RegistryEx.LOCAL_MACHINE or RegistryEx.CURRENT_USER))
            throw new InvalidDataException(AppString.W("RecordPathInvalid"));
        foreach(string part in parts.Skip(1)) CheckName(part);
        return path;
    }

    internal static void Toggle(MenuEntry entry, bool desired)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if(entry.Action != "rule" || !entry.CanToggle)
            throw new InvalidOperationException(entry.ReadOnlyReason ?? AppString.W("NoSafeRestore"));
        if(entry.Enabled == desired) return;
        switch(entry.Payload)
        {
            case EnhancementRule rule:
                ToggleEnhancement(entry, rule, desired);
                break;
            case Setting[] settings:
                ApplySettings(entry.Title, settings[0].Path, PlanSettings(entry, desired));
                break;
            default: throw new InvalidOperationException(AppString.W("NoSafeRestore"));
        }
    }
}
