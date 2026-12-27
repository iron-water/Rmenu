using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kind = Rmemu.Workspace.FileVisibility.Kind;

namespace Rmemu.Workspace;

// One preview is one transaction. No caller-provided path is used before checking the profile boundary.
internal sealed partial class ShortcutTransaction
{
    private const int MaxFiles = 256, MaxBytes = 1024 * 1024, MaxTotal = 8 * MaxBytes;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private const string Conflict = "菜单文件或分组已更改，请刷新后再试。";
    private const string Limit = "快捷方式快照超过限制（256 个文件，单个 1 MiB，合计 8 MiB）。";
    private const string Invalid = "快捷方式操作的路径、内容或类型不受支持。";
    private const string Exists = "目标已存在，未覆盖同名文件或分组。";

    internal static string TestRoot => FileVisibility.TestRoot;
    internal static string MenuFolder(string scene) => FileVisibility.MenuFolder(scene);
    internal static void WithTestRoot(string root, Action run) => FileVisibility.WithTestRoot(root, run);

    private readonly Dictionary<string, Image> captured = new(Names);
    private readonly Dictionary<string, string[]> listings = new(Names);
    private readonly List<Change> edits = new();
    private Change group;
    private long budget;
    private bool submitted;

    private static Kind Check(string path) => FileVisibility.CheckPath(path, shortcut: true);

    private static void RequireUser()
    {
        if(ChangeHistory.IsElevated) throw new InvalidOperationException("请在普通用户窗口修改个人菜单文件。");
    }

    private void Count(int bytes)
    {
        if(bytes > MaxBytes || (budget += bytes) > MaxTotal) throw new InvalidDataException(Limit);
    }

    private Image Capture(string path)
    {
        RequireUser();
        if(captured.TryGetValue(path, out var value)) return value;
        if(captured.Count >= MaxFiles * 2 + 2) throw new InvalidDataException(Limit);
        value = Snapshot(path);
        Count(value?.Bytes?.Length ?? 0);
        captured.Add(path, value);
        return value;
    }

    internal byte[] Read(string path)
    {
        if(Check(path) == Kind.Group) throw new InvalidDataException(Invalid);
        return Capture(path)?.Bytes.ToArray();
    }

    internal FileAttributes? Attributes(string path) => Capture(path)?.Info.Attributes;

    internal string[] Links(string groupPath) => Files(groupPath).Where(path => Check(path) == Kind.Link).ToArray();

    internal string[] Files(string groupPath)
    {
        RequireUser();
        if(!listings.TryGetValue(groupPath, out var files))
        {
            files = Enumerate(groupPath, false);
            listings.Add(groupPath, files);
            foreach(string path in files) if(Capture(path) == null) throw new IOException(Conflict);
        }
        return files.ToArray();
    }

    private static string[] Enumerate(string directory, bool wholeGroup)
    {
        bool sendTo = directory == MenuFolder("SendTo");
        if(!sendTo && Check(directory) != Kind.Group) throw new InvalidDataException(Invalid);
        // Pin the directory itself as well as its ancestors before the first enumeration.
        using var parents = FileVisibility.PinParents(Path.Combine(directory, "desktop.ini"));
        var result = new List<string>();
        foreach(string path in Directory.EnumerateFileSystemEntries(directory))
        {
            string name = Path.GetFileName(path);
            if(!wholeGroup && !(name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                || Names.Equals(name, "desktop.ini") || sendTo && FileVisibility.IsRecipient(name))) continue;
            Check(path);
            if(result.Count >= MaxFiles) throw new InvalidDataException(Limit);
            result.Add(path);
        }
        result.Sort(Names);
        return result.ToArray();
    }

    private void Add(Image before, Image after)
    {
        if(edits.Count >= MaxFiles) throw new InvalidDataException(Limit);
        Count(after?.Bytes?.Length ?? 0);
        edits.Add(new Change(before, after));
    }

    internal void Write(string path, byte[] data, FileAttributes? attributes = null)
    {
        Kind kind = Check(path);
        if(kind == Kind.Group || data == null || group != null) throw new InvalidDataException(Invalid);
        if(data.Length > MaxBytes) throw new InvalidDataException(Limit);
        bool known = captured.ContainsKey(path);
        Image current = Capture(path);
        if(current != null && (!known || kind == Kind.Recipient)) throw new IOException(Exists);
        FileAttributes flags = attributes ?? current?.Info.Attributes ?? FileAttributes.Archive;
        if(kind == Kind.Ini) flags = (flags & ~FileAttributes.Normal) | FileAttributes.Hidden | FileAttributes.System;
        if(current != null && current.Info.Attributes == flags && data.AsSpan().SequenceEqual(current.Bytes)) return;
        var info = current?.Info.Copy() ?? NewInfo(path);
        info.LastWriteTime = DateTime.UtcNow.ToFileTimeUtc();
        info.Length = data.Length;
        info.Attributes = flags;
        Add(current, new Image(info, data.ToArray()));
    }

    private static FileVisibility NewInfo(string path)
    {
        long now = DateTime.UtcNow.ToFileTimeUtc();
        return new FileVisibility { Path = path, CreationTime = now, LastWriteTime = now, Length = 0 };
    }

    internal void Delete(string path)
    {
        if(Check(path) == Kind.Group) { PlanGroup(path, null); return; }
        if(group != null) throw new InvalidDataException(Invalid);
        Add(Capture(path) ?? throw new IOException(Conflict), null);
    }

    // Moves describe a simultaneous permutation. An occupied destination must itself be a source in this batch.
    internal void Move(string source, string destination)
    {
        Kind kind = Check(source);
        if(kind != Check(destination) || Names.Equals(source, destination)) throw new InvalidDataException(Invalid);
        if(kind == Kind.Group) { PlanGroup(source, destination); return; }
        if(kind != Kind.Link || group != null) throw new InvalidDataException(Invalid);
        Image from = Capture(source) ?? throw new IOException(Conflict);
        Capture(destination);
        Add(from, from.At(destination));
    }

    internal void CreateGroup(string path)
    {
        if(Check(path) != Kind.Group || edits.Count != 0 || group != null) throw new InvalidDataException(Invalid);
        if(Capture(path) != null) throw new IOException(Exists);
        var info = NewInfo(path);
        info.Attributes = FileAttributes.Directory | FileAttributes.ReadOnly;
        group = new Change(null, new Image(info, null));
        var ini = NewInfo(Path.Combine(path, "desktop.ini"));
        ini.Attributes = FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive;
        ini.Length = 2;
        Add(null, new Image(ini, [0xff, 0xfe]));
    }

    private void PlanGroup(string path, string destination)
    {
        if(group != null || edits.Count != 0) throw new InvalidDataException(Invalid);
        Image from = Capture(path) ?? throw new IOException(Conflict);
        if(destination != null && Capture(destination) != null) throw new IOException(Exists);
        group = new Change(from, destination == null ? null : from.At(destination));
        foreach(string file in Enumerate(path, true))
        {
            var item = Capture(file) ?? throw new IOException(Conflict);
            Add(item, destination == null ? null : item.At(Path.Combine(destination, Path.GetFileName(file))));
        }
    }

    private void VerifyPreview()
    {
        foreach(var pair in listings)
            if(!pair.Value.SequenceEqual(Enumerate(pair.Key, false))) throw new IOException(Conflict);
        foreach(var pair in captured)
            if(!Same(pair.Value, Snapshot(pair.Key))) throw new IOException(Conflict);
    }

    internal bool TryCommit(string description, out string error, Action verify = null)
    {
        if(submitted) { error = Conflict; return false; }
        submitted = true;
        return ChangeHistory.TryApplyShortcuts(new Batch(group, edits.ToArray()), description, VerifyPreview, verify, out error);
    }
}
