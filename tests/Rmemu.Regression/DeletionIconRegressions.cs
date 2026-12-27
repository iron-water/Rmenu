using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;
using System.Text;

internal static partial class Program
{
    // Icon extraction and non-executable resource loading belong to the WinUI desktop checks.
    private static void RunDeletionAndBackupRegressions()
    {
        ShellExDeletionPreservesOppositeRegistration(false);
        ShellExDeletionPreservesOppositeRegistration(true);
        RegistryExportCommitsOnlyVerifiedBackups();
        BackupNamesRemovePathsQuotesAndControls();
    }

    private static void ShellExDeletionPreservesOppositeRegistration(bool selectedDisabled)
    {
        string scenario = selectedDisabled ? "DeleteDisabled" : "DeleteEnabled";
        string root = Path + @"\" + scenario + @"\shellex";
        string selected = root + (selectedDisabled ? @"\-ContextMenuHandlers\SameName" : @"\ContextMenuHandlers\SameName");
        string opposite = root + (selectedDisabled ? @"\ContextMenuHandlers\SameName" : @"\-ContextMenuHandlers\SameName");
        Guid selectedGuid = Guid.NewGuid();
        Guid otherGuid = Guid.NewGuid();
        using(var key = RegistryEx.GetRegistryKey(selected, true, true)) key.SetValue("", selectedGuid.ToString("B"));
        using(var key = RegistryEx.GetRegistryKey(opposite, true, true))
        {
            key.SetValue("", otherGuid.ToString("B"));
            key.SetValue("Preserve", new byte[] { 1, 17, 255 }, RegistryValueKind.Binary);
            using(var child = key.CreateSubKey("Child")) child.SetValue("Value", "unselected data");
        }
        var before = ChangeHistory.CaptureSnapshot(selected);
        var other = ChangeHistory.CaptureSnapshot(opposite);
        // Ambiguous pairs are read-only in the workspace. Only exercise the journal's exact-path
        // deletion primitive here, inside the test subtree. RemovalChecks covers user-facing refusal.
        var conflict = ShellCatalog.Load("CustomRegPath", Path + @"\" + scenario, default)
            .Single(row => row.Source.Contains(selected, StringComparison.OrdinalIgnoreCase)
                && row.Source.Contains(opposite, StringComparison.OrdinalIgnoreCase));
        Check(!conflict.CanToggle && conflict.Target == null && RegistrationRemoval.Prepare(conflict) == null,
            scenario + " prevents ambiguous registration removal from the workspace");
        Check(ChangeHistory.TryDeleteRegistration(scenario, selected, out string error), scenario + " exact-path deletion: " + error);
        using(var key = RegistryEx.GetRegistryKey(selected)) Check(key == null, scenario + " removes the selected registration");
        Check((string)Registry.GetValue(opposite, "", null) == otherGuid.ToString("B")
            && ((byte[])Registry.GetValue(opposite, "Preserve", null)).SequenceEqual(new byte[] { 1, 17, 255 })
            && (string)Registry.GetValue(opposite + @"\Child", "Value", null) == "unselected data",
            scenario + " preserves a same-name opposite registration with another CLSID and its complete data");
        Check(ChangeHistory.TryUndoLast(out error) && ChangeHistory.SameRuleTemplate(before, ChangeHistory.CaptureSnapshot(selected))
            && ChangeHistory.SameRuleTemplate(other, ChangeHistory.CaptureSnapshot(opposite)),
            scenario + " undo restores only the selected registration: " + error);
    }

    private static void RegistryExportCommitsOnlyVerifiedBackups()
    {
        string source = Path + @"\Export fixture";
        using(var key = RegistryEx.GetRegistryKey(source, true, true)) key.SetValue("Preserve", "registry source remains");
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Rmemu.Export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string output = System.IO.Path.Combine(directory, "备份 with spaces.reg");
            File.WriteAllText(output, "previous backup", Encoding.UTF8);
            byte[] original = File.ReadAllBytes(output);
            bool rejected = false;
            try { ExternalProgram.ExportRegistry(source + @"\Missing", output); }
            catch(IOException ex) { rejected = ex.Message.Contains(source + @"\Missing") && ex.Message.Contains(output); }
            Check(rejected && File.ReadAllBytes(output).SequenceEqual(original), "missing registry source throws a useful error and preserves an existing backup");

            using(var locked = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                rejected = false;
                try { ExternalProgram.ExportRegistry(source, output); }
                catch(IOException) { rejected = true; }
                Check(rejected && File.ReadAllBytes(output).SequenceEqual(original), "locked export destination rejects replacement without damaging its original contents");
            }
            rejected = false;
            try { ExternalProgram.ExportRegistry(source, System.IO.Path.Combine(directory, "Absent", "backup.reg")); }
            catch(IOException) { rejected = true; }
            Check(rejected && File.ReadAllBytes(output).SequenceEqual(original), "missing destination directory fails without changing an existing backup");
            Check((string)Registry.GetValue(source, "Preserve", null) == "registry source remains", "all failed exports leave the source registration unchanged");
            Check(!Directory.GetFiles(directory, ".rmemu-export-*").Any(), "failed exports remove their staged files");

            ExternalProgram.ExportRegistry(source, output);
            string exported = File.ReadAllText(output, Encoding.Unicode);
            Check(exported.StartsWith("Windows Registry Editor Version 5.00\r\n", StringComparison.Ordinal)
                && exported.Contains("[" + source + "]", StringComparison.OrdinalIgnoreCase)
                && exported.Contains("\"Preserve\"=\"registry source remains\"", StringComparison.Ordinal),
                "successful export replaces the destination with a real registry header, requested key, and source values");
            Check(!Directory.GetFiles(directory, ".rmemu-export-*").Any(), "successful export leaves no staged file");
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void BackupNamesRemovePathsQuotesAndControls()
    {
        string name = ObjectPath.RemoveIllegalChars("..\\folder/\"quoted\":name\r\n\t\0\u007f|*?<> ");
        Check(!name.Any(c => char.IsControl(c) || System.IO.Path.GetInvalidFileNameChars().Contains(c)),
            "backup filename sanitization removes path separators, quotes, and all control characters");
        Check(System.IO.Path.GetFileName(name) == name, "sanitized backup text remains a single filename component");
    }
}
