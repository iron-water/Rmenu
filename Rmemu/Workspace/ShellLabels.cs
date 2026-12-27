using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Rmemu.Workspace;

/// <summary>只解析资源与注册信息，不创建 COM 处理程序。未变更的只读字典快照可供多个场景复用。</summary>
internal sealed class ShellLabels
{
    private readonly IniReader user;
    private readonly IniReader web;
    private static readonly Lazy<IniReader> BuiltIn = new(() => new IniReader(new StringBuilder(Properties.Resources.GuidInfosDic)));

    // 按文件缓存解析结果，不跨次缓存注册项、可写性、异常或调用方的回调。
    private static readonly Dictionary<string, (DateTime Created, DateTime Modified, long Length, IniReader Data)> GuidCache
        = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (DateTime Created, DateTime Modified, long Length, XElement Data)> UwpCache
        = new(StringComparer.OrdinalIgnoreCase);

    // 手动刷新也要识别保留了长度和时间戳的字典替换。已有读取者可继续使用原快照。
    internal static void Invalidate()
    {
        lock(GuidCache) GuidCache.Clear();
        lock(UwpCache) UwpCache.Clear();
    }

    private static T Snapshot<T>(string path,
        Dictionary<string, (DateTime Created, DateTime Modified, long Length, T Data)> cache, Func<FileInfo, T> parse)
    {
        lock(cache)
        {
            var file = new FileInfo(path);
            long length = file.Exists ? file.Length : -1;
            if(cache.TryGetValue(file.FullName, out var cached) && cached.Length == length
                && cached.Created == file.CreationTimeUtc && cached.Modified == file.LastWriteTimeUtc) return cached.Data;
            T data = parse(file);
            cache[file.FullName] = (file.CreationTimeUtc, file.LastWriteTimeUtc, length, data);
            return data;
        }
    }

    internal ShellLabels(Action<string, Exception> report)
    {
        IniReader Read(string path)
        {
            try { return Snapshot(path, GuidCache, static file => new IniReader(file.FullName)); }
            catch(Exception ex) when(ShellCatalog.IsReadError(ex))
            {
                report(path, ex);
                return new IniReader();
            }
        }
        user = Read(AppConfig.UserGuidInfosDic);
        web = Read(AppConfig.WebGuidInfosDic);
    }

    private string Lookup(Guid id, string key)
    {
        string section = id.ToString();
        if(user.TryGetValue(section, key, out string text) || web.TryGetValue(section, key, out text)
            || BuiltIn.Value.TryGetValue(section, key, out text)) return text;
        return null;
    }

    internal string UwpName(Guid id) => Lookup(id, "UwpName");

    internal string HandlerIcon(Guid id, string fallback) =>
        user.TryGetValue(id.ToString(), "Icon", out string location) && TryParseIcon(location, out _, out _)
            ? location : fallback;
    internal string FallbackText(Guid id) => Lookup(id, "Text");

    // 只为扫描到的项目查找标签。嵌入资源与外部更新字典相互独立，缓存中不保存当前语言。
    private sealed class AliasIndex
    {
        internal readonly Dictionary<(string Package, string Publisher, string Verb), XElement> Packages = new();
        internal readonly Dictionary<Guid, XElement> Handlers = new();

        internal AliasIndex()
        {
            using Stream input = typeof(ShellLabels).Assembly.GetManifestResourceStream("Rmemu.Workspace.MenuAliases.xml");
            if(input == null) return;
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024
            });
            XElement root = XElement.Load(reader);
            foreach(var entry in root.Elements("Package"))
            {
                string name = (string)entry.Attribute("name");
                string publisher = (string)entry.Attribute("publisher");
                string verb = (string)entry.Attribute("verb");
                if(!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(publisher) && !string.IsNullOrWhiteSpace(verb))
                    Packages.TryAdd((name, publisher, verb), entry);
            }
            foreach(var entry in root.Elements("Handler"))
                if(Guid.TryParse((string)entry.Attribute("clsid"), out Guid id) && id != Guid.Empty)
                    Handlers.TryAdd(id, entry);
        }
    }

    private static readonly Lazy<AliasIndex> Aliases = new(() => new AliasIndex());

    private static (string Title, string SearchText) Localize(XElement entry, string language)
    {
        if(entry == null) return default;
        string english = (string)entry.Attribute("en");
        string chinese = (string)entry.Attribute("zh");
        string terms = (string)entry.Attribute("terms");
        if(string.IsNullOrEmpty(language) || language == "default") language = CultureInfo.CurrentUICulture.Name;
        string title = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? chinese ?? english : english;
        return (title, $"{english} {chinese} {terms}".Trim());
    }

    internal static (string Title, string SearchText) ManifestAlias(ModernExtensionEntry item, string language)
    {
        const string prefix = @"HKEY_CLASSES_ROOT\PackagedCom\Package\";
        if(!item.IsPackaged || item.ClassId == Guid.Empty || item.RegistryPath == null
            || !item.RegistryPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return default;
        int end = item.RegistryPath.IndexOf('\\', prefix.Length);
        if(end < 0 || !item.RegistryPath.AsSpan(end).Equals($@"\Class\{item.ClassId:B}", StringComparison.OrdinalIgnoreCase))
            return default;
        string[] parts = item.RegistryPath[prefix.Length..end].Split('_');
        if(parts.Length != 5 || !Aliases.Value.Packages.TryGetValue((parts[0], parts[^1], item.Name), out var entry))
            return default;
        return Localize(entry, language);
    }

    internal static (string Title, string SearchText) HandlerAlias(Guid id, string language) =>
        id != Guid.Empty && Aliases.Value.Handlers.TryGetValue(id, out var entry) ? Localize(entry, language) : default;

    // WinUI 的文本控件会原样显示旧式助记键。保留转义的 && 和标题正文中的 &。
    internal static bool TryParseIcon(string location, out string path, out int index)
    {
        path = null;
        index = 0;
        if(string.IsNullOrWhiteSpace(location) || location.Length > 2048) return false;
        string value = location.Trim();
        int comma = value.LastIndexOf(',');
        if(comma >= 0)
        {
            if(!int.TryParse(value.AsSpan(comma + 1), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out index) || index is < -65535 or > 65535) return false;
            value = value[..comma].TrimEnd();
        }
        if(value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
        if(value.Contains('%')) value = Environment.ExpandEnvironmentVariables(value);
        if(!SourceInspection.IsFileLiteral(value) || Path.GetExtension(value).ToLowerInvariant() is not (".exe" or ".dll" or ".ico")) return false;
        path = value;
        return true;
    }

    internal static string Caption(string title, bool verb = false)
    {
        if(string.IsNullOrEmpty(title) || !title.Contains('&')) return title;
        int end = title.TrimEnd('.', '…').Length;
        if(end > 4 && title[end - 4] == '(' && title[end - 3] == '&' && char.IsLetterOrDigit(title[end - 2]) && title[end - 1] == ')')
            title = title[..(end - 4)].TrimEnd() + title[end..];
        if(!verb) return title.Replace("&&", "&");
        var caption = new System.Text.StringBuilder(title.Length);
        for(int i = 0; i < title.Length; ++i)
        {
            if(title[i] == '&' && i + 1 < title.Length)
            {
                if(title[i + 1] == '&') ++i;
                else if(char.IsLetterOrDigit(title[i + 1])) continue;
            }
            caption.Append(title[i]);
        }
        return caption.ToString();
    }

    private static XElement UwpDictionary(FileInfo file)
    {
        const int limit = 4 * 1024 * 1024;
        if(!file.Exists) return null;
        if(file.Length > limit) throw new InvalidDataException("UWP 字典超过 4 MB。");
        using var input = new StringReader(File.ReadAllText(file.FullName, EncodingType.GetType(file.FullName)));
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = limit
        });
        XElement root = XElement.Load(reader);
        if(root.Name != "Scene") throw new InvalidDataException("UWP 字典缺少 Scene 根节点。");
        return root;
    }

    private static readonly Lazy<XElement> BuiltInUwp = new(() => XElement.Parse(Properties.Resources.UwpModeItemsDic));

    internal static IEnumerable<Guid> UwpItems(string path, string scene, bool useDefault)
    {
        XElement root = Snapshot(path, UwpCache, UwpDictionary);
        if(root == null && useDefault) root = BuiltInUwp.Value;
        if(root == null) yield break;
        foreach(XElement group in root.Elements())
        {
            if(!group.Name.LocalName.Equals(scene, StringComparison.OrdinalIgnoreCase)) continue;
            foreach(XElement item in group.Elements())
                if(Guid.TryParse((string)item.Attribute("Guid"), out Guid guid) && guid != Guid.Empty) yield return guid;
        }
    }

    internal static string Resolve(string text)
    {
        if(string.IsNullOrWhiteSpace(text)) return null;
        if(text[0] == '@') text = ResourceString.GetDirectString(text);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    // Explorer 的多级菜单不使用默认值作标题。特殊动词缺省名来自系统语言资源。
    internal static string Verb(RegistryKey key, string name, bool cascade)
    {
        string title = Resolve(key.GetValue("MUIVerb") as string);
        if(title == null && !cascade) title = Resolve(key.GetValue(null) as string);
        if(title != null) return title;
        int resource = name.ToLowerInvariant() switch
        {
            "open" => 8496, "edit" => 8516, "print" => 8497, "find" => 8503,
            "play" => 8498, "runas" => 8505, "explore" => 8502, "preview" => 8499,
            _ => 0
        };
        return resource == 0 ? name : Resolve($"@windows.storage.dll,-{resource}") ?? name;
    }

    private static string PackageResource(string resource, string package)
    {
        if(package == null) return null;
        string full = "@{" + package + resource[3..];
        string title = Resolve(full);
        if(title != null) return title;

        // 有些包升级后将组件的资源移到了包根目录，例如终端从 TerminalApp/Resources 迁至 Resources。
        // 只复用原包与同一资源名，不据此推断其他菜单。
        const string scheme = "?ms-resource://";
        int start = full.IndexOf(scheme, StringComparison.OrdinalIgnoreCase);
        if(start < 0) return null;
        int root = full.IndexOf('/', start + scheme.Length);
        int resources = full.LastIndexOf("/Resources/", StringComparison.OrdinalIgnoreCase);
        return root >= 0 && resources > root ? Resolve(full[..root] + full[resources..]) : null;
    }

    internal string Handler(Guid id, string file, string package = null)
    {
        // An explicit local caption is literal and takes priority over a shipped resource string.
        if(user.TryGetValue(id.ToString(), "Text", out string custom) && !string.IsNullOrWhiteSpace(custom)) return custom;
        string resource = Lookup(id, "ResText");
        if(resource?.StartsWith("@{*?", StringComparison.Ordinal) == true)
            resource = PackageResource(resource, package);
        else if(resource?.StartsWith("@*", StringComparison.Ordinal) == true)
            resource = file == null ? null : "@" + file + resource[2..];
        else if(resource?.StartsWith(@"@.\", StringComparison.Ordinal) == true
            || resource?.StartsWith(@"@..\", StringComparison.Ordinal) == true)
            resource = !Path.IsPathFullyQualified(file ?? "") ? null
                : "@" + Path.GetFullPath(resource[1..], Path.GetDirectoryName(file));

        string title = Resolve(resource) ?? Resolve(Lookup(id, CultureInfo.CurrentUICulture.Name + "-Text"))
            ?? Resolve(Lookup(id, "Text"));
        if(title != null) return title;
        foreach(string path in ClassPaths(id))
        {
            using RegistryKey key = RegistryEx.GetRegistryKey(path);
            if(key == null) continue;
            title = Resolve(key.GetValue("LocalizedString") as string) ?? Resolve(key.GetValue("InfoTip") as string)
                ?? Resolve(key.GetValue(null) as string);
            if(title != null) return title;
        }
        if(!File.Exists(file)) return null;
        string description = FileVersionInfo.GetVersionInfo(file).FileDescription;
        return string.IsNullOrWhiteSpace(description) ? Path.GetFileName(file) : description;
    }

    private static IEnumerable<string> ClassPaths(Guid id)
    {
        yield return $@"HKEY_CLASSES_ROOT\CLSID\{id:B}";
        yield return $@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Classes\CLSID\{id:B}";
    }

    internal static string ServerFile(Guid id)
    {
        foreach(string path in ClassPaths(id))
        {
            using RegistryKey registration = RegistryEx.GetRegistryKey(path);
            if(registration == null) continue;
            foreach(string server in new[] { "InprocServer32", "LocalServer32" })
            {
                using RegistryKey key = registration.OpenSubKey(server);
                if(key == null) continue;
                string codeBase = key.GetValue("CodeBase") as string;
                if(Uri.TryCreate(codeBase, UriKind.Absolute, out Uri uri) && uri.IsFile && File.Exists(uri.LocalPath))
                    return uri.LocalPath;
                string file = ObjectPath.ExtractFilePath(key.GetValue(null) as string);
                if(file != null) return file;
            }
        }
        return null;
    }
}
