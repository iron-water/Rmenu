using System;
using System.IO;
using System.Text;

namespace Rmemu.Platform
{
    /// <summary>
    /// 配置/字典类小文件的原子写入：先写同目录临时文件，再整体替换目标。
    /// 直接截断写目标文件时，异常或断电会留下半截 INI / XML。
    /// </summary>
    internal static class AtomicText
    {
        internal static void WriteAllLines(string filePath, string[] lines, Encoding encoding)
        {
            string temporaryPath = Stage(filePath, path => File.WriteAllLines(path, lines, encoding));
            try { Replace(temporaryPath, filePath); }
            finally { if(File.Exists(temporaryPath)) File.Delete(temporaryPath); }
        }

        internal static void WriteAllText(string filePath, string contents, Encoding encoding)
        {
            string temporaryPath = Stage(filePath, path => File.WriteAllText(path, contents, encoding));
            try { Replace(temporaryPath, filePath); }
            finally { if(File.Exists(temporaryPath)) File.Delete(temporaryPath); }
        }

        private static string Stage(string filePath, Action<string> write)
        {
            string directory = Path.GetDirectoryName(filePath);
            if(!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { write(temporaryPath); }
            catch
            {
                if(File.Exists(temporaryPath)) File.Delete(temporaryPath);
                throw;
            }
            return temporaryPath;
        }

        private static void Replace(string temporaryPath, string filePath)
        {
            //目标可能带隐藏/只读/系统属性（例如 desktop.ini），替换前必须临时摘掉，替换后再还原。
            FileAttributes attributes = FileAttributes.Normal;
            bool existed = File.Exists(filePath);
            if(!existed)
            {
                File.Move(temporaryPath, filePath, true);
                return;
            }
            attributes = File.GetAttributes(filePath);
            const FileAttributes blocked = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
            if((attributes & blocked) != 0) File.SetAttributes(filePath, attributes & ~blocked);
            try { File.Move(temporaryPath, filePath, true); }
            finally { File.SetAttributes(filePath, attributes); }
        }
    }
}
