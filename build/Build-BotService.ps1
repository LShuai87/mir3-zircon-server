[CmdletBinding()]
param([string]$OutputRoot, [string]$MSBuildPath, [switch]$IncludeServer, [switch]$IncludeRuntimeDiagnostics, [ValidateSet('Debug','Release')][string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
if (!$OutputRoot) { $OutputRoot = Join-Path ([IO.Path]::GetTempPath()) ('ZirconBotPackage-' + [guid]::NewGuid().ToString('N')) }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if (!$MSBuildPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $MSBuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
}
if (!$MSBuildPath -or !(Test-Path -LiteralPath $MSBuildPath)) { throw 'Install VS Build Tools with the .NET Framework 4.8 targeting pack, or pass -MSBuildPath.' }
[IO.Directory]::CreateDirectory($OutputRoot) | Out-Null
$projects = @('BotService')
if ($IncludeServer) { $projects += 'Server' }
foreach ($project in $projects) {
    $destination = Join-Path $OutputRoot $project
    & $MSBuildPath (Join-Path $repositoryRoot ($project + '\' + $project + '.csproj')) /t:Rebuild ('/p:Configuration=' + $Configuration) ('/p:OutDir=' + $destination + '\') ('/p:BaseIntermediateOutputPath=' + $OutputRoot + '\obj\$(MSBuildProjectName)\') /v:minimal /nologo
    if ($LASTEXITCODE -ne 0) { throw ($project + ' build failed.') }
}
if ($IncludeRuntimeDiagnostics) {
    $diagnostics = Join-Path $OutputRoot 'Diagnostics'
    & $MSBuildPath (Join-Path $repositoryRoot 'tests\dummy-player\GcRuntimeProbe.csproj') /t:Rebuild ('/p:Configuration=' + $Configuration) ('/p:OutDir=' + $diagnostics + '\') ('/p:BaseIntermediateOutputPath=' + $OutputRoot + '\obj\GcRuntimeProbe\') /v:minimal /nologo
    if ($LASTEXITCODE -ne 0) { throw 'Standalone runtime diagnostic build failed.' }
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'tests\dummy-player\Test-GcRuntime.ps1') -Destination (Join-Path $diagnostics 'Test-GcRuntime.ps1')
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'tests\dummy-player\RuntimeDiagnostics.README.md') -Destination (Join-Path $diagnostics 'README.md')
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'diagnostics\Watch-BotRuntime.ps1') -Destination (Join-Path $diagnostics 'Watch-BotRuntime.ps1')
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'diagnostics\RuntimeTrace.README.md') -Destination (Join-Path $diagnostics 'RuntimeTrace.README.md')
}
Write-Output ('Package root: ' + $OutputRoot)
