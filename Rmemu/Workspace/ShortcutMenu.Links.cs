using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Rmemu.Workspace;

internal static partial class ShortcutMenu
{
    internal static ShortcutFields ReadFields(byte[] image, string name)
    {
        using var link = OpenLink(image);
        var icon = link.IconLocation;
        return new(name, link.TargetPath, link.Arguments, link.WorkingDirectory,
            icon.IconPath, icon.IconIndex, link.RunAsAdministrator);
    }

    private static ShellLink OpenLink(byte[] image)
    {
        var link = new ShellLink();
        try
        {
            if(image != null) link.LoadImage(image);
            return link;
        }
        catch(Exception ex)
        {
            link.Dispose();
            if(ex is COMException) throw new InvalidDataException("无法读取快捷方式的已保存内容。", ex);
            throw;
        }
    }

    private static string Text(string value)
    {
        if(value is { Length: >= 32767 } || value?.IndexOfAny(['\r', '\n', '\0']) >= 0)
            throw new ArgumentException("快捷方式字段过长，或包含换行符和空字符。");
        return value ?? "";
    }

    private static string LocalPath(string value, bool allowEmpty = true)
    {
        string path = Text(value);
        if(allowEmpty && path.Length == 0) return path;
        if(path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || path[3..].IndexOfAny(['/', ':', '"', '*', '?', '<', '>', '|']) >= 0 || path.Any(char.IsControl)
            || !Names.Equals(Path.GetFullPath(path), path))
            throw new ArgumentException("请输入完整的本机路径，程序参数请单独填写。");
        return path;
    }

    // Change only explicitly edited fields. PIDLs, descriptions on SendTo links, hotkeys and window state survive.
    internal static byte[] RenderLink(ShortcutFields fields, bool winX, byte[] original = null, bool importing = false)
    {
        ArgumentNullException.ThrowIfNull(fields);
        CheckName(fields.Name);
        using var link = OpenLink(original);
        bool newLink = original == null;
        bool targetChanged = newLink || fields.TargetPath != link.TargetPath;
        bool argumentsChanged = (fields.Arguments ?? "") != link.Arguments;
        if(targetChanged) link.TargetPath = LocalPath(fields.TargetPath, false);
        if(argumentsChanged) link.Arguments = Text(fields.Arguments);
        if((fields.WorkingDirectory ?? "") != link.WorkingDirectory) link.WorkingDirectory = LocalPath(fields.WorkingDirectory);
        if((fields.IconPath ?? "") != link.IconPath || fields.IconIndex != link.IconIndex)
            link.IconLocation = new ShellLink.ICONLOCATION { IconPath = LocalPath(fields.IconPath), IconIndex = fields.IconIndex };
        if(fields.RunAsAdministrator != link.RunAsAdministrator) link.RunAsAdministrator = fields.RunAsAdministrator;
        if(winX && fields.Name != link.Description) link.Description = fields.Name;
        byte[] result = link.SaveImage();
        if(winX && (targetChanged || argumentsChanged || importing)) result = PrepareWinX(result);
        VerifyFields(result, fields, winX);
        return result;
    }

    // The existing platform operation accepts only a pathname. Never call it on a live menu file.
    private static byte[] PrepareWinX(byte[] image)
    {
        var stage = Directory.CreateTempSubdirectory("Rmemu.LinkPreview.");
        string path = Path.Combine(stage.FullName, "item.lnk");
        try
        {
            using(var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) output.Write(image);
            WinXHasher.HashLnk(path);
            return File.ReadAllBytes(path);
        }
        finally
        {
            File.Delete(path);
            stage.Delete();
        }
    }

    private static void VerifyFields(byte[] image, ShortcutFields expected, bool winX)
    {
        var current = ReadFields(image, expected.Name);
        if(!Names.Equals(current.TargetPath, expected.TargetPath) || current.Arguments != (expected.Arguments ?? "")
            || !Names.Equals(current.WorkingDirectory, expected.WorkingDirectory ?? "")
            || !Names.Equals(current.IconPath, expected.IconPath ?? "") || current.IconIndex != expected.IconIndex
            || current.RunAsAdministrator != expected.RunAsAdministrator)
            throw new IOException("快捷方式字段回读不一致，无法保存。");
        if(!winX) return;
        using var link = OpenLink(image);
        if(link.Description != expected.Name) throw new IOException("Win+X 快捷方式说明回读不一致。");
    }

    private static void VerifyLink(string path, ShortcutFields expected, bool winX, bool verifyName)
    {
        var transaction = new ShortcutTransaction();
        VerifyFields(transaction.Read(path) ?? throw Changed(), expected, winX);
        if(verifyName) VerifyLabel(transaction, path, expected.Name);
    }

    private static void VerifyLabel(ShortcutTransaction transaction, string path, string name)
    {
        var labels = new DesktopIni(transaction.Read(DesktopIni.GetDesktopIniPath(path)));
        if(labels.Get(Path.GetFileName(path)) != name) throw new IOException("菜单项显示名称回读不一致。");
    }

    private static string Details(ShortcutFields fields) =>
        $"{fields.Name}\n目标　{fields.TargetPath}\n参数　{fields.Arguments}\n起始位置　{fields.WorkingDirectory}\n" +
        $"图标　{fields.IconPath},{fields.IconIndex}\n以管理员身份运行　{(fields.RunAsAdministrator ? "是" : "否")}";

    private static string LinkName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string stem = new string(value.Where(c => !invalid.Contains(c) && c != '=').ToArray()).TrimStart(';', '#', '[', ' ').TrimEnd(' ', '.');
        return (stem.Length == 0 ? "Shortcut" : stem) + ".lnk";
    }

    private static byte[] ReadSource(string path)
    {
        var file = SourceInspection.CheckLocalFile(path, default);
        if(file.Length > 1024 * 1024) throw new InvalidDataException("快捷方式或模板文件超过 1 MiB。");
        using var input = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        if(input.Length > 1024 * 1024) throw new InvalidDataException("快捷方式或模板文件超过 1 MiB。");
        byte[] image = new byte[input.Length];
        input.ReadExactly(image);
        return image;
    }

    internal static ShortcutMenuPlan PreviewCreate(string scene, string group, ShortcutFields fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        string folder = Folder(scene, group);
        CheckName(fields.Name);
        var transaction = new ShortcutTransaction();
        var labels = new DesktopIni(transaction.Read(Path.Combine(folder, Ini)));
        bool winX = scene == "WinX";
        string target = LocalPath(fields.TargetPath, false);
        string name = winX ? NewWinXName(transaction, folder, LinkName(Path.GetFileNameWithoutExtension(target))) : LinkName(fields.Name);
        string path = Path.Combine(folder, name);
        if(transaction.Read(path) != null || labels.Get(name) != null) throw new IOException($"同名菜单项已存在，请更换名称。\n{path}");
        byte[] source = null;
        if(Names.Equals(Path.GetExtension(target), ".lnk"))
        {
            source = ReadSource(target);
            var imported = ReadFields(source, fields.Name);
            fields = imported with
            {
                Arguments = string.IsNullOrEmpty(fields.Arguments) ? imported.Arguments : fields.Arguments,
                WorkingDirectory = string.IsNullOrEmpty(fields.WorkingDirectory) ? imported.WorkingDirectory : fields.WorkingDirectory,
                IconPath = string.IsNullOrEmpty(fields.IconPath) ? imported.IconPath : fields.IconPath,
                IconIndex = string.IsNullOrEmpty(fields.IconPath) ? imported.IconIndex : fields.IconIndex,
                RunAsAdministrator = imported.RunAsAdministrator || fields.RunAsAdministrator
            };
        }
        byte[] image = RenderLink(fields, winX, source, importing: source != null);
        transaction.Write(path, image);
        labels.Set(name, fields.Name);
        WriteLabels(transaction, folder, labels);
        string import = source == null ? "" : $"导入　{target}\n";
        return new(transaction, "新建快捷方式", path, $"{path}\n{import}{Details(fields)}\n同步更新 desktop.ini。", () =>
        {
            if(source != null && !source.AsSpan().SequenceEqual(ReadSource(target))) throw Changed();
        }, () => VerifyLink(path, fields, winX, true));
    }

    internal static ShortcutMenuPlan PreviewEdit(MenuEntry row, ShortcutFields fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var item = new Selection(row);
        if(!item.IsLink) throw new InvalidOperationException("请选择快捷方式。");
        var previous = ReadFields(item.Image, item.Name);
        if(previous == fields) throw Unchanged();
        bool winX = item.Scene == "WinX", rename = previous.Name != fields.Name;
        if(!winX && previous with { Name = fields.Name } == fields) return PreviewRename(row, fields.Name);
        byte[] image = RenderLink(fields, winX, item.Image);
        item.Transaction.Write(item.PathName, image);
        if(rename) item.SetLabel(fields.Name);
        return item.Plan("编辑快捷方式", item.PathName,
            $"{item.PathName}\n\n原设置\n{Details(previous)}\n\n新设置\n{Details(fields)}" + (rename ? "\n同步更新 desktop.ini。" : ""),
            () => VerifyLink(item.PathName, fields, winX, rename));
    }
}
