#Requires -Version 7.0
# Offline structural check. Run after restore/build. The optional payload is inspected, never loaded.
[CmdletBinding()]
param([string] $Package, [string] $Report, [switch] $ProductOnly)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$dependencies = @('Microsoft.WindowsAppSDK.WinUI', 'Microsoft.WindowsAppSDK.Runtime')
$allowed = $dependencies + @('Microsoft.WindowsAppSDK.Foundation', 'Microsoft.WindowsAppSDK.InteractiveExperiences',
    'Microsoft.WindowsAppSDK.Base', 'Microsoft.Web.WebView2', 'Microsoft.Windows.SDK.BuildTools', 'Microsoft.Windows.SDK.BuildTools.MSIX')
$expected = [ordered]@{
    'Rmemu/Rmemu.csproj' = @()
    'Rmemu.WinUI/Rmemu.WinUI.csproj' = @('Rmemu/Rmemu.csproj')
    'tests/Rmemu.Regression/Rmemu.Regression.csproj' = @('Rmemu/Rmemu.csproj')
    'tests/Rmemu.DesktopChecks/Rmemu.DesktopChecks.csproj' = @('Rmemu.WinUI/Rmemu.WinUI.csproj')
}
$summary = [ordered]@{ projects = [ordered]@{}; packages = @(); payload = $null }
foreach ($project in $expected.Keys) {
    if ($ProductOnly -and $project.StartsWith('tests/')) { continue }
    $file = Join-Path $repo $project
    $folder = Split-Path -Parent $file
    $xml = [xml][IO.File]::ReadAllText($file)
    $isUi = $project -eq 'Rmemu.WinUI/Rmemu.WinUI.csproj'
    $edges = @($xml.SelectNodes('//ProjectReference') | ForEach-Object {
        [IO.Path]::GetRelativePath($repo, [IO.Path]::GetFullPath($_.Include, $folder)).Replace('\','/')
    })
    if (($edges -join ';') -ne ($expected[$project] -join ';')) { throw "Unexpected project dependency: $project -> $edges" }
    if ($xml.SelectNodes('//Reference|//COMReference|//FrameworkReference|//UseWindowsForms|//UseWPF').Count) {
        throw "Review additional frameworks, binary or COM dependencies in $project"
    }
    $assets = [IO.File]::ReadAllText((Join-Path $folder 'obj/project.assets.json')) | ConvertFrom-Json -AsHashtable -Depth 128
    $direct = @($assets.project.frameworks.Values | ForEach-Object { $_.dependencies.Keys } | Where-Object { $_ } | Sort-Object -Unique)
    $resolved = @($assets.libraries.GetEnumerator() | Where-Object { $_.Value.type -eq 'package' })
    if ($isUi) {
        if (($direct -join ';') -ne (($dependencies | Sort-Object) -join ';')) { throw "Review direct dependencies: $direct" }
    } elseif ($direct.Count -or $resolved.Count) { throw "Unexpected NuGet dependency in $project" }
    foreach ($framework in $assets.project.frameworks.Values) {
        if ($framework.frameworkReferences.Keys -match '^Microsoft\.WindowsDesktop') { throw "Windows Desktop runtime in $project" }
    }
    foreach ($item in $resolved) {
        $id, $version = $item.Key.Split('/',2)
        if ($id -notin $allowed) { throw "Review new transitive dependency: $id" }
        $spec = $null
        foreach ($cache in $assets.packageFolders.Keys) {
            $candidate = Join-Path $cache $item.Value.path ($id.ToLowerInvariant() + '.nuspec')
            if ([IO.File]::Exists($candidate)) { $spec = $candidate; break }
        }
        if (!$spec) { throw "Missing package metadata: $id" }
        $metadata = ([xml][IO.File]::ReadAllText($spec)).package.metadata
        $license = $metadata.license
        $terms = if ($license.type -eq 'file') {
            $licensePath = Join-Path (Split-Path -Parent $spec) $license.InnerText
            if (![IO.File]::Exists($licensePath)) { throw "Missing license: $id" }
            $license.InnerText
        } elseif ($license.type -eq 'expression') { $license.InnerText } else { $metadata.licenseUrl }
        if (!$terms) { throw "No license metadata: $id" }
        $summary.packages += [ordered]@{ id=$id; version=$version; direct=($id -in $direct); terms=$terms; sha512=$item.Value.sha512 }
    }
    $summary.projects[$project] = [ordered]@{ references=$edges; direct=$direct; totalPackages=$resolved.Count }
}
if ($Package) {
    $dir = (Resolve-Path -LiteralPath $Package).Path
    $runtime = ([IO.File]::ReadAllText((Join-Path $dir 'Rmemu.runtimeconfig.json')) | ConvertFrom-Json).runtimeOptions
    $files = @(Get-ChildItem -LiteralPath $dir -Recurse -File -Force)
    $unexpected = @($files.Name -match '^(Rmemu\.WinUI\.|Rmenu-Classic\.cmd|System\.Windows\.Forms\.|System\.Drawing\.Common\.|Presentation(Core|Framework)\.|WindowsFormsIntegration\.)')
    $hosts = @($files.Name -like 'Rmemu*.exe')
    $deps = [IO.File]::ReadAllText((Join-Path $dir 'Rmemu.deps.json')) | ConvertFrom-Json -AsHashtable -Depth 128
    if ($hosts.Count -ne 1 -or $hosts[0] -ne 'Rmemu.exe' -or $unexpected.Count -or
        ($runtime.includedFrameworks.name -join ';') -ne 'Microsoft.NETCore.App' -or $runtime.framework -or $runtime.frameworks -or
        ($deps.libraries.Keys -match 'Microsoft\.WindowsDesktop\.App') -or !($deps.libraries.Keys -match '^Rmemu\.Core/')) {
        throw "Not a single-host .NET WinUI payload. Hosts=$hosts, unexpected files=$unexpected"
    }
    $summary.payload = [ordered]@{ host=$hosts[0]; frameworks=$runtime.includedFrameworks; files=$files.Count; bytes=($files | Measure-Object Length -Sum).Sum }
}
if ($Report) {
    $json = $summary | ConvertTo-Json -Depth 10
    [IO.File]::WriteAllText($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Report), $json + "`n")
}
Write-Output "Dependency checks passed: $($summary.projects.Count) projects, headless core, $($dependencies.Count) direct UI packages, $($summary.packages.Count) resolved packages."
