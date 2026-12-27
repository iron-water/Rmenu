using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Rmemu.Platform
{
    /// <summary>外部程序</summary>
    public static class ExternalProgram
    {
        /// <summary>导出指定注册表项的.reg文件</summary>
        /// <param name="regPath">注册表项路径</param>
        /// <param name="filePath">.reg文件保存路径</param>
        public static void ExportRegistry(string regPath, string filePath)
        {
            if(string.IsNullOrWhiteSpace(regPath)) throw new ArgumentException("Registry path is required.", nameof(regPath));
            if(string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("Export file path is required.", nameof(filePath));
            RegistryEx.GetRootAndSubRegPath(regPath, out RegistryKey root, out string subPath);
            string canonicalPath = root.Name + (subPath.Length == 0 ? "" : "\\" + subPath.TrimEnd('\\'));
            string destination = Path.GetFullPath(filePath);
            string stagedPath = Path.Combine(Path.GetDirectoryName(destination), ".rmemu-export-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using(new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                using(Process process = new Process())
                {
                    process.StartInfo = new ProcessStartInfo
                    {
                        FileName = Path.Combine(Environment.SystemDirectory, "reg.exe"),
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    process.StartInfo.ArgumentList.Add("export");
                    process.StartInfo.ArgumentList.Add(canonicalPath);
                    process.StartInfo.ArgumentList.Add(stagedPath);
                    process.StartInfo.ArgumentList.Add("/y");
                    process.StartInfo.ArgumentList.Add(Environment.Is64BitProcess ? "/reg:64" : "/reg:32");
                    process.Start();
                    var output = process.StandardOutput.ReadToEndAsync();
                    var error = process.StandardError.ReadToEndAsync();
                    process.WaitForExit();
                    string details = error.GetAwaiter().GetResult().Trim();
                    string result = output.GetAwaiter().GetResult().Trim();
                    if(process.ExitCode != 0)
                        throw new IOException($"reg.exe exited with code {process.ExitCode}: {(details.Length == 0 ? result : details)}");
                }
                using(StreamReader reader = new StreamReader(stagedPath, Encoding.Unicode, true))
                {
                    if(reader.ReadLine() != "Windows Registry Editor Version 5.00")
                        throw new IOException("The registry export has an invalid or missing header.");
                    bool containsRoot = false;
                    string line;
                    while((line = reader.ReadLine()) != null)
                    {
                        if(line.Equals("[" + canonicalPath + "]", StringComparison.OrdinalIgnoreCase))
                        {
                            containsRoot = true;
                            break;
                        }
                    }
                    if(!containsRoot) throw new IOException("The registry export does not contain the requested key.");
                }
                File.Move(stagedPath, destination, true);
            }
            catch(Exception ex)
            {
                throw new IOException($"Could not export registry key '{regPath}' to '{filePath}'. {ex.Message}", ex);
            }
            finally
            {
                try { File.Delete(stagedPath); }
                catch(IOException) { }
                catch(UnauthorizedAccessException) { }
            }
        }
    }
}
