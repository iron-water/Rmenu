using Microsoft.UI.Xaml;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.Globalization;
using System.IO;

namespace Rmemu.WinUI;

public partial class App : Application
{
    private MainWindow window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => Log(e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            string[] command = Environment.GetCommandLineArgs();
            if(!SingleInstance.WaitForPreviousInstance(command) || SingleInstance.IsRunning(ShellActions.Activate))
            {
                Exit();
                return;
            }
            AppString.LoadStrings();
            AppString.General.AppName = "Rmemu";
            window = new MainWindow(command);
            window.Activate();
        }
        catch(Exception exception)
        {
            Log(exception);
            throw;
        }
    }

    internal static void Log(Exception ex)
    {
        try { File.AppendAllText(Path.Combine(AppConfig.ConfigDir, "Error.log"), $"{DateTimeOffset.Now:u} {ex}\r\n"); }
        catch(Exception) { System.Diagnostics.Debug.WriteLine(ex); }
    }
}

internal static class Texts
{
    private static readonly bool Chinese = string.Equals(AppConfig.Language, "default", StringComparison.OrdinalIgnoreCase)
        || (string.IsNullOrWhiteSpace(AppConfig.Language) ? CultureInfo.CurrentUICulture.Name : AppConfig.Language)
            .StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    internal static string Pick(string zh, string en) => Chinese ? zh : en;
}
