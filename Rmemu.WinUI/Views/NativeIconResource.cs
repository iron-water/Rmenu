using Microsoft.Win32.SafeHandles;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Rmemu.WinUI.Views;

// Return a single ICO frame. Preserve the original PNG alpha or DIB + AND mask for WinUI's icon decoder.
// No COM icon handlers, thumbnail providers, shortcuts, target processes or executable image loads.
internal static class NativeIconResource
{
    private const int GroupIcon = 14, Icon = 3, Header = 6, GroupEntry = 14, FileEntry = 16;
    private const int MaxEntries = 256, MaxFrame = 1024 * 1024, FrameStart = Header + FileEntry;

    internal static byte[] Read(string location, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!ShellLabels.TryParseIcon(location, out string path, out int index)) return null;
        return SourceInspection.WithLocalObject<byte[]>(path, false, token, handle =>
        {
            long length = RandomAccess.GetLength(handle);
            if(length is < FrameStart or > 268435456) return null;
            if(Path.GetExtension(path).Equals(".ico", StringComparison.OrdinalIgnoreCase))
                return index == 0 ? ReadFile(handle, length, token) : null;
            // DATAFILE_EXCLUSIVE | IMAGE_RESOURCE maps resources only. It never runs DllMain or loads imports.
            nint module = LoadLibraryExW(path, 0, 0x40 | 0x20);
            if(module == 0) return null;
            try
            {
                nint group = 0;
                if(index < 0) group = FindResourceW(module, -index, GroupIcon);
                else EnumResourceNamesW(module, GroupIcon, (_, _, name, _) =>
                {
                    if(token.IsCancellationRequested) return false;
                    if(index-- != 0) return true;
                    // Named resources are valid only for the duration of this callback.
                    group = FindResourceW(module, name, GroupIcon);
                    return false;
                }, 0);
                token.ThrowIfCancellationRequested();
                byte[] directory = CopyResource(module, group, Header + MaxEntries * GroupEntry);
                int offset = ChooseFrame(directory, GroupEntry);
                if(offset < 0) return null;
                var entry = directory.AsSpan(offset, GroupEntry);
                int id = ReadUInt16LittleEndian(entry[12..]);
                if(id == 0) return null;
                byte[] frame = CopyResource(module, FindResourceW(module, id, Icon), MaxFrame);
                return SingleFrame(entry, frame);
            }
            finally { FreeLibrary(module); }
        });
    }

    private static byte[] CopyResource(nint module, nint resource, int limit)
    {
        if(resource == 0) return null;
        uint size = SizeofResource(module, resource);
        if(size == 0 || size > limit) return null;
        nint loaded = LoadResource(module, resource);
        if(loaded == 0) return null;
        nint data = LockResource(loaded);
        if(data == 0) return null;
        var copy = new byte[size];
        Marshal.Copy(data, copy, 0, copy.Length);
        return copy;
    }

    private static byte[] ReadFile(SafeFileHandle handle, long length, CancellationToken token)
    {
        using var stream = new FileStream(handle, FileAccess.Read);
        Span<byte> header = stackalloc byte[Header];
        stream.ReadExactly(header);
        int count = ReadUInt16LittleEndian(header[4..]);
        if(count is 0 or > MaxEntries || Header + count * FileEntry > length) return null;
        var directory = new byte[Header + count * FileEntry];
        header.CopyTo(directory);
        stream.ReadExactly(directory.AsSpan(Header));
        int offset = ChooseFrame(directory, FileEntry);
        if(offset < 0) return null;
        var entry = directory.AsSpan(offset, FileEntry);
        long position = ReadUInt32LittleEndian(entry[12..]);
        int size = ReadInt32LittleEndian(entry[8..]);
        if(position < directory.Length || size is <= 0 or > MaxFrame || position + size > length) return null;
        token.ThrowIfCancellationRequested();
        stream.Position = position;
        var frame = new byte[size];
        stream.ReadExactly(frame);
        return SingleFrame(entry, frame);
    }

    private static int Dimension(byte value) => value == 0 ? 256 : value;

    private static int ChooseFrame(ReadOnlySpan<byte> directory, int stride)
    {
        if(directory.Length < Header || ReadUInt32LittleEndian(directory) != 0x00010000) return -1;
        int count = ReadUInt16LittleEndian(directory[4..]);
        if(count is 0 or > MaxEntries || Header + count * stride > directory.Length) return -1;
        int best = -1, distance = int.MaxValue, depth = -1;
        for(int i = 0; i < count; i++)
        {
            int offset = Header + i * stride;
            var entry = directory.Slice(offset, stride);
            if(ReadInt32LittleEndian(entry[8..]) is <= 0 or > MaxFrame) continue;
            // Prefer a native 48px frame for the 23 DIP view, then the closest frame and highest colour depth.
            int delta = Math.Abs(48 - Dimension(entry[0])) + Math.Abs(48 - Dimension(entry[1]));
            int bits = ReadUInt16LittleEndian(entry[6..]);
            if(delta > distance || delta == distance && bits <= depth) continue;
            (best, distance, depth) = (offset, delta, bits);
        }
        return best;
    }

    private static byte[] SingleFrame(ReadOnlySpan<byte> entry, ReadOnlySpan<byte> frame)
    {
        // Limit both the encoded size and the decoded dimensions before submitting the frame to WIC.
        if(frame.Length < 40 || frame.Length != ReadInt32LittleEndian(entry[8..])) return null;
        int width = Dimension(entry[0]), height = Dimension(entry[1]);
        if(ReadUInt64BigEndian(frame) == 0x89504E470D0A1A0A)
        {
            if(!frame[12..16].SequenceEqual("IHDR"u8) || ReadInt32BigEndian(frame[16..]) != width
                || ReadInt32BigEndian(frame[20..]) != height) return null;
        }
        else if(ReadInt32LittleEndian(frame) is not (40 or 108 or 124) || ReadInt32LittleEndian(frame[4..]) != width
            || ReadInt32LittleEndian(frame[8..]) != height * 2) return null;
        var ico = new byte[FrameStart + frame.Length];
        ico[2] = ico[4] = 1;
        entry[..12].CopyTo(ico.AsSpan(Header));
        ico[Header + 12] = FrameStart;
        frame.CopyTo(ico.AsSpan(FrameStart));
        return ico;
    }

    private delegate bool ResourceName(nint module, nint type, nint name, nint context);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint LoadLibraryExW(string path, nint file, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool FreeLibrary(nint module);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool EnumResourceNamesW(nint module, nint type, ResourceName callback, nint context);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint FindResourceW(nint module, nint name, nint type);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint SizeofResource(nint module, nint resource);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LoadResource(nint module, nint resource);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LockResource(nint resource);
}
