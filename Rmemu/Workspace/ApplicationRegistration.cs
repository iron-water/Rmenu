using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace Rmemu.Workspace;

/// <summary>A one-use creation proposal. Its checked registry paths, file and exact value are fixed before confirmation.</summary>
internal sealed class ApplicationRegistration
{
    private const string Applications = @"Software\Classes\Applications\";
    private const string Explorer = @"Software\Microsoft\Internet Explorer\";
    private readonly RegistryHistoryChange[] changes;
    private readonly string file;
    private readonly FileStamp stamp;
    private int used;

    internal string Title { get; }
    internal string StoragePath { get; }
    internal string Value { get; }
    internal bool OpenWith { get; }

    internal static ApplicationRegistration Prepare(string scene, string title, string file)
        => new(scene, title, file, null);

    internal static ApplicationRegistration ForRegression(Guid fixture, string scene, string title, string file)
        => new(scene, title, file, fixture);

    private ApplicationRegistration(string scene, string title, string file, Guid? fixture)
    {
        if(scene is not ("OpenWith" or "IE")) throw new ArgumentException(nameof(scene));
        OpenWith = scene == "OpenWith";
        if(!SafeName(title) || title.Length > 80 || title.StartsWith('@') || title.IndexOfAny(['"', '<', '>', '|', '%', ':']) >= 0)
            throw new ArgumentException(AppString.Message.UnsupportedFilename ?? AppString.W("RecordPathInvalid"));
        Title = title;
        ValidatePath(file, OpenWith);
        this.file = file;
        stamp = WithFile(current => current);

        // Tests redirect the opposing store too. Neither entry point accepts a caller-supplied registry root.
        string root = fixture.HasValue ? $@"HKEY_CURRENT_USER\Software\Rmemu.Regression\{fixture:N}\" : null;
        string user = root == null ? @"HKEY_CURRENT_USER\" : root + @"User\";
        string machine = root == null ? @"HKEY_LOCAL_MACHINE\" : root + @"Machine\";
        string relative = OpenWith ? Applications + Path.GetFileName(file) : Explorer + @"MenuExt\" + title;
        StoragePath = user + relative;
        Value = OpenWith ? $"\"{file}\" \"%1\"" : file;
        var guards = new List<string> { machine + relative };
        if(!OpenWith)
        {
            guards.Add(user + Explorer + @"-MenuExt\" + title);
            guards.Add(machine + Explorer + @"-MenuExt\" + title);
        }
        RequireAbsent(StoragePath);
        foreach(string guard in guards) RequireAbsent(guard);

        var item = new RegistryHistoryNode();
        var command = item;
        if(OpenWith)
        {
            item.Values.Add(ChangeHistory.EncodeValue("FriendlyAppName", RegistryValueKind.String, Title));
            foreach(string part in new[] { "shell", "open", "command" })
                command = command.Children[part] = new RegistryHistoryNode();
        }
        command.Values.Add(ChangeHistory.EncodeValue("", RegistryValueKind.String, Value));
        var creation = ChangeHistory.PlanChange(StoragePath, null, item);
        var plan = new List<RegistryHistoryChange> { creation };
        // When IE's parent is itself missing, the creation snapshot already guards the entire -MenuExt branch.
        foreach(string guard in guards)
            if(!guard.StartsWith(creation.Path + "\\", StringComparison.OrdinalIgnoreCase))
                plan.Add(new RegistryHistoryChange { Path = guard });
        changes = plan.ToArray();
    }

    internal bool Commit(bool confirmed)
    {
        if(Interlocked.Exchange(ref used, 1) != 0) throw new InvalidOperationException(AppString.W("KeyChangedElsewhere"));
        if(!confirmed) return false;
        return WithFile(current =>
        {
            if(current != stamp) throw new IOException(AppString.W("KeyChangedElsewhere"));
            // Preserve the original first missing ancestor. A moved boundary would also change what undo removes.
            foreach(var change in changes) RequireAbsent(change.Path);
            using var parent = RegistryEx.GetRegistryKey(RegistryEx.GetParentPath(changes[0].Path));
            if(parent == null) throw new IOException(AppString.W("KeyChangedElsewhere"));
            if(!ChangeHistory.TryApplyChanges(AppString.W("AddItem") + " · " + Title, StoragePath, changes, out string error))
                throw new IOException(error);
            return true;
        });
    }

    private static void RequireAbsent(string path)
    {
        using var key = RegistryEx.GetRegistryKey(path);
        if(key != null) throw new IOException(AppString.W("TargetExists", path));
    }

    private static bool SafeName(string text) => DictionarySafety.IsSafeKeyName(text) && text.Trim() == text
        && text.Length <= 255 && !text.EndsWith('.') && !text.Any(UnsafeCharacter);

    private static bool UnsafeCharacter(char value) => char.IsControl(value)
        || char.GetUnicodeCategory(value) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    private static void ValidatePath(string path, bool program)
    {
        static Exception Invalid() => new InvalidDataException(AppString.Message.UnsupportedFilename ?? AppString.W("RecordPathInvalid"));
        if(path is not { Length: >= 5 and < 32760 } || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || path.IndexOfAny(['%', '&', '|', '^', '!', ';', '`', '#']) >= 0) throw Invalid();
        foreach(string part in path[3..].Split('\\'))
        {
            if(!SafeName(part) || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw Invalid();
            string device = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if(device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
                || (device.Length == 4 && device[..3] is "COM" or "LPT" && "0123456789¹²³".Contains(device[3]))) throw Invalid();
        }
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if((program ? ext != ".exe" : ext is not (".htm" or ".html")) || string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path))
            || Path.GetFullPath(path) != path) throw Invalid();
        // Do not turn the selected document into a command or script for a command interpreter.
        if(program && Path.GetFileNameWithoutExtension(path).ToLowerInvariant() is "cmd" or "powershell" or "pwsh"
            or "wscript" or "cscript" or "mshta" or "rundll32" or "regsvr32") throw Invalid();
        if(new DriveInfo(path[..3]).DriveType != DriveType.Fixed) throw Invalid();
    }

    private sealed record FileStamp(DateTime Created, DateTime Modified, long Length, string Digest);

    // As in FileVisibility, inspect components in order and keep parent directories open without delete sharing.
    // The file is only read, never shell-resolved, started, loaded as a library or passed through a command parser.
    private T WithFile<T>(Func<FileStamp, T> action)
    {
        var parents = new Stack<SafeFileHandle>();
        try
        {
            for(int i = file.IndexOf('\\', 3); i >= 0; i = file.IndexOf('\\', i + 1))
                parents.Push(Open(file[..i], directory: true));
            using var handle = Open(file, directory: false);
            using var stream = new FileStream(handle, FileAccess.Read);
            if(stream.Length == 0) throw new InvalidDataException(AppString.W("RecordPathInvalid"));
            if(OpenWith)
            {
                var headers = new PEHeaders(stream);
                if(headers.PEHeader == null || !headers.IsExe || headers.IsDll) throw new BadImageFormatException(file);
                stream.Position = 0;
            }
            var current = new FileStamp(File.GetCreationTimeUtc(handle), File.GetLastWriteTimeUtc(handle), stream.Length,
                Convert.ToHexString(SHA256.HashData(stream)));
            return action(current);
        }
        finally { while(parents.TryPop(out var parent)) parent.Dispose(); }
    }

    private static SafeFileHandle Open(string path, bool directory)
    {
        const uint genericRead = 0x80000000, readDirectory = 0x81, backupSemantics = 0x02000000,
            openReparsePoint = 0x00200000, openNoRecall = 0x00100000;
        var handle = CreateFileW(@"\\?\" + path, directory ? readDirectory : genericRead,
            directory ? FileShare.ReadWrite : FileShare.Read, IntPtr.Zero, FileMode.Open,
            backupSemantics | openReparsePoint | openNoRecall, IntPtr.Zero);
        try
        {
            if(handle.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
            var flags = File.GetAttributes(handle);
            if((flags & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device)) != 0
                || ((flags & FileAttributes.Directory) != 0) != directory) throw new InvalidDataException(AppString.W("RecordPathInvalid"));
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode disposition, uint flags, IntPtr template);
}
