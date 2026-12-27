using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Rmemu.Platform
{
    public static class SingleInstance
    {
        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr hWnd, int cmdShow);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private static Mutex instanceMutex;
        private static readonly object InstanceGate = new object();
        private static string Executable => Environment.ProcessPath ?? throw new InvalidOperationException("Process path unavailable");
        private static bool IsProduct(string path) => Path.GetFileName(path).Equals("Rmemu.exe", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(path).Equals("Rmemu.WinUI.exe", StringComparison.OrdinalIgnoreCase);

        internal static bool SameInstall(string first, string second) => !string.IsNullOrEmpty(first) && !string.IsNullOrEmpty(second)
            && (string.Equals(first, second, StringComparison.OrdinalIgnoreCase)
                || IsProduct(first) && IsProduct(second) && string.Equals(Path.GetDirectoryName(first), Path.GetDirectoryName(second), StringComparison.OrdinalIgnoreCase));

        internal static string MutexName(string executable, string config)
        {
            string identity = Path.GetFullPath(IsProduct(executable) ? config : executable).TrimEnd('\\').ToUpperInvariant();
            return @"Local\Rmemu-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        }

        public static bool IsRunning()
        {
            lock(InstanceGate)
            {
                if(instanceMutex != null) return false;
                string name = MutexName(Executable, IsProduct(Executable) ? Methods.AppConfig.ConfigDir : null);
                var candidate = new Mutex(false, name);
                bool acquired;
                try { acquired = candidate.WaitOne(0); }
                catch(AbandonedMutexException) { acquired = true; }
                if(acquired)
                {
                    instanceMutex = candidate;
                    return false;
                }
                candidate.Dispose();
            }
            string[] names = IsProduct(Executable) ? new[] { "Rmemu.WinUI", "Rmemu" } : new[] { Path.GetFileNameWithoutExtension(Executable) };
            foreach(string name in names)
                foreach(Process process in Process.GetProcessesByName(name))
                    using(process)
                    {
                        if(process.Id == Environment.ProcessId) continue;
                        try
                        {
                            if(!SameInstall(process.MainModule?.FileName, Executable) || process.MainWindowHandle == IntPtr.Zero) continue;
                            ShowWindowAsync(process.MainWindowHandle, 9);
                            SetForegroundWindow(process.MainWindowHandle);
                            return true;
                        }
                        catch(Win32Exception) { }
                        catch(InvalidOperationException) { }
                    }
            return true;
        }

        public static bool WaitForPreviousInstance(string[] args)
        {
            int index = Array.IndexOf(args, "--restart-from");
            if(index < 0 || index + 1 >= args.Length || !int.TryParse(args[index + 1], out int id)) return true;
            if(id == Environment.ProcessId) return true;
            try
            {
                using var previous = Process.GetProcessById(id);
                return !SameInstall(previous.MainModule?.FileName, Executable) || previous.WaitForExit(10000);
            }
            catch(ArgumentException) { return true; }
            catch(InvalidOperationException) { return true; }
            catch(Win32Exception) { return true; }
        }

        internal static bool TryGetClassicRoute(string[] args, out int group, out int index)
        {
            group = index = -1;
            int at = Array.IndexOf(args, "--classic");
            if(at < 0 || at + 2 >= args.Length || !int.TryParse(args[at + 1], out group) || !int.TryParse(args[at + 2], out index)) return false;
            return group switch
            {
                0 => index is >= 0 and <= 9 or 11 or 12 or 13 or 15,
                1 => index is 0 or 1 or 2 or 4 or 5 or 6 or 8 or 9,
                2 => index is 0 or 1 or 3 or 4 or 5 or 7 or 8,
                4 => index is >= 0 and <= 3,
                -4 or -3 or -2 => index == 0,
                _ => false
            };
        }

        // In a combined distribution, old shortcuts launch the new host. Standalone recovery builds still run directly.
        internal static bool ForwardToWinUI(string[] args)
        {
            if(Array.IndexOf(args, "--classic") >= 0 || !Path.GetFileName(Executable).Equals("Rmemu.exe", StringComparison.OrdinalIgnoreCase)) return false;
            string path = Path.Combine(AppContext.BaseDirectory, "Rmemu.WinUI.exe");
            if(!File.Exists(path) || !File.Exists(Path.ChangeExtension(path, ".dll")) || !File.Exists(Path.Combine(AppContext.BaseDirectory, "App.xbf"))) return false;
            try
            {
                var start = new ProcessStartInfo(path) { UseShellExecute = false };
                for(int i = 1; i < args.Length; ++i) start.ArgumentList.Add(args[i]);
                using var process = Process.Start(start);
                return process != null;
            }
            catch(Exception ex) when(ex is Win32Exception or IOException or UnauthorizedAccessException) { return false; }
        }

        internal static bool StartSibling(bool classic, bool elevated, params string[] args)
        {
            string path = Path.Combine(AppContext.BaseDirectory, classic ? "Rmemu.exe" : "Rmemu.WinUI.exe");
            if(!File.Exists(path)) throw new FileNotFoundException(path);
            var start = new ProcessStartInfo(path) { UseShellExecute = true };
            if(elevated) start.Verb = "runas";
            start.ArgumentList.Add("--restart-from");
            start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            if(classic) start.ArgumentList.Add("--classic");
            foreach(string arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            return process != null;
        }

        public static void Restart(string[] args = null, bool elevated = false)
        {
            if(StartSibling(true, elevated, args ?? Array.Empty<string>())) Application.Exit();
        }
    }
}
