using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Rmemu.Regression;

internal static class SourceChecks
{
    internal static void Run()
    {
        LocationChecks();
        string relative = $@"Software\Rmemu.Regression\{Guid.NewGuid():N}";
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(relative);
            using var verb = root.CreateSubKey(@"shell\Example");
            using var command = verb.CreateSubKey("command");
            const string line = "\"%TEMP%\\Unregistered test application.exe\" \"%1\"";
            command.SetValue("", line, RegistryValueKind.ExpandString);
            verb.SetValue("Value", "完整保留");
            var entry = new MenuEntry("shell:" + verb.Name, @"..\not-a-file", "description", verb.Name,
                true, Target: new ShellTarget(verb.Name), SearchText: "untrusted search content");
            var source = SourceInspection.Read(entry, default);
            Check(source.CanExport && source.Command == line && source.Diagnostic == null, "Literal command text and an eligible target are required.");
            Check(command.GetValueKind("") == RegistryValueKind.ExpandString && command.GetValue("", null,
                RegistryValueOptions.DoNotExpandEnvironmentNames) is line, "Inspection must leave REG_EXPAND_SZ unexpanded.");
            Reject(entry with { Target = null });
            Reject(entry with { Id = "shell:" + root.Name });
            Reject(entry with { Source = root.Name });
            Reject(entry with { Enabled = false });
            Reject(entry with { Action = "special" });
            Reject(entry with { Payload = new object() });
            Reject(entry with { Id = "shell:" + root.Name, Target = new ShellTarget(root.Name), Source = root.Name });
            string outside = @"HKEY_CURRENT_USER\Software\Unrelated\shell\Example";
            Reject(entry with { Id = "shell:" + outside, Target = new ShellTarget(outside), Source = outside });
            Reject(entry with { Payload = new ModernExtensionEntry { RegistryPath = verb.Name, ClassId = Guid.NewGuid() } });

            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            try { source.Export(canceled.Token); throw new InvalidOperationException("Canceled export proceeded."); }
            catch(OperationCanceledException) when(canceled.IsCancellationRequested) { }
            try { SourceInspection.Read(entry, canceled.Token); throw new InvalidOperationException("Canceled inspection proceeded."); }
            catch(OperationCanceledException) when(canceled.IsCancellationRequested) { }

            // Export only our random HKCU fixture with the same system exporter used for a menu backup.
            string first = null, second = null;
            try
            {
                first = source.Export(default);
                byte[] original = File.ReadAllBytes(first);
                second = source.Export(default);
                string directory = ChangeHistory.IsElevated
                    ? Path.Combine(Path.GetDirectoryName(TrustedRecoveryStore.GetJournalPath(AppConfig.ConfigDir)), "Exports")
                    : AppConfig.BackupDir;
                Check(first != second && original.SequenceEqual(File.ReadAllBytes(first)) && original.SequenceEqual(File.ReadAllBytes(second)),
                    "Two explicit exports must produce distinct, identical, non-overwriting backups.");
                foreach(string file in new[] { first, second })
                {
                    Check(Path.GetDirectoryName(file) == directory && Path.GetFileName(file).StartsWith("Menu-")
                        && Path.GetExtension(file) == ".reg", "Only a generated backup path may be used.");
                    if(ChangeHistory.IsElevated) TrustedRecoveryStore.ValidateFileIfPresent(file);
                    string contents = File.ReadAllText(file, Encoding.Unicode);
                    Check(contents.StartsWith("Windows Registry Editor Version 5.00") && contents.Contains("[" + verb.Name + "]")
                        && contents.Contains("[" + command.Name + "]") && contents.Contains("完整保留") && contents.Contains("@=hex(2):"),
                        "Backup must contain the selected root, child, Unicode data and expandable command type.");
                }
                command.SetValue("", "externally changed");
                try { source.Export(default); throw new InvalidOperationException("Stale registration was exported."); }
                catch(IOException) { }
                Check(command.GetValue("") as string == "externally changed" && original.SequenceEqual(File.ReadAllBytes(first)),
                    "Stale inspection must preserve the live source and earlier backup.");
            }
            finally
            {
                if(first != null) File.Delete(first);
                if(second != null) File.Delete(second);
            }

            var coverage = new ModernExtensionCoverage();
            coverage.Warn("First warning");
            coverage.Warn("Second warning");
            var warnings = SourceInspection.Read(new MenuEntry("modern:coverage", "Coverage", "", "summary",
                SearchText: "not a warning", Payload: coverage), default);
            Check(!warnings.CanExport && warnings.Warnings.SequenceEqual(new[] { "First warning", "Second warning" }),
                "Coverage should retain actual warning messages without depending on search text.");
            var package = new ModernExtensionEntry { IsPackaged = true, RegistryPath = "package registration", ManifestPath = "example.xml" };
            var packaged = SourceInspection.Read(new MenuEntry("modern:example", "Example", "", package.ManifestPath, Payload: package), default);
            Check(!packaged.CanExport && packaged.Registration == package.RegistryPath, "Manifest paths are informational only.");

            Guid handlerId = Guid.NewGuid();
            using var handler = root.CreateSubKey(@"shellex\-ContextMenuHandlers\Extension");
            handler.SetValue("", handlerId.ToString("B"));
            var closed = new MenuEntry("shell:" + ShellTarget.AlternatePath(handler.Name), "Extension", "", handler.Name,
                false, Target: new ShellTarget(handler.Name, handlerId));
            var disabled = SourceInspection.Read(closed, default);
            Check(disabled.CanExport && disabled.ClassId == handlerId, "Disabled handlers must validate against their enabled logical ID.");
            handler.SetValue("", Guid.NewGuid().ToString("B"));
            Reject(closed);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(relative, false); }
    }

    // Pure path and payload decisions. No filesystem probes, registry changes or process launches.
    internal static void LocationChecks()
    {
        const string file = @"C:\Program Files\Vendor\菜单扩展.dll";
        Check(SourceInspection.IsModule(file), "Local literal module names can contain spaces and Unicode.");
        foreach(string unsafePath in new string[] { null, "", @"\\remote\share\file.dll", @"\\?\C:\app.dll", @"\\.\C:\app.dll",
            @"C:relative.dll", @"C:\app.dll:extra.dll", @"C:\..\bad.dll", @"C:\aux\x.dll", @"C:\sub.\bad.dll", @"C:/app.dll",
            @"file:///C:/menu.dll", @"%SystemRoot%\menu.dll", @"C:\menu.dll /x", "\"C:\\menu.dll\"", @"C:\a.dll,entry",
            @"C:\menu.dll & app.dll", @"C:\menu.exe -arg something.dll", @"C:\x.dll --load module.dll", "C:\\test\n.dll", "C:\\test\u202E.dll", @"shell:AppsFolder\App", @"C:\program.exe -embedding" })
            Check(!SourceInspection.IsModule(unsafePath), "Unsafe or ambiguous module path accepted: " + unsafePath);

        var spoof = new MenuEntry("special:" + file, "File", file, file, true, SearchText: file, Action: "special");
        var missing = SourceInspection.Read(spoof, default);
        Check(missing.FileLocation == null && missing.RegistryLocation == null, "Captions, IDs and source text cannot supply a file target alone.");
        const string package = "Example.App_1.2.3.4_x64__123456789abcd";
        string manifest = $@"C:\Program Files\WindowsApps\{package}\AppxManifest.xml";
        var id = Guid.Parse("d271686d-63d7-4b31-9c43-b65397c26fe0");
        string path = $@"HKEY_CLASSES_ROOT\PackagedCom\Package\{package}\Class\{id:B}";
        var item = new ModernExtensionEntry { Name = "Action", IsPackaged = true, ManifestPath = manifest, RegistryPath = path, ClassId = id };
        var row = new MenuEntry($"modern:{path}|Action", "Command", "", manifest, Payload: item);
        var registered = SourceInspection.Read(row, default);
        Check(registered.FileLocation == manifest && registered.RegistryLocation == path && !registered.CanExport,
            "Only matching package and class identities should offer manifest navigation.");
        Check(SourceInspection.Read(row with { Id = "modern:other" }, default).FileLocation == null
            && SourceInspection.Read(row with { Source = file }, default).FileLocation == null,
            "Mismatched registration and metadata must not authorize file navigation.");
        item.ManifestPath = @"\\remote\share\AppxManifest.xml";
        Check(SourceInspection.Read(row with { Source = item.ManifestPath }, default).FileLocation == null,
            "A package registration cannot authorize a remote manifest.");
        var uwp = new MenuEntry($"uwp:{id:D}", "Example", "", path);
        Check(SourceInspection.Read(uwp, default).RegistryLocation == path
            && SourceInspection.Read(uwp with { Id = "uwp:" + Guid.Empty }, default).RegistryLocation == null
            && SourceInspection.Read(uwp with { Source = path + @"\Other" }, default).RegistryLocation == null,
            "A UWP key must belong to the exact class and end at the class key.");
    }

    private static void Reject(MenuEntry entry)
    {
        var inspection = SourceInspection.Read(entry, default);
        Check(!inspection.CanExport, "An unverified source was marked eligible for export.");
        try { inspection.Export(default); }
        catch(InvalidOperationException) { return; }
        throw new InvalidOperationException("Export did not enforce the source check.");
    }

    private static void Check(bool condition, string message)
    {
        if(!condition) throw new InvalidOperationException(message);
    }
}
