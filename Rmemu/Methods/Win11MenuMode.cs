using Rmemu.Platform;
using Microsoft.Win32;
using System;

namespace Rmemu.Methods
{
    /// <summary>
    /// Windows 11「经典（完整）右键菜单」开关。
    /// 机制：HKCU\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32
    /// 的默认值为空字符串时，资源管理器改用完整菜单（即旧的经典菜单）；
    /// 删掉整个 CLSID 键即回到 Windows 11 新菜单。切换后需要重启资源管理器。
    /// </summary>
    internal static class Win11MenuMode
    {
        internal const string ClsidKey = @"HKEY_CURRENT_USER\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
        internal const string InprocKey = ClsidKey + @"\InprocServer32";

        /// <summary>Windows 11 = build 22000 起。</summary>
        internal static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

        /// <summary>是否已启用经典菜单（本工具写入的形态：InprocServer32 默认值为空）。</summary>
        internal static bool ClassicMenuEnabled
        {
            get
            {
                using(RegistryKey key = RegistryEx.GetRegistryKey(InprocKey))
                    return key != null && string.IsNullOrEmpty(key.GetValue("", null)?.ToString());
            }
        }

        /// <summary>切换经典菜单：走 ChangeHistory，可撤销。切换后需重启资源管理器。</summary>
        internal static bool SetClassicMenu(bool enabled, out string error)
        {
            if(enabled)
                return ChangeHistory.TrySetRegistryValue(AppString.W("ClassicMenuEnable"), InprocKey, null,
                    string.Empty, RegistryValueKind.String, out error);
            //只在确实是本工具认识的经典菜单形态时才删除，避免误删别的 COM 注册。
            if(!ClassicMenuEnabled) { error = null; return true; }
            return ChangeHistory.TryDeleteRegistration(AppString.W("ClassicMenuDisable"), ClsidKey, out error);
        }
    }
}
