using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using IOPath = System.IO.Path;

namespace Rmemu.Workspace;

// One journal operation changes only Hidden. Never follow a shortcut or open its destination.
internal sealed class FileVisibility
{
    public string Path { get; set; }
    public ulong VolumeSerialNumber { get; set; }
    public Guid FileId { get; set; }
    public long CreationTime { get; set; }
    public long LastWriteTime { get; set; }
    public long Length { get; set; } = -1;
    public FileAttributes Attributes { get; set; }

    internal FileVisibility Copy() => (FileVisibility)MemberwiseClone();
    internal bool Visible => (Attributes & FileAttributes.Hidden) == 0;

    // Request attribute access at inventory time so an unwriteable item can be presented as read-only.
    internal static FileVisibility Capture(string path) => WithHandle(path, true, static (_, current) => current);

    // Journal loading must also work after a menu or an entire group has been removed.
    internal void Validate() => ValidateMetadata(CheckPath(Path));

    internal void ValidateMetadata(Kind kind, bool creating = false)
    {
        bool directory = (Attributes & FileAttributes.Directory) != 0;
        if((!creating && (VolumeSerialNumber == 0 || FileId == Guid.Empty)) || CreationTime <= 0 || LastWriteTime <= 0 || Length < 0
            || (directory && Length != 0) || (kind == Kind.Group && !directory) || (kind is Kind.Link or Kind.Ini or Kind.Recipient && directory)
            || Attributes == 0 || (Attributes & ~AllowedAttributes) != 0
            || ((Attributes & FileAttributes.Normal) != 0 && Attributes != FileAttributes.Normal))
            throw new InvalidDataException("菜单文件的标识、类型或属性不受支持。已保留原状。");
    }

    internal bool Matches(bool before)
    {
        try
        {
            Validate();
            return WithHandle(Path, false, (_, current) => Same(current, before));
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.Security.SecurityException) { return false; }
    }

    private bool Same(FileVisibility current, bool before) => FileId == current.FileId
        && VolumeSerialNumber == current.VolumeSerialNumber && CreationTime == current.CreationTime
        && LastWriteTime == current.LastWriteTime && Length == current.Length && Expected(before) == current.Attributes;

    // Normal is the representation of a plain file with no other attribute bits.
    private static FileAttributes Normalize(FileAttributes value) => value == 0 ? FileAttributes.Normal : value;
    private FileAttributes Expected(bool before) => before ? Attributes
        : Normalize((Attributes & ~FileAttributes.Normal) ^ FileAttributes.Hidden);

    internal void Apply(bool before, Stack<Action> rollback)
    {
        ArgumentNullException.ThrowIfNull(rollback);
        // Freeze the JSON payload as well as the path for a later journal-failure callback.
        var snapshot = Copy();
        snapshot.Validate();
        snapshot.Write(before, rollback);
    }

    private void Write(bool before, Stack<Action> rollback)
    {
        WithHandle(Path, true, (handle, current) =>
        {
            if(rollback == null && Same(current, before)) return true;
            if(!Same(current, !before)) throw new IOException("菜单文件已被替换或更改，请刷新后再试。");

            // Arm the checked inverse before the first mutation, including when the subsequent readback fails.
            rollback?.Push(() => Write(!before, null));
            File.SetAttributes(handle, Normalize(Expected(before) & ~FileAttributes.Directory));
            if(!Same(Read(handle, Path), before)) throw new IOException("菜单文件隐藏属性回读校验失败。");
            return true;
        });
    }

    internal enum Kind { Group, Link, SendTo, Ini, Recipient }
    private const FileAttributes AllowedAttributes = FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.Archive
        | FileAttributes.System | FileAttributes.ReadOnly | FileAttributes.NotContentIndexed | FileAttributes.Normal;
    private static readonly char[] InvalidNameChars = IOPath.GetInvalidFileNameChars();
    [ThreadStatic] private static string fixture;
    internal static string TestRoot => fixture;

    // Synchronous, thread-local fixtures only. There is no configurable production root or environment override.
    internal static void WithTestRoot(string root, Action run)
    {
        if(fixture != null || IOPath.GetDirectoryName(root) != IOPath.TrimEndingDirectorySeparator(IOPath.GetTempPath())
            || !(IOPath.GetFileName(root).StartsWith("Rmemu.FileVisibility.", StringComparison.Ordinal)
                || IOPath.GetFileName(root).StartsWith("Rmemu.Shortcut.", StringComparison.Ordinal)))
            throw new InvalidOperationException("文件测试必须使用独立的临时目录。");
        fixture = root;
        try { run(); }
        finally { fixture = null; }
    }

    internal static string MenuFolder(string scene)
    {
        var folder = scene switch
        {
            "WinX" => Environment.SpecialFolder.LocalApplicationData,
            "SendTo" => Environment.SpecialFolder.ApplicationData,
            _ => throw new ArgumentOutOfRangeException(nameof(scene))
        };
        if(fixture != null) return IOPath.Combine(fixture, scene);
        string profile = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        if(!IOPath.IsPathFullyQualified(profile)) throw new DirectoryNotFoundException(scene);
        return IOPath.Combine(profile, @"Microsoft\Windows", scene);
    }

    internal static Kind CheckPath(string path, bool shortcut = false)
    {
        const string invalid = "菜单文件路径不属于可安全修改的本机 Win+X 或 SendTo 项目。";
        if(path is not { Length: >= 4 and < 32763 } || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
            throw new InvalidDataException(invalid);
        foreach(string part in path[3..].Split('\\'))
        {
            if(part.Length is 0 or > 255 || part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(InvalidNameChars) >= 0)
                throw new InvalidDataException(invalid);
            string device = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if(device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
                || (device.Length == 4 && device[..3] is "COM" or "LPT" && "0123456789¹²³".Contains(device[3])))
                throw new InvalidDataException(invalid);
        }

        string winX = MenuFolder("WinX"), sendTo = MenuFolder("SendTo");
        string parent = IOPath.GetDirectoryName(path);
        string name = IOPath.GetFileName(path);
        bool ini = name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);
        if(parent == winX && !ini) return Kind.Group;
        if(parent == sendTo && !shortcut && !ini) return Kind.SendTo;
        if(parent == sendTo || (IOPath.GetDirectoryName(parent) == winX && !IOPath.GetFileName(parent).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
        {
            if(ini && shortcut) return Kind.Ini;
            if(name.Length > 4 && name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return Kind.Link;
            if(shortcut && parent == sendTo && IsRecipient(name)) return Kind.Recipient;
        }
        throw new InvalidDataException(invalid);
    }

    internal static bool IsRecipient(string name) => IOPath.GetExtension(name).ToUpperInvariant()
        is ".DESKLINK" or ".ZFSENDTOTARGET" or ".MAPIMAIL" or ".BLUETOOTH";

    private static T WithHandle<T>(string path, bool writable, Func<SafeFileHandle, FileVisibility, T> use)
    {
        CheckPath(path);
        using var parents = PinParents(path);
        using var handle = Open(path, writable, FileShare.Read);
        var current = Read(handle, path);
        current.Validate();
        return use(handle, current);
    }

    private sealed class ParentHandles : Stack<SafeFileHandle>, IDisposable
    {
        public void Dispose() { while(TryPop(out var parent)) parent.Dispose(); }
    }

    // Callers validate the menu path first. Intermediate names for a swap are generated internally.
    internal static IDisposable PinParents(string path)
    {
        var drive = new DriveInfo(path[..3]);
        if(drive.DriveType != DriveType.Fixed || drive.DriveFormat is not ("NTFS" or "ReFS"))
            throw new IOException("仅支持具有稳定文件标识的本机固定磁盘。");

        // Open in order, without following reparse points. Keep parents pinned without delete sharing through readback.
        var parents = new ParentHandles();
        try
        {
            for(int i = path.IndexOf('\\', 3); i >= 0; i = path.IndexOf('\\', i + 1))
            {
                var parent = Open(path[..i], false, FileShare.ReadWrite);
                parents.Push(parent);
                var attributes = File.GetAttributes(parent);
                if((attributes & FileAttributes.Directory) == 0 || (attributes & ~AllowedAttributes) != 0)
                    throw new IOException("菜单上级目录包含重解析点、离线标记或不支持的属性。");
            }
            return parents;
        }
        catch { parents.Dispose(); throw; }
    }

    internal static SafeFileHandle Open(string path, bool writable, FileShare share, uint extraAccess = 0,
        FileMode disposition = FileMode.Open, bool allowMissing = false)
    {
        const uint readData = 0x1, readAttributes = 0x80, writeAttributes = 0x100;
        const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000, openNoRecall = 0x00100000;
        // READ_DATA (LIST_DIRECTORY for folders) participates in share checks. No content is read or written.
        var handle = CreateFileW(@"\\?\" + path, readData | readAttributes | (writable ? writeAttributes : 0) | extraAccess, share,
            IntPtr.Zero, disposition, backupSemantics | openReparsePoint | openNoRecall, IntPtr.Zero);
        if(!handle.IsInvalid) return handle;
        int code = Marshal.GetLastPInvokeError();
        handle.Dispose();
        if(allowMissing && code == 2) return null;
        throw NativeError(code);
    }

    internal static FileVisibility Read(SafeFileHandle handle, string path)
    {
        const int fileBasicInfo = 0, fileStandardInfo = 1, fileIdInfo = 18;
        if(!GetFileInformationByHandleEx(handle, fileStandardInfo, out StandardInfo standard, Marshal.SizeOf<StandardInfo>())
            || !GetFileInformationByHandleEx(handle, fileIdInfo, out IdInfo id, Marshal.SizeOf<IdInfo>())
            || !GetFileInformationByHandleEx(handle, fileBasicInfo, out BasicInfo basic, Marshal.SizeOf<BasicInfo>()))
            throw NativeError();
        if(standard.NumberOfLinks != 1 || standard.DeletePending != 0 || (basic.Attributes & ~AllowedAttributes) != 0
            || (standard.Directory != 0) != ((basic.Attributes & FileAttributes.Directory) != 0))
            throw new IOException("菜单项目含硬链接、重解析点、离线标记或不支持的属性，或正在删除。");
        var buffer = new StringBuilder(path.Length + 5);
        uint size = GetFinalPathNameByHandleW(handle, buffer, buffer.Capacity, 0);
        if(size == 0) throw NativeError();
        if(size >= buffer.Capacity || !buffer.ToString().Equals(@"\\?\" + path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("菜单项目的实际路径与记录不一致。");
        var value = new FileVisibility
        {
            Path = path, VolumeSerialNumber = id.VolumeSerialNumber, FileId = id.FileId,
            CreationTime = basic.CreationTime, LastWriteTime = basic.LastWriteTime,
            Attributes = basic.Attributes, Length = standard.EndOfFile
        };
        return value;
    }

    internal static IOException NativeError(int? code = null)
    {
        var cause = new Win32Exception(code ?? Marshal.GetLastPInvokeError());
        return new IOException(cause.Message, cause);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IdInfo { public ulong VolumeSerialNumber; public Guid FileId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInfo
    {
        public long AllocationSize, EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending, Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo
    {
        public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
        public FileAttributes Attributes;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder buffer, int size, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out IdInfo value, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out StandardInfo value, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out BasicInfo value, int size);
}
