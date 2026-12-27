# Shared by the navigation and launch checks. Never copy a profile, even from an installed package.
function New-CheckCopy([string] $ApplicationDir, [string] $OutputDirectory, [string] $Language, [switch] $Published) {
    if (!$IsWindows -or ![Environment]::UserInteractive) { throw 'An interactive Windows desktop is required.' }
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run without elevation.' }
    $source = [IO.Path]::TrimEndingDirectorySeparator((Resolve-Path -LiteralPath $ApplicationDir).ProviderPath)
    $output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
    $id = [guid]::NewGuid().ToString('N')
    $run = Join-Path ([IO.Path]::GetTempPath()) "Rmemu.WinUITest-$id"
    foreach ($path in $output, $run) {
        if ($path.StartsWith("$source\", [StringComparison]::OrdinalIgnoreCase)) { throw 'Keep results and temporary files outside the package.' }
    }
    if ((Test-Path -LiteralPath $output) -and (!(Test-Path -LiteralPath $output -PathType Container) -or [IO.Directory]::GetFileSystemEntries($output).Length)) {
        throw 'Choose an unused results directory.'
    }
    $files = @('Rmemu.exe','Rmemu.dll','Rmemu.Core.dll','Rmemu.runtimeconfig.json','Rmemu.deps.json','Rmemu.pri','App.xbf','MainWindow.xbf',
        'Views\MenuListView.xbf','Views\ProtectionView.xbf','Views\PreferencesView.xbf','Microsoft.WindowsAppRuntime.dll','Microsoft.UI.Xaml.dll')
    if ($Published) { $files += 'hostfxr.dll','hostpolicy.dll','coreclr.dll','System.Private.CoreLib.dll' }
    $assets = @('Languages\zh-CN.ini','Languages\en-US.ini','Dictionaries\Web\GuidInfosDic.ini','Dictionaries\Web\UwpModeItemsDic.xml',
        'Dictionaries\Web\EnhanceMenusDic.xml','Dictionaries\Web\DetailedEditDic.xml')
    foreach ($file in $files + @($assets | ForEach-Object { "Config\$_" })) {
        $item = Get-Item -LiteralPath (Join-Path $source $file)
        if ($item.PSIsContainer -or !$item.Length) { throw "Missing or empty application file $file" }
    }
    $runtime = ([IO.File]::ReadAllText((Join-Path $source 'Rmemu.runtimeconfig.json')) | ConvertFrom-Json).runtimeOptions
    if ($Published -and ($runtime.framework -or $runtime.frameworks -or $runtime.includedFrameworks.name -notcontains 'Microsoft.NETCore.App')) {
        throw 'Pass a self-contained WinUI package.'
    }
    if ($Published -and ((Test-Path -LiteralPath (Join-Path $source 'Rmemu.WinUI.exe')) -or
        (Test-Path -LiteralPath (Join-Path $source 'System.Windows.Forms.dll')))) { throw 'Unexpected legacy host or runtime in package.' }
    [IO.Directory]::CreateDirectory($output) | Out-Null
    New-Item -ItemType Directory -Path $run | Out-Null
    try {
        Get-ChildItem -LiteralPath $source -Force | Where-Object Name -ne 'Config' | Copy-Item -Destination $run -Recurse
        $config = Join-Path $run 'Config'
        $checks = Join-Path $config 'Checks'
        $roaming = Join-Path $run 'TestProfile\Roaming'
        foreach ($path in $checks, $roaming, (Join-Path $config 'Languages'), (Join-Path $config 'Dictionaries\Web')) {
            [IO.Directory]::CreateDirectory($path) | Out-Null
        }
        foreach ($asset in $assets) {
            [IO.File]::Copy((Join-Path $source "Config\$asset"), (Join-Path $config $asset))
        }
        $ini = Join-Path $config 'Config.ini'
        $settings = "[General]`r`nLanguage=$Language`r`nShowAdvancedTools=1`r`nHideDisabledItems=0`r`nUpdateFrequency=-1`r`nGuardAutoWatch=0`r`nGuardAutoRestore=0`r`nAutoBackup=0`r`n"
        [IO.File]::WriteAllText($ini, $settings, [Text.Encoding]::Unicode)
        return [pscustomobject]@{ Source=$source; Output=$output; Run=$run; Config=$config; Checks=$checks; Roaming=$roaming; Id=$id;
            Ini=$ini; Hash=(Get-FileHash -LiteralPath $ini).Hash; Journal=(Join-Path $config 'Backup\ChangeHistory.json') }
    }
    catch {
        Remove-Item -LiteralPath $run -Recurse -Force
        throw
    }
}

function New-CheckStartInfo($Copy) {
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $Copy.Run 'Rmemu.exe'))
    $start.UseShellExecute = $false
    $start.WorkingDirectory = $Copy.Run
    $start.Environment['APPDATA'] = $Copy.Roaming
    return $start
}

function Assert-CheckIsolation($Copy, [switch] $AllowFixtureJournal) {
    $log = Join-Path $Copy.Config 'Error.log'
    if (Test-Path -LiteralPath $log) {
        Copy-Item -LiteralPath $log -Destination $Copy.Output
        throw 'Application wrote Error.log'
    }
    if (Test-Path -LiteralPath (Join-Path $Copy.Roaming 'Rmemu')) { throw 'Unexpected roaming config fallback' }
    if (!$AllowFixtureJournal -and (Test-Path -LiteralPath $Copy.Journal)) { throw 'Unexpected change journal' }
    foreach ($name in 'baseline.json','locks.json') {
        if (Test-Path -LiteralPath (Join-Path $Copy.Config "Guard\$name")) { throw "Unexpected Guard data $name" }
    }
}
