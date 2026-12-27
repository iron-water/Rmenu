using Microsoft.Win32.SafeHandles;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Kind = Rmemu.Workspace.FileVisibility.Kind;

namespace Rmemu.Workspace;

internal sealed partial class ShortcutTransaction
{
    private const uint DeleteAccess = 0x10000, WriteData = 2;

    private static Image Snapshot(string path)
    {
        var kind = Check(path);
        using var parents = FileVisibility.PinParents(path);
        using var handle = FileVisibility.Open(path, false, FileShare.Read, allowMissing: true);
        return handle == null ? null : ReadImage(handle, path, kind);
    }

    private static Image ReadImage(SafeFileHandle handle, string path, Kind kind)
    {
        FileVisibility info = FileVisibility.Read(handle, path);
        info.ValidateMetadata(kind);
        if(kind == Kind.Group) return new Image(info, null);
        if(info.Length > MaxBytes) throw new IOException(Limit);
        var bytes = new byte[info.Length];
        for(int offset = 0; offset < bytes.Length;)
        {
            int count = RandomAccess.Read(handle, bytes.AsSpan(offset), offset);
            if(count == 0) throw new EndOfStreamException(Conflict);
            offset += count;
        }
        return new Image(info, bytes);
    }

    private static SafeFileHandle OpenExpected(Image expected, uint access, bool writable = false)
    {
        var handle = FileVisibility.Open(expected.Name, writable, FileShare.Read, access);
        try
        {
            // Generated swap names have no public menu extension. Compare the same identity and bytes on every leg.
            Kind kind = expected.Bytes == null ? Kind.Group : Kind.Link;
            if(!Same(expected, ReadImage(handle, expected.Name, kind))) throw new IOException(Conflict);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private static void SetMetadata(SafeFileHandle handle, FileVisibility info)
    {
        File.SetCreationTimeUtc(handle, DateTime.FromFileTimeUtc(info.CreationTime));
        File.SetLastWriteTimeUtc(handle, DateTime.FromFileTimeUtc(info.LastWriteTime));
        FileAttributes flags = info.Attributes & ~FileAttributes.Directory;
        File.SetAttributes(handle, flags == 0 ? FileAttributes.Normal : flags);
    }

    private static void WriteImage(SafeFileHandle handle, Image desired)
    {
        RandomAccess.Write(handle, desired.Bytes, 0);
        RandomAccess.SetLength(handle, desired.Bytes.Length);
        RandomAccess.FlushToDisk(handle);
        SetMetadata(handle, desired.Info);
    }

    // Existing files stay on their original file object. This preserves ACLs, alternate streams and earlier Hidden records.
    private static void Replace(Image expected, Image desired, Stack<Action> rollback)
    {
        using var parents = FileVisibility.PinParents(expected.Name);
        using var handle = OpenExpected(expected, WriteData, true);
        try { WriteImage(handle, desired); }
        catch(Exception ex)
        {
            // The exclusive writer is still open, so even a partial write can be restored without reopening by name.
            try { WriteImage(handle, expected); }
            catch(Exception failure) { throw new IOException($"{ex.Message}\r\n恢复原文件失败 {expected.Name} {failure.Message}", ex); }
            throw;
        }
        rollback?.Push(() => Replace(desired, expected, null));
    }

    private static void Create(Image item, Stack<Action> rollback, Action<FileVisibility, FileVisibility> rebound)
    {
        using var parents = FileVisibility.PinParents(item.Name);
        bool directory = item.Bytes == null;
        if(directory && !CreateDirectoryW(@"\\?\" + item.Name, IntPtr.Zero)) throw FileVisibility.NativeError();
        using var handle = FileVisibility.Open(item.Name, true, FileShare.Read, DeleteAccess | (directory ? 0 : WriteData),
            directory ? FileMode.Open : FileMode.CreateNew);
        try
        {
            var identity = FileVisibility.Read(handle, item.Name);
            if(directory != identity.Attributes.HasFlag(FileAttributes.Directory)) throw new IOException(Conflict);
            if(directory) SetMetadata(handle, item.Info);
            else WriteImage(handle, item);
            var created = item.At(item.Name);
            created.Info.VolumeSerialNumber = identity.VolumeSerialNumber;
            created.Info.FileId = identity.FileId;
            rollback.Push(() => Remove(created));
            rebound(item.Info, created.Info);
        }
        catch
        {
            // A directory is removed only if still empty. The file handle was obtained with CREATE_NEW.
            DeleteHandle(handle);
            throw;
        }
    }

    private static void Remove(Image expected)
    {
        using var parents = FileVisibility.PinParents(expected.Name);
        using var handle = OpenExpected(expected, DeleteAccess, true);
        DeleteHandle(handle);
    }

    private static void DeleteHandle(SafeFileHandle handle)
    {
        const int fileDispositionInfo = 4;
        var attributes = File.GetAttributes(handle);
        if(attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(handle, FileAttributes.Normal);
        if(SetFileInformationByHandle(handle, fileDispositionInfo, [1], 1)) return;
        var error = FileVisibility.NativeError();
        if(attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(handle, attributes & ~FileAttributes.Directory);
        throw error;
    }

    private static string TemporaryName(string path) => Path.Combine(Path.GetDirectoryName(path), $".Rmemu-{Guid.NewGuid():N}.tmp");

    private static void Rename(Image source, string destination, Stack<Action> rollback)
    {
        using var parents = FileVisibility.PinParents(source.Name);
        using var targetParents = FileVisibility.PinParents(destination);
        using var handle = OpenExpected(source, DeleteAccess);
        // FILE_RENAME_INFO starts with a zero ReplaceIfExists flag and a null RootDirectory. The target can
        // never be overwritten, even if another program creates it after the preflight.
        const int fileRenameInfo = 3;
        int lengthOffset = 2 * IntPtr.Size;
        int nameOffset = lengthOffset + sizeof(int);
        string full = @"\\?\" + destination;
        int size = Encoding.Unicode.GetByteCount(full);
        var buffer = new byte[nameOffset + size + 2];
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(lengthOffset), size);
        Encoding.Unicode.GetBytes(full, buffer.AsSpan(nameOffset));
        if(!SetFileInformationByHandle(handle, fileRenameInfo, buffer, buffer.Length)) throw FileVisibility.NativeError();
        rollback?.Push(() => Rename(source.At(destination), source.Name, null));
    }

    // Keep the original objects until the verified journal is durable. Failure restores them by rename,
    // including the original IDs expected by older v2 entries. Cleanup is nonrecursive and checks every identity.
    private static void StageRemoval(Image source, IEnumerable<Image> children, Stack<Action> rollback, List<Action> cleanup)
    {
        string staged = TemporaryName(source.Name);
        Rename(source, staged, rollback);
        foreach(var child in children)
        {
            var moved = child.At(Path.Combine(staged, Path.GetFileName(child.Name)));
            cleanup.Add(() => Remove(moved));
        }
        cleanup.Add(() => Remove(source.At(staged)));
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateDirectoryW(string path, IntPtr security);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] info, int length);
}
