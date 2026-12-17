using Rmemu.Platform;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Rmemu.Methods
{
    static class ObjectPath
    {
        /// <summary>路径类型</summary>
        public enum PathType { File, Directory, Registry }
        private const string RegAppPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
        private const string ShellExecuteCommand = "mshta vbscript:createobject(\"shell.application\").shellexecute(\"";

        private static readonly char[] IllegalChars = { '/', '*', '?', '\"', '<', '>', '|' };
        private static readonly List<string> IgnoreCommandParts = new List<string> { "", "%1", "%v" };

        /// <summary>根据文件名获取完整的文件路径</summary>
        /// <remarks>fileName为Win+R、注册表等可直接使用的文件名</remarks>
        /// <param name="fileName">文件名</param>
        /// <returns>成功提取返回true, fullPath为现有文件路径; 否则返回false, fullPath为null</returns>
        public static bool GetFullFilePath(string fileName, out string fullPath)
        {
            fullPath = null;
            if(fileName.IsNullOrWhiteSpace()) return false;

            foreach(string name in new[] { fileName, $"{fileName}.exe" })
            {
                //右键菜单仅支持%SystemRoot%\System32和%SystemRoot%两个环境变量，不考虑其他系统环境变量和用户环境变量，和Win+R命令有区别
                foreach(string dir in new[] { "", @"%SystemRoot%\System32\", @"%SystemRoot%\" })
                {
                    //含路径成分的名字不能拼到系统目录里，但仍要继续尝试 {name}.exe 与 App Paths。
                    if(dir != "" && (name.Contains('\\') || name.Contains(':'))) break;
                    //空目录位是“当前目录”语义：只接受完整路径，不要返回一个相对路径当作文件路径。
                    if(dir == "" && !Path.IsPathRooted(name)) continue;
                    fullPath = Environment.ExpandEnvironmentVariables($@"{dir}{name}");
                    if(File.Exists(fullPath)) return true;
                }

                fullPath = Registry.GetValue($@"{RegAppPath}\{name}", "", null)?.ToString();
                if(File.Exists(fullPath)) return true;
            }
            fullPath = null;
            return false;
        }


        public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> FilePathDic
            = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>从包含现有文件路径的命令语句中提取文件路径</summary>
        /// <param name="command">命令语句</param>
        /// <returns>成功提取返回现有文件路径，否则返回值为null</returns>
        public static string ExtractFilePath(string command)
        {
            if(command.IsNullOrWhiteSpace()) return null;
            if(FilePathDic.TryGetValue(command, out string cachedPath)) return cachedPath;
            else
            {
                string filePath = null;
                string partCmd = Environment.ExpandEnvironmentVariables(command).Replace(@"\\", @"\");
                if(partCmd.StartsWith(ShellExecuteCommand, StringComparison.OrdinalIgnoreCase))
                {
                    partCmd = partCmd.Substring(ShellExecuteCommand.Length);
                    string[] arr = partCmd.Split(new[] { "\",\"" }, StringSplitOptions.None);
                    if(arr.Length > 0)
                    {
                        string fileName = arr[0];
                        if(GetFullFilePath(fileName, out filePath))
                        {
                            FilePathDic.TryAdd(command, filePath);
                            return filePath;
                        }
                        if(arr.Length > 1)
                        {
                            string arguments = arr[1];
                            filePath = ExtractFilePath(arguments);
                            if(filePath != null) return filePath;
                        }
                    }
                }

                string[] strs = Array.FindAll(partCmd.Split(IllegalChars), str
                    => IgnoreCommandParts.Any(part => !part.Equals(str.Trim()))).Reverse().ToArray();

                foreach(string str1 in strs)
                {
                    string str2 = str1;
                    int index = -1;
                    do
                    {
                        List<string> paths = new List<string>();
                        string path1 = str2.Substring(index + 1);
                        paths.Add(path1);
                        if(index > 0)
                        {
                            string path2 = str2.Substring(0, index);
                            paths.Add(path2);
                        }
                        int count = paths.Count;
                        for(int i = 0; i < count; i++)
                        {
                            foreach(char c in new[] { ',', '-' })
                            {
                                if(paths[i].Contains(c)) paths.AddRange(paths[i].Split(c));
                            }
                        }
                        foreach(string path in paths)
                        {
                            if(GetFullFilePath(path, out filePath))
                            {
                                FilePathDic.TryAdd(command, filePath);
                                return filePath;
                            }
                        }
                        str2 = path1;
                        index = str2.IndexOf(' ');
                    }
                    while(index != -1);
                }
                //不缓存失败结果：用户装了对应程序后应该能立即识别，而不是重启才生效。
                return null;
            }
        }

        /// <summary>移除文件或文件夹名称中的非法字符</summary>
        /// <param name="fileName">文件或文件夹名称</param>
        /// <returns>返回移除非法字符后的文件或文件夹名称</returns>
        public static string RemoveIllegalChars(string fileName)
        {
            if(fileName == null) return string.Empty;
            Array.ForEach(IllegalChars, c => fileName = fileName.Replace(c.ToString(), ""));
            return new string(fileName.Where(c => !char.IsControl(c) && c != '\\' && c != ':').ToArray());
        }

        /// <summary>判断文件或文件夹或注册表项是否存在</summary>
        /// <param name="path">文件或文件夹或注册表项路径</param>
        /// <param name="type">路径类型</param>
        /// <returns>目标路径存在返回true，否则返回false</returns>
        public static bool ObjectPathExist(string path, PathType type)
        {
            switch(type)
            {
                case PathType.File:
                    return File.Exists(path);
                case PathType.Directory:
                    return Directory.Exists(path);
                case PathType.Registry:
                    return RegistryEx.GetRegistryKey(path) != null;
                default:
                    return false;
            }
        }

        /// <summary>获取带序号的新路径</summary>
        /// <param name="oldPath">目标路径</param>
        /// <param name="type">路径类型</param>
        /// <returns>如果目标路径不存在则返回目标路径，否则返回带序号的新路径</returns>
        public static string GetNewPathWithIndex(string oldPath, PathType type, int startIndex = -1)
        {
            string newPath;
            string dirPath = type == PathType.Registry ? RegistryEx.GetParentPath(oldPath) : Path.GetDirectoryName(oldPath);
            string name = type == PathType.Registry ? RegistryEx.GetKeyName(oldPath) : Path.GetFileNameWithoutExtension(oldPath);
            string extension = type == PathType.Registry ? "" : Path.GetExtension(oldPath);

            do
            {
                newPath = $@"{dirPath}\{name}";
                if(startIndex > -1) newPath += startIndex;
                newPath += extension;
                startIndex++;
            } while(ObjectPathExist(newPath, type));
            return newPath;
        }
    }
}