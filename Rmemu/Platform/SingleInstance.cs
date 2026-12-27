using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Rmemu.Platform
{
    public static class SingleInstance
    {
        private static Mutex instanceMutex;
        private static readonly object InstanceGate = new object();
        private static string Executable => Environment.ProcessPath ?? throw new InvalidOperationException("Process path unavailable");
        private static bool IsProduct(string path) => string.Equals(Path.GetFileName(path), "Rmemu.exe", StringComparison.OrdinalIgnoreCase);

        internal static bool SameInstall(string first, string second) => !string.IsNullOrEmpty(first) && !string.IsNullOrEmpty(second)
            && string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

        internal static string MutexName(string executable, string config)
        {
            string identity = Path.GetFullPath(IsProduct(executable) ? config : executable).TrimEnd('\\').ToUpperInvariant();
            return @"Local\Rmemu-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        }

        public static bool IsRunning(Action<IntPtr> activate = null)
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
            if(activate == null) return true;
            foreach(Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Executable)))
                using(process)
                {
                    if(process.Id == Environment.ProcessId) continue;
                    try
                    {
                        if(!SameInstall(process.MainModule?.FileName, Executable) || process.MainWindowHandle == IntPtr.Zero) continue;
                        activate(process.MainWindowHandle);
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
    }
}
