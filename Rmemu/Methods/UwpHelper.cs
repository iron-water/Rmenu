using Rmemu.Platform;
using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;

namespace Rmemu.Methods
{
    static class UwpHelper
    {
        private const string PackageRegPath = @"HKEY_CLASSES_ROOT\PackagedCom\Package";
        private const string PackagesRegPath = @"HKEY_CLASSES_ROOT\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\PackageRepository\Packages";

        public static string GetPackageName(string uwpName) => Resolve(uwpName, null)?.PackageName;
        public static string GetRegPath(string uwpName, Guid guid) => Resolve(uwpName, guid)?.RegPath;
        public static string GetFilePath(string uwpName, Guid guid) => Resolve(uwpName, guid)?.FilePath;

        // PackagedCom 在更新后可能保留多个版本。用完整身份名匹配，避免混入 Preview 等同前缀包。
        // 类、资源包名和文件位置必须来自同一个可用版本。
        internal static (string PackageName, string RegPath, string FilePath)? Resolve(
            string uwpName, Guid? guid, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(uwpName)) return null;
            string prefix = uwpName.TrimEnd('_') + "_";
            using RegistryKey packages = RegistryEx.GetRegistryKey(PackageRegPath);
            if(packages == null) return null;
            var candidates = packages.GetSubKeyNames()
                .Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(uwpName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(PackageVersion).ThenBy(name => name, StringComparer.OrdinalIgnoreCase);
            Exception failure = null;
            foreach(string name in candidates)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using RegistryKey package = RegistryEx.GetRegistryKey($@"{PackagesRegPath}\{name}");
                    string directory = package?.GetValue("Path") as string;
                    if(!Directory.Exists(directory)) continue;
                    string path = $@"{PackageRegPath}\{name}";
                    if(guid == null) return (name, path, directory);
                    using RegistryKey registration = packages.OpenSubKey($@"{name}\Class\{guid:B}");
                    if(registration == null) continue;
                    string dll = registration.GetValue("DllPath") as string;
                    if(!string.IsNullOrWhiteSpace(dll))
                    {
                        string file = Path.Combine(directory, dll);
                        if(File.Exists(file)) return (name, registration.Name, file);
                        continue;
                    }
                    // 非 DLL 的应用注册保留原有 AppsFolder / 安装目录回退。
                    string[] apps = package.GetSubKeyNames();
                    return (name, registration.Name, apps.Length == 1 ? @"shell:AppsFolder\" + apps[0] : directory);
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
                {
                    failure ??= ex;
                }
            }
            if(failure != null) throw new IOException(failure.Message, failure);
            return null;
        }

        private static Version PackageVersion(string fullName)
        {
            string[] parts = fullName.Split('_');
            return parts.Length > 1 && Version.TryParse(parts[1], out Version version) ? version : null;
        }
    }
}