using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Xml;

namespace Rmemu.Workspace;

/// <summary>读取一次菜单注册快照。隐藏已禁用项由 MenuWorkspace.Filter 统一处理，保留显式的已禁用筛选。</summary>
internal static class ShellCatalog
{
    private const string Classes = RegistryEx.CLASSES_ROOT + @"\";
    private const string Associations = Classes + @"SystemFileAssociations\";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static IReadOnlyList<MenuEntry> Load(string scene, string argument, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = new Reader(token).Load(scene, argument);
        token.ThrowIfCancellationRequested();
        return result;
    }

    internal static bool IsReadError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
        or SecurityException or ArgumentException or InvalidOperationException or NotSupportedException or FormatException
        or OverflowException or InvalidCastException or Win32Exception or XmlException;

    private static string Join(params string[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    // SystemFileAssociations 中的 MAPI/IPM.Note 等是单个注册表键名。只读枚举允许字面量 /，
    // 不将它替换成层级分隔符，也不放宽文件后缀、外部字典或 ShellTarget 的校验。
    internal static bool IsTypeName(string name, bool extension)
    {
        if(string.IsNullOrWhiteSpace(name) || name.Length > 255) return false;
        if(extension || !name.Contains('/')) return DictionarySafety.IsSafeKeyName(name);
        return !name.Contains(':') && name.Split('/').All(part => part != "." && DictionarySafety.IsSafeKeyName(part));
    }

    internal static MenuEntry ManifestEntry(ModernExtensionEntry item, string detail, string resource, string language)
    {
        var alias = ShellLabels.ManifestAlias(item, language);
        string title = !string.IsNullOrWhiteSpace(resource) ? resource : alias.Title ?? ShellLabels.Resolve(item.Name) ?? item.Name;
        if(!Names.Equals(title, item.Name)) detail = Join(item.Name, detail);
        return new MenuEntry($"modern:{item.RegistryPath}|{item.Name}", title, detail, item.ManifestPath,
            ReadOnlyReason: item.BlockingNote ?? AppString.W("PackagedNote"),
            SearchText: Join(item.SearchText, alias.SearchText, resource), Payload: item);
    }

    private sealed class Reader(CancellationToken token)
    {
        private readonly List<MenuEntry> rows = new();
        private readonly HashSet<string> ids = new(Names);
        private readonly bool showFilePath = AppConfig.ShowFilePath;
        private ShellLabels labels;
        private ShellLabels Labels => labels ??= new ShellLabels(Error);

        internal IReadOnlyList<MenuEntry> Load(string scene, string argument)
        {
            argument = argument?.Trim();
            string name = scene?.ToLowerInvariant();
            switch(name)
            {
                case "file": ReadRoot(Classes + "*"); break;
                case "folder": ReadRoot(Classes + "Folder"); break;
                case "directory": ReadRoot(Classes + "Directory"); break;
                case "background": ReadRoot(Classes + @"Directory\Background"); break;
                case "desktop": ReadRoot(Classes + "DesktopBackground"); break;
                case "drive": ReadRoot(Classes + "Drive"); break;
                case "allobjects": ReadRoot(Classes + "AllFilesystemObjects"); break;
                case "computer": ReadRoot(Classes + @"CLSID\{20D04FE0-3AEA-1069-A2D8-08002B30309D}"); break;
                case "recyclebin": ReadRoot(Classes + @"CLSID\{645FF040-5081-101B-9F08-00AA002F954E}"); break;
                case "library":
                    ReadRoot(Classes + "LibraryFolder", "库");
                    ReadRoot(Classes + @"LibraryFolder\Background", "库背景");
                    ReadRoot(Classes + "UserLibraryFolder", "用户库");
                    break;
                case "exefile": ReadExtension(".exe"); break;
                case "lnkfile": ReadExtension(".lnk"); break;
                case "uwplnk": ReadRoot(Classes + "Launcher.ImmersiveApplication"); break;
                case "unknowntype": ReadRoot(Classes + "Unknown"); break;
                case "customextension":
                case "perceivedtype":
                case "directorytype":
                    if(string.IsNullOrEmpty(argument)) return rows;
                    if(!IsTypeName(argument, name == "customextension"))
                    {
                        Error(argument, new ArgumentException("文件类型不能包含路径。"));
                        return rows;
                    }
                    if(name == "customextension") ReadExtension(argument.StartsWith('.') ? argument : "." + argument);
                    else
                    {
                        bool directory = name == "directorytype";
                        if(directory && argument.StartsWith("Directory.", StringComparison.OrdinalIgnoreCase)) argument = argument[10..];
                        if(argument.Length == 0) return rows;
                        ReadRoot(Associations + (directory ? "Directory." : "") + argument, TypeLabel(argument, directory));
                    }
                    break;
                case "customregpath":
                    if(string.IsNullOrEmpty(argument)) return rows;
                    Read(argument, () =>
                    {
                        using var root = RegistryEx.GetRegistryKey(argument.TrimEnd('\\'));
                        if(root == null) throw new IOException(AppString.W("MenuKeyDeleted"));
                        ReadRoot(root.Name);
                    });
                    break;
                case "commandstore":
                    ReadVerbs(ShellTarget.CommandStorePath, AppString.SideBar.PublicReferences ?? "公共引用", AppConfig.HideSysStoreItems);
                    return rows;
                case "dragdrop":
                    ReadHandlers(Classes + "Folder", AppString.SideBar.Folder, true);
                    ReadHandlers(Classes + "Directory", AppString.SideBar.Directory, true);
                    ReadHandlers(Classes + "Drive", AppString.SideBar.Drive, true);
                    ReadHandlers(Classes + "AllFilesystemObjects", AppString.SideBar.AllObjects, true);
                    return rows;
                case "modern": Read(scene, ReadModern); return rows;
                default: return rows;
            }
            ReadUwp(scene);
            if(name is "background" or "computer" or "recyclebin")
            {
                Read(scene, () =>
                {
                    foreach(MenuEntry policy in SpecialCatalog.Policies(scene))
                    {
                        token.ThrowIfCancellationRequested();
                        Add(policy);
                    }
                });
            }
            return rows;
        }

        private void Read(string source, Action action)
        {
            token.ThrowIfCancellationRequested();
            try { action(); }
            catch(Exception ex) when(IsReadError(ex)) { Error(source, ex); }
            token.ThrowIfCancellationRequested();
        }

        private void Error(string source, Exception ex) => Add(new MenuEntry("error:" + source, "无法读取项目",
            ex.Message, source, ReadOnlyReason: ex.Message));

        private void Add(MenuEntry entry)
        {
            if(!ids.Add(entry.Id)) return;
            string caption = ShellLabels.Caption(entry.Title, entry.Target is { HandlerId: null });
            if(caption != entry.Title) entry = entry with { Title = caption, SearchText = Join(entry.SearchText, entry.Title) };
            rows.Add(entry);
        }

        private static string TypeLabel(string value, bool directory = false)
        {
            string title = (directory, value?.ToLowerInvariant()) switch
            {
                (true, "document") => AppString.Dialog.DocumentDirectory,
                (true, "image") => AppString.Dialog.ImageDirectory,
                (true, "video") => AppString.Dialog.VideoDirectory,
                (true, "audio") => AppString.Dialog.AudioDirectory,
                (false, "text") => AppString.Dialog.TextFile,
                (false, "document") => AppString.Dialog.DocumentFile,
                (false, "image") => AppString.Dialog.ImageFile,
                (false, "video") => AppString.Dialog.VideoFile,
                (false, "audio") => AppString.Dialog.AudioFile,
                (false, "compressed") => AppString.Dialog.CompressedFile,
                (false, "system") => AppString.Dialog.SystemFile,
                _ => null
            };
            return title ?? value;
        }

        private void ReadExtension(string extension)
        {
            // 快捷方式只查关联项。关联缺失时不可把路径退化成 HKCR 根。
            if(!Names.Equals(extension, ".lnk")) ReadRoot(Associations + extension);
            Read(extension, () =>
            {
                string progId = FileExtension.GetOpenMode(extension);
                if(!string.IsNullOrWhiteSpace(progId)) ReadRoot(Classes + progId, progId);
            });
            // 全局检索会经过所有已注册的后缀，只为确实有菜单的后缀查询系统显示名称。
            if(rows.Count == 0) return;
            string description = null, perceived = null;
            Read(Classes + extension, () =>
            {
                description = FileExtension.GetExtentionInfo(FileExtension.AssocStr.FriendlyDocName, extension);
                perceived = Registry.GetValue(Classes + extension, "PerceivedType", null) as string;
            });
            string type = Join(extension, description, TypeLabel(perceived));
            for(int i = 0; i < rows.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                MenuEntry row = rows[i];
                rows[i] = row with { Subtitle = Join(type, row.Subtitle), SearchText = Join(type, row.SearchText) };
            }
        }

        private void ReadRoot(string root, string type = null)
        {
            ReadVerbs(root + @"\shell", type);
            ReadHandlers(root, type, false);
        }

        private void ReadVerbs(string path, string type, bool hideSystem = false)
        {
            Read(path, () =>
            {
                using RegistryKey verbs = RegistryEx.GetRegistryKey(path);
                if(verbs == null) return;
                foreach(string name in verbs.GetSubKeyNames())
                {
                    token.ThrowIfCancellationRequested();
                    if(hideSystem && name.StartsWith("Windows.", StringComparison.OrdinalIgnoreCase)) continue;
                    Read(verbs.Name + "\\" + name, () =>
                    {
                        using RegistryKey key = verbs.OpenSubKey(name) ?? throw new IOException(AppString.W("MenuKeyDeleted"));
                        bool cascade = key.GetValue("SubCommands") != null || !string.IsNullOrEmpty(key.GetValue("ExtendedSubCommandsKey") as string);
                        string title = ShellLabels.Verb(key, name, cascade);
                        using RegistryKey command = key.OpenSubKey("command");
                        using RegistryKey dropTarget = key.OpenSubKey("DropTarget");
                        string text = command?.GetValue(null) as string;
                        string explorerCommand = key.GetValue("ExplorerCommandHandler") as string;
                        string handler = command?.GetValue("DelegateExecute") as string;
                        if(!Guid.TryParse(handler, out _)) handler = dropTarget?.GetValue("CLSID") as string;
                        if(!Guid.TryParse(handler, out _)) handler = explorerCommand;
                        string file = null;
                        Read(key.Name, () =>
                        {
                            if(Guid.TryParse(handler, out Guid server)) file = ShellLabels.ServerFile(server);
                            file ??= ObjectPath.ExtractFilePath(text);
                        });
                        string detail = Join(type, "Shell", cascade ? AppString.Dialog.MultiMenu ?? "子菜单" : null,
                            key.GetValue("Extended") != null ? "Shift" : null, showFilePath ? file ?? text : Path.GetFileName(file) ?? name);
                        string icon = key.GetValue("Icon", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        AddRegistration(new ShellTarget(key.Name), key.Name, title, detail, Join(text, handler, file, name),
                            explorerCommand: explorerCommand, iconLocation: string.IsNullOrWhiteSpace(icon) ? file : icon);
                    });
                }
            });
        }

        private void ReadHandlers(string root, string type, bool dragDrop)
        {
            string group = dragDrop ? "DragDropHandlers" : "ContextMenuHandlers";
            string active = root + @"\ShellEx\" + group;
            string inactive = root + @"\ShellEx\-" + group;
            // 记录同一注册项的两个位置，保留名称中的前导空格。顺序、显示名和启用状态均不参与身份判断。
            var locations = new Dictionary<string, (string On, string Off)>(Names);
            foreach(string path in new[] { active, inactive })
            {
                Read(path, () =>
                {
                    using RegistryKey parent = RegistryEx.GetRegistryKey(path);
                    if(parent == null) return;
                    foreach(string name in parent.GetSubKeyNames())
                    {
                        token.ThrowIfCancellationRequested();
                        locations.TryGetValue(name, out var pair);
                        string key = parent.Name + "\\" + name;
                        locations[name] = path == active ? (key, pair.Off) : (pair.On, key);
                    }
                });
            }
            foreach(var (name, pair) in locations)
            {
                string path = pair.On ?? pair.Off;
                Read(path, () =>
                {
                    using RegistryKey key = RegistryEx.GetRegistryKey(path) ?? throw new IOException(AppString.W("MenuKeyDeleted"));
                    string value = key.GetValue(null) as string;
                    if(!Guid.TryParse(value, out Guid id)) Guid.TryParse(name, out id);
                    string canonical = active + "\\" + name;
                    bool conflict = pair.On != null && pair.Off != null;
                    string file = null, title = null;
                    if(id != Guid.Empty)
                    {
                        Read(path, () => file = ShellLabels.ServerFile(id));
                        Read(path, () => title = Labels.Handler(id, file));
                    }
                    title ??= (Guid.TryParse(name, out _) ? ShellLabels.Resolve(value) : null) ?? name;
                    var alias = dragDrop ? default : ShellLabels.HandlerAlias(id, AppConfig.Language);
                    string detail = Join(type, "ShellEx", dragDrop ? AppString.SideBar.DragDrop ?? "拖放" : null,
                        alias.Title, showFilePath ? file : Path.GetFileName(file),
                        id == Guid.Empty ? value : id.ToString("B"));
                    if(conflict || id == Guid.Empty)
                    {
                        string other = conflict ? Registry.GetValue(pair.Off, null, null) as string : null;
                        Add(new MenuEntry("shell:" + canonical, title, detail, Join(pair.On, pair.Off),
                            ReadOnlyReason: AppString.W(conflict ? "BothLocations" : "InvalidClsid"),
                            SearchText: Join(name, file, value, other, alias.SearchText)));
                    }
                    else AddRegistration(new ShellTarget(path, id), canonical, title, detail, Join(name, file, value, alias.SearchText), iconLocation: Labels.HandlerIcon(id, file));
                });
            }
        }

        private void AddRegistration(ShellTarget target, string canonical, string title, string subtitle, string search,
            ModernExtensionEntry payload = null, string explorerCommand = null, string iconLocation = null)
        {
            string registration = target.RegPath;
            if(registration.Contains('/'))
            {
                Add(new MenuEntry("shell:" + canonical, title, subtitle, registration,
                    ReadOnlyReason: "注册表键名含正斜杠，仅支持查看。", SearchText: search, Payload: payload));
                return;
            }
            bool? enabled = null;
            string reason = null;
            try
            {
                // 身份沿用逻辑路径。实际操作固定到这次读到的存储层，避免稍后写入另一层同名项。
                var (storage, visible) = target.Resolve();
                enabled = visible;
                target = target with
                {
                    RegPath = storage,
                    ExpectedCommandHandler = target.HandlerId.HasValue ? null
                        : Guid.TryParse(explorerCommand, out Guid serverId) ? serverId : Guid.Empty
                };
                if(!target.CanToggle(out reason)) reason ??= AppString.W("NoSafeRestore");
                else if(explorerCommand != null)
                {
                    // 现代目录的清单可能来自缓存。比对当前单键，拒绝把旧的声明附到新的处理程序上。
                    string actual = Registry.GetValue(storage, "ExplorerCommandHandler", null) as string;
                    if(!Guid.TryParse(explorerCommand, out Guid expected) || expected == Guid.Empty)
                        reason = AppString.W("InvalidClsid");
                    else if(!Guid.TryParse(actual, out Guid current) || current != expected)
                        reason = AppString.W("ExtensionClassChanged");
                    else
                    {
                        using var clsid = Registry.ClassesRoot.OpenSubKey($@"CLSID\{current:B}");
                        using var inProcess = clsid?.OpenSubKey("InprocServer32");
                        using var local = clsid?.OpenSubKey("LocalServer32");
                        if(string.IsNullOrWhiteSpace(inProcess?.GetValue(null) as string)
                            && string.IsNullOrWhiteSpace(local?.GetValue(null) as string))
                            reason = AppString.W("UnregisteredCom");
                    }
                }
            }
            catch(Exception ex) when(IsReadError(ex)) { reason = ex.Message; }
            Add(new MenuEntry("shell:" + canonical, title, subtitle, target.RegPath, enabled, reason,
                enabled.HasValue ? target : null, Join(search, title, subtitle, registration, target.RegPath), Payload: payload, IconLocation: iconLocation));
        }

        private void ReadUwp(string scene)
        {
            var seen = new HashSet<Guid>();
            foreach(string path in new[] { AppConfig.WebUwpModeItemsDic, AppConfig.UserUwpModeItemsDic })
            {
                Read(path, () =>
                {
                    foreach(Guid id in ShellLabels.UwpItems(path, scene, path == AppConfig.WebUwpModeItemsDic))
                    {
                        token.ThrowIfCancellationRequested();
                        if(!seen.Add(id)) continue;
                        Read(id.ToString("B"), () =>
                        {
                            string identity = Labels.UwpName(id);
                            if(UwpHelper.Resolve(identity, id, token) is not { } package) return;
                            string title = Labels.Handler(id, package.FilePath, package.PackageName) ?? identity;
                            string detail = Join("UWP", identity, BlockPolicy(id), showFilePath ? package.FilePath : null, id.ToString("B"));
                            Add(new MenuEntry("uwp:" + id.ToString("D"), title, detail, package.RegPath,
                                ReadOnlyReason: AppString.W("PackagedNote"),
                                SearchText: Join(Labels.FallbackText(id), package.PackageName, package.FilePath, id.ToString("B")), IconLocation: Labels.HandlerIcon(id, package.FilePath)));
                        });
                    }
                });
            }
        }

        // 屏蔽记录只说明策略存在，不能据此断言包命令在 Explorer 中不可见。
        private static string BlockPolicy(Guid id)
        {
            if(id == Guid.Empty) return null;
            try
            {
                using var machine = Registry.LocalMachine.OpenSubKey(ModernExtensionCatalog.BlockedKey);
                using var user = Registry.CurrentUser.OpenSubKey(ModernExtensionCatalog.BlockedKey);
                bool Contains(RegistryKey key) => key?.GetValueNames().Any(name => Guid.TryParse(name, out Guid value) && value == id) == true;
                if(Contains(machine)) return AppString.W("BlockedMachine");
                if(Contains(user)) return AppString.W("BlockedUser");
                return null;
            }
            catch(Exception ex) when(IsReadError(ex)) { return AppString.W("BlockedKeyUnreadable", ex.Message); }
        }

        private void ReadModern()
        {
            var catalog = ModernExtensionCatalog.Scan();
            token.ThrowIfCancellationRequested();
            if(catalog.Coverage.Warnings.Count != 0)
                Add(new MenuEntry("modern:coverage", AppString.W("CoverageReportTitle"), catalog.Coverage.ToString(),
                    AppString.W("ModernScope"), ReadOnlyReason: AppString.W("ModernIncomplete"),
                    SearchText: string.Join("\n", catalog.Coverage.Warnings), Payload: catalog.Coverage));
            foreach(var item in catalog.Entries)
            {
                Read(item.RegistryPath, () =>
                {
                    string detail = Join(item.Source, item.Package, item.Provider, item.ItemTypes, BlockPolicy(item.ClassId));
                    if(item.IsPackaged)
                    {
                        string label = null;
                        string identity = Labels.UwpName(item.ClassId);
                        if(identity != null) Read(item.RegistryPath, () =>
                        {
                            if(UwpHelper.Resolve(identity, item.ClassId, token) is { } package
                                && Names.Equals(item.RegistryPath, package.RegPath))
                                label = Labels.Handler(item.ClassId, package.FilePath, package.PackageName);
                        });
                        Add(ManifestEntry(item, detail, label, AppConfig.Language));
                    }
                    else
                    {
                        string title = ShellLabels.Resolve(item.Name) ?? item.Name;
                        var target = new ShellTarget(item.RegistryPath)
                        {
                            IsSubItem = item.RegistryPath.IndexOf(@"\shell\", StringComparison.OrdinalIgnoreCase)
                                != item.RegistryPath.LastIndexOf(@"\shell\", StringComparison.OrdinalIgnoreCase)
                        };
                        AddRegistration(target, item.RegistryPath, title, detail, item.SearchText, item, item.ClassId.ToString("B"));
                    }
                });
            }
        }
    }
}
