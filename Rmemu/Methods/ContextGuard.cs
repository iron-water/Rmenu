using Rmemu.Platform;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rmemu.Methods
{
    internal enum GuardChangeKind { Added, Removed, Changed, FileAdded, FileRemoved, FileChanged }

    internal sealed class GuardChange
    {
        public GuardChangeKind Kind { get; set; }
        public string Path { get; set; }
        public string Name { get; set; }
        public bool PerUser { get; set; }
        public RegistryHistoryNode Snapshot { get; set; }
        public string Content { get; set; }
        /// <summary>识别到的来源应用名（例如“夸克网盘”）；认不出时为 null。</summary>
        public string SourceApp { get; set; }
        /// <summary>来源可执行文件 / DLL 路径；认不出时为 null。</summary>
        public string SourcePath { get; set; }
    }

    internal sealed class GuardEntry
    {
        public GuardEntry() { }
        public string Path { get; set; }
        public string Signature { get; set; }
        public bool PerUser { get; set; }
        public RegistryHistoryNode Snapshot { get; set; }
    }

    internal sealed class GuardFile
    {
        public GuardFile() { }
        public string Path { get; set; }
        public string Sha256 { get; set; }
        public string Content { get; set; }
    }

    internal sealed class GuardBaseline
    {
        public GuardBaseline() { }
        public int Version { get; set; } = 1;
        public DateTimeOffset CreatedUtc { get; set; }
        public List<GuardEntry> Entries { get; set; } = new List<GuardEntry>();
        public List<GuardFile> Files { get; set; } = new List<GuardFile>();
    }

    /// <summary>
    /// 「守护」：右键菜单基线与篡改检测。
    /// 基线记录每类菜单根下的每一个菜单项（名字 + 快速签名 + 全量快照），
    /// 之后定期/手动对比：新增项 → 可删除；缺失项 / 被改项 → 可用基线快照还原。
    /// 所有还原都走 ChangeHistory，因此可撤销、可审计。
    /// </summary>
    internal static class ContextGuard
    {
        /// <summary>菜单项来源根（HKCR 合并视图，包含 HKLM 与 HKCU 两处存储）。</summary>
        internal static readonly string[] RegistryRoots =
        {
            @"HKEY_CLASSES_ROOT\*\shell",
            @"HKEY_CLASSES_ROOT\*\shellex\ContextMenuHandlers",
            @"HKEY_CLASSES_ROOT\*\shellex\DragDropHandlers",
            @"HKEY_CLASSES_ROOT\AllFilesystemObjects\shell",
            @"HKEY_CLASSES_ROOT\AllFilesystemObjects\shellex\ContextMenuHandlers",
            @"HKEY_CLASSES_ROOT\Directory\shell",
            @"HKEY_CLASSES_ROOT\Directory\Background\shell",
            @"HKEY_CLASSES_ROOT\Directory\shellex\ContextMenuHandlers",
            @"HKEY_CLASSES_ROOT\Directory\Background\shellex\ContextMenuHandlers",
            @"HKEY_CLASSES_ROOT\Folder\shell",
            @"HKEY_CLASSES_ROOT\Folder\shellex\ContextMenuHandlers",
            @"HKEY_CLASSES_ROOT\Drive\shell",
            @"HKEY_CLASSES_ROOT\Drive\shellex\ContextMenuHandlers",
            @"HKEY_CLASSES_ROOT\DesktopBackground\Shell",
            @"HKEY_CLASSES_ROOT\DesktopBackground\shellex\ContextMenuHandlers",
            @"HKEY_CLASSES_ROOT\lnkfile\shellex\ContextMenuHandlers",
        };

        /// <summary>文件形式的菜单容器。</summary>
        internal static readonly string[] FileRoots =
        {
            Environment.ExpandEnvironmentVariables(@"%AppData%\Microsoft\Windows\SendTo"),
            Environment.ExpandEnvironmentVariables(@"%LocalAppData%\Microsoft\Windows\WinX\Group1"),
            Environment.ExpandEnvironmentVariables(@"%LocalAppData%\Microsoft\Windows\WinX\Group2"),
            Environment.ExpandEnvironmentVariables(@"%LocalAppData%\Microsoft\Windows\WinX\Group3"),
        };

        private const int MaxStoredFileBytes = 512 * 1024;
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions();
        private static readonly object Gate = new object();
        private static GuardBaseline cachedBaseline;
        private static DateTime cachedStamp;
        internal static string LastError { get; private set; }

        /// <summary>测试钩子：替换受监视的注册表根（默认 null，使用 <see cref="RegistryRoots"/>）。</summary>
        internal static string[] RootOverride;
        /// <summary>测试钩子：替换受监视的文件目录（默认 null，使用 <see cref="FileRoots"/>）。</summary>
        internal static string[] FileRootOverride;
        /// <summary>测试钩子：替换基线文件路径（默认 null，使用 <see cref="BaselinePath"/>）。</summary>
        internal static string BaselinePathOverride;

        private static string[] Roots => RootOverride ?? RegistryRoots;
        private static string[] FileDirectories => FileRootOverride ?? FileRoots;

        internal static string BaselinePath => BaselinePathOverride ?? Path.Combine(AppConfig.ConfigDir, "Guard", "baseline.json");

        internal static bool HasBaseline
        {
            get { lock(Gate) return Load() != null; }
        }

        internal static DateTimeOffset? BaselineTime
        {
            get { lock(Gate) return Load()?.CreatedUtc; }
        }

        // ------------------------------------------------------------------ 基线

        internal static bool BuildBaseline(out string error)
        {
            error = null;
            try
            {
                var baseline = new GuardBaseline { CreatedUtc = DateTimeOffset.Now };
                foreach(string root in Roots)
                {
                    using(RegistryKey key = RegistryEx.GetRegistryKey(root))
                    {
                        if(key == null) continue;
                        foreach(string name in key.GetSubKeyNames())
                        {
                            string path = root + "\\" + name;
                            // 防劫持占位键是 Rmemu 自己建的空键，不是菜单项，不进基线。
                            if(GuardLocks.IsPlaceholderPath(path)) continue;
                            RegistryHistoryNode snapshot = ChangeHistory.CaptureSnapshot(path);
                            if(snapshot == null) continue;
                            baseline.Entries.Add(new GuardEntry
                            {
                                Path = path,
                                Signature = QuickSignature(path),
                                PerUser = RegistryScope.IsPerUser(path),
                                Snapshot = snapshot
                            });
                        }
                    }
                }
                foreach(string root in FileDirectories)
                {
                    if(!Directory.Exists(root)) continue;
                    foreach(string file in Directory.GetFiles(root))
                    {
                        var entry = new GuardFile { Path = file, Sha256 = HashFile(file) };
                        if(new FileInfo(file).Length <= MaxStoredFileBytes)
                            entry.Content = Convert.ToBase64String(File.ReadAllBytes(file));
                        baseline.Files.Add(entry);
                    }
                }
                Save(baseline);
                LastError = null;
                return true;
            }
            catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                LastError = error = AppString.W("GuardBaselineFailed", ex.Message);
                return false;
            }
        }

        // ------------------------------------------------------------------ 对比

        /// <summary>对比当前状态与基线；没有基线时返回空列表。</summary>
        internal static IReadOnlyList<GuardChange> Check()
        {
            var changes = new List<GuardChange>();
            GuardBaseline baseline;
            lock(Gate) baseline = Load();
            if(baseline == null) return changes;
            var known = new Dictionary<string, GuardEntry>(StringComparer.OrdinalIgnoreCase);
            foreach(GuardEntry entry in baseline.Entries) known[entry.Path] = entry;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string root in Roots)
            {
                using(RegistryKey key = RegistryEx.GetRegistryKey(root))
                {
                    if(key == null) continue;
                    foreach(string name in key.GetSubKeyNames())
                    {
                        string path = root + "\\" + name;
                        if(!seen.Add(path)) continue;
                        // 防劫持占位键：被阻止的应用路径，不作为菜单项变动报告。
                        if(GuardLocks.IsPlaceholderPath(path)) continue;
                        string signature = QuickSignature(path);
                        if(!known.TryGetValue(path, out GuardEntry entry))
                        {
                            changes.Add(WithSource(new GuardChange
                            {
                                Kind = GuardChangeKind.Added,
                                Path = path,
                                Name = name,
                                PerUser = RegistryScope.IsPerUser(path)
                            }));
                            continue;
                        }
                        if(!string.Equals(entry.Signature, signature, StringComparison.Ordinal))
                            changes.Add(WithSource(new GuardChange { Kind = GuardChangeKind.Changed, Path = path, Name = name, PerUser = entry.PerUser, Snapshot = entry.Snapshot }));
                    }
                }
            }
            foreach(GuardEntry entry in baseline.Entries)
            {
                if(GuardLocks.IsPlaceholderPath(entry.Path)) continue;
                if(seen.Contains(entry.Path)) continue;
                changes.Add(new GuardChange
                {
                    Kind = GuardChangeKind.Removed,
                    Path = entry.Path,
                    Name = RegistryEx.GetKeyName(entry.Path),
                    PerUser = entry.PerUser,
                    Snapshot = entry.Snapshot
                });
            }
            var knownFiles = new Dictionary<string, GuardFile>(StringComparer.OrdinalIgnoreCase);
            foreach(GuardFile file in baseline.Files) knownFiles[file.Path] = file;
            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string root in FileDirectories)
            {
                if(!Directory.Exists(root)) continue;
                foreach(string file in Directory.GetFiles(root))
                {
                    if(!seenFiles.Add(file)) continue;
                    if(!knownFiles.TryGetValue(file, out GuardFile entry))
                    {
                        changes.Add(new GuardChange { Kind = GuardChangeKind.FileAdded, Path = file, Name = Path.GetFileName(file) });
                        continue;
                    }
                    if(!string.Equals(entry.Sha256, HashFile(file), StringComparison.OrdinalIgnoreCase))
                        changes.Add(new GuardChange { Kind = GuardChangeKind.FileChanged, Path = file, Name = Path.GetFileName(file), Content = entry.Content });
                }
            }
            foreach(GuardFile entry in baseline.Files)
            {
                if(seenFiles.Contains(entry.Path)) continue;
                changes.Add(new GuardChange
                {
                    Kind = GuardChangeKind.FileRemoved,
                    Path = entry.Path,
                    Name = Path.GetFileName(entry.Path),
                    Content = entry.Content
                });
            }
            return changes;
        }

        // ------------------------------------------------------------------ 还原

        /// <summary>给变动项附上已识别到的来源应用（认不出就不填，不影响其它字段）。</summary>
        private static GuardChange WithSource(GuardChange change)
        {
            if(HijackSource.TryResolve(change.Path, out string app, out string executable))
            {
                change.SourceApp = app;
                change.SourcePath = executable;
            }
            return change;
        }

        /// <summary>按给定差异逐条还原；每个注册表项都是一次可撤销的 ChangeHistory 事务。</summary>
        internal static bool Restore(IReadOnlyList<GuardChange> changes, out string error)
        {
            error = null;
            var failures = new List<string>();
            foreach(GuardChange change in changes ?? Array.Empty<GuardChange>())
            {
                try
                {
                    bool ok;
                    string itemError = null;
                    switch(change.Kind)
                    {
                        case GuardChangeKind.Added:
                            ok = ChangeHistory.TryDeleteRegistration(AppString.W("GuardRemoveDesc", change.Name), change.Path, out itemError);
                            break;
                        case GuardChangeKind.Removed:
                        case GuardChangeKind.Changed:
                            ok = ChangeHistory.TryRestoreSnapshot(AppString.W("GuardRestoreDesc", change.Name), ResolveTarget(change), change.Snapshot, out itemError);
                            break;
                        case GuardChangeKind.FileAdded:
                            ok = true;
                            if(File.Exists(change.Path)) File.Delete(change.Path);
                            break;
                        default:
                            ok = RestoreFile(change);
                            itemError = ok ? null : AppString.W("GuardFileRestoreFailed", change.Path);
                            break;
                    }
                    if(!ok) failures.Add(change.Name + ": " + (itemError ?? AppString.W("GuardRestoreUnknown")));
                }
                catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    failures.Add(change.Name + ": " + ex.Message);
                }
            }
            if(failures.Count == 0) { LastError = null; return true; }
            LastError = error = string.Join("\r\n", failures);
            return false;
        }

        private static string ResolveTarget(GuardChange change)
        {
            //每用户项（HKCU\Software\Classes）恢复时必须写回 HKCU，否则标准用户会被 HKLM 拒绝。
            if(change.PerUser && RegistryScope.TryGetClassesSubPath(change.Path, out string subPath))
                return $@"HKEY_CURRENT_USER\Software\Classes\{subPath}";
            return change.Path;
        }

        private static bool RestoreFile(GuardChange change)
        {
            if(change.Content == null) return false;
            byte[] bytes = Convert.FromBase64String(change.Content);
            string directory = Path.GetDirectoryName(change.Path);
            if(!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string temporary = change.Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, bytes);
                File.Move(temporary, change.Path, true);
                return true;
            }
            finally { if(File.Exists(temporary)) File.Delete(temporary); }
        }

        // ------------------------------------------------------------------ 签名与存取

        /// <summary>轻量签名：只读值与子键名（两层），不读 ACL，用于轮询比较。</summary>
        internal static string QuickSignature(string path)
        {
            using(RegistryKey key = RegistryEx.GetRegistryKey(path))
            {
                if(key == null) return null;
                var text = new StringBuilder();
                AppendSignature(text, key, 0);
                return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
            }
        }

        private static void AppendSignature(StringBuilder text, RegistryKey key, int depth)
        {
            text.Append('{');
            foreach(string name in key.GetValueNames().OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
            {
                text.Append(name).Append('=').Append((int)key.GetValueKind(name)).Append(':');
                object value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if(value is byte[] bytes) text.Append(Convert.ToHexString(bytes));
                else if(value is string[] lines) text.Append(string.Join("\u0001", lines));
                else text.Append(value);
                text.Append(';');
            }
            if(depth < 2)
            {
                foreach(string child in key.GetSubKeyNames().OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
                {
                    text.Append('/').Append(child);
                    using(RegistryKey sub = key.OpenSubKey(child))
                        if(sub != null) AppendSignature(text, sub, depth + 1);
                }
            }
            text.Append('}');
        }

        private static string HashFile(string path)
        {
            try
            {
                using(FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    return Convert.ToHexString(SHA256.HashData(stream));
            }
            catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException) { return null; }
        }

        private static GuardBaseline Load()
        {
            string path = BaselinePath;
            if(!File.Exists(path)) { cachedBaseline = null; return null; }
            DateTime stamp = File.GetLastWriteTimeUtc(path);
            if(cachedBaseline != null && stamp == cachedStamp) return cachedBaseline;
            try
            {
                if(new FileInfo(path).Length > 64L * 1024 * 1024) throw new InvalidDataException(AppString.W("JournalTooLarge"));
                GuardBaseline baseline = JsonSerializer.Deserialize<GuardBaseline>(File.ReadAllBytes(path), JsonOptions);
                if(baseline == null || baseline.Version != 1 || baseline.Entries == null || baseline.Files == null)
                    throw new InvalidDataException(AppString.W("GuardBaselineUnreadable"));
                cachedBaseline = baseline;
                cachedStamp = stamp;
                return baseline;
            }
            catch(Exception ex) when(ex is IOException || ex is InvalidDataException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                LastError = AppString.W("GuardBaselineUnreadable") + "\r\n" + ex.Message;
                return null;
            }
        }

        private static void Save(GuardBaseline baseline)
        {
            string directory = Path.GetDirectoryName(BaselinePath);
            Directory.CreateDirectory(directory);
            AtomicText.WriteAllText(BaselinePath, JsonSerializer.Serialize(baseline, JsonOptions), new UTF8Encoding(false));
            cachedBaseline = baseline;
            cachedStamp = File.GetLastWriteTimeUtc(BaselinePath);
        }

        /// <summary>清掉缓存（测试与「重新载入基线」用）。</summary>
        internal static void Invalidate()
        {
            lock(Gate) { cachedBaseline = null; cachedStamp = default(DateTime); }
        }
    }
}
