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
    /// <summary>一条防劫持锁记录：锁定一个右键菜单根（容器及其下所有键）的写入。</summary>
    internal sealed class GuardLockRecord
    {
        /// <summary>菜单根路径，例如 <c>HKEY_CLASSES_ROOT\*\shell</c>。</summary>
        public string Path { get; set; }
        /// <summary>实际被加拒绝 ACE 的注册表路径（HKCU\Software\Classes\… 或测试夹子）。</summary>
        public string StorePath { get; set; }
        public string Name { get; set; }
        /// <summary>null/空 = 全局防劫持锁定（用户手动开启）；非空 = 被「禁止此应用」锁定的来源应用名。</summary>
        public string AppName { get; set; }
        public string AppPath { get; set; }
        public DateTimeOffset CreatedUtc { get; set; }
    }

    /// <summary>
    /// 防劫持「源头锁」：把右键菜单的注册表位置（16 个菜单根：`*\shell`、`*\shellex\ContextMenuHandlers`、
    /// `Directory\shell`、`Directory\Background\shell` …）以及其下已有的所有键，统一加上一条拒绝写入的 ACL：
    /// Everyone 拒绝 写值 / 建子键 / 建链接 / 删键。
    /// 之后任何普通权限的程序（安装器、网盘的右键扩展 DLL、后台进程……）想往这些位置新建/修改/删除菜单项，
    /// 系统直接返回 ACCESS_DENIED —— 改动根本不会发生，不是“改完再还原”。
    /// Rmemu 自己的改写走 <see cref="WriteScope"/>：操作期间临时移除拒绝 ACE，操作完立刻重新加回（含新建的键）。
    /// 只锁每用户存储（HKCU\Software\Classes）：标准权限下流氓软件只能写这里；HKLM 层本来就需要管理员权限。
    /// 局限：以管理员身份运行的程序、或专门改写 ACL 的对抗性程序仍可绕过（注册表 ACL 的边界）。
    /// </summary>
    internal static class GuardLocks
    {
        /// <summary>被拒绝的权限：写值、建子键、建链接、删除。保留 READ_CONTROL / WRITE_DAC，解锁与放行还能改回 DACL。</summary>
        internal const RegistryRights DeniedRights = RegistryRights.SetValue | RegistryRights.CreateSubKey
            | RegistryRights.CreateLink | RegistryRights.Delete;

        // 测试钩子：替换存储位置，避免测试碰真实 Classes 与真实锁文件。
        internal static string LocksPathOverride;
        internal static string StoreRootOverride;

        private static readonly object Gate = new object();
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions();
        private static readonly SecurityIdentifier WorldSid = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        private static readonly Dictionary<string, int> lifts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static List<GuardLockRecord> cache;
        private static DateTime cacheStamp;

        internal static string LocksPath => LocksPathOverride ?? System.IO.Path.Combine(AppConfig.ConfigDir, "Guard", "locks.json");
        private static string StoreRoot => StoreRootOverride ?? @"HKEY_CURRENT_USER\Software\Classes";

        // ------------------------------------------------------------------ 查询

        /// <summary>当前全部锁记录（含全局保护与按应用的锁定）。</summary>
        internal static IReadOnlyList<GuardLockRecord> List()
        {
            lock(Gate) return Load().ToList();
        }

        /// <summary>是否已开启全局防劫持锁定（有任何 AppName 为空的记录）。</summary>
        internal static bool IsProtectionEnabled
        {
            get { lock(Gate) return Load().Any(r => string.IsNullOrEmpty(r.AppName)); }
        }

        /// <summary>某个菜单路径是否落在已锁定的菜单根里（HKCR / HKCU\.Classes / 测试夹子路径都可以）。</summary>
        /// <remarks>先看锁记录；记录文件丢失时直接读注册表 ACL 兜底（ACL 才是真正的事实源）。</remarks>
        internal static bool IsLocked(string menuPath)
        {
            if(!TryMapClassesSubPath(menuPath, out string sub)) return false;
            lock(Gate)
            {
                foreach(GuardLockRecord record in Load())
                {
                    if(!TryMapClassesSubPath(record.Path, out string rootSub)) continue;
                    if(IsSubPathOrSelf(sub, rootSub)) return true;
                }
            }
            string root = RootOf(menuPath);
            if(root == null || !TryMapClassesSubPath(root, out string fallbackSub)) return false;
            return HasContainerLock(StoreRoot + "\\" + fallbackSub);
        }

        /// <summary>菜单根容器键上是否真的有 Rmemu 的拒绝 ACE（直接读注册表 ACL，不看锁记录文件）。</summary>
        internal static bool HasContainerLock(string storePath)
        {
            try
            {
                using(RegistryKey key = RegistryEx.GetRegistryKey(storePath))
                {
                    if(key == null) return false;
                    RegistrySecurity security = key.GetAccessControl(AccessControlSections.Access);
                    foreach(AuthorizationRule rule in security.GetAccessRules(true, false, typeof(SecurityIdentifier)))
                        if(rule is RegistryAccessRule access && IsOwnDenyRule(access)) return true;
                    return false;
                }
            }
            catch(Exception ex) when(IsRegistryFailure(ex)) { return false; }
        }

        /// <summary>找出 menuPath 所属的菜单根（如 HKEY_CLASSES_ROOT\*\shell）；不属于受保护的 16 个菜单根时返回 null。
        /// 容错 HKCR / HKCU\Software\Classes / HKLM\Software\Classes / 测试夹子 几种写法。</summary>
        internal static string RootOf(string menuPath)
        {
            if(!TryMapClassesSubPath(menuPath, out string sub)) return null;
            foreach(string root in ContextGuard.RegistryRoots)
            {
                if(!TryMapClassesSubPath(root, out string rootSub)) continue;
                if(IsSubPathOrSelf(sub, rootSub)) return root;
            }
            return null;
        }

        /// <summary>把任意注册表路径（HKCR / HKCU\Software\Classes / HKLM\Software\Classes / 测试夹子）映射成 Classes 子路径。</summary>
        internal static bool TryMapClassesSubPath(string regPath, out string subPath)
        {
            subPath = null;
            if(string.IsNullOrEmpty(regPath)) return false;
            string path = regPath.TrimEnd('\\');
            string store = StoreRoot + "\\";
            if(path.StartsWith(store, StringComparison.OrdinalIgnoreCase)) subPath = path.Substring(store.Length);
            else if(path.StartsWith(@"HKEY_CURRENT_USER\Software\Classes\", StringComparison.OrdinalIgnoreCase)) subPath = path.Substring(@"HKEY_CURRENT_USER\Software\Classes\".Length);
            else if(path.StartsWith(@"HKEY_LOCAL_MACHINE\Software\Classes\", StringComparison.OrdinalIgnoreCase)) subPath = path.Substring(@"HKEY_LOCAL_MACHINE\Software\Classes\".Length);
            else if(path.StartsWith(@"HKEY_CLASSES_ROOT\", StringComparison.OrdinalIgnoreCase)) subPath = path.Substring(@"HKEY_CLASSES_ROOT\".Length);
            else return false;
            return subPath.Length > 0;
        }

        // ------------------------------------------------------------------ 锁定 / 解锁

        /// <summary>开启全局防劫持锁定：锁住全部 16 个菜单根（含其下已有键）。</summary>
        internal static bool EnableProtection(out string error)
        {
            error = null;
            var failures = new List<string>();
            foreach(string root in ContextGuard.RegistryRoots)
                if(!LockRoot(root, null, null, out string itemError)) failures.Add(itemError);
            if(failures.Count == 0) return true;
            error = string.Join("\r\n", failures.Distinct());
            return false;
        }

        /// <summary>关闭全局防劫持锁定（按应用加的锁保留；同一菜单根仍被按应用锁着时不解锁）。</summary>
        internal static bool DisableProtection(out string error)
        {
            error = null;
            lock(Gate)
            {
                List<GuardLockRecord> records = Load().ToList();
                List<GuardLockRecord> protection = records.Where(r => string.IsNullOrEmpty(r.AppName)).ToList();
                if(protection.Count == 0) return true;
                var failures = new List<string>();
                foreach(GuardLockRecord record in protection)
                {
                    records.Remove(record);
                    if(records.Any(r => PathEquals(r.Path, record.Path))) continue; // 仍被按应用锁引用
                    try { ApplyToSubtree(record.StorePath, false); }
                    catch(Exception ex) when(IsRegistryFailure(ex))
                    {
                        records.Add(record);
                        failures.Add(AppString.W("GuardUnlockFailed", ex.Message));
                    }
                }
                Save(records);
                if(failures.Count == 0) return true;
                error = string.Join("\r\n", failures);
                return false;
            }
        }

        /// <summary>锁住一个菜单根（容器及其实有子键），并记录来源应用（appName 为 null 表示全局保护）。</summary>
        internal static bool LockRoot(string menuRootOrChild, string appName, string appPath, out string error)
        {
            error = null;
            string canonical = RootOf(menuRootOrChild) ?? menuRootOrChild;
            if(string.IsNullOrEmpty(canonical) || !TryMapClassesSubPath(canonical, out string subPath))
            {
                error = AppString.W("GuardLockUnsupported", menuRootOrChild ?? "");
                return false;
            }
            string storePath = StoreRoot + "\\" + subPath;
            lock(Gate)
            {
                List<GuardLockRecord> records = Load().ToList();
                bool already = records.Any(r => PathEquals(r.Path, canonical) && string.Equals(r.AppName ?? "", appName ?? "", StringComparison.OrdinalIgnoreCase));
                if(already) return true;
                bool containerLocked = records.Any(r => PathEquals(r.Path, canonical));
                if(!containerLocked)
                {
                    try { ApplyToSubtree(storePath, true); }
                    catch(Exception ex) when(IsRegistryFailure(ex))
                    {
                        error = AppString.W("GuardBlockFailed", ex.Message);
                        return false;
                    }
                }
                records.Add(new GuardLockRecord
                {
                    Path = canonical,
                    StorePath = storePath,
                    Name = RegistryEx.GetKeyName(canonical),
                    AppName = appName,
                    AppPath = appPath,
                    CreatedUtc = DateTimeOffset.Now
                });
                Save(records);
                return true;
            }
        }

        /// <summary>解除一条锁记录；同一菜单根上已无其它记录时去掉拒绝 ACE，恢复正常可写。</summary>
        internal static bool Unlock(GuardLockRecord record, out string error)
        {
            error = null;
            if(record == null) return true;
            lock(Gate)
            {
                List<GuardLockRecord> records = Load().ToList();
                GuardLockRecord match = records.FirstOrDefault(r => PathEquals(r.Path, record.Path)
                    && string.Equals(r.AppName ?? "", record.AppName ?? "", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(r.AppPath ?? "", record.AppPath ?? "", StringComparison.OrdinalIgnoreCase));
                if(match == null) return true;
                records.Remove(match);
                if(!records.Any(r => PathEquals(r.Path, match.Path)))
                {
                    try { ApplyToSubtree(match.StorePath, false); }
                    catch(Exception ex) when(IsRegistryFailure(ex))
                    {
                        error = AppString.W("GuardUnlockFailed", ex.Message);
                        return false;
                    }
                }
                Save(records);
                return true;
            }
        }

        /// <summary>清掉内存缓存（测试与外部修改锁文件后用）。</summary>
        internal static void Invalidate()
        {
            lock(Gate) { cache = null; cacheStamp = default(DateTime); lifts.Clear(); }
        }

        /// <summary>
        /// 以注册表里真实的 ACL 为准修复锁记录（自愈），永不抛异常：
        /// · 菜单根上还有我们的拒绝 ACE 但锁记录丢了（重装清空了配置目录、锁文件被删……）→ 补回“全局保护”记录；
        /// · 记录说锁着但拒绝 ACE 被抹掉了（例如被管理员手动解锁）→ 按记录重新上锁。
        /// 返回修复后生效的全局锁定根数。
        /// </summary>
        internal static int ReconcileFromRegistry()
        {
            try
            {
                lock(Gate)
                {
                    List<GuardLockRecord> records = Load().ToList();
                    bool changed = false;
                    foreach(string root in ContextGuard.RegistryRoots)
                    {
                        if(!TryMapClassesSubPath(root, out string rootSub)) continue;
                        string storePath = StoreRoot + "\\" + rootSub;
                        bool hasLock = HasContainerLock(storePath);
                        bool hasRecord = records.Any(r => PathEquals(r.Path, root));
                        if(hasLock && !hasRecord)
                        {
                            records.Add(new GuardLockRecord { Path = root, StorePath = storePath, Name = RegistryEx.GetKeyName(root), CreatedUtc = DateTimeOffset.Now });
                            changed = true;
                        }
                        else if(!hasLock && hasRecord)
                        {
                            try { ApplyToSubtree(storePath, true); } catch(Exception ex) when(IsRegistryFailure(ex)) { }
                        }
                    }
                    if(changed) Save(records);
                    return records.Count(r => string.IsNullOrEmpty(r.AppName));
                }
            }
            catch(Exception) { return 0; }
        }

        // ------------------------------------------------------------------ Rmemu 自己的写入放行

        /// <summary>
        /// Rmemu 自己改写菜单期间临时放行被锁的菜单根，Dispose 时重新上锁（含期间新建的键）。
        /// 没有任何锁覆盖这些路径时直接返回 null（零开销）。可嵌套，内部按菜单根计数。
        /// 判断依据是<b>注册表里真实存在的拒绝 ACE</b>（<see cref="HasContainerLock"/>），不是锁记录文件：
        /// 只要菜单根还被我们的 ACL 锁着就放行——哪怕 locks.json 丢失、被重装清掉也一样能透锁写入。
        /// </summary>
        internal static IDisposable WriteScope(IEnumerable<string> registryPaths)
        {
            List<string> lifted = null;
            lock(Gate)
            {
                foreach(string regPath in registryPaths ?? Array.Empty<string>())
                {
                    string root = RootOf(regPath);
                    if(root == null || !TryMapClassesSubPath(root, out string rootSub)) continue;
                    string storePath = StoreRoot + "\\" + rootSub;
                    if(!HasContainerLock(storePath)) continue;
                    if(lifted == null) lifted = new List<string>();
                    if(!lifted.Contains(storePath, StringComparer.OrdinalIgnoreCase)) lifted.Add(storePath);
                }
                if(lifted == null) return null;
                try
                {
                    foreach(string storePath in lifted) Lift(storePath);
                }
                catch(Exception ex) when(IsRegistryFailure(ex))
                {
                    // 放行失败时把已放行的补回，让上层操作按“拒绝访问”失败，不留下无锁状态。
                    foreach(string storePath in lifted) { try { Relift(storePath); } catch(Exception) { } }
                    throw new IOException(AppString.W("GuardLiftFailed", ex.Message), ex);
                }
            }
            return new Scope(lifted);
        }

        private sealed class Scope : IDisposable
        {
            private List<string> roots;
            internal Scope(List<string> roots) { this.roots = roots; }
            public void Dispose()
            {
                if(roots == null) return;
                List<string> pending = roots;
                roots = null;
                lock(Gate)
                {
                    foreach(string storePath in pending)
                    {
                        try { Relift(storePath); }
                        catch(Exception) { /* 重新上锁失败（键被删等）时不能抛给调用方；下次锁定/校验会补回 */ }
                    }
                }
            }
        }

        private static void Lift(string storePath)
        {
            lifts.TryGetValue(storePath, out int count);
            if(count == 0) ApplyToSubtree(storePath, false);
            lifts[storePath] = count + 1;
        }

        private static void Relift(string storePath)
        {
            if(!lifts.TryGetValue(storePath, out int count)) return;
            if(count > 1) { lifts[storePath] = count - 1; return; }
            lifts.Remove(storePath);
            ApplyToSubtree(storePath, true);
        }

        private static bool IsSubPathOrSelf(string sub, string rootSub)
            => string.Equals(sub, rootSub, StringComparison.OrdinalIgnoreCase)
                || (sub.Length > rootSub.Length && sub.StartsWith(rootSub, StringComparison.OrdinalIgnoreCase) && sub[rootSub.Length] == '\\');

        // ------------------------------------------------------------------ ACL 子键树

        /// <summary>对一个菜单根及其下所有键统一加（deny=true）或去（deny=false）拒绝 ACE；加锁时先补建容器链。</summary>
        private static void ApplyToSubtree(string storePath, bool deny)
        {
            if(deny) EnsureContainer(storePath);
            var keys = new List<string>();
            CollectKeys(storePath, keys, 0);
            foreach(string keyPath in keys)
            {
                if(deny) AddDenyRule(keyPath);
                else RemoveDenyRule(keyPath);
            }
        }

        private static void EnsureContainer(string storePath)
        {
            using(RegistryKey existing = RegistryEx.GetRegistryKey(storePath)) { if(existing != null) return; }
            using(RegistryKey created = RegistryEx.GetRegistryKey(storePath, true, true)) { }
        }

        private static void CollectKeys(string storePath, List<string> results, int depth)
        {
            results.Add(storePath);
            if(depth >= 4) return; // 菜单结构最多三四层；限深防病态递归
            using(RegistryKey key = RegistryEx.GetRegistryKey(storePath))
            {
                if(key == null) return;
                foreach(string child in key.GetSubKeyNames())
                    CollectKeys(storePath + "\\" + child, results, depth + 1);
            }
        }

        internal static bool IsOwnDenyRule(RegistryAccessRule rule)
            => rule != null && rule.AccessControlType == AccessControlType.Deny
                && rule.IdentityReference is SecurityIdentifier sid && sid.Equals(WorldSid)
                && (rule.RegistryRights & DeniedRights) == DeniedRights;

        private static RegistryAccessRule CreateDenyRule()
            => new RegistryAccessRule(WorldSid, DeniedRights, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);

        private static RegistryKey OpenForKeyAcl(string storePath)
            => RegistryEx.GetRegistryKey(storePath, RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.ReadPermissions | RegistryRights.ChangePermissions);

        private static void AddDenyRule(string storePath)
        {
            using(RegistryKey key = OpenForKeyAcl(storePath))
            {
                if(key == null) throw new IOException(AppString.W("GuardLockUnsupported", storePath));
                RegistrySecurity security = key.GetAccessControl(AccessControlSections.Access);
                if(HasDenyRule(security)) return;
                security.AddAccessRule(CreateDenyRule());
                key.SetAccessControl(security);
            }
        }

        private static void RemoveDenyRule(string storePath)
        {
            using(RegistryKey key = OpenForKeyAcl(storePath))
            {
                if(key == null) return;
                RegistrySecurity security = key.GetAccessControl(AccessControlSections.Access);
                if(!HasDenyRule(security)) return;
                security.RemoveAccessRuleAll(CreateDenyRule());
                key.SetAccessControl(security);
            }
        }

        private static bool HasDenyRule(RegistrySecurity security)
        {
            foreach(AuthorizationRule rule in security.GetAccessRules(true, false, typeof(SecurityIdentifier)))
                if(rule is RegistryAccessRule access && IsOwnDenyRule(access)) return true;
            return false;
        }

        private static bool IsRegistryFailure(Exception ex)
            => ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException
                || ex is InvalidOperationException || ex is ArgumentException || ex is System.Security.Cryptography.CryptographicException;

        // ------------------------------------------------------------------ 存取

        private static bool PathEquals(string left, string right)
            => string.Equals((left ?? "").TrimEnd('\\'), (right ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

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
                loaded.RemoveAll(r => r == null || string.IsNullOrEmpty(r.Path) || string.IsNullOrEmpty(r.StorePath) || RootOf(r.Path) == null);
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
