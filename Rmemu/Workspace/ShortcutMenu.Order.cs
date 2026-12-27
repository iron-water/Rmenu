using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Rmemu.Workspace;

internal static partial class ShortcutMenu
{
    internal static ShortcutMenuPlan PreviewCreateGroup(string name)
    {
        string path = Folder("WinX", name);
        var transaction = new ShortcutTransaction();
        transaction.CreateGroup(path);
        return new(transaction, "新建 Win+X 分组", path, path);
    }

    // File order must match the Win+X inventory, even for unnumbered or non-contiguous names.
    private static string[] OrderedLinks(ShortcutTransaction transaction, string folder) =>
        transaction.Links(folder).OrderDescending(Names).ToArray();

    private static int Prefix(string name, out string suffix)
    {
        int separator = name.IndexOf(" - ", StringComparison.Ordinal);
        if(separator > 0 && separator + 3 < name.Length && int.TryParse(name.AsSpan(0, separator),
            NumberStyles.None, CultureInfo.InvariantCulture, out int number))
        {
            suffix = name[(separator + 3)..];
            return number;
        }
        suffix = name;
        return 0;
    }

    private static string Numbered(int number, int width, string suffix) =>
        number.ToString("D" + width, CultureInfo.InvariantCulture) + " - " + suffix;

    private static string NewWinXName(ShortcutTransaction transaction, string folder, string suffix)
    {
        int max = 0;
        foreach(string path in transaction.Links(folder)) max = Math.Max(max, Prefix(Path.GetFileName(path), out _));
        return Numbered(checked(max + 1), 2, suffix);
    }

    private static void CheckSorting()
    {
        if(!AppConfig.WinXSortable) throw new InvalidOperationException("请先在设置中允许调整 Win+X 顺序。");
    }

    internal static ShortcutMenuPlan PreviewMove(MenuEntry row, bool up)
    {
        CheckSorting();
        var item = new Selection(row);
        if(item.Scene != "WinX" || !item.IsLink) throw new InvalidOperationException("请选择 Win+X 快捷方式。");
        string[] paths = OrderedLinks(item.Transaction, item.DirectoryName);
        int index = Array.IndexOf(paths, item.PathName);
        if(index < 0) throw Changed();
        int next = index + (up ? -1 : 1);
        if(next < 0 || next >= paths.Length) throw new InvalidOperationException("已到达当前分组的边界。");
        (paths[index], paths[next]) = (paths[next], paths[index]);
        return Renumber(item.Transaction, item.DirectoryName, item.Labels, paths, item,
            (up ? "上移 " : "下移 ") + item.Name);
    }

    internal static ShortcutMenuPlan PreviewSort(string group)
    {
        CheckSorting();
        var transaction = new ShortcutTransaction();
        string folder = Folder("WinX", group);
        string[] paths = OrderedLinks(transaction, folder);
        var labels = new DesktopIni(transaction.Read(Path.Combine(folder, Ini)));
        return Renumber(transaction, folder, labels, paths, null, "按当前显示顺序重新编号 " + group);
    }

    // Build the entire permutation before moving a single label. In particular two links may have identical suffixes.
    internal static (string From, string To, string Label)[] OrderChanges(string[] ordered, DesktopIni labels)
    {
        int width = Math.Max(2, ordered.Length.ToString(CultureInfo.InvariantCulture).Length);
        var changes = new List<(string From, string To, string Label)>();
        for(int i = 0; i < ordered.Length; ++i)
        {
            string from = Path.GetFileName(ordered[i]);
            Prefix(from, out string suffix);
            string to = Numbered(ordered.Length - i, width, suffix);
            if(!Names.Equals(from, to)) changes.Add((from, to, labels.Get(from)));
        }
        foreach(var change in changes) labels.Set(change.From, null);
        foreach(var change in changes)
        {
            if(labels.Get(change.To) != null) throw new IOException($"desktop.ini 已包含目标名称 {change.To}。");
            labels.Set(change.To, change.Label);
        }
        return changes.ToArray();
    }

    private static ShortcutMenuPlan Renumber(ShortcutTransaction transaction, string folder, DesktopIni labels,
        string[] paths, Selection selected, string title)
    {
        var changes = OrderChanges(paths, labels);
        if(changes.Length == 0) throw Unchanged();
        string result = selected?.PathName ?? folder;
        foreach(var change in changes)
        {
            string source = Path.Combine(folder, change.From), destination = Path.Combine(folder, change.To);
            transaction.Move(source, destination);
            if(selected?.PathName == source) result = destination;
        }
        WriteLabels(transaction, folder, labels);
        string details = string.Join(Environment.NewLine, changes.Select(change => $"{change.From} → {change.To}"));
        return new(transaction, title, result, $"{folder}\n{details}\n同步移动 desktop.ini 中的名称。", () =>
        {
            CheckSorting();
            selected?.Verify();
        });
    }

    internal static ShortcutMenuPlan PreviewChangeGroup(MenuEntry row, string group)
    {
        var item = new Selection(row);
        if(item.Scene != "WinX" || !item.IsLink) throw new InvalidOperationException("请选择 Win+X 快捷方式。");
        if(Names.Equals(group, item.Group)) throw Unchanged();
        var transaction = item.Transaction;
        string folder = Folder("WinX", group);
        string from = Path.GetFileName(item.PathName);
        Prefix(from, out string suffix);
        string name = NewWinXName(transaction, folder, suffix);
        string destination = Path.Combine(folder, name);
        var labels = new DesktopIni(transaction.Read(Path.Combine(folder, Ini)));
        if(labels.Get(name) != null) throw new IOException($"desktop.ini 已包含目标名称 {name}。");
        transaction.Move(item.PathName, destination);
        labels.Set(name, item.Labels.Get(from));
        item.SetLabel(null);
        WriteLabels(transaction, folder, labels);
        return item.Plan("移动到 Win+X 分组 " + group, destination,
            $"{item.PathName}\n→ {destination}\n同步移动两个分组 desktop.ini 中的名称。");
    }
}
