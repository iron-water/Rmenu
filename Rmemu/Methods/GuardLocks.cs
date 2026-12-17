using Rmemu.Platform;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Rmemu.Methods
{
    /// <summary>一条防劫持占位锁：被阻止的菜单项路径、实际占位键位置和来源应用。</summary>
    internal sealed class GuardLockRecord
    {
        public string Path { get; set; }
        public string StorePath { get; set; }
        public string Name { get; set; }
        public string AppName { get; set; }
        public string AppPath { get; set; }
        public DateTimeOffset CreatedUtc { get; set; }
    }

    /// <summary>
    /// 防劫持「占位锁」：把一个被应用偷偷加进来的菜单项删掉后，在原路径建一个空占位键，
    /// 并给该键加一条拒绝写入的 ACL（Everyone 拒绝 写值 / 建子键 / 删键）。
    /// 之后任何程序（包括做这件事的应用）想把菜单项写回来都会拿到 ACCESS_DENIED。
    /// 锁只作用于这一个叶子键，不动共享的菜单容器，所以 Rmemu 自己对其它菜单项的编辑不受影响；
    /// 解锁时去掉这条拒绝 ACE，空占位键一并删除。
    /// 局限：同账户下专门改写 ACL 的对抗性程序仍可绕过（Windows 上同用户进程无法真正隔离，
    /// 文档中如实说明）；常规应用/安装器的写入会被系统直接拒绝。
    /// </summary>
    internal static class GuardLocks
    {
        /// <summary>被拒绝的权限：写值、建子键、建链接、删除。保留 READ_CONTROL / WRITE_DAC，解锁时还能改回 DACL。</summary>
        internal const RegistryRights DeniedRights = RegistryRights.SetValue | RegistryRights.CreateSubKey
            | RegistryRights.CreateLink | RegistryRights.Delete;

        // 测试钩子：替换存储位置，避免测试碰真实 Classes 与真实锁文件。
        internal static string LocksPathOverride;
        internal static string StoreRootOverride;

        private static readonly object Gate = new object();
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions();
        private static List<GuardLockRecord> cache;
        private static DateTime cacheStamp;

        internal static string LocksPath => LocksPathOverride ?? System.IO.Path.Combine(AppConfig.ConfigDir, "Guard", "locks.json");
        private static string StoreRoot => StoreRootOverride ?? @"HKEY_CURRENT_USER\Software\Classes";

        /// <summary>当前全部占位锁。</summary>
        internal static IReadOnlyList<GuardLockRecord> List()
        {
            lock(Gate) return Load().ToList();
        }

        /// <summary>给定菜单项路径（或占位键实际路径）是否已被占位锁保护。</summary>
        internal static bool IsPlaceholderPath(string path)
        {
            if(string.IsNullOrEmpty(path)) return false;
            string normalized = Normalize(path);
            lock(Gate)
            {
                foreach(GuardLockRecord record in Load())
                    if(PathEquals(record.Path, normalized) || PathEquals(record.StorePath, normalized)) return true;
                return false;
            }
        }

        /// <summary>在菜单项原路径建立占位键并拒绝其它程序写入；已锁时幂等返回 true。</summary>
        internal static bool Lock(string menuPath, string appName, string appPath, out string error)
        {
            error = null;
            if(!RegistryScope.TryGetClassesSubPath(menuPath, out string subPath))
            {
                error = AppString.W("GuardLockUnsupported", menuPath ?? "");
                return false;
            }
            string storePath = StoreRoot + "\\" + subPath;
            lock(Gate)
            {
                List<GuardLockRecord> records = new List<GuardLockRecord>(Load());
                if(records.Any(r => PathEquals(r.Path, menuPath))) return true;
                bool created = false;
                try
                {
                    using(RegistryKey existing = RegistryEx.GetRegistryKey(storePath)) created = existing == null;
                    if(created)
                    {
                        using(RegistryKey placeholder = RegistryEx.GetRegistryKey(storePath, true, true)) { }
                    }
                    AddDenyRule(storePath);
                    records.Add(new GuardLockRecord
                    {
                        Path = menuPath,
                        StorePath = storePath,
                        Name = RegistryEx.GetKeyName(menuPath),
                        AppName = appName,
                        AppPath = appPath,
                        CreatedUtc = DateTimeOffset.Now
                    });
                    Save(records);
                    return true;
                }
                catch(Exception ex) when(IsRegistryFailure(ex))
                {
                    if(created) RegistryEx.DeleteKeyTree(storePath);
                    error = AppString.W("GuardBlockFailed", ex.Message);
                    return false;
                }
            }
        }

        /// <summary>解除占位锁：去掉拒绝 ACE，删除空占位键并移除记录。</summary>
        internal static bool Unlock(string menuPath, out string error)
        {
            error = null;
            lock(Gate)
            {
                List<GuardLockRecord> records = new List<GuardLockRecord>(Load());
                GuardLockRecord record = records.FirstOrDefault(r => PathEquals(r.Path, menuPath));
                if(record == null) return true;
                string storePath = record.StorePath;
                try
                {
                    using(RegistryKey key = OpenForKeyAcl(storePath))
                    {
                        if(key != null)
                        {
                            RegistrySecurity security = key.GetAccessControl(AccessControlSections.Access);
                            security.RemoveAccessRuleAll(CreateDenyRule());
                            key.SetAccessControl(security);
                        }
                    }
                    RegistryEx.DeleteKeyTree(storePath);
                    if(RegistryEx.GetRegistryKey(storePath) != null)
                    {
                        // 占位键里出现了意外数据：不删数据，恢复锁定状态并报告。
                        AddDenyRule(storePath);
                        error = AppString.W("GuardUnlockFailed", AppString.W("GuardPlaceholderNotEmpty"));
                        return false;
                    }
                    records.Remove(record);
                    Save(records);
                    return true;
                }
                catch(Exception ex) when(IsRegistryFailure(ex))
                {
                    error = AppString.W("GuardUnlockFailed", ex.Message);
                    return false;
                }
            }
        }

        /// <summary>清掉内存缓存（测试与外部修改锁文件后用）。</summary>
        internal static void Invalidate()
        {
            lock(Gate) { cache = null; cacheStamp = default(DateTime); }
        }

        // ------------------------------------------------------------------ ACL

        private static RegistryAccessRule CreateDenyRule()
            => new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), DeniedRights,
                InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);

        private static RegistryKey OpenForKeyAcl(string storePath)
            => RegistryEx.GetRegistryKey(storePath, RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.ReadPermissions | RegistryRights.ChangePermissions);

        private static void AddDenyRule(string storePath)
        {
            using(RegistryKey key = OpenForKeyAcl(storePath))
            {
                if(key == null) throw new IOException(AppString.W("GuardLockUnsupported", storePath));
                RegistrySecurity security = key.GetAccessControl(AccessControlSections.Access);
                RegistryAccessRule rule = CreateDenyRule();
                security.RemoveAccessRuleAll(rule);
                security.AddAccessRule(rule);
                key.SetAccessControl(security);
            }
        }

        private static bool IsRegistryFailure(Exception ex)
            => ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException
                || ex is InvalidOperationException || ex is ArgumentException || ex is System.Security.Cryptography.CryptographicException;

        // ------------------------------------------------------------------ 存取

        private static string Normalize(string path)
        {
            string value = (path ?? string.Empty).Trim().TrimEnd('\\');
            if(value.StartsWith("HKCR\\", StringComparison.OrdinalIgnoreCase))
                value = "HKEY_CLASSES_ROOT\\" + value.Substring(5);
            return value;
        }

        private static bool PathEquals(string left, string right)
            => string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

        private static List<GuardLockRecord> Load()
        {
            string path = LocksPath;
            if(!File.Exists(path)) { cache = null; return new List<GuardLockRecord>(); }
            DateTime stamp = File.GetLastWriteTimeUtc(path);
            if(cache != null && stamp == cacheStamp) return cache;
            try
            {
                if(new FileInfo(path).Length > 4L * 1024 * 1024) throw new InvalidDataException("lock list too large");
                List<GuardLockRecord> loaded = JsonSerializer.Deserialize<List<GuardLockRecord>>(File.ReadAllBytes(path), JsonOptions)
                    ?? new List<GuardLockRecord>();
                loaded.RemoveAll(r => r == null || string.IsNullOrEmpty(r.Path) || string.IsNullOrEmpty(r.StorePath));
                cache = loaded;
                cacheStamp = stamp;
                return cache;
            }
            catch(Exception ex) when(ex is IOException || ex is JsonException || ex is UnauthorizedAccessException || ex is InvalidDataException)
            {
                cache = null;
                return new List<GuardLockRecord>();
            }
        }

        private static void Save(List<GuardLockRecord> records)
        {
            string directory = System.IO.Path.GetDirectoryName(LocksPath);
            if(!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            AtomicText.WriteAllText(LocksPath, JsonSerializer.Serialize(records, JsonOptions), new UTF8Encoding(false));
            cache = records;
            cacheStamp = File.Exists(LocksPath) ? File.GetLastWriteTimeUtc(LocksPath) : default(DateTime);
        }
    }
}
