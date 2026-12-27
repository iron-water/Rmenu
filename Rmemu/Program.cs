using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Rmemu
{
    static class Program
    {
        private const string CrashLogName = "Error.log";

        [STAThread]
        static void Main()
        {
            string[] args = Environment.GetCommandLineArgs();
            if(!SingleInstance.WaitForPreviousInstance(args)) return;
            if(SingleInstance.ForwardToWinUI(args)) return;
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            //注册表/文件/COM 操作都会在标准权限下失败；统一兜底，避免一次未处理异常直接结束进程。
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (sender, e) => ReportUnhandled(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (sender, e) => ReportUnhandled(e.ExceptionObject as Exception);
            FluentTheme.Initialize();
            if(SingleInstance.IsRunning()) return;
            AppString.LoadStrings();
            AppString.General.AppName = "Rmemu";
            Updater.PeriodicUpdate();
            XmlDicHelper.ReloadDics();
            var form = new MainForm();
            if(SingleInstance.TryGetClassicRoute(args, out int group, out int index))
                form.Shown += (_, _) => form.JumpItem(group, index);
            Application.Run(form);
        }

        /// <summary>记录未处理异常并提示用户，不让异常逃进消息循环。</summary>
        private static void ReportUnhandled(Exception exception)
        {
            if(exception == null) return;
            string logPath = null;
            try
            {
                logPath = Path.Combine(AppConfig.ConfigDir, CrashLogName);
                Directory.CreateDirectory(AppConfig.ConfigDir);
                File.AppendAllText(logPath, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {exception}\r\n\r\n", Encoding.UTF8);
            }
            catch(Exception) { logPath = null; }
            try
            {
                string message = AppString.W("UnexpectedError") + "\r\n" + exception.Message;
                if(logPath != null) message += "\r\n" + AppString.W("ErrorLogPath", logPath);
                try { AppMessageBox.Show(message, MessageBoxButtons.OK, MessageBoxIcon.Error); }
                catch(Exception) { MessageBox.Show(message, AppString.General.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
            catch(Exception) { /* 提示失败时也不能再次抛出。 */ }
        }
    }
}
