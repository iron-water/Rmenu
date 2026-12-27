using Microsoft.Win32.SafeHandles;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

internal static class SourceActions
{
    internal static async Task AppendAsync(StackPanel panel, MenuEntry entry, CancellationToken token)
    {
        if(token.IsCancellationRequested) return;
        SourceInspection source;
        try { source = await Task.Run(() => SourceInspection.Read(entry, token), token); }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { return; }
        catch(Exception ex)
        {
            if(!token.IsCancellationRequested) panel.Children.Add(Plain(Pick("读取来源失败", "Could not inspect source") + "\n" + ex.Message));
            return;
        }
        if(token.IsCancellationRequested) return;

        void Detail(string heading, string value)
        {
            if(string.IsNullOrWhiteSpace(value)) return;
            panel.Children.Add(Plain(heading + "\n" + value));
        }

        Detail(Pick("注册命令行（仅显示原文）", "Registered command line (literal text)"), source.Command);
        if(source.ClassId is Guid id && entry.Payload is not ModernExtensionEntry) Detail("CLSID", id.ToString("B"));
        if(source.Modules.Count > 0)
            Detail(Pick("已注册的 COM 服务器", "Registered COM servers"), string.Join("\n", source.Modules));
        if(!string.Equals(entry.Source, source.Registration, StringComparison.OrdinalIgnoreCase))
            Detail(Pick("注册位置", "Registration"), source.Registration);
        if(source.Warnings.Count > 0)
            Detail(Pick("现代扩展扫描警告", "Modern extension scan warnings"), string.Join("\n\n", source.Warnings));
        Detail(Pick("诊断说明", "Diagnostic note"), source.Diagnostic);
        if(source.RegistryLocation == null && source.FileLocation == null && !source.CanExport) return;

        var actions = new List<Button>();
        var status = Plain("");
        bool busy = false;
        void Add(string caption, Func<string> run)
        {
            var button = new Button { Content = caption };
            actions.Add(button);
            panel.Children.Add(button);
            button.Click += async (_, _) =>
            {
                if(busy || !button.IsLoaded || token.IsCancellationRequested) return;
                busy = true;
                foreach(var action in actions) action.IsEnabled = false;
                try
                {
                    status.Text = caption + "…";
                    string result = await Task.Run(run, token);
                    if(!token.IsCancellationRequested && status.IsLoaded) status.Text = result;
                }
                catch(OperationCanceledException) when(token.IsCancellationRequested) { }
                catch(Exception ex)
                {
                    if(!token.IsCancellationRequested && status.IsLoaded)
                        status.Text = Pick("操作失败", "Action failed") + "\n" + ex.Message;
                }
                finally
                {
                    busy = false;
                    if(!token.IsCancellationRequested && button.IsLoaded)
                        foreach(var action in actions) action.IsEnabled = true;
                }
            };
        }
        if(source.RegistryLocation != null)
            Add(Pick("定位注册表项（可能请求 UAC）", "Locate in Registry Editor (may prompt for UAC)"),
                () => LocateRegistry(source.CheckedRegistryPath(token), token));
        if(source.FileLocation != null)
        {
            if(!string.Equals(source.FileLocation, entry.Source, StringComparison.OrdinalIgnoreCase))
                Detail(Pick("来源文件", "Source file"), source.FileLocation);
            Add(Pick("在资源管理器中选中", "Select in File Explorer"), () =>
            {
                string file = source.CheckedFile(token).FullName;
                string explorer = SystemViewer("explorer.exe");
                var start = new ProcessStartInfo(explorer) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(explorer) };
                start.ArgumentList.Add(AppConfig.OpenMoreExplorer ? "/n,/select," : "/select,");
                start.ArgumentList.Add(file);
                token.ThrowIfCancellationRequested();
                using var process = Process.Start(start) ?? throw new IOException(Pick("无法打开资源管理器。", "Could not start File Explorer."));
                return Pick("已请求选中来源文件", "Requested file selection") + "\n" + file;
            });
            // A native properties verb can activate third-party property-sheet handlers. Show filesystem metadata in place.
            Add(Pick("文件属性", "File properties"), () =>
            {
                var file = source.CheckedFile(token);
                return string.Join("\n", file.FullName, Pick("大小", "Size") + $"  {file.Length:N0} B",
                    Pick("创建时间", "Created") + $"  {file.CreationTime:G}", Pick("修改时间", "Modified") + $"  {file.LastWriteTime:G}",
                    Pick("属性", "Attributes") + "  " + file.Attributes);
            });
        }
        if(source.CanExport)
        {
            Add(Pick("导出此注册项 (.reg)", "Export this registration (.reg)"),
                () => Pick("已回读验证备份", "Backup verified") + "\n" + source.Export(token));
            status.Text = ChangeHistory.IsElevated
                ? Pick("备份将保存到受保护的管理员目录。", "The backup will be stored in a protected administrator folder.")
                : Pick("备份将保存到当前配置的备份目录。", "The backup will be stored in this configuration's backup folder.");
        }
        panel.Children.Add(status);
    }

    private static string SystemViewer(string name)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if(!Path.IsPathFullyQualified(windows) || name is not ("regedit.exe" or "explorer.exe"))
            throw new InvalidDataException(AppString.W("RecordPathInvalid"));
        return Path.Combine(windows, name);
    }

    private static string LocateRegistry(string path, CancellationToken token)
    {
        string program = SystemViewer("regedit.exe");
        bool separate = AppConfig.OpenMoreRegedit;
        var window = separate ? IntPtr.Zero : EditorWindow(program, 0);
        if(window == IntPtr.Zero)
        {
            // Never set LastKey or pass a registry path on regedit's command line (it could be treated as an import).
            var start = new ProcessStartInfo(program)
            {
                UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(program),
                Arguments = separate ? "/m" : ""
            };
            token.ThrowIfCancellationRequested();
            using var launched = Process.Start(start);
            var clock = Stopwatch.StartNew();
            while(clock.ElapsedMilliseconds < 4000)
            {
                token.ThrowIfCancellationRequested();
                if(separate && (launched == null || launched.HasExited)) break;
                window = EditorWindow(program, separate ? launched.Id : 0);
                if(window != IntPtr.Zero) break;
                if(token.WaitHandle.WaitOne(80)) token.ThrowIfCancellationRequested();
            }
        }
        token.ThrowIfCancellationRequested();
        if(window != IntPtr.Zero)
        {
            ShowWindowAsync(window, 9); // SW_RESTORE
            SetForegroundWindow(window);
            var edit = FindWindowExW(window, IntPtr.Zero, "Edit", null);
            GetWindowThreadProcessId(window, out int owner);
            GetWindowThreadProcessId(edit, out int childOwner);
            const uint setText = 0x000C, keyDown = 0x0100, enter = 13, abortIfHung = 0x0002, errorOnExit = 0x0020;
            if(edit != IntPtr.Zero && owner != 0 && childOwner == owner && IsEditor(owner, program)
                && SendMessageTimeoutW(edit, setText, 0, path, abortIfHung | errorOnExit, 600, out var accepted) != IntPtr.Zero
                && accepted != 0 && !token.IsCancellationRequested
                && SendMessageTimeoutW(edit, keyDown, enter, null, abortIfHung | errorOnExit, 600, out _) != IntPtr.Zero)
                return Pick("已向注册表编辑器发送路径", "Path sent to Registry Editor") + "\n" + path;
        }
        // UIPI or an older/hidden address bar can prevent navigation. Never weaken message filtering or simulate global keystrokes.
        return Pick("无法自动定位。请将下方路径粘贴到注册表编辑器地址栏。",
            "Automatic navigation was unavailable. Paste this path into Registry Editor’s address bar.") + "\n" + path;
    }

    private static IntPtr EditorWindow(string program, int expectedPid)
    {
        IntPtr window = IntPtr.Zero;
        for(int i = 0; i < 32; i++)
        {
            window = FindWindowExW(IntPtr.Zero, window, "RegEdit_RegEdit", null);
            if(window == IntPtr.Zero) break;
            GetWindowThreadProcessId(window, out int pid);
            if(pid != 0 && (expectedPid == 0 || pid == expectedPid) && IsEditor(pid, program)) return window;
        }
        return IntPtr.Zero;
    }

    private static bool IsEditor(int pid, string program)
    {
        using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        var image = new StringBuilder(1024);
        int size = image.Capacity;
        return !process.IsInvalid && QueryFullProcessImageNameW(process, 0, image, ref size)
            && string.Equals(program, image.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder name, ref int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string className, string title);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, nuint key, string text,
        uint flags, uint timeout, out nuint result);

    private static TextBlock Plain(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 13
    };
}
