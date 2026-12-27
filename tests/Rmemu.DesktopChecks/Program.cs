using System.Diagnostics;

const string usage = "Rmemu.DesktopChecks [--output <directory>] [--timeout-seconds <seconds>]";
try
{
    string output = Path.Combine("artifacts", "full-review");
    int timeout = 1800;
    for(int i = 0; i < args.Length; ++i)
    {
        switch(args[i])
        {
            case "--help":
                Console.WriteLine(usage);
                Console.WriteLine("Run from a non-elevated interactive Windows desktop with PowerShell 7. Default timeout is 1800 seconds.");
                Console.WriteLine("Tests an isolated copy of Rmemu.exe, including Light/Dark at two sizes and a temporary HKCU fixture.");
                Console.WriteLine("Results include report.json, ui-results.json and PNGs. An existing nonempty directory receives a new subdirectory.");
                return 0;
            case "--output" when i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]):
                output = args[++i];
                break;
            case "--timeout-seconds" when i + 1 < args.Length && int.TryParse(args[i + 1], out int seconds) && seconds is > 0 and <= 2147483:
                timeout = seconds;
                ++i;
                break;
            default:
                throw new ArgumentException(usage);
        }
    }

    output = Path.GetFullPath(output);
    if(Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
        output = Path.Combine(output, "review-" + Guid.NewGuid().ToString("N"));
    var home = AppContext.BaseDirectory;
    var target = File.ReadLines(Path.Combine(home, "WinUiHost.txt")).Single();
    var start = new ProcessStartInfo("pwsh.exe") { UseShellExecute = false };
    foreach(string arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", Path.Combine(home, "check.ps1"),
        "-ApplicationDir", Path.GetDirectoryName(target)!, "-OutputDirectory", output, "-TimeoutSeconds", timeout.ToString(), "-FullReview" })
        start.ArgumentList.Add(arg);
    using var runner = Process.Start(start) ?? throw new IOException("Unable to start the WinUI checks.");
    runner.WaitForExit();
    return runner.ExitCode;
}
catch(Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}
