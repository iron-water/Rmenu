using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Rmemu.Workspace;

/// <summary>Inventory is passive. Only a user action may check a local source file or start a system viewer.</summary>
internal sealed class SourceInspection
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly MenuEntry entry;
    private readonly RegistryHistoryNode baseline;
    private readonly List<string> modules = new();
    internal string Command { get; }
    internal Guid? ClassId { get; }
    internal IReadOnlyList<string> Modules => modules;
    internal IReadOnlyList<string> Warnings { get; } = [];
    internal string Registration { get; }
    internal string Diagnostic { get; }
    internal bool CanExport => baseline != null;
    internal string RegistryLocation { get; }
    internal string FileLocation { get; }
    private const string PackageRoot = @"HKEY_CLASSES_ROOT\PackagedCom\Package\";

    internal static SourceInspection Read(MenuEntry entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entry);
        var result = new SourceInspection(entry, token);
        token.ThrowIfCancellationRequested();
        return result;
    }

    private SourceInspection(MenuEntry row, CancellationToken token)
    {
        entry = row;
        if(row.Payload is ModernExtensionCoverage coverage)
        {
            Warnings = coverage.Warnings.ToArray();
            return;
        }
        if(row.Payload is ModernExtensionEntry modern)
        {
            Registration = modern.RegistryPath;
            if(modern.IsPackaged)
            {
                if(OwnsManifest(row, modern))
                {
                    RegistryLocation = modern.RegistryPath;
                    FileLocation = modern.ManifestPath;
                }
                return;
            }
        }
        if(row.Target == null)
        {
            Command = SpecialCatalog.RegisteredCommand(row);
            RegistryLocation = SpecialCatalog.OwnedRegistration(row);
            if(RegistryLocation == null && IsPackagedClass(row)) RegistryLocation = row.Source;
            if(SpecialCatalog.OwnedFile(row) is string file && IsFileLiteral(file)) FileLocation = file;
            return;
        }
        try
        {
            var snapshot = Capture();
            token.ThrowIfCancellationRequested();
            snapshot.Children.TryGetValue("command", out var command);
            snapshot.Children.TryGetValue("DropTarget", out var dropTarget);
            Command = Text(command, "");
            string explorer = Text(snapshot, "ExplorerCommandHandler");
            if(row.Payload is ModernExtensionEntry declaration && (declaration.ClassId == Guid.Empty
                || !Guid.TryParse(explorer, out Guid live) || live != declaration.ClassId
                || !Names.Equals(row.Id, "shell:" + declaration.RegistryPath)))
                throw new IOException(AppString.W("ExtensionClassChanged"));
            ClassId = row.Target.HandlerId ?? Parse(Text(command, "DelegateExecute"))
                ?? Parse(Text(dropTarget, "CLSID")) ?? Parse(explorer);
            baseline = snapshot;
            RegistryLocation = row.Target.RegPath;
            if(ClassId is not Guid id) return;
            // A GUID is the only value allowed into a COM lookup. Server strings remain literal, even REG_EXPAND_SZ.
            using var clsid = Registry.ClassesRoot.OpenSubKey($@"CLSID\{id:B}");
            foreach(string server in new[] { "InprocServer32", "LocalServer32" })
            {
                token.ThrowIfCancellationRequested();
                using var key = clsid?.OpenSubKey(server);
                if(key?.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value
                    && !string.IsNullOrWhiteSpace(value))
                {
                    modules.Add(server + " · " + value);
                    if(server == "InprocServer32" && IsModule(value)) FileLocation = value;
                }
            }
            if(modules.Count == 0) Diagnostic = AppString.W("UnregisteredCom");
        }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { Diagnostic = ex.Message; }
    }

    private static string Text(RegistryHistoryNode node, string name) =>
        node?.Values.Find(v => Names.Equals(v.Name, name))?.GetData() as string;
    private static Guid? Parse(string value) => Guid.TryParse(value, out Guid id) && id != Guid.Empty ? id : null;

    private RegistryHistoryNode Capture()
    {
        var target = entry.Target;
        string path = target.RegPath;
        if(!entry.Enabled.HasValue || entry.Action != null || entry.Payload is not (null or ModernExtensionEntry)
            || string.IsNullOrWhiteSpace(path) || !Names.Equals(path, entry.Source)
            || path.Any(c => char.IsControl(c) || c is '[' or ']' or '"' or '/' or ':')
            || path.StartsWith(@"HKEY_CLASSES_ROOT\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(AppString.W("RecordPathInvalid"));

        // The logical ID for a disabled handler still names its enabled location. Never take a key from Source or SearchText.
        string canonical = target.HandlerId.HasValue && !entry.Enabled.Value ? ShellTarget.AlternatePath(path) : path;
        bool matches = Names.Equals(entry.Id, "shell:" + canonical);
        if(!matches && ShellTarget.OtherStorage(path) != null && GuardLocks.TryMapClassesSubPath(canonical, out string relative))
            matches = Names.Equals(entry.Id, @"shell:HKEY_CLASSES_ROOT\" + relative);
        if(!matches && target.IsSubItem && entry.Id?.Split(':', 3) is ["cascade", var index, var location])
            matches = int.TryParse(index, out int position) && position >= 0 && Names.Equals(path, location);
        if(!matches) throw new InvalidDataException(AppString.W("RecordPathInvalid"));

        // Resolve applies ShellTarget's hive and shell/shellex shape checks and rejects ambiguous or moved registrations.
        var current = target.Resolve();
        if(current.Visible != entry.Enabled || !Names.Equals(current.Path, path)) throw new IOException(AppString.W("KeyChangedElsewhere"));
        var snapshot = ChangeHistory.CaptureSnapshot(path) ?? throw new IOException(AppString.W("MenuKeyDeleted"));
        if(target.ReadVisibility(path, snapshot) != current.Visible) throw new IOException(AppString.W("KeyChangedElsewhere"));
        return snapshot;
    }

    private static bool IsPackagedClass(MenuEntry row) => row.Payload == null && row.Action == null
        && row.Source?.StartsWith(PackageRoot, StringComparison.OrdinalIgnoreCase) == true
        && row.Source[PackageRoot.Length..].Split('\\') is [var package, var category, var clsid]
        && ValidPackage(package) && Names.Equals(category, "Class") && Guid.TryParseExact(clsid, "B", out var id)
        && id != Guid.Empty && Names.Equals(row.Id, $"uwp:{id:D}");

    private static bool ValidPackage(string name) => name.Length is > 0 and <= 255 && !name.Contains("..")
        && name.Split('_').Length == 5 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    private static bool OwnsManifest(MenuEntry row, ModernExtensionEntry item)
    {
        if(row.Action != null || row.Target != null || !Names.Equals(row.Source, item.ManifestPath)
            || !Names.Equals(row.Id, $"modern:{item.RegistryPath}|{item.Name}") || !IsFileLiteral(item.ManifestPath)
            || !Names.Equals(Path.GetFileName(item.ManifestPath), "AppxManifest.xml")) return false;
        string package = Path.GetFileName(Path.GetDirectoryName(item.ManifestPath));
        string suffix = item.ClassId == Guid.Empty ? "" : $@"\Class\{item.ClassId:B}";
        return ValidPackage(package) && Names.Equals(item.RegistryPath, PackageRoot + package + suffix);
    }

    // Treat the entire input as a single literal. Do not split command lines, trim quotes or expand variables.
    internal static bool IsFileLiteral(string path)
    {
        if(path is not { Length: >= 4 and < 32700 } || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || path[3..].IndexOfAny(['/', ':', '"', '*', '?', '<', '>', '|', '%', ',', '&', ';']) >= 0
            || path.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)) return false;
        foreach(string part in path[3..].Split('\\'))
        {
            if(part.Length is 0 or > 255 || part.EndsWith('.') || part.Trim() != part) return false;
            string stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if(stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
                || (stem.Length == 4 && stem[..3] is "COM" or "LPT" && "0123456789¹²³".Contains(stem[3]))) return false;
        }
        return true;
    }

    internal static bool IsModule(string value) => IsFileLiteral(value) && value.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
        && !value.Contains(".exe ", StringComparison.OrdinalIgnoreCase) && !value.Contains(".dll ", StringComparison.OrdinalIgnoreCase)
        && !value.Contains(" -", StringComparison.Ordinal);

    internal string CheckedRegistryPath(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = RegistryLocation;
        if(string.IsNullOrWhiteSpace(path) || path.Any(c => char.IsControl(c) || c is '/' or '"' or ':' or '[' or ']')
            || path.Split('\\').Any(part => part is "" or "." or ".." || part.Trim() != part))
            throw new InvalidDataException(AppString.W("RecordPathInvalid"));
        if(baseline != null)
        {
            if(!ChangeHistory.SameRuleTemplate(baseline, Capture())) throw new IOException(AppString.W("KeyChangedElsewhere"));
        }
        else
        {
            bool valid = entry.Payload is ModernExtensionEntry { IsPackaged: true } package
                ? OwnsManifest(entry, package) && Names.Equals(path, package.RegistryPath)
                : IsPackagedClass(entry) || Names.Equals(path, SpecialCatalog.OwnedRegistration(entry, verify: true));
            if(!valid) throw new IOException(AppString.W("KeyChangedElsewhere"));
            using var key = RegistryEx.GetRegistryKey(path) ?? throw new IOException(AppString.W("MenuKeyDeleted"));
        }
        token.ThrowIfCancellationRequested();
        return path;
    }

    internal FileInfo CheckedFile(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = FileLocation;
        if(!IsFileLiteral(path) || new DriveInfo(path[..3]).DriveType != DriveType.Fixed)
            throw new InvalidDataException(AppString.W("RecordPathInvalid"));
        if(baseline != null && ClassId is Guid id)
        {
            CheckedRegistryPath(token);
            using var key = Registry.ClassesRoot.OpenSubKey($@"CLSID\{id:B}\InprocServer32");
            if(!Names.Equals(key?.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string, path))
                throw new IOException(AppString.W("ExtensionClassChanged"));
        }
        else if(entry.Payload is ModernExtensionEntry { IsPackaged: true } item)
        {
            if(!OwnsManifest(entry, item) || !Names.Equals(path, item.ManifestPath)) throw new IOException(AppString.W("KeyChangedElsewhere"));
            string directory = Path.GetDirectoryName(path);
            string name = Path.GetFileName(directory);
            using var package = Registry.ClassesRoot.OpenSubKey($@"Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\PackageRepository\Packages\{name}");
            if(!Names.Equals(directory, package?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string))
                throw new IOException(AppString.W("KeyChangedElsewhere"));
        }
        else if(!Names.Equals(path, SpecialCatalog.OwnedFile(entry, verify: true))) throw new IOException(AppString.W("KeyChangedElsewhere"));

        return CheckLocalFile(path, token);
    }

    internal static FileInfo CheckLocalFile(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!IsFileLiteral(path) || new DriveInfo(path[..3]).DriveType != DriveType.Fixed)
            throw new InvalidDataException(AppString.W("RecordPathInvalid"));
        // Inspect ancestors from the drive down. Never traverse a junction, symlink, mount point or cloud placeholder.
        for(int i = path.IndexOf('\\', 3); i >= 0; i = path.IndexOf('\\', i + 1))
        {
            token.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(path[..i]);
            if((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) != FileAttributes.Directory)
                throw new IOException(AppString.W("RecoveryReparse", path[..i]));
        }
        var file = new FileInfo(path);
        if(!file.Exists || (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device)) != 0)
            throw new IOException(AppString.W("RecoveryNotFile", path));
        token.ThrowIfCancellationRequested();
        return file;
    }

    internal string Export(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!CanExport) throw new InvalidOperationException(AppString.W("NoSafeRestore"));
        if(!ChangeHistory.SameRuleTemplate(baseline, Capture())) throw new IOException(AppString.W("KeyChangedElsewhere"));
        string directory = BackupDirectory();
        string file = Path.Combine(directory, $"Menu-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.reg");
        string staged = file + ".tmp";
        try
        {
            token.ThrowIfCancellationRequested();
            // This wrapper pins SystemDirectory\reg.exe and passes arguments separately. It never executes menu commands.
            ExternalProgram.ExportRegistry(entry.Target.RegPath, staged);
            token.ThrowIfCancellationRequested();
            if(!ChangeHistory.SameRuleTemplate(baseline, Capture())) throw new IOException(AppString.W("KeyChangedElsewhere"));
            byte[] expected = Verify(staged, token);
            token.ThrowIfCancellationRequested();
            File.Move(staged, file, overwrite: false);
            try
            {
                if(!expected.AsSpan().SequenceEqual(Verify(file, CancellationToken.None)))
                    throw new IOException(AppString.W("VerifyFailed", file));
                return file;
            }
            catch { File.Delete(file); throw; }
        }
        finally { if(File.Exists(staged)) File.Delete(staged); }
    }

    private static string BackupDirectory()
    {
        if(ChangeHistory.IsElevated)
        {
            TrustedRecoveryStore.Ensure(AppConfig.ConfigDir);
            string folder = Path.Combine(Path.GetDirectoryName(TrustedRecoveryStore.GetJournalPath(AppConfig.ConfigDir)), "Exports");
            TrustedRecoveryStore.EnsureTrustedDirectory(folder);
            return folder;
        }
        string directory = Path.GetFullPath(AppConfig.BackupDir);
        if(!Names.Equals(directory, Path.GetFullPath(Path.Combine(AppConfig.ConfigDir, "Backup")))
            || directory.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(directory).DriveType == DriveType.Network)
            throw new IOException(AppString.W("RecordPathInvalid"));
        for(var parent = new DirectoryInfo(directory); parent != null; parent = parent.Parent)
            if(parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(AppString.W("RecoveryReparse", parent.FullName));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private byte[] Verify(string file, CancellationToken token)
    {
        if(ChangeHistory.IsElevated) TrustedRecoveryStore.ValidateFileIfPresent(file);
        var sections = new HashSet<string>(Names);
        void Collect(string path, RegistryHistoryNode node)
        {
            token.ThrowIfCancellationRequested();
            sections.Add("[" + path + "]");
            foreach(var (name, child) in node.Children) Collect(path + "\\" + name, child);
        }
        Collect(entry.Target.RegPath, baseline);
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new StreamReader(stream, Encoding.Unicode, true);
        if(reader.ReadLine() != "Windows Registry Editor Version 5.00") throw new InvalidDataException(AppString.W("VerifyFailed", file));
        while(reader.ReadLine() is string line)
        {
            token.ThrowIfCancellationRequested();
            if(line.TrimStart().StartsWith('[') && !sections.Remove(line)) throw new InvalidDataException(AppString.W("VerifyFailed", file));
        }
        if(sections.Count != 0) throw new InvalidDataException(AppString.W("VerifyFailed", file));
        stream.Position = 0;
        return SHA256.HashData(stream);
    }
}

internal static partial class SpecialCatalog
{
    internal static string RegisteredCommand(MenuEntry row) => row.Payload is ApplicationTarget app ? app.Command : null;

    internal static string OwnedRegistration(MenuEntry row, bool verify = false)
    {
        if(row is not { Action: "special", Target: null, Payload: RegistryTarget { Plan: var plan } }
            || row.Id != "special:" + plan.Id || row.Source != plan.Storage || row.Enabled != plan.Enabled
            || verify && plan.ReadState() != plan.Enabled) return null;
        return plan.Storage;
    }

    internal static string OwnedFile(MenuEntry row, bool verify = false)
    {
        if(row is not { Action: "special", Target: null, Payload: FileTarget { Snapshot: var file } }
            || row.Id != "special:" + file.Path || row.Source != file.Path || row.Enabled != file.Visible
            || (file.Attributes & FileAttributes.Directory) != 0 || verify && !file.Matches(true)) return null;
        return file.Path;
    }
}
