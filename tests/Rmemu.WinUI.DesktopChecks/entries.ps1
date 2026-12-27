#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ApplicationDir,
    [ValidateNotNullOrEmpty()][string] $OutputDirectory = "artifacts/winui-entries-$(Get-Date -Format yyyyMMdd-HHmmss-fff)"
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'isolated-copy.ps1')
$copy = New-CheckCopy $ApplicationDir $OutputDirectory 'zh-CN' -Published
$owned = [Collections.Generic.List[Diagnostics.Process]]::new()
$results = [ordered]@{
    startedUtc = [DateTime]::UtcNow
    package = $copy.Source
    temporaryDirectory = $copy.Run
    events = [Collections.Generic.List[object]]::new()
    failures = [Collections.Generic.List[string]]::new()
}

function Start-Entry([int] $RestartFrom = 0) {
    $start = New-CheckStartInfo $copy
    if ($RestartFrom) {
        $start.ArgumentList.Add('--restart-from')
        $start.ArgumentList.Add($RestartFrom.ToString())
    }
    $process = [Diagnostics.Process]::Start($start)
    $owned.Add($process)
    $results.events.Add(@{ action='start'; restartFrom=$RestartFrom; pid=$process.Id })
    return $process
}

function Assert-EntryExited([Diagnostics.Process] $Process, [string] $Role) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (!$Process.WaitForExit(50)) {
        $Process.Refresh()
        if ($Role -eq 'duplicate' -and $Process.MainWindowHandle -ne [IntPtr]::Zero) {
            throw "A duplicate window opened for PID $($Process.Id)"
        }
        if ($timer.Elapsed.TotalSeconds -ge 15) { throw "$Role did not exit within 15 seconds (PID $($Process.Id))" }
    }
    $results.events.Add(@{ action='exit'; role=$Role; pid=$Process.Id; exitCode=$Process.ExitCode })
    if ($Process.ExitCode -ne 0) { throw "$Role exited with $($Process.ExitCode)" }
}

function Assert-EntryWindow([Diagnostics.Process] $Process) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $Process.Refresh()
        if ($Process.HasExited) { throw "PID $($Process.Id) exited unexpectedly with $($Process.ExitCode)" }
        if ($Process.MainWindowHandle -ne [IntPtr]::Zero -and $Process.MainWindowTitle -in 'Rmenu','Rmemu' -and $Process.Responding) { break }
        if ($timer.Elapsed.TotalSeconds -ge 30) { throw "No responsive main window. Last title $($Process.MainWindowTitle)" }
        Start-Sleep -Milliseconds 100
    } while ($true)
    if ($Process.MainModule.FileName -ne (Join-Path $copy.Run 'Rmemu.exe')) { throw 'Unexpected process image.' }
    $mutex = [Threading.Mutex]::OpenExisting($results.mutex)
    try {
        if ($mutex.WaitOne(0)) { $mutex.ReleaseMutex(); throw 'The test config mutex was not held.' }
    }
    finally { $mutex.Dispose() }
    $results.events.Add(@{ action='window'; pid=$Process.Id; image=$Process.MainModule.FileName
        hwnd=$Process.MainWindowHandle.ToInt64(); title=$Process.MainWindowTitle; mutexHeld=$true })
}

function Assert-SingleInstance([Diagnostics.Process] $Primary) {
    Assert-EntryWindow $Primary
    $window = $Primary.MainWindowHandle
    Assert-EntryExited (Start-Entry) 'duplicate'
    Assert-EntryWindow $Primary
    if ($Primary.MainWindowHandle -ne $window) { throw 'The original main window was replaced.' }
}

try {
    # Same normalized config identity as SingleInstance.MutexName.
    $identity = [Text.Encoding]::UTF8.GetBytes($copy.Config.ToUpperInvariant())
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $results.mutex = 'Local\Rmemu-' + [BitConverter]::ToString($sha.ComputeHash($identity)).Replace('-', '') }
    finally { $sha.Dispose() }
    $primary = Start-Entry
    Assert-SingleInstance $primary
    $replacement = Start-Entry -RestartFrom $primary.Id
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.ElapsedMilliseconds -lt 2000) {
        if ($replacement.WaitForExit(50)) { throw 'Restart exited before its predecessor.' }
        $replacement.Refresh()
        if ($replacement.MainWindowHandle -ne [IntPtr]::Zero) { throw 'Restart opened a window before its predecessor closed.' }
    }
    $results.events.Add(@{ action='waiting'; pid=$replacement.Id; durationMs=$timer.ElapsedMilliseconds })
    Assert-EntryWindow $primary
    if (!$primary.CloseMainWindow()) { throw 'Could not close the original instance normally.' }
    Assert-EntryExited $primary 'primary'
    Assert-SingleInstance $replacement
    if (!$replacement.CloseMainWindow()) { throw 'Could not close the restarted instance normally.' }
    Assert-EntryExited $replacement 'replacement'
}
catch { $results.failures.Add("Line $($_.InvocationInfo.ScriptLineNumber) - $($_.Exception.Message)") }
finally {
    foreach ($process in $owned) {
        try {
            if (!$process.HasExited) {
                [void]$process.CloseMainWindow()
                if (!$process.WaitForExit(3000)) { $process.Kill(); [void]$process.WaitForExit(5000) }
                if (!$process.HasExited) { throw "Cleanup failed for PID $($process.Id)" }
            }
        }
        catch { $results.failures.Add($_.Exception.Message) }
        finally { $process.Dispose() }
    }
    try { Assert-CheckIsolation $copy }
    catch { $results.failures.Add($_.Exception.Message) }
    try { Remove-Item -LiteralPath $copy.Run -Recurse -Force }
    catch { $results.failures.Add($_.Exception.Message) }
    $results.finishedUtc = [DateTime]::UtcNow
    $results.passed = $results.failures.Count -eq 0
    $results | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $copy.Output 'entries.json') -Encoding utf8
}
if (!$results.passed) { throw "Entry checks failed. $($results.failures -join ' / ') See $($copy.Output)\entries.json" }
Write-Output "Verified single instance, restart wait and mutex reacquisition. Evidence in $($copy.Output)\entries.json"
