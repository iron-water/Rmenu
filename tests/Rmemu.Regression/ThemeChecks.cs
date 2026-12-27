using Rmemu.Platform;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Text;

namespace Rmemu.Regression;

internal static class ThemeChecks
{
    internal static void Run()
    {
        using var fixture = new ThemeFixture();
        string path = fixture.FilePath;
        Check(ThemePreference.ReadFrom(path) == "System" && !File.Exists(path),
            "Reading a missing theme must not create Theme.ini.");

        File.WriteAllText(path, "[Appearance]\r\nMode=Unknown\r\nNote=保留\r\n[Another]\r\nMode=Light\r\n", Encoding.Unicode);
        byte[] initial = File.ReadAllBytes(path);
        Check(ThemePreference.ReadFrom(path) == "System" && initial.AsSpan().SequenceEqual(File.ReadAllBytes(path)),
            "An unknown theme must fall back to System without rewriting the file.");

        var compatibility = new IniWriter(path);
        compatibility.SetValue("Appearance", "Mode", "dArK");
        Check(ThemePreference.ReadFrom(path) == "Dark", "The compatibility window's mode must be read case-insensitively.");
        foreach(string mode in new[] { "Light", "Dark", "System" })
        {
            Check(ThemePreference.WriteTo(path, mode), "The persisted theme must verify.");
            var reader = new IniReader(path);
            Check(reader.GetValue("Appearance", "Mode") == mode && ThemePreference.ReadFrom(path) == mode,
                "Both windows must read the same theme.");
            Check(reader.GetValue("Appearance", "Note") == "保留" && reader.GetValue("Another", "Mode") == "Light",
                "A theme change must preserve unrelated INI values.");
        }

        compatibility.SetValue("Appearance", "Mode", "Dark");
        using(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Check(ThemePreference.ReadFrom(path) == "System", "A locked theme file must not prevent startup.");
            bool failed = false;
            try { failed = !ThemePreference.WriteTo(path, "System"); }
            catch(IOException) { failed = true; }
            Check(failed, "An unreadable file must not verify a System write through the default fallback.");
        }
        Check(ThemePreference.ReadFrom(path) == "Dark", "The locked file must retain its previous theme.");
    }

    private sealed class ThemeFixture : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("Rmemu.Theme-");
        internal string FilePath => Path.Combine(directory.FullName, "Theme.ini");
        public void Dispose() => directory.Delete(recursive: true);
    }

    private static void Check(bool condition, string message)
    {
        if(!condition) throw new InvalidOperationException(message);
    }
}
