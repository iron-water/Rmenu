#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ApplicationDir,
    [string]$OutputDirectory = "artifacts/winui-review-$(Get-Date -Format yyyyMMdd-HHmmss-fff)",
    [ValidateSet('zh-CN','en-US')][string]$Language = 'zh-CN'
)
$ErrorActionPreference='Stop'
if (-not [Environment]::UserInteractive) { throw 'An interactive desktop is required.' }
if (([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Use an unelevated process.' }
$source = (Resolve-Path -LiteralPath $ApplicationDir).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Choose an unused results directory.' }
if (-not (Test-Path -LiteralPath (Join-Path $source 'MainWindow.xbf'))) { throw 'Pass the WinUI output directory.' }
$dir = Join-Path ([IO.Path]::GetTempPath()) ("Rmemu.WinUITest-"+[guid]::NewGuid().ToString('N'))
New-Item -Path $dir -ItemType Directory | Out-Null
try {
    Get-ChildItem -LiteralPath $source -Force | Where-Object { $_.Name -ne 'Config' } | Copy-Item -Destination $dir -Recurse
    $config = Join-Path $dir 'Config'
    $checks = Join-Path $config 'Checks'
    New-Item -Path $checks -ItemType Directory -Force | Out-Null
    # Use the actual output resources. A checkout must not mask a missing language or dictionary in a package.
    $languages=Join-Path $source 'Config\Languages'
    foreach ($fileName in 'zh-CN.ini','en-US.ini') {
        if (!(Test-Path -LiteralPath (Join-Path $languages $fileName) -PathType Leaf)) { throw "Missing $fileName" }
    }
    Copy-Item -LiteralPath $languages -Destination (Join-Path $config 'Languages') -Recurse
    $web = Join-Path $config 'Dictionaries\Web'
    New-Item -ItemType Directory -Path $web -Force | Out-Null
    foreach ($item in 'GuidInfosDic.ini','UwpModeItemsDic.xml','EnhanceMenusDic.xml','DetailedEditDic.xml') {
        Copy-Item -LiteralPath (Join-Path $source "Config\Dictionaries\Web\$item") -Destination $web
    }
    $ini = Join-Path $config 'Config.ini'
    [IO.File]::WriteAllText($ini,"[General]`r`nLanguage=$Language`r`nShowAdvancedTools=1`r`nHideDisabledItems=0`r`nUpdateFrequency=-1`r`nGuardAutoWatch=0`r`n",[Text.Encoding]::Unicode)
    $before = (Get-FileHash -LiteralPath $ini).Hash
    $runner = Start-Process -FilePath (Join-Path $dir 'Rmemu.WinUI.exe') -ArgumentList '--desktop-check' -WorkingDirectory $dir -PassThru
    if (-not $runner.WaitForExit(150000)) { $runner.Kill(); $runner.WaitForExit(); throw 'WinUI check timed out' }
    [IO.Directory]::CreateDirectory($output) | Out-Null
    Get-ChildItem -LiteralPath $checks -File | Copy-Item -Destination $output
    $log=Join-Path $config 'Error.log'
    if(Test-Path -LiteralPath $log){ Copy-Item -LiteralPath $log -Destination $output; [IO.File]::ReadAllText($log) | Write-Output }
    if ($runner.ExitCode -ne 0) { throw "UI exited with $($runner.ExitCode)" }
    $report = [IO.File]::ReadAllText((Join-Path $output 'ui-results.json')) | ConvertFrom-Json
    if (-not $report.passed) { throw $report.failure }
    if ((Get-FileHash -LiteralPath $ini).Hash -ne $before -or (Test-Path -LiteralPath (Join-Path $config 'Backup\ChangeHistory.json'))) { throw 'Unexpected configuration or journal changes' }
    if ($report.fixtureToggleRequests -ne 1 -or $report.writes -ne 0 -or $report.unexpectedToggleRequests -ne 0) { throw 'Invalid toggle count' }
    if ($report.dialogsCanceled.Count -ne 9 -or $report.realized.Count -ne 4) { throw 'UI check coverage is incomplete' }
    if ($null -eq $report.EnhanceMenu -or $null -eq $report.GuidBlocked) { throw 'Advanced pages did not run' }
    Write-Output ("Verified WinUI. Realized {0}. Global {1} rows in {2} ms. Results {3}" -f ($report.realized -join ','),$report.Global.rows,$report.Global.durationMs,$output)
}
finally {
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
}
