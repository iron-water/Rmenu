#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ApplicationDir,
    [ValidateNotNullOrEmpty()][string] $OutputDirectory = "artifacts/winui-entries-$(Get-Date -Format yyyyMMdd-HHmmss-fff)"
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::UserInteractive) { throw 'An interactive Windows desktop is required.' }
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run without elevation.' }
$source = [IO.Path]::TrimEndingDirectorySeparator((Resolve-Path -LiteralPath $ApplicationDir).ProviderPath)
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$run = Join-Path ([IO.Path]::GetTempPath()) ('Rmemu.WinUITest-' + [guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $output) { throw 'Choose a new results directory.' }
foreach ($path in $output, $run) {
    if ($path.StartsWith("$source\", [StringComparison]::OrdinalIgnoreCase)) { throw 'Keep results and temporary files outside the package.' }
}
foreach ($file in 'Rmemu.exe','Rmemu.dll','Rmemu.WinUI.exe','Rmemu.WinUI.dll','App.xbf','MainWindow.xbf','Rmemu.WinUI.pri','coreclr.dll','Microsoft.WindowsAppRuntime.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $source $file) -PathType Leaf)) { throw "Incomplete published package. Missing $file" }
}
# Confirm that the local parent-PID query works before launching an indirect child.
if (!(Get-CimInstance Win32_Process -Filter "ProcessId = $PID" -Property ProcessId -OperationTimeoutSec 5)) { throw 'Local process information unavailable.' }

$config = Join-Path $run 'Config'
$checks = Join-Path $config 'Checks'
$roaming = Join-Path $checks 'Roaming'
$winUiPath = Join-Path $run 'Rmemu.WinUI.exe'
# Same full, upper-case config identity as SingleInstance.MutexName.
$identity = [Text.Encoding]::UTF8.GetBytes($config.ToUpperInvariant())
$sha = [Security.Cryptography.SHA256]::Create()
try { $mutexName = 'Local\Rmemu-' + [BitConverter]::ToString($sha.ComputeHash($identity)).Replace('-', '') }
finally { $sha.Dispose() }
$owned = [Collections.Generic.List[Diagnostics.Process]]::new()
$legacy = [Collections.Generic.List[Diagnostics.Process]]::new()
$results = [ordered]@{
    startedUtc = [DateTime]::UtcNow
    package = $source
    temporaryDirectory = $run
    mutex = $mutexName
    events = [Collections.Generic.List[object]]::new()
    failures = [Collections.Generic.List[string]]::new()
}

function Start-Entry([string] $FileName, [switch] $Classic) {
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $run $FileName))
    $start.UseShellExecute = $false
    $start.WorkingDirectory = $run
    $start.Environment['APPDATA'] = $roaming
    if ($Classic) { $start.ArgumentList.Add('--classic') }
    $process = [Diagnostics.Process]::Start($start)
    $owned.Add($process)
    if ($FileName -eq 'Rmemu.exe') { $legacy.Add($process) }
    $results.events.Add(@{ action = 'start'; file = $FileName; classic = $Classic.IsPresent; pid = $process.Id })
    return $process
}

function Find-ForwardedWindowProcess([int] $ParentId) {
    # The forwarding stub can already have exited. Match its recorded parent ID and the unique full image path.
    $filter = "ParentProcessId = $ParentId AND Name = 'Rmemu.WinUI.exe'"
    foreach ($child in Get-CimInstance Win32_Process -Filter $filter -Property ProcessId,ParentProcessId -OperationTimeoutSec 5) {
        $candidate = [Diagnostics.Process]::GetProcessById($child.ProcessId)
        try {
            $null = $candidate.Handle
            if ($candidate.MainModule.FileName -ne $winUiPath -or $candidate.Id -in $owned.Id) { continue }
            $owned.Add($candidate)
            $results.events.Add(@{ action = 'forward'; parent = $ParentId; pid = $candidate.Id; image = $candidate.MainModule.FileName })
            return $candidate
        }
        finally { if (!$owned.Contains($candidate)) { $candidate.Dispose() } }
    }
}

function Assert-EntryExited([Diagnostics.Process] $Process, [string] $Role) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (!$Process.WaitForExit(100)) {
        $Process.Refresh()
        if ($Role -eq 'second entry' -and $Process.MainWindowHandle -ne [IntPtr]::Zero) {
            throw "A second main window opened for PID $($Process.Id)"
        }
        if ($timer.Elapsed.TotalSeconds -ge 15) { throw "$Role did not exit within 15 seconds (PID $($Process.Id))" }
    }
    $results.events.Add(@{ action = 'exit'; role = $Role; pid = $Process.Id; exitCode = $Process.ExitCode })
    if ($Process.ExitCode -ne 0) { throw "$Role exited with $($Process.ExitCode)" }
}

function Assert-EntryWindow([Diagnostics.Process] $Process, [string] $FileName) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $Process.Refresh()
        if ($Process.HasExited) { throw "$FileName exited unexpectedly with $($Process.ExitCode)" }
        if ($Process.MainWindowHandle -ne [IntPtr]::Zero -and $Process.MainWindowTitle -in 'Rmenu','Rmemu' -and $Process.Responding) { break }
        if ($timer.Elapsed.TotalSeconds -ge 30) { throw "No responsive $FileName main window. Last title $($Process.MainWindowTitle)" }
        Start-Sleep -Milliseconds 100
    } while ($true)
    if ($Process.MainModule.FileName -ne (Join-Path $run $FileName)) { throw 'Unexpected process image.' }
    $mutex = [Threading.Mutex]::OpenExisting($mutexName)
    try {
        if ($mutex.WaitOne(0)) { $mutex.ReleaseMutex(); throw 'The test config mutex was not held.' }
    }
    finally { $mutex.Dispose() }
    $results.events.Add(@{ action = 'window'; pid = $Process.Id; image = $Process.MainModule.FileName
        hwnd = $Process.MainWindowHandle.ToInt64(); title = $Process.MainWindowTitle; mutexHeld = $true })
}

function Test-EntryPair([Diagnostics.Process] $Primary, [string] $FileName) {
    Assert-EntryWindow $Primary $FileName
    $window = $Primary.MainWindowHandle
    if ($FileName -eq 'Rmemu.exe') { $duplicate = Start-Entry 'Rmemu.WinUI.exe' }
    else { $duplicate = Start-Entry 'Rmemu.exe' -Classic }
    Assert-EntryExited $duplicate 'second entry'
    Assert-EntryWindow $Primary $FileName
    if ($Primary.MainWindowHandle -ne $window) { throw 'The original main window was replaced.' }
    if (!$Primary.CloseMainWindow()) { throw "Could not close $FileName normally." }
    Assert-EntryExited $Primary 'primary'
}

$launcher = $forwarded = $null
New-Item -ItemType Directory -Path $output | Out-Null
New-Item -ItemType Directory -Path $run | Out-Null
try {
    # Never bring in the user's settings, backups, guard baselines or ACL lock records.
    Get-ChildItem -LiteralPath $source -Force | Where-Object Name -ne 'Config' | Copy-Item -Destination $run -Recurse
    $repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $web = Join-Path $config 'Dictionaries\Web'
    [IO.Directory]::CreateDirectory($web) | Out-Null
    [IO.Directory]::CreateDirectory($roaming) | Out-Null
    Copy-Item -LiteralPath (Join-Path $repo 'languages') -Destination (Join-Path $config 'Languages') -Recurse
    foreach ($file in 'GuidInfosDic.ini','UwpModeItemsDic.xml','EnhanceMenusDic.xml','DetailedEditDic.xml') {
        Copy-Item -LiteralPath (Join-Path $repo "Rmemu\Properties\Resources\Texts\$file") -Destination $web
    }
    $ini = "[General]`r`nLanguage=default`r`nUpdateFrequency=-1`r`nGuardAutoWatch=0`r`nGuardAutoRestore=0`r`nAutoBackup=0`r`n"
    [IO.File]::WriteAllText((Join-Path $config 'Config.ini'), $ini, [Text.Encoding]::Unicode)
    # Disable updates and automatic guard actions even if the portable write probe unexpectedly fails.
    $fallback = Join-Path $roaming 'Rmemu\Config'
    [IO.Directory]::CreateDirectory($fallback) | Out-Null
    [IO.File]::WriteAllText((Join-Path $fallback 'Config.ini'), $ini, [Text.Encoding]::Unicode)

    # Exercise normal launches without running the longer --desktop-check navigation suite.
    $launcher = Start-Entry 'Rmemu.exe'
    Assert-EntryExited $launcher 'forwarding stub'
    $forwarded = Find-ForwardedWindowProcess $launcher.Id
    if (!$forwarded) { throw 'The legacy shortcut did not create a WinUI child in the test folder.' }
    Test-EntryPair $forwarded 'Rmemu.WinUI.exe'
    Test-EntryPair (Start-Entry 'Rmemu.exe' -Classic) 'Rmemu.exe'
}
catch { $results.failures.Add("Line $($_.InvocationInfo.ScriptLineNumber) - $($_.Exception.Message)") }
finally {
    # A timed-out stub or broken --classic dispatch might have spawned an unobserved sibling.
    # Recheck each legacy parent after it exits. The loop also visits any newly verified child.
    for ($i = 0; $i -lt $owned.Count; $i++) {
        $process = $owned[$i]
        try {
            if (!$process.HasExited) {
                [void]$process.CloseMainWindow()
                $forced = !$process.WaitForExit(3000)
                if ($forced) { $process.Kill(); [void]$process.WaitForExit(5000) }
                $results.events.Add(@{ action = 'cleanup'; pid = $process.Id; forced = $forced; exited = $process.HasExited })
                if (!$process.HasExited) { throw "Cleanup failed for PID $($process.Id)" }
            }
            if ($results.failures.Count -and $legacy.Contains($process) -and ($process -ne $launcher -or !$forwarded)) {
                $null = Find-ForwardedWindowProcess $process.Id
            }
        }
        catch { $results.failures.Add($_.Exception.Message) }
    }
    foreach ($process in $owned) { $process.Dispose() }
    try {
        $log = Join-Path $config 'Error.log'
        if (Test-Path -LiteralPath $log) {
            $results.failures.Add('Application wrote Error.log')
            Copy-Item -LiteralPath $log -Destination $output
        }
        if (Test-Path -LiteralPath (Join-Path $config 'Backup\ChangeHistory.json')) { $results.failures.Add('Unexpected change journal') }
        if (Test-Path -LiteralPath (Join-Path $roaming 'Rmemu\Config\Languages')) { $results.failures.Add('Unexpected roaming config fallback') }
    }
    catch { $results.failures.Add($_.Exception.Message) }
    try { Remove-Item -LiteralPath $run -Recurse -Force }
    catch { $results.failures.Add($_.Exception.Message) }
    $results.finishedUtc = [DateTime]::UtcNow
    $results.passed = $results.failures.Count -eq 0
    $results | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $output 'entries.json') -Encoding utf8
}
if (!$results.passed) { throw "Entry checks failed. $($results.failures -join ' / ') See $output\entries.json" }
Write-Output "Verified forwarding, Classic and both single-instance directions. Evidence in $output\entries.json"
