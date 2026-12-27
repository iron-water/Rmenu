using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.IO;
using System.Security;

namespace Rmemu.Workspace;

/// <summary>Shares the compatibility window's Theme.ini without initializing its renderer.</summary>
internal static class ThemePreference
{
    private static string FilePath => Path.Combine(AppConfig.ConfigDir, "Theme.ini");
    private const string Section = "Appearance";
    private const string Key = "Mode";

    internal static string Read() => ReadFrom(FilePath);
    internal static bool Write(string mode) => WriteTo(FilePath, mode);

    // Keep the file path explicit for isolated callers. A missing or unreadable file must not
    // prevent the window from opening or result in a replacement file being created at startup.
    internal static string ReadFrom(string path)
    {
        try
        {
            string value = new IniReader(path).GetValue(Section, Key);
            if(string.Equals(value, "Light", StringComparison.OrdinalIgnoreCase)) return "Light";
            if(string.Equals(value, "Dark", StringComparison.OrdinalIgnoreCase)) return "Dark";
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException) { }
        return "System";
    }

    internal static bool WriteTo(string path, string mode)
    {
        if(mode is not ("System" or "Light" or "Dark")) throw new ArgumentOutOfRangeException(nameof(mode));
        var writer = new IniWriter(path);
        if(writer.GetValue(Section, Key) != mode) writer.SetValue(Section, Key, mode);
        // Read the persisted value directly. A failed read must never verify a write of System.
        return new IniReader(path).GetValue(Section, Key) == mode;
    }
}
