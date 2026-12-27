#Requires -Version 7.0
[CmdletBinding()]
param(
    [Alias('OutputDir')]
    [ValidateNotNullOrEmpty()]
    [string] $OutputDirectory = (Join-Path $PSScriptRoot "..\artifacts\publish\winui-x64-$(Get-Date -Format yyyyMMdd-HHmmss-fff)")
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$winUi = Join-Path $repo 'Rmemu.WinUI'
$destination = [IO.Path]::TrimEndingDirectorySeparator($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory))
if (Test-Path -LiteralPath $destination) {
    throw "Choose a new output directory to preserve existing files and Config. Already present at $destination"
}

function Assert-PublishedFile([string] $Directory, [string] $RelativePath) {
    $path = Join-Path $Directory $RelativePath
    if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
        throw "Missing or empty published file $RelativePath"
    }
}

function Assert-SelfContainedApp([string] $Directory, [string] $Name) {
    foreach ($suffix in '.exe', '.dll', '.runtimeconfig.json', '.deps.json') {
        Assert-PublishedFile $Directory "$Name$suffix"
    }
    $runtime = (Get-Content -LiteralPath (Join-Path $Directory "$Name.runtimeconfig.json") -Raw | ConvertFrom-Json).runtimeOptions
    $frameworks = $runtime.includedFrameworks.name
    if ($runtime.tfm -ne 'net11.0' -or $runtime.framework -or $runtime.frameworks -or
        @($frameworks).Count -ne 1 -or $frameworks -notcontains 'Microsoft.NETCore.App') {
        throw "$Name must contain only the self-contained .NET 11 base runtime."
    }
    $deps = Get-Content -LiteralPath (Join-Path $Directory "$Name.deps.json") -Raw | ConvertFrom-Json -AsHashtable
    if ($deps.runtimeTarget.name -notlike '*/win-x64') {
        throw "Unexpected runtime target for $Name ($($deps.runtimeTarget.name))"
    }
}

# A sibling staging directory keeps the final move on the same volume. Never publish into an installation.
$parent = Split-Path -Parent $destination
$stage = Join-Path $parent ('.rmemu-' + [guid]::NewGuid().ToString('N'))
$payload = Join-Path $stage 'package'
[IO.Directory]::CreateDirectory($parent) | Out-Null
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    $options = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:Platform=x64', '-p:CopyOutputSymbolsToPublishDirectory=false')
    & dotnet publish (Join-Path $winUi 'Rmemu.WinUI.csproj') @options -p:WindowsAppSDKSelfContained=true -o $payload
    if ($LASTEXITCODE -ne 0) { throw "WinUI publish failed with exit code $LASTEXITCODE" }

    $guide = Join-Path $payload 'build'
    [IO.Directory]::CreateDirectory($guide) | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md'),(Join-Path $PSScriptRoot 'dependencies.md') -Destination $guide
    foreach ($name in 'Config.ini', 'Theme.ini', 'Backup', 'Guard', 'Error.log', 'Checks') {
        if (Test-Path -LiteralPath (Join-Path $payload "Config\$name")) { throw "Unexpected personal data in Config\$name" }
    }
    # The project reference can contribute a separate PDB independently of the SDK publish switch.
    foreach ($symbol in 'Rmemu.Core.pdb', 'Rmemu.pdb') {
        $symbolPath = Join-Path $payload $symbol
        if (Test-Path -LiteralPath $symbolPath -PathType Leaf) { Remove-Item -LiteralPath $symbolPath }
    }
    Assert-SelfContainedApp $payload 'Rmemu'
    foreach ($file in @(
        'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll', 'System.Private.CoreLib.dll', 'Rmemu.Core.dll',
        'Microsoft.WindowsAppRuntime.dll', 'Microsoft.UI.Xaml.dll', 'Microsoft.UI.Xaml.Controls.dll',
        'Microsoft.UI.Composition.OSSupport.dll', 'Microsoft.UI.Windowing.dll',
        'Rmemu.pri', 'App.xbf', 'MainWindow.xbf',
        'Config\Languages\zh-CN.ini', 'Config\Languages\en-US.ini', 'Config\Dictionaries\Web\GuidInfosDic.ini',
        'Config\Dictionaries\Web\UwpModeItemsDic.xml', 'Config\Dictionaries\Web\EnhanceMenusDic.xml',
        'Config\Dictionaries\Web\DetailedEditDic.xml', 'README.md', 'README-en.md', 'build\README.md', 'LICENSE'
    )) {
        Assert-PublishedFile $payload $file
    }
    foreach ($page in Get-ChildItem -LiteralPath $winUi -File -Filter '*.xaml' -Recurse) {
        $relative = [IO.Path]::GetRelativePath($winUi, $page.FullName)
        if ($relative -match '^(bin|obj)[\\/]') { continue }
        Assert-PublishedFile $payload ([IO.Path]::ChangeExtension($relative, '.xbf'))
    }

    & (Join-Path $PSScriptRoot 'audit-dependencies.ps1') -Package $payload -ProductOnly
    # Move fails if another publisher created the destination during the build.
    [IO.Directory]::Move($payload, $destination)
    Write-Output "Published single WinUI entry Rmemu.exe in $destination"
}
finally {
    Remove-Item -LiteralPath $stage -Recurse -Force
}
