# Pure map tile shadow tests: no Client build, Library, SlimDX or server required.
[CmdletBinding()]
param([string]$CompilerPath)
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
if (!$CompilerPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (!(Test-Path -LiteralPath $vswhere)) { throw 'Compiler discovery requires vswhere.exe; pass -CompilerPath explicitly.' }
    $CompilerPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1
}
if (!$CompilerPath -or !(Test-Path -LiteralPath $CompilerPath)) { throw 'C# compiler not found; pass -CompilerPath explicitly.' }
$testDirectory = Join-Path ([IO.Path]::GetTempPath()) ('ZirconMapTileShadowTests-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testDirectory) | Out-Null
try {
    $executable = Join-Path $testDirectory 'MapTileShadowTests.exe'
    & $CompilerPath /nologo /target:exe /platform:x86 /warnaserror+ ('/out:' + $executable) (Join-Path $repositoryRoot 'Client\Models\MapTileShadow.cs') (Join-Path $PSScriptRoot 'MapTileShadowTests.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Map tile shadow test compilation failed.' }
    & $executable
    if ($LASTEXITCODE -ne 0) { throw 'Map tile shadow tests failed.' }
} finally {
    $resolved = [IO.Path]::GetFullPath($testDirectory)
    $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if (!$resolved.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($resolved) -notmatch '^ZirconMapTileShadowTests-[a-f0-9]{32}$') { throw 'Refusing cleanup outside generated map tile shadow test directory.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
