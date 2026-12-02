# Builds a portable skin-only patch for an existing compatible client.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [string]$ClientDirectory,
    [string]$PackagePath,
    [string]$CompilerPath
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'GameUiReleaseTools.ps1')
if (!$ClientDirectory) {
    $workspace = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
    $ClientDirectory = Join-Path $workspace 'Release\Client'
}
$client = Get-GameUiFullPath ($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ClientDirectory))
if (!$PackagePath) { $PackagePath = Join-Path $client 'Data\GameUI\OfficialV1.Zl' }
$package = Get-GameUiFullPath ($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PackagePath))
$output = Get-GameUiFullPath ($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath))
foreach ($path in @($client, $package, $output)) { Assert-GameUiOrdinaryPath $path }
$extension = [IO.Path]::GetExtension($output)
if ($extension -notin '.zip', '.exe' -or (Test-Path -LiteralPath $output)) {
    throw "Output must be a new .zip or .exe file: $output"
}
foreach ($name in @('Zircon.exe', 'Library.dll', 'SlimDX.dll')) {
    $file = Join-Path $client $name
    Assert-GameUiOrdinaryPath $file
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing client runtime: $file" }
}
if (!(Test-Path -LiteralPath $package -PathType Leaf)) { throw "UI package not found: $package" }

$files = [ordered]@{
    'OfficialV1.Zl' = $package
    'Install-OfficialUi.ps1' = Join-Path $PSScriptRoot 'Prepare-GameUiPreview.ps1'
    'GameUiReleaseTools.ps1' = Join-Path $PSScriptRoot 'GameUiReleaseTools.ps1'
    'Read-GameUiReleaseContract.ps1' = Join-Path $PSScriptRoot 'Read-GameUiReleaseContract.ps1'
}
$parent = [IO.Path]::GetDirectoryName($output)
$temporary = Join-Path $parent ('.gameui-' + [guid]::NewGuid().ToString('N') + $extension)
$lease = [IO.File]::Open($package, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    $contract = Invoke-GameUiContractInspection $client $package
    [IO.Directory]::CreateDirectory($parent) | Out-Null
    if ($extension -ieq '.exe') {
        if (!$CompilerPath) {
            $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
            if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
                $CompilerPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1
            }
        }
        if (!$CompilerPath -or !(Test-Path -LiteralPath $CompilerPath -PathType Leaf)) {
            throw 'Install Visual Studio Build Tools or pass -CompilerPath to Roslyn csc.exe.'
        }
        $resourceArgs = @($files.GetEnumerator() | ForEach-Object { '/resource:"' + $_.Value + '",' + $_.Key })
        $icon = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'Client\Zircon.ico'
        & $CompilerPath /nologo /target:winexe /optimize+ /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll `
            ('/win32icon:' + $icon) ('/out:' + $temporary) @resourceArgs (Join-Path $PSScriptRoot 'OfficialUiInstaller.cs') | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Installer compilation failed (csc $LASTEXITCODE)." }
    } else {
        Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
        $files['README.txt'] = Join-Path $PSScriptRoot 'OfficialUiAssetPatch.txt'
        $archive = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($entry in $files.GetEnumerator()) {
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $entry.Value, $entry.Key) | Out-Null
            }
        } finally { $archive.Dispose() }
    }
    [IO.File]::Move($temporary, $output)
    [pscustomobject]@{
        OutputPath = $output
        SizeBytes = (Get-Item -LiteralPath $output).Length
        UiSha256 = $contract.packageSha256
        UiFrameCount = @($contract.frames).Count
    }
} finally {
    $lease.Dispose()
    if (Test-Path -LiteralPath $temporary -PathType Leaf) { Remove-Item -LiteralPath $temporary -Force }
}
