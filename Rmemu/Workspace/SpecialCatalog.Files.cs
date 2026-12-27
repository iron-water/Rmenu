using Rmemu.Methods;
using Rmemu.Platform;
using System.Runtime.InteropServices;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rmemu.Workspace;

internal static partial class SpecialCatalog
{
    private sealed record FileTarget(FileVisibility Snapshot, string Scene, string Name, string LocalizedName) : SpecialTarget;

    internal static bool IsMenuFile(MenuEntry row) => row is { Action: "special", Target: null, ReadOnlyReason: null,
        Payload: FileTarget file } && row.Source == file.Snapshot.Path && row.Id == "special:" + row.Source
        && row.Title == file.Name && row.Enabled == file.Snapshot.Visible;

    internal static (FileVisibility File, string Scene, string LocalizedName) MenuFile(MenuEntry row)
    {
        if(!IsMenuFile(row)) throw new InvalidOperationException(row?.ReadOnlyReason ?? "请选择可修改的个人菜单项。");
        var file = (FileTarget)row.Payload;
        if(!file.Snapshot.Matches(true)) throw Changed();
        return (file.Snapshot.Copy(), file.Scene, file.LocalizedName);
    }

    private static MenuEntry VisibilityRow(string path, string title, string subtitle, FileAttributes attributes,
        string scene, string localized = null)
    {
        string reason;
        if(ChangeHistory.IsElevated) reason = "请在普通用户窗口修改个人菜单的隐藏属性。";
        else try
        {
            var file = FileVisibility.Capture(path);
            return Row(path, title, subtitle, path, file.Visible, new FileTarget(file, scene, title, localized));
        }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { reason = ex.Message; }
        return Row(path, title, subtitle, path, (attributes & FileAttributes.Hidden) == 0, reason: reason);
    }

    internal static string MenuFolder(string scene) => ShortcutTransaction.MenuFolder(scene);

    private static void LoadSendTo(List<MenuEntry> rows, CancellationToken token)
    {
        string root = MenuFolder("SendTo");
        if(Directory.Exists(root))
        {
            using var pinned = FileVisibility.PinParents(Path.Combine(root, "desktop.ini"));
            foreach(string path in Directory.EnumerateFileSystemEntries(root))
            {
                token.ThrowIfCancellationRequested();
                if(Names.Equals(Path.GetFileName(path), "desktop.ini")) continue;
                ReadItem(rows, path, () => rows.Add(FileRow(path, "SendTo", "SendTo")));
            }
            rows.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Title, b.Title));
        }
        if(ShortcutTransaction.TestRoot != null) return;
        AddPolicy(rows, ShellLabels.Resolve("@shell32.dll,-9309") ?? "在发送到菜单中显示驱动器",
            ExplorerPolicies, "NoDrivesInSendToMenu");
        AddPolicy(rows, AppString.Other.BuildSendtoMenu ?? "快速构建发送到子菜单", @"Software\Microsoft\Windows\CurrentVersion\Explorer", "DelaySendToMenuBuild");
    }

    private static void LoadWinX(List<MenuEntry> rows, CancellationToken token)
    {
        string root = MenuFolder("WinX");
        if(!Directory.Exists(root)) return;
        using var pinned = FileVisibility.PinParents(Path.Combine(root, "desktop.ini"));
        // Only order the displayed paths. Renumbering links on disk also changes their desktop.ini entries.
        foreach(string group in Directory.EnumerateDirectories(root).OrderDescending(Names))
        {
            token.ThrowIfCancellationRequested();
            ReadItem(rows, group, () =>
            {
                string name = Path.GetFileName(group);
                FileAttributes attributes = File.GetAttributes(group);
                bool linked = (attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0;
                rows.Add(linked ? Row(group, name, "Win+X", group, null, reason: "分组目录是重解析点或离线目录，未遍历其目标。")
                    : VisibilityRow(group, name, "Win+X", attributes, "WinX"));
                if(linked) return;
                using var pinnedGroup = FileVisibility.PinParents(Path.Combine(group, "desktop.ini"));
                foreach(string path in Directory.EnumerateFiles(group, "*.lnk").OrderDescending(Names))
                {
                    token.ThrowIfCancellationRequested();
                    ReadItem(rows, path, () => rows.Add(FileRow(path, "WinX", name)));
                }
            });
        }
    }

    private static MenuEntry FileRow(string path, string scene, string group)
    {
        FileAttributes attributes = File.GetAttributes(path);
        string localized = null, title = null;
        try { localized = DesktopIni.GetLocalizedFileNames(path); }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { }
        // Win+X prefers the description stored in the link. Never resolve the target during inventory.
        if(scene == "WinX" && (attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0)
        {
            try
            {
                using var link = new ShellLink();
                link.Load(path);
                title = link.Description.Trim();
            }
            catch(Exception ex) when(ex is COMException || ShellCatalog.IsReadError(ex)) { }
        }
        if(string.IsNullOrWhiteSpace(title)) title = DesktopIni.Display(localized);
        if(string.IsNullOrWhiteSpace(title)) title = (attributes & FileAttributes.Directory) != 0
            ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        if(string.IsNullOrWhiteSpace(title)) title = Path.GetFileName(path);
        var row = VisibilityRow(path, title, group + " · " + Path.GetFileName(path), attributes, scene, localized);
        return scene == "SendTo" && FileVisibility.IsRecipient(path) && !attributes.HasFlag(FileAttributes.Directory)
            ? row with { IconLocation = RecipientIcon.Read(path)?.Location } : row;
    }
}
