#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ApplicationDir,
    [ValidateNotNullOrEmpty()][string] $OutputDirectory = "artifacts/winui-review-$(Get-Date -Format yyyyMMdd-HHmmss-fff)",
    [ValidateSet('zh-CN','en-US')][string] $Language = 'zh-CN',
    [switch] $FullReview,
    [ValidateRange(1,2147483)][int] $TimeoutSeconds = 150
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'isolated-copy.ps1')

function Assert-DesktopReport($Report) {
    if ($Report.passed -isnot [bool] -or !$Report.passed) { throw "UI check failed. $($Report.failure)" }
    if ($Report.runId -cne $copy.Id -or $Report.language -ne $Language -or $Report.fullReview -ne $FullReview.IsPresent) { throw 'Unexpected test run or language.' }
    if (!$Report.iconChecked -or $Report.fixtureToggleRequests -ne 1 -or $Report.unexpectedToggleRequests -ne 0 -or $Report.unknownRows -ne 250 -or
        $Report.realized.Count -ne 4 -or !$Report.windowRestored -or !$Report.guardFixture -or !$Report.narrowWidthDip) { throw 'UI coverage is incomplete.' }
    $routes = 'Home','File','Folder','Directory','Background','Desktop','Drive','AllObjects','Computer','RecycleBin','Library','ShellNew','SendTo','OpenWith',
        'WinX','CustomExtension','PerceivedType','DirectoryType','LnkFile','UwpLnk','ExeFile','UnknownType','Analyze','Global','Modern','EnhanceMenu',
        'DetailedEdit','DragDrop','CommandStore','CustomRegPath','GuidBlocked','IE','Guard','History','Settings','Languages','Dictionaries','About'
    foreach ($route in $routes) {
        if ($Report.$route.loadIssues -ne 0) { throw "Missing or failed route $route" }
    }
    $screens = @('home','home-Light','home-Dark','Directory','Guard','guard-fixture','History','Settings','narrow','Modern','Analyze')
    $passes = if ($FullReview) { 4 } else { 1 }
    if ($Report.visits.Count -ne $passes * $Report.routes.Count -or $Report.routes.Count -lt $routes.Count) { throw 'Incomplete route coverage.' }
    $seen = @{}
    foreach ($visit in $Report.visits) {
        $name = if ($FullReview) { "$($visit.theme)-$($visit.size)-$($visit.route)" } else { $visit.route }
        if ($seen[$name] -or $visit.metrics.loadIssues -ne 0 -or $visit.widthDip -le 0 -or $visit.heightDip -le 0) { throw "Invalid visit $name" }
        $seen[$name] = $true
    }
    foreach ($route in $routes) {
        if (!$FullReview) {
            if (!$seen[$route]) { throw "Missing visit $route" }
            continue
        }
        foreach ($prefix in 'Light-compact','Light-desktop','Dark-compact','Dark-desktop') {
            if (!$seen["$prefix-$route"]) { throw "Missing visit $prefix-$route" }
            $screens += "$prefix-$route"
        }
    }
    if ($FullReview) { $screens += 'fixture-toggle-restored','fixture-history' }
    foreach ($name in $screens) {
        if (!(Test-Path -LiteralPath (Join-Path $copy.Checks "$name.png") -PathType Leaf)) { throw "Missing screenshot $name" }
    }
    foreach ($scene in 'File','Directory','OpenWith','IE','CustomExtension','DragDrop','Modern','ShellNew','SendTo','WinX') {
        $expected = if ($scene -in 'ShellNew','SendTo','WinX') { 2 } else { 1 }
        if (@($Report.dialogsCanceled | Where-Object { $_ -eq $scene }).Count -ne $expected * $passes) { throw "Unexpected canceled dialog count on $scene" }
    }
    if (!$FullReview) {
        if ($Report.writes -ne 0) { throw 'Unexpected changes during read-only review.' }
        return
    }
    if (!$Report.fixtureTogglePassed -or $Report.writes -ne 2 -or ($Report.fixtureReadback -join ',') -ne 'True,False,True') { throw 'Missing fixture transitions.' }
    $entries = ([IO.File]::ReadAllText($copy.Journal) | ConvertFrom-Json).Entries
    if ($entries.Count -ne 2) { throw 'Expected exactly two fixture transactions.' }
    $path = "HKEY_CURRENT_USER\$fixtureKey\shell\DesktopFixture"
    foreach ($entry in $entries) {
        if (!$entry.IsUndoable -or $entry.IsUndone -or $entry.Target -ne $path -or $entry.FileChange -or
            $entry.RegistryChanges.Count -ne 1 -or $entry.RegistryChanges[0].Path -ne $path) { throw 'Unexpected transaction outside the fixture.' }
    }
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$fixtureKey\shell\DesktopFixture")
    try {
        if (!$key -or $key.GetValue('MUIVerb') -ne $copy.Id -or $key.GetValueNames().Count -ne 1) { throw 'Fixture was not restored.' }
    }
    finally { if ($key) { $key.Dispose() } }
}

$copy = New-CheckCopy $ApplicationDir $OutputDirectory $Language
$fixtureKey = "Software\Rmemu.DesktopChecks\$($copy.Id)"
$created = $false
$runner = $null
$summary = [ordered]@{ StartedUtc=[DateTime]::UtcNow; Completed=$false; Issues=[Collections.Generic.List[string]]::new();
    ConfigDirectory=$copy.Config; StartupEntryPoint='Rmemu.exe'; FullReview=$FullReview.IsPresent; FixtureTogglePassed=$false }
try {
    $start = New-CheckStartInfo $copy
    $start.ArgumentList.Add('--desktop-check')
    $start.Environment['RMEMU_DESKTOP_CHECK_ID'] = $copy.Id
    $start.Environment['RMEMU_DESKTOP_FULL_REVIEW'] = if ($FullReview) { '1' } else { '0' }
    if ($FullReview) {
        $existing = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($fixtureKey)
        if ($existing) { $existing.Dispose(); throw 'Fixture key already exists.' }
        $root = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($fixtureKey)
        $created = $true
        try {
            $verb = $root.CreateSubKey('shell\DesktopFixture')
            try {
                $verb.SetValue('MUIVerb', $copy.Id)
                $command = $verb.CreateSubKey('command')
                try { $command.SetValue('', 'desktop-checks-never-execute.exe') }
                finally { $command.Dispose() }
            }
            finally { $verb.Dispose() }
        }
        finally { $root.Dispose() }
    }
    $runner = [Diagnostics.Process]::Start($start)
    if (!$runner.WaitForExit($TimeoutSeconds * 1000)) { throw "WinUI check exceeded $TimeoutSeconds seconds." }
    if ($runner.ExitCode -ne 0) { throw "UI exited with $($runner.ExitCode)" }
    $report = [IO.File]::ReadAllText((Join-Path $copy.Checks 'ui-results.json')) | ConvertFrom-Json
    Assert-DesktopReport $report
    $summary.FixtureTogglePassed = $report.fixtureTogglePassed
    $summary.DeviceDpi = $report.deviceDpi
    $summary.Routes = $report.routes
    $summary.Visits = $report.visits
    $summary.Modals = $report.dialogsCanceled
    $summary.ScreenshotFiles = $report.screenshots
    $summary.Limits = $report.limits
    $summary.Completed = $true
}
catch { $summary.Issues.Add("Line $($_.InvocationInfo.ScriptLineNumber) - $($_.Exception.Message)") }
finally {
    if ($runner) {
        try {
            if (!$runner.HasExited) { $runner.Kill(); if (!$runner.WaitForExit(5000)) { throw 'Could not stop the test app.' } }
        }
        catch { $summary.Issues.Add($_.Exception.Message) }
        finally { $runner.Dispose() }
    }
    if ($created) {
        try { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($fixtureKey, $true) }
        catch { $summary.Issues.Add("Cleanup failed for HKCU\$fixtureKey. $($_.Exception.Message)") }
    }
    try {
        Get-ChildItem -LiteralPath $copy.Checks -File | Copy-Item -Destination $copy.Output
        Assert-CheckIsolation $copy -AllowFixtureJournal:$FullReview
        if ((Get-FileHash -LiteralPath $copy.Ini).Hash -ne $copy.Hash) { throw 'Unexpected settings change.' }
    }
    catch { $summary.Issues.Add($_.Exception.Message) }
    try { Remove-Item -LiteralPath $copy.Run -Recurse -Force }
    catch { $summary.Issues.Add($_.Exception.Message) }
    $summary.UpdatedUtc = [DateTime]::UtcNow
    $summary.ErrorCount = $summary.Issues.Count
    $summary.Completed = $summary.Completed -and !$summary.ErrorCount
    $summary | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath (Join-Path $copy.Output 'report.json') -Encoding utf8
}
if (!$summary.Completed) { throw "Desktop checks failed. $($summary.Issues -join ' / ') See $($copy.Output)\report.json" }
Write-Output ("Verified WinUI. Visits {0}. Dialogs {1}. Global {2} rows in {3} ms. Results {4}" -f $summary.Visits.Count,$summary.Modals.Count,$report.Global.rows,$report.Global.durationMs,$copy.Output)
