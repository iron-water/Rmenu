using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Rmemu.Workspace;

internal static partial class ShortcutMenu
{
    [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool GetDefaultUserProfileDirectoryW(StringBuilder directory, ref int length);

    private static string TemplateFolder(string scene, string group)
    {
        string profile;
        if(ShortcutTransaction.TestRoot is string root) profile = Path.Combine(root, "Default");
        else
        {
            var buffer = new StringBuilder(32768);
            int capacity = buffer.Capacity;
            if(!GetDefaultUserProfileDirectoryW(buffer, ref capacity)) throw new IOException("无法定位默认用户目录。");
            profile = buffer.ToString();
        }
        string folder = Path.Combine(profile, "AppData", scene == "WinX" ? "Local" : "Roaming", @"Microsoft\Windows", scene);
        return scene == "WinX" ? Path.Combine(folder, GroupName(group)) : folder;
    }

    private sealed record Template(byte[] Image, FileAttributes Attributes);

    private static Dictionary<string, Template> Templates(string folder, bool sendTo)
    {
        CheckDirectory(folder);
        using var pinned = FileVisibility.PinParents(Path.Combine(folder, Ini));
        var result = new Dictionary<string, Template>(Names);
        long bytes = 0;
        foreach(string path in Directory.EnumerateFiles(folder))
        {
            string name = Path.GetFileName(path);
            if(!Names.Equals(name, Ini) && !Names.Equals(Path.GetExtension(name), ".lnk")
                && !(sendTo && FileVisibility.IsRecipient(name))) continue;
            var image = ReadSource(path);
            if(result.Count >= 256 || (bytes += image.Length) > 8 * 1024 * 1024)
                throw new InvalidDataException("默认菜单文件超过快照上限。");
            result.Add(name, new Template(image, File.GetAttributes(path)));
        }
        if(!result.Keys.Any(name => !Names.Equals(name, Ini))) throw new InvalidDataException("未找到可还原的默认菜单项。");
        return result;
    }

    internal static ShortcutMenuPlan PreviewRestore(string scene, string group = null)
    {
        string folder = Folder(scene, group);
        if(scene == "WinX") FileVisibility.CheckPath(folder, shortcut: true);
        string templateFolder = TemplateFolder(scene, group);
        bool sendTo = scene == "SendTo";
        var templates = Templates(templateFolder, sendTo);
        var transaction = new ShortcutTransaction();
        string[] files = transaction.Files(folder);
        var labels = new DesktopIni(transaction.Read(Path.Combine(folder, Ini)));
        var defaults = new DesktopIni(templates.GetValueOrDefault(Ini)?.Image);
        var changes = new List<string>();
        foreach(string path in files)
        {
            string name = Path.GetFileName(path);
            if(Names.Equals(name, Ini) || templates.ContainsKey(name) || FileVisibility.IsRecipient(name)) continue;
            transaction.Delete(path);
            labels.Set(name, null);
            changes.Add("删除　" + name);
        }
        foreach(var (name, template) in templates.OrderBy(entry => entry.Key, Names))
        {
            if(Names.Equals(name, Ini)) continue;
            string path = Path.Combine(folder, name);
            byte[] current = transaction.Read(path);
            bool recipient = FileVisibility.IsRecipient(name);
            if(current == null || !recipient && (!current.AsSpan().SequenceEqual(template.Image)
                || template.Attributes != transaction.Attributes(path)))
            {
                transaction.Write(path, template.Image, template.Attributes);
                changes.Add((current == null ? "补充　" : "替换　") + name);
            }
            string value = defaults.Get(name);
            if(value == labels.Get(name)) continue;
            labels.Set(name, value);
            changes.Add($"默认显示名称　{name} → {value ?? "（使用文件名）"}");
        }
        if(changes.Count == 0) throw Unchanged();
        WriteLabels(transaction, folder, labels);
        string scope = sendTo ? "保留已有的非快捷方式文件、子目录及无关的 desktop.ini 设置。" : "保留其他文件和无关的 desktop.ini 设置。";
        string details = $"{templateFolder}\n→ {folder}\n{scope}\n" + string.Join(Environment.NewLine, changes);
        return new(transaction, sendTo ? "还原发送到菜单" : "还原 Win+X 分组 " + group, folder, details, () =>
        {
            var latest = Templates(templateFolder, sendTo);
            if(latest.Count != templates.Count || templates.Any(pair => !latest.TryGetValue(pair.Key, out var other)
                || pair.Value.Attributes != other.Attributes || !pair.Value.Image.AsSpan().SequenceEqual(other.Image))) throw Changed();
        });
    }
}
