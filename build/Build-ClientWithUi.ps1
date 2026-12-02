# Builds a separate local client with legacy assets and a verified OfficialV1 skin.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$ResourceRoot,
    [string]$UiPackagePath,
    [string]$MSBuildPath
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'game-ui\GameUiReleaseTools.ps1')
$repo = Split-Path -Parent $PSScriptRoot
$workspace = Split-Path -Parent $repo
if (!$ResourceRoot) { $ResourceRoot = Join-Path $repo 'data' }

function Resolve-BuildPath([string]$Path) {
    Get-GameUiFullPath ($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path))
}

$resource = Resolve-BuildPath $ResourceRoot
$output = Resolve-BuildPath $OutputDirectory
$parent = [IO.Path]::GetDirectoryName($output)
foreach ($path in @($resource, $output)) { Assert-GameUiOrdinaryPath $path }
if (!$parent -or (Test-Path -LiteralPath $output)) { throw "Output must be a new directory: $output" }
if ((Test-GameUiWithin $output $resource) -or (Test-GameUiWithin $resource $output)) {
    throw 'Output and base assets must be in disjoint directories.'
}
if (Test-GameUiWithin $output 'E:\Program Files\ShengquGames\Mir3') {
    throw 'The official game installation is read-only; choose a separate output directory.'
}
if (!(Test-Path -LiteralPath $resource -PathType Container)) { throw "Base asset directory not found: $resource" }

$packageRelative = 'Data\GameUI\OfficialV1.Zl'
if ($UiPackagePath) {
    $package = Resolve-BuildPath $UiPackagePath
} else {
    $catalog = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'game-ui\asset-manifest.json') -Raw | ConvertFrom-Json
    $candidates = @(
        (Join-Path $resource $packageRelative)
        (Join-Path $workspace "$Configuration\Client\$packageRelative")
        (Join-Path $workspace "Debug\Client\$packageRelative")
        (Join-Path $workspace "Release\Client\$packageRelative")
    ) | Select-Object -Unique
    $package = $null
    foreach ($candidate in $candidates) {
        if (!(Test-Path -LiteralPath $candidate -PathType Leaf)) { continue }
        Assert-GameUiOrdinaryPath $candidate
        if ((Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash -ieq $catalog.package.sha256) {
            $package = $candidate
            break
        }
    }
    if (!$package) { throw 'No matching OfficialV1.Zl was found beside the base assets or the standard client outputs. Pass -UiPackagePath.' }
}
Assert-GameUiOrdinaryPath $package
if (!(Test-Path -LiteralPath $package -PathType Leaf)) { throw "UI package not found: $package" }

if (!$MSBuildPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
        $MSBuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
    }
}
if (!$MSBuildPath) { throw 'Install VS Build Tools with the .NET Framework 4.8 targeting pack, or pass -MSBuildPath.' }
$MSBuildPath = Resolve-BuildPath $MSBuildPath
if (!(Test-Path -LiteralPath $MSBuildPath -PathType Leaf)) { throw "MSBuild not found: $MSBuildPath" }

# Publish only after compilation, UI inspection and all asset copies succeed.
$stage = Join-Path $parent ('.zircon-client-' + [guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $stage) { throw "Staging directory already exists: $stage" }
[IO.Directory]::CreateDirectory($stage) | Out-Null
try {
    & $MSBuildPath (Join-Path $repo 'Client\Client.csproj') /t:Build ('/p:Configuration=' + $Configuration) `
        /p:Platform=AnyCPU ('/p:OutDir=' + $stage + '/') /nologo /v:minimal | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Client build failed (MSBuild $LASTEXITCODE)." }
    & (Join-Path $PSScriptRoot 'Setup-ClientRuntime.ps1') -OutputDirectories @($stage)

    Write-Host "Checking OfficialV1 package: $package"
    $ui = & (Join-Path $PSScriptRoot 'game-ui\Prepare-GameUiPreview.ps1') -ClientDirectory $stage -PackagePath $package
    & (Join-Path $PSScriptRoot 'Setup-ClientAssets.ps1') -ResourceRoot $resource -OutputDirectories @($stage) -ExcludeGameUi

    Assert-GameUiOrdinaryPath $output
    [IO.Directory]::Move($stage, $output)
    Write-Host "Client package ready: $output"
    if (!$ui.runtimeReady) { Write-Warning 'Local/test package only: the compiled OfficialV1 release gate is not ready.' }
    [pscustomobject]@{
        OutputDirectory = $output
        Configuration = $Configuration
        PreviewLauncher = Join-Path $output 'Start-OfficialUiPreview.cmd'
        LegacyLauncher = Join-Path $output 'Start-LegacyUi.cmd'
        UiSha256 = $ui.packageSha256
        UiFrameCount = $ui.frameCount
        RuntimeReady = $ui.runtimeReady
    }
} finally {
    if (Test-Path -LiteralPath $stage) {
        $cleanup = Get-GameUiFullPath $stage
        if ([IO.Path]::GetDirectoryName($cleanup) -ne $parent -or
            [IO.Path]::GetFileName($cleanup) -cnotmatch '^\.zircon-client-[0-9a-f]{32}$') {
            throw "Refusing unsafe build cleanup: $cleanup"
        }
        Assert-GameUiOrdinaryPath $cleanup
        Remove-Item -LiteralPath $cleanup -Recurse -Force
    }
}
