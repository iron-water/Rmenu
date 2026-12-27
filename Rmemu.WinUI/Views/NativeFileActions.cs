using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

// Only explicit user actions reach the shell. Never invoke a file's default verb or resolve shortcuts.
internal static class NativeFileActions
{
    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool SHObjectProperties(IntPtr owner, uint kind, string path, string page);

    internal static void ShowProperties(string path, CancellationToken token = default)
    {
        if(ChangeHistory.IsElevated || Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException(Pick("请在普通用户窗口查看系统属性。", "Open system properties in a standard user window."));
        SourceInspection.WithLocalObject(path, true, token, _ =>
        {
            const uint filePath = 2; // SHOP_FILEPATH
            if(!SHObjectProperties(IntPtr.Zero, filePath, path, null))
                throw new IOException(Pick("无法打开系统属性。", "Could not open system properties."));
            return true;
        });
    }

    internal static string SelectInExplorer(string path, CancellationToken token = default) =>
        SourceInspection.WithLocalObject(path, true, token, _ =>
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if(!Path.IsPathFullyQualified(windows)) throw new InvalidDataException(AppString.W("RecordPathInvalid"));
            var start = new ProcessStartInfo(Path.Combine(windows, "explorer.exe")) { UseShellExecute = false, WorkingDirectory = windows };
            start.ArgumentList.Add(AppConfig.OpenMoreExplorer ? "/n,/select," : "/select,");
            start.ArgumentList.Add(path);
            token.ThrowIfCancellationRequested();
            using var process = Process.Start(start) ?? throw new IOException(Pick("无法打开资源管理器。", "Could not start File Explorer."));
            return Pick("已请求选中来源文件", "Requested file selection") + "\n" + path;
        });
}
