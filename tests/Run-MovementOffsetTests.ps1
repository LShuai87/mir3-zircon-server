# Pure movement offset tests: no Client build, Library, SlimDX or server required.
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
$testDirectory = Join-Path ([IO.Path]::GetTempPath()) ('ZirconMovementOffsetTests-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testDirectory) | Out-Null
try {
    $executable = Join-Path $testDirectory 'MovementOffsetTests.exe'
    & $CompilerPath /nologo /target:exe /platform:x86 /warnaserror+ /r:System.Drawing.dll ('/out:' + $executable) (Join-Path $repositoryRoot 'Client\Models\MovementOffset.cs') (Join-Path $PSScriptRoot 'MovementOffsetTests.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Movement offset test compilation failed.' }
    & $executable
    if ($LASTEXITCODE -ne 0) { throw 'Movement offset tests failed.' }
} finally {
    $resolved = [IO.Path]::GetFullPath($testDirectory)
    $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if (!$resolved.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($resolved) -notmatch '^ZirconMovementOffsetTests-[a-f0-9]{32}$') { throw 'Refusing cleanup outside generated movement offset test directory.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
