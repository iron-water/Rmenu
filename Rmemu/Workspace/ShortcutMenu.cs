using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rmemu.Workspace;

internal sealed record ShortcutFields(string Name, string TargetPath, string Arguments = "", string WorkingDirectory = "",
    string IconPath = "", int IconIndex = 0, bool RunAsAdministrator = false);

internal sealed record ShortcutInfo(string Scene, string Group, string Name, bool IsGroup, bool IsLink,
    ShortcutFields Fields, bool CanMoveUp, bool CanMoveDown);

/// <summary>The preview and the commit share the same captured files. A failed confirmation requires a new preview.</summary>
internal sealed class ShortcutMenuPlan
{
    private readonly string description;
    private readonly Action check, verify;
    private ShortcutTransaction pending;
    internal string Preview { get; }
    internal string ResultPath { get; }

    internal ShortcutMenuPlan(ShortcutTransaction transaction, string description, string resultPath, string details,
        Action check = null, Action verify = null)
    {
        pending = transaction;
        this.description = description;
        this.check = check;
        this.verify = verify;
        Preview = description + Environment.NewLine + details;
        ResultPath = resultPath;
    }

    internal void Apply()
    {
        var transaction = Interlocked.Exchange(ref pending, null) ?? throw new InvalidOperationException("请重新预览此操作。");
        check?.Invoke();
        if(!transaction.TryCommit(description, out string error, verify)) throw new IOException(error);
    }
}

internal static partial class ShortcutMenu
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private const string Ini = "desktop.ini";
    private static IOException Changed() => new("菜单已发生变化，请刷新后重新预览。");
    private static InvalidOperationException Unchanged() => new("没有需要保存的修改。");
    internal static bool CanManage(MenuEntry row) => SpecialCatalog.IsMenuFile(row);

    private static void CheckUser()
    {
        if(ChangeHistory.IsElevated) throw new InvalidOperationException("请在普通用户窗口中管理个人菜单。");
    }

    private static string CheckName(string value)
    {
        if(string.IsNullOrWhiteSpace(value) || value.Length > 255 || value != value.Trim() || value.Any(char.IsControl))
            throw new ArgumentException("请填写不含首尾空格和控制字符的名称，最多 255 个字符。");
        return value;
    }

    private static string GroupName(string name)
    {
        CheckName(name);
        if(name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || Names.Equals(name, Ini))
            throw new ArgumentException("请填写有效的 Win+X 分组名称。");
        return name;
    }

    internal static IReadOnlyList<string> Groups()
    {
        string root = SpecialCatalog.MenuFolder("WinX");
        if(!Directory.Exists(root)) return [];
        CheckDirectory(root);
        return Directory.EnumerateDirectories(root)
            .Where(path => (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0)
            .Select(Path.GetFileName).OrderDescending(Names).ToArray();
    }

    private static string Folder(string scene, string group)
    {
        CheckUser();
        string root = SpecialCatalog.MenuFolder(scene);
        if(scene == "SendTo" && !string.IsNullOrEmpty(group)) throw new ArgumentException("发送到菜单不包含 Win+X 分组。");
        return scene == "WinX" ? Path.Combine(root, GroupName(group)) : root;
    }

    private static void CheckDirectory(string path)
    {
        if(!Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || new DriveInfo(path[..3]).DriveType != DriveType.Fixed)
            throw new IOException("仅支持本机固定磁盘上的菜单目录。");
        for(int i = 3; i <= path.Length; ++i)
        {
            if(i != path.Length && path[i] != '\\') continue;
            var attributes = File.GetAttributes(path[..i]);
            if((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) != FileAttributes.Directory)
                throw new IOException("目录包含重解析点或离线标记。");
        }
    }

    private sealed class Selection
    {
        internal readonly ShortcutTransaction Transaction = new();
        internal readonly string Scene, PathName, Name, Group, DirectoryName;
        internal readonly bool IsGroup, IsLink;
        internal readonly FileVisibility File;
        internal readonly DesktopIni Labels;
        internal readonly byte[] Image;

        internal Selection(MenuEntry row)
        {
            CheckUser();
            var (file, scene, localized) = SpecialCatalog.MenuFile(row);
            File = file;
            Scene = scene;
            PathName = File.Path;
            Name = row.Title;
            bool folder = File.Attributes.HasFlag(FileAttributes.Directory);
            IsGroup = Scene == "WinX" && folder;
            IsLink = !folder && Names.Equals(Path.GetExtension(PathName), ".lnk");
            DirectoryName = IsGroup ? PathName : Path.GetDirectoryName(PathName);
            Group = Scene == "WinX" ? Path.GetFileName(DirectoryName) : null;
            if(DirectoryName != Folder(Scene, Group)) throw Changed();
            if(IsGroup) return;
            if(IsLink || (!folder && FileVisibility.IsRecipient(PathName))) Image = Transaction.Read(PathName) ?? throw Changed();
            Labels = new DesktopIni(Transaction.Read(Path.Combine(DirectoryName, Ini)));
            if((Labels.Get(Path.GetFileName(PathName)) ?? "") != (localized ?? "")) throw Changed();
            Verify();
        }

        internal void Verify()
        {
            if(!File.Matches(true)) throw Changed();
        }

        internal void SetLabel(string name)
        {
            Labels.Set(Path.GetFileName(PathName), name);
            WriteLabels(Transaction, DirectoryName, Labels);
        }

        internal ShortcutMenuPlan Plan(string title, string result, string details, Action verify = null)
            => new(Transaction, title, result, details, Verify, verify);
    }

    internal static ShortcutInfo Inspect(MenuEntry row)
    {
        var item = new Selection(row);
        bool up = false, down = false;
        if(item.Scene == "WinX" && item.IsLink && AppConfig.WinXSortable)
        {
            string[] paths = OrderedLinks(item.Transaction, item.DirectoryName);
            int index = Array.IndexOf(paths, item.PathName);
            if(index < 0) throw Changed();
            up = index != 0;
            down = index < paths.Length - 1;
        }
        return new(item.Scene, item.Group, item.Name, item.IsGroup, item.IsLink,
            item.IsLink ? ReadFields(item.Image, item.Name) : null, up, down);
    }

    private static void WriteLabels(ShortcutTransaction transaction, string directory, DesktopIni labels)
    {
        string path = Path.Combine(directory, Ini);
        byte[] before = transaction.Read(path);
        byte[] after = labels.Image();
        if(before == null && after.Length == 2 || before.AsSpan().SequenceEqual(after)) return;
        transaction.Write(path, after);
    }

    internal static ShortcutMenuPlan PreviewRename(MenuEntry row, string name)
    {
        var item = new Selection(row);
        if(CheckName(name) == item.Name) throw Unchanged();
        if(item.IsGroup)
        {
            string destination = Folder("WinX", name);
            if(Names.Equals(destination, item.PathName)) throw Unchanged();
            item.Transaction.Move(item.PathName, destination);
            return item.Plan("重命名 Win+X 分组", destination, $"{item.PathName}\n→ {destination}");
        }
        ShortcutFields fields = null;
        if(item.Scene == "WinX")
        {
            fields = ReadFields(item.Image, name);
            item.Transaction.Write(item.PathName, RenderLink(fields, true, item.Image));
        }
        item.SetLabel(name);
        return item.Plan("修改菜单显示名称", item.PathName, $"{item.PathName}\n{item.Name} → {name}\n{Path.Combine(item.DirectoryName, Ini)}", () =>
        {
            if(fields != null) VerifyLink(item.PathName, fields, true, true);
            else VerifyLabel(new ShortcutTransaction(), item.PathName, name);
        });
    }

    internal static ShortcutMenuPlan PreviewDelete(MenuEntry row)
    {
        var item = new Selection(row);
        if(item.IsGroup)
        {
            string files = string.Join(Environment.NewLine, item.Transaction.Files(item.PathName).Select(Path.GetFileName));
            item.Transaction.Delete(item.PathName);
            return item.Plan("删除 Win+X 分组及其中的快捷方式", null, $"{item.PathName}\n{files}");
        }
        if(item.Image == null) throw new InvalidOperationException("此类型的发送到项目仅可修改显示名称和可见性。");
        item.Transaction.Delete(item.PathName);
        item.SetLabel(null);
        return item.Plan("删除菜单项", null, $"{item.Name}\n{item.PathName}\n同时清除 desktop.ini 中对应的名称。");
    }
}
