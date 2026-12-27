using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rmemu.Workspace;

internal static partial class SpecialCatalog
{
    private sealed record FileTarget(FileVisibility Snapshot) : SpecialTarget;

    private static MenuEntry VisibilityRow(string path, string title, string subtitle, FileAttributes attributes)
    {
        string reason;
        if(ChangeHistory.IsElevated) reason = "请在普通用户窗口修改个人菜单的隐藏属性。";
        else try
        {
            var file = FileVisibility.Capture(path);
            return Row(path, title, subtitle, path, file.Visible, new FileTarget(file));
        }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { reason = ex.Message; }
        return Row(path, title, subtitle, path, (attributes & FileAttributes.Hidden) == 0, reason: reason);
    }

    internal static string MenuFolder(string scene)
    {
        var folder = scene switch
        {
            "SendTo" => Environment.SpecialFolder.ApplicationData,
            "WinX" => Environment.SpecialFolder.LocalApplicationData,
            _ => throw new ArgumentOutOfRangeException(nameof(scene))
        };
        string profile = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        if(!Path.IsPathFullyQualified(profile)) throw new DirectoryNotFoundException(scene);
        return Path.Combine(profile, @"Microsoft\Windows", scene);
    }

    private static void LoadSendTo(List<MenuEntry> rows, CancellationToken token)
    {
        string root = MenuFolder("SendTo");
        if(Directory.Exists(root))
        {
            foreach(string path in Directory.EnumerateFileSystemEntries(root))
            {
                token.ThrowIfCancellationRequested();
                if(Names.Equals(Path.GetFileName(path), "desktop.ini")) continue;
                ReadItem(rows, path, () => rows.Add(FileRow(path, "SendTo")));
            }
            rows.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Title, b.Title));
        }
        AddPolicy(rows, ShellLabels.Resolve("@shell32.dll,-9309") ?? "在发送到菜单中显示驱动器",
            ExplorerPolicies, "NoDrivesInSendToMenu");
        AddPolicy(rows, AppString.Other.BuildSendtoMenu ?? "快速构建发送到子菜单", @"Software\Microsoft\Windows\CurrentVersion\Explorer", "DelaySendToMenuBuild");
    }

    private static void LoadWinX(List<MenuEntry> rows, CancellationToken token)
    {
        string root = MenuFolder("WinX");
        if(!Directory.Exists(root)) return;
        // Only order the displayed paths. Renumbering links on disk also changes their desktop.ini entries.
        foreach(string group in Directory.EnumerateDirectories(root).OrderDescending(Names))
        {
            token.ThrowIfCancellationRequested();
            ReadItem(rows, group, () =>
            {
                string name = Path.GetFileName(group);
                FileAttributes attributes = File.GetAttributes(group);
                bool linked = (attributes & FileAttributes.ReparsePoint) != 0;
                rows.Add(linked ? Row(group, name, "Win+X", group, null, reason: "分组目录是重解析点，未遍历其目标。")
                    : VisibilityRow(group, name, "Win+X", attributes));
                if(linked) return;
                foreach(string path in Directory.EnumerateFiles(group, "*.lnk").OrderDescending(Names))
                {
                    token.ThrowIfCancellationRequested();
                    ReadItem(rows, path, () => rows.Add(FileRow(path, name)));
                }
            });
        }
    }

    private static MenuEntry FileRow(string path, string group)
    {
        FileAttributes attributes = File.GetAttributes(path);
        string title = null;
        // ShellLink.Load requests STGM_READWRITE. Use only the localized label and filename for inventory.
        try { title = DesktopIni.GetLocalizedFileNames(path, true); }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { }
        if(string.IsNullOrWhiteSpace(title)) title = (attributes & FileAttributes.Directory) != 0
            ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        if(string.IsNullOrWhiteSpace(title)) title = Path.GetFileName(path);
        return VisibilityRow(path, title, group + " · " + Path.GetFileName(path), attributes);
    }
}
