using Rmemu.Platform;
using System.IO;

namespace Rmemu.Methods
{
    static class DesktopIni
    {
        private const string LocalizedFileNames = "LocalizedFileNames";

        public static string GetDesktopIniPath(string filePath)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
            return string.IsNullOrEmpty(directory) ? null : Path.Combine(directory, "desktop.ini");
        }

        public static void DeleteLocalizedFileNames(string filePath)
        {
            string iniPath = GetDesktopIniPath(filePath);
            //没有 desktop.ini 时不要凭空造一个空文件。
            if(iniPath == null || !File.Exists(iniPath)) return;
            IniWriter writer = new IniWriter(iniPath);
            string fileName = Path.GetFileName(filePath);
            writer.DeleteKey(LocalizedFileNames, fileName);
        }

        public static void SetLocalizedFileNames(string filePath, string name)
        {
            string iniPath = GetDesktopIniPath(filePath);
            if(iniPath == null) return;
            IniWriter writer = new IniWriter(iniPath);
            string fileName = Path.GetFileName(filePath);
            writer.SetValue(LocalizedFileNames, fileName, name);
            //资源管理器只认带 Hidden + System 属性的 desktop.ini，否则自定义名称不会生效。
            if(File.Exists(iniPath))
                File.SetAttributes(iniPath, File.GetAttributes(iniPath) | FileAttributes.Hidden | FileAttributes.System);
        }

        public static string GetLocalizedFileNames(string filePath, bool translate = false)
        {
            string iniPath = GetDesktopIniPath(filePath);
            if(iniPath == null || !File.Exists(iniPath)) return string.Empty;
            IniWriter writer = new IniWriter(iniPath);
            string fileName = Path.GetFileName(filePath);
            string name = writer.GetValue(LocalizedFileNames, fileName);
            if(translate) name = ResourceString.GetDirectString(name);
            return name;
        }
    }
}