using System;
using System.IO;

namespace Rmemu.Methods
{
    /// <summary>
    /// 字典（内置、用户自建或在线更新）内容落到注册表与磁盘前的唯一校验入口。
    /// 字典是外部数据，任何键名/文件名都不能直接拼进注册表路径或目录。
    /// </summary>
    internal static class DictionarySafety
    {
        /// <summary>注册表键名不得含路径分隔符、上级引用或控制字符。</summary>
        internal static bool IsSafeKeyName(string name)
            => !string.IsNullOrWhiteSpace(name) && name.IndexOf('\\') < 0 && name.IndexOf('/') < 0
                && !name.Contains("..") && name.IndexOf('\0') < 0;

        /// <summary>字典声明的文件只能落在指定目录内的单个文件名；返回 false 时调用方必须丢弃该项。</summary>
        internal static bool TryResolveContainedFile(string directory, string fileName, out string path)
        {
            path = null;
            if(string.IsNullOrWhiteSpace(fileName)) return false;
            if(fileName != Path.GetFileName(fileName)) return false;
            if(fileName == "." || fileName == "..") return false;
            if(fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            string root = Path.GetFullPath(directory).TrimEnd('\\') + "\\";
            string candidate = Path.GetFullPath(Path.Combine(root, fileName));
            if(!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
            path = candidate;
            return true;
        }
    }
}
