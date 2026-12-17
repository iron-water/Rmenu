using Microsoft.Win32;
using Rmemu.Methods;
using System;
using System.IO;
using System.Security.AccessControl;

namespace Rmemu.Platform
{
    public static class RegistryEx
    {
        public const string CLASSES_ROOT = "HKEY_CLASSES_ROOT";
        public const string CURRENT_USER = "HKEY_CURRENT_USER";
        public const string LOCAL_MACHINE = "HKEY_LOCAL_MACHINE";
        public const string CURRENT_CONFIG = "HKEY_CURRENT_CONFIG";
        public const string USERS = "HKEY_USERS";

        public const string HKCR = "HKCR";
        public const string HKCU = "HKCU";
        public const string HKLM = "HKLM";
        public const string HKCC = "HKCC";
        public const string HKU = "HKU";

        public static void CopyTo(this RegistryKey srcKey, RegistryKey dstKey)
        {
            if(srcKey == null) throw new IOException(AppString.W("SourceKeyDeleted"));
            if(dstKey == null) throw new IOException(AppString.W("TargetKeyUnavailable"));
            CheckIndependentPaths(srcKey.Name, dstKey.Name);
            foreach(string name in srcKey.GetValueNames())
            {
                dstKey.SetValue(name, srcKey.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), srcKey.GetValueKind(name));
            }
            foreach(string name in srcKey.GetSubKeyNames())
            {
                using(RegistryKey srcSubKey = srcKey.OpenSubKey(name))
                using(RegistryKey dstSubKey = dstKey.CreateSubKey(name, true))
                    srcSubKey.CopyTo(dstSubKey);
            }
        }

        public static void CopyTo(string srcPath, string dstPath)
        {
            CheckIndependentPaths(srcPath, dstPath);
            using(RegistryKey srcKey = GetRegistryKey(srcPath))
            {
                if(srcKey == null) throw new IOException(AppString.W("SourceKeyDeletedAt", srcPath));
                // 整个目标子树的写入在同一个放行作用域里，避免锁着的目标菜单根拒绝创建子键。
                using(GuardLocks.WriteScope(new[] { dstPath }))
                using(RegistryKey dstKey = GetRegistryKey(dstPath, true, true)) CopyTo(srcKey, dstKey);
            }
            ContextGuard.NoteOwnChange(dstPath);
        }

        public static void MoveTo(this RegistryKey srcKey, RegistryKey dstKey)
        {
            if(srcKey == null || dstKey == null) throw new IOException(AppString.W("MovedKeyUnavailable"));
            if(srcKey.Name.Equals(dstKey.Name, StringComparison.OrdinalIgnoreCase)) return;
            CheckIndependentPaths(srcKey.Name, dstKey.Name);
            if(!Rmemu.Methods.ChangeHistory.TryMoveRegistration(srcKey.Name, dstKey.Name, true, out string error))
                throw new IOException(error);
        }

        public static void MoveTo(string srcPath, string dstPath)
        {
            CheckIndependentPaths(srcPath, dstPath);
            if(!Rmemu.Methods.ChangeHistory.TryMoveRegistration(srcPath, dstPath, false, out string error))
                throw new IOException(error);
        }

        private static void CheckIndependentPaths(string source, string destination)
        {
            GetRootAndSubRegPath(source, out RegistryKey sourceRoot, out string sourcePath);
            GetRootAndSubRegPath(destination, out RegistryKey destinationRoot, out string destinationPath);
            string first = sourceRoot.Name + "\\" + sourcePath.TrimEnd('\\');
            string second = destinationRoot.Name + "\\" + destinationPath.TrimEnd('\\');
            if(first.Equals(second, StringComparison.OrdinalIgnoreCase) || first.StartsWith(second + "\\", StringComparison.OrdinalIgnoreCase)
                || second.StartsWith(first + "\\", StringComparison.OrdinalIgnoreCase))
                throw new IOException(AppString.W("KeysMustDiffer"));
        }

        public static RegistryKey CreateSubKey(this RegistryKey key, string subKeyName, bool writable)
        {
            using(key.CreateSubKey(subKeyName))
                return key.OpenSubKey(subKeyName, writable);
        }

        /// <summary>获取指定路径注册表项的上一级路径</summary>
        public static string GetParentPath(string regPath) => regPath.Substring(0, regPath.LastIndexOf('\\'));

        /// <summary>获取指定路径注册表项的项名</summary>
        public static string GetKeyName(string regPath) => regPath.Substring(regPath.LastIndexOf('\\') + 1);

        /// <summary>获取指定路径注册表项的根项项名</summary>
        public static string GetRootName(string regPath) => regPath.Substring(0, regPath.IndexOf('\\'));

        /// <summary>获取不包含根项部分的注册表路径</summary>
        public static string GetPathWithoutRoot(string regPath) => regPath.Substring(regPath.IndexOf('\\') + 1);

        /// <summary>写入字符串值（替代 Registry.SetValue：写之前自动临时放行被防劫持锁住的菜单根）。</summary>
        public static void SetValue(string regPath, string valueName, string value)
            => SetValue(regPath, valueName, value, RegistryValueKind.String);

        /// <summary>写入 DWORD 值。</summary>
        public static void SetValue(string regPath, string valueName, int value)
            => SetValue(regPath, valueName, value, RegistryValueKind.DWord);

        /// <summary>写入指定类型的值；键不存在时创建（同 Registry.SetValue 语义，但会放行防劫持锁）。</summary>
        public static void SetValue(string regPath, string valueName, object value, RegistryValueKind kind)
        {
            using(RegistryKey key = GetRegistryKey(regPath, true, true))
            {
                if(key == null) return;
                key.SetValue(valueName, value, kind);
            }
            ContextGuard.NoteOwnChange(regPath); // Rmemu 自己的改动同步进守护基线，不当成劫持
        }

        /// <summary>按值类型推断写入类型（与 Registry.SetValue(name, valueName, object) 同语义）。</summary>
        public static void SetValue(string regPath, string valueName, object value)
        {
            RegistryValueKind kind = value is int ? RegistryValueKind.DWord
                : value is byte[] ? RegistryValueKind.Binary
                : value is string[] ? RegistryValueKind.MultiString
                : RegistryValueKind.String;
            SetValue(regPath, valueName, value, kind);
        }

        /// <summary>删除指定路径的注册表项的指定名称的键值</summary>
        /// <param name="regPath">注册表项路径</param>
        /// <param name="valueName">要删除的键值名称</param>
        /// <param name="throwOnMissingValue">找不到键值时是否抛出异常</param>
        public static void DeleteValue(string regPath, string valueName, bool throwOnMissingValue = false)
        {
            bool removed = false;
            using(RegistryKey key = GetRegistryKey(regPath, true))
            {
                if(key == null) return;
                key.DeleteValue(valueName, throwOnMissingValue);
                removed = true;
            }
            if(removed) ContextGuard.NoteOwnChange(regPath);
        }

        /// <summary>递归删除指定注册表项及所有子项</summary>
        /// <param name="regPath">注册表路径</param>
        /// <param name="throwOnMissingKey">找不到注册表项或者没有操作权限时是否抛出异常</param>
        public static void DeleteKeyTree(string regPath, bool throwOnMissingKey = false)
        {
            string dirPath = GetParentPath(regPath);
            string keyName = GetKeyName(regPath);
            try
            {
                using(GuardLocks.WriteScope(new[] { regPath }))
                using(RegistryKey parent = GetRegistryKey(dirPath, true))
                {
                    if(parent == null && throwOnMissingKey) throw new IOException(AppString.W("ParentKeyDeleted", dirPath));
                    if(parent == null) return;
                    parent.DeleteSubKeyTree(keyName, throwOnMissingKey);
                    ContextGuard.NoteOwnChange(regPath); // Rmemu 自己的删除同步进守护基线，不当成劫持
                }
            }
            catch(Exception)
            {
                if(throwOnMissingKey) throw;
            }
        }

        /// <summary>获取指定注册表路径的根项RegistryKey和不包含根项部分的注册表路径</summary>
        /// <param name="regPath">注册表路径</param>
        /// <param name="root">成功解析返回一个RegistryKey，否则抛出异常</param>
        /// <param name="subRegPath">不包含根项的注册表路径</param>
        public static void GetRootAndSubRegPath(string regPath, out RegistryKey root, out string subRegPath)
        {
            string rootPath;
            int index = regPath.IndexOf('\\');
            if(index > 0)
            {
                rootPath = regPath.Substring(0, index).ToUpperInvariant();
                subRegPath = regPath.Substring(index + 1);
            }
            else
            {
                rootPath = regPath.ToUpperInvariant();
                subRegPath = string.Empty;
            }
            switch(rootPath)
            {
                case HKCR:
                case CLASSES_ROOT:
                    root = Registry.ClassesRoot;
                    break;
                case HKCU:
                case CURRENT_USER:
                    root = Registry.CurrentUser;
                    break;
                case HKLM:
                case LOCAL_MACHINE:
                    root = Registry.LocalMachine;
                    break;
                case HKU:
                case USERS:
                    root = Registry.Users;
                    break;
                case HKCC:
                case CURRENT_CONFIG:
                    root = Registry.CurrentConfig;
                    break;
                default:
                    throw new ArgumentNullException(regPath);
            }
        }

        /// <summary>获取指定注册表项路径的RegistryKey</summary>
        /// <param name="regPath">注册表项路径</param>
        /// <param name="writable">写入访问权限</param>
        /// <param name="create">是否创建新项</param>
        public static RegistryKey GetRegistryKey(string regPath, bool writable = false, bool create = false)
        {
            GetRootAndSubRegPath(regPath, out RegistryKey root, out string keyPath);
            using(root)
            {
                if(!writable && !create) return root.OpenSubKey(keyPath, false);
                // 写/建子键时，如该路径落在防劫持锁（GuardLocks）里，先临时放行再打开：
                // 句柄的访问权限在打开时确定，之后重新上锁不影响这个句柄继续写入。
                using(GuardLocks.WriteScope(new[] { regPath }))
                    return create ? root.CreateSubKey(keyPath, writable) : root.OpenSubKey(keyPath, writable);
            }
        }

        public static RegistryKey GetRegistryKey(string regPath, RegistryKeyPermissionCheck check, RegistryRights rights)
        {
            GetRootAndSubRegPath(regPath, out RegistryKey root, out string keyPath);
            using(root) return root.OpenSubKey(keyPath, check, rights);
        }
    }
}