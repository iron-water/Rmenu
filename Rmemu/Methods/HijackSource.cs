using Rmemu.Platform;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace Rmemu.Methods
{
    /// <summary>
    /// 识别劫持来源应用：解析菜单项的 command 可执行文件或 CLSID 处理器的 InprocServer32，
    /// 再读文件版本信息拿到产品名（例如“夸克网盘”），拿不到时退回文件名。
    /// 只读注册表与文件版本信息，不改任何东西。
    /// </summary>
    internal static class HijackSource
    {
        /// <summary>测试钩子：替换 Classes 存储为指定完整注册表路径前缀；默认读 HKCR 合并视图。</summary>
        internal static string ClassesRootOverride;

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, ResolvedSource> Cache = new Dictionary<string, ResolvedSource>(StringComparer.OrdinalIgnoreCase);

        private sealed class ResolvedSource
        {
            public string AppName;
            public string AppPath;
        }

        internal static void ResetCache()
        {
            lock(Gate) Cache.Clear();
        }

        /// <summary>从菜单项路径（HKEY_CLASSES_ROOT\...）推断来源应用；识别不到时返回 false。</summary>
        internal static bool TryResolve(string menuPath, out string appName, out string appPath)
        {
            appName = null;
            appPath = null;
            if(string.IsNullOrEmpty(menuPath)) return false;
            if(!RegistryScope.TryGetClassesSubPath(menuPath, out string subPath))
            {
                // 测试钩子：允许直接传 Classes 存储下的完整路径（仅当设置了存储覆盖时）。
                if(ClassesRootOverride == null || !menuPath.StartsWith(ClassesRootOverride + "\\", StringComparison.OrdinalIgnoreCase)) return false;
                subPath = menuPath.Substring(ClassesRootOverride.Length + 1);
            }
            lock(Gate)
            {
                if(!Cache.TryGetValue(subPath, out ResolvedSource source))
                {
                    source = Resolve(subPath);
                    Cache[subPath] = source;
                }
                appName = source.AppName;
                appPath = source.AppPath;
            }
            return !string.IsNullOrEmpty(appName) || !string.IsNullOrEmpty(appPath);
        }

        private static ResolvedSource Resolve(string subPath)
        {
            var result = new ResolvedSource();
            try
            {
                // 1) shell 动词：<项>\command 的默认值是可执行命令。
                string executable = ExtractExecutable(ReadDefault(subPath + @"\command"));
                // 2) shellex 处理器：项默认值是 {CLSID}，到 CLSID\<guid>\InprocServer32 找 DLL。
                if(string.IsNullOrEmpty(executable))
                {
                    string guid = NormalizeGuid(ReadDefault(subPath));
                    if(guid != null) executable = ExtractExecutable(ReadDefault(@"CLSID\" + guid + @"\InprocServer32"));
                }
                // 3) 少数项直接把可执行文件写在自己的默认值里。
                if(string.IsNullOrEmpty(executable)) executable = ExtractExecutable(ReadDefault(subPath));
                if(string.IsNullOrEmpty(executable) || !File.Exists(executable)) return result;
                result.AppPath = executable;
                result.AppName = DescribeFile(executable);
                return result;
            }
            catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException
                || ex is System.Security.SecurityException || ex is ArgumentException)
            {
                return result;
            }
        }

        private static RegistryKey Open(string relative)
        {
            if(ClassesRootOverride != null) return RegistryEx.GetRegistryKey(ClassesRootOverride + "\\" + relative);
            return Registry.ClassesRoot.OpenSubKey(relative);
        }

        private static string ReadDefault(string relative)
        {
            using(RegistryKey key = Open(relative)) return key?.GetValue("") as string;
        }

        private static string NormalizeGuid(string text)
        {
            if(string.IsNullOrWhiteSpace(text)) return null;
            string value = text.Trim();
            return Guid.TryParse(value, out Guid guid) ? guid.ToString("B") : null;
        }

        /// <summary>从命令行里取出可执行文件 / DLL 路径（支持带引号、带空格路径与 %环境变量%）。</summary>
        private static string ExtractExecutable(string command)
        {
            if(string.IsNullOrWhiteSpace(command)) return null;
            string text = Environment.ExpandEnvironmentVariables(command.Trim());
            if(text.Length == 0) return null;
            if(text[0] == '"')
            {
                int end = text.IndexOf('"', 1);
                return end > 1 ? text.Substring(1, end - 1).Trim() : null;
            }
            string[] parts = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length == 0) return null;
            // 未加引号：从长到短尝试真实存在的完整路径（兼容 C:\Program Files\... 这类带空格路径）。
            for(int i = parts.Length; i >= 1; i--)
            {
                string candidate = string.Join(" ", parts, 0, i).Trim();
                if(candidate.IndexOf('\\') >= 0 && File.Exists(candidate)) return candidate;
            }
            return null;
        }

        private static string DescribeFile(string path)
        {
            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
                foreach(string candidate in new[] { info.FileDescription, info.ProductName, info.CompanyName })
                    if(!string.IsNullOrWhiteSpace(candidate)) return candidate.Trim();
            }
            catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException
                || ex is ArgumentException || ex is System.Security.SecurityException) { }
            return Path.GetFileNameWithoutExtension(path);
        }
    }
}
