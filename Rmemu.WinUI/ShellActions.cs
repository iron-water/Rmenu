using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI;

// The application owns window activation and all user-requested interactive process launches.
internal static class ShellActions
{
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int id);

    internal static void Activate(IntPtr window)
    {
        if(IsIconic(window)) ShowWindowAsync(window, 9);
        SetForegroundWindow(window);
    }

    internal static bool StartReplacement(bool elevated)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = true };
        if(elevated) start.Verb = "runas";
        start.ArgumentList.Add("--restart-from");
        start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        using var process = Process.Start(start);
        return process != null;
    }

    internal static void OpenDirectory(string directory)
    {
        if(!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
        using var process = Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
    }

    internal static void OpenWebUrl(string url)
    {
        if(!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length != 0)
            throw new InvalidDataException(Pick("网址格式无效。", "Invalid web address."));
        using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    // Called only after confirmation. Do not target every explorer.exe on a multi-user computer.
    internal static void RestartExplorer()
    {
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        IntPtr window = GetShellWindow();
        if(window == IntPtr.Zero || GetWindowThreadProcessId(window, out int id) == 0 || id <= 0) throw NoShell();
        using var current = Process.GetCurrentProcess();
        using var shell = Process.GetProcessById(id);
        if(shell.SessionId != current.SessionId || !string.Equals(shell.MainModule?.FileName, explorer, StringComparison.OrdinalIgnoreCase)
            || GetShellWindow() != window) throw NoShell();
        shell.Kill(entireProcessTree: false);
        if(!shell.WaitForExit(8000)) throw NoShell();
        if(GetShellWindow() == IntPtr.Zero)
        {
            using var replacement = Process.Start(new ProcessStartInfo(explorer) { UseShellExecute = true });
        }
        static IOException NoShell() => new(Pick("无法确认当前桌面的资源管理器，请手动重启。",
            "Could not verify the desktop shell. Restart Explorer manually."));
    }
}
