using Rmemu.Platform;
using Microsoft.Win32;
using System;

namespace Rmemu.Methods
{
    /// <summary>
    /// HKCR 是合并视图：读取时 HKLM 与 HKCU 的 Classes 一起出现，但「新建子键」只会落到 HKLM。
    /// 每用户安装的软件（网盘、输入法、编辑器……）把菜单项写在 HKCU\Software\Classes，
    /// 标准权限下若把它的「停用副本」也建在 HKCR，会被 HKLM 拒绝。
    /// 因此在为每用户项创建兄弟键 / 改名目标时，把目标写回 HKCU\Software\Classes。
    /// </summary>
    internal static class RegistryScope
    {
        private const string ClassesRoot = "HKEY_CLASSES_ROOT";
        private const string UserClasses = @"HKEY_CURRENT_USER\Software\Classes";
        private const string MachineClasses = @"HKEY_LOCAL_MACHINE\Software\Classes";

        /// <summary>把 HKEY_CLASSES_ROOT\X 拆成 X；不是 HKCR 路径时返回 false。</summary>
        internal static bool TryGetClassesSubPath(string path, out string subPath)
        {
            subPath = null;
            if(string.IsNullOrEmpty(path)) return false;
            string prefix = ClassesRoot + "\\";
            if(!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            subPath = path.Substring(prefix.Length);
            return subPath.Length > 0;
        }

        /// <summary>
        /// 为「新增菜单项」选择目标根：能写 HKLM 就用系统范围（HKCR），否则退到当前用户
        /// （HKCU\Software\Classes）——标准权限下也能添加右键项。perUser 表示是否降级。
        /// </summary>
        internal static string WritableClassesTarget(string hkcrPath, out bool perUser)
        {
            perUser = false;
            if(!TryGetClassesSubPath(hkcrPath, out string subPath)) return hkcrPath;
            if(CanWriteMachineClasses(subPath)) return hkcrPath;
            perUser = true;
            return $@"{UserClasses}\{subPath}";
        }

        private static bool CanWriteMachineClasses(string subPath)
        {
            int index = subPath.LastIndexOf('\\');
            string parent = index < 0 ? "" : subPath.Substring(0, index);
            string machineParent = string.IsNullOrEmpty(parent) ? MachineClasses : $@"{MachineClasses}\{parent}";
            try
            {
                using(RegistryKey key = RegistryEx.GetRegistryKey(machineParent, true)) return key != null;
            }
            catch(Exception ex) when(ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                return false;
            }
        }

        /// <summary>
        /// 返回该项实际所在的存储路径：只存在于 HKCU\Software\Classes 时返回它的 HKCU 路径，
        /// 否则返回原路径。读写/删除/撤销都应用这个路径，才能在标准权限下站得住。
        /// </summary>
        internal static string ResolveStoragePath(string hkcrPath)
        {
            if(!TryGetClassesSubPath(hkcrPath, out string subPath)) return hkcrPath;
            using(RegistryKey machine = RegistryEx.GetRegistryKey($@"{MachineClasses}\{subPath}"))
                if(machine != null) return hkcrPath;
            using(RegistryKey user = RegistryEx.GetRegistryKey($@"{UserClasses}\{subPath}"))
                return user == null ? hkcrPath : $@"{UserClasses}\{subPath}";
        }

        /// <summary>该项是否只存在于当前用户存储（每个用户单独安装的软件通常如此）。</summary>
        internal static bool IsPerUser(string hkcrPath)
        {
            if(!TryGetClassesSubPath(hkcrPath, out string subPath)) return false;
            using(RegistryKey user = RegistryEx.GetRegistryKey($@"{UserClasses}\{subPath}"))
                if(user == null) return false;
            using(RegistryKey machine = RegistryEx.GetRegistryKey($@"{MachineClasses}\{subPath}"))
                return machine == null;
        }

        /// <summary>
        /// 为 source 创建兄弟键（如停用副本、改名后的新键）时使用：
        /// source 是每用户项时，把目标也放回 HKCU\Software\Classes。
        /// </summary>
        internal static string SiblingTarget(string sourcePath, string targetPath)
        {
            if(!IsPerUser(sourcePath)) return targetPath;
            if(!TryGetClassesSubPath(targetPath, out string subPath)) return targetPath;
            return $@"{UserClasses}\{subPath}";
        }
    }
}
