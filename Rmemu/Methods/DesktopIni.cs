using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Rmemu.Methods;

/// <summary>Edits only the localized names in a captured desktop.ini. The menu transaction owns all writes.</summary>
internal sealed class DesktopIni
{
    private const string Section = "[LocalizedFileNames]";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, (int Line, string Value)> entries = new(Names);
    private readonly List<string> lines = [];
    private int insertAt = -1;
    private readonly string newline;
    private readonly byte[] original;
    private bool changed;

    internal DesktopIni(byte[] bytes)
    {
        original = bytes;
        string text = Decode(bytes);
        if(text.Contains('\0')) throw new InvalidDataException("desktop.ini 包含无效的空字符。");
        newline = text.Contains("\r\n", StringComparison.Ordinal) || !text.Contains('\n') ? "\r\n" : "\n";
        bool localized = false;
        for(int start = 0; start < text.Length;)
        {
            int end = text.IndexOfAny(['\r', '\n'], start);
            if(end < 0) end = text.Length;
            string line = text[start..end].Trim();
            if(end < text.Length && text[end++] == '\r' && end < text.Length && text[end] == '\n') ++end;
            lines.Add(text[start..end]);
            start = end;
            if(line.StartsWith('['))
            {
                localized = Names.Equals(line, Section);
                if(localized && insertAt != -1) throw new InvalidDataException("desktop.ini 包含重复的本地化名称节。");
            }
            if(!localized) continue;
            insertAt = lines.Count;
            if(line.StartsWith(';') || line.StartsWith('#')) continue;
            int equals = line.IndexOf('=');
            if(equals <= 0) continue;
            string key = line[..equals].TrimEnd();
            if(!entries.TryAdd(key, (lines.Count - 1, line[(equals + 1)..].Trim())))
                throw new InvalidDataException($"desktop.ini 包含重复的名称项 {key}。");
        }
    }

    private static string Decode(byte[] bytes)
    {
        if(bytes == null || bytes.Length == 0) return string.Empty;
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        try { return reader.ReadToEnd(); }
        catch(DecoderFallbackException)
        {
            var ansi = CodePagesEncodingProvider.Instance.GetEncoding(0, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            return ansi.GetString(bytes);
        }
    }

    internal string Get(string fileName) => entries.TryGetValue(fileName, out var entry) ? entry.Value : null;

    // Remove old keys before adding any new keys so swaps never overwrite the other name.
    internal void Set(string fileName, string value)
    {
        if(Get(fileName) == value) return;
        if(string.IsNullOrWhiteSpace(fileName) || fileName != fileName.Trim() || fileName[0] is ';' or '#' or '['
            || fileName.IndexOfAny(['=', '\r', '\n', '\0']) >= 0 || value?.IndexOfAny(['\r', '\n', '\0']) >= 0)
            throw new InvalidDataException("此名称不能安全地存储在 desktop.ini 中。");
        changed = true;
        if(entries.Remove(fileName, out var previous))
        {
            lines[previous.Line] = string.Empty;
            if(value == null) return;
            lines[previous.Line] = fileName + "=" + value + newline;
            entries.Add(fileName, (previous.Line, value));
            return;
        }
        if(insertAt == -1)
        {
            lines.Add(Section + newline);
            insertAt = lines.Count;
        }
        lines.Insert(insertAt, fileName + "=" + value + newline);
        entries.Add(fileName, (insertAt++, value));
    }

    internal byte[] Image()
    {
        if(!changed && original != null) return original;
        var text = new StringBuilder("\uFEFF");
        foreach(string line in lines)
        {
            if(line.Length == 0) continue;
            if(text.Length > 1 && text[^1] is not ('\r' or '\n')) text.Append(newline);
            text.Append(line);
        }
        // The Windows profile APIs recognize Unicode via the UTF-16LE BOM, including in a new empty group.
        return new UnicodeEncoding(false, false, true).GetBytes(text.ToString());
    }

    internal static string GetDesktopIniPath(string filePath) => Path.Combine(Path.GetDirectoryName(filePath), "desktop.ini");

    internal static string GetLocalizedFileNames(string filePath, bool translate = false)
    {
        string iniPath = GetDesktopIniPath(filePath);
        var info = new FileInfo(iniPath);
        if(!info.Exists || info.Length > 1024 * 1024 || (info.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0)
            return string.Empty;
        var ini = new DesktopIni(File.ReadAllBytes(iniPath));
        string value = ini.Get(Path.GetFileName(filePath));
        return translate ? Display(value) : value ?? string.Empty;
    }

    internal static string Display(string value)
    {
        if(string.IsNullOrWhiteSpace(value)) return string.Empty;
        if(!value.StartsWith('@')) return value;
        // A menu can contain arbitrary indirect strings. Only look up local Windows resources.
        int comma = value.LastIndexOf(',');
        if(comma <= 1 || !int.TryParse(value.AsSpan(comma + 1), out int index)) return string.Empty;
        string module = Environment.ExpandEnvironmentVariables(value[1..comma]).Trim('"');
        if(!Path.IsPathRooted(module)) module = Path.Combine(Environment.SystemDirectory, module);
        if(!Names.Equals(Path.GetDirectoryName(module), Environment.SystemDirectory) || !Names.Equals(Path.GetExtension(module), ".dll"))
            return string.Empty;
        return ResourceString.GetDirectString($"@{module},{index}");
    }
}
