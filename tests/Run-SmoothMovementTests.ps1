# Exercises Client movement, cursor picking and trace lifecycle; no window, network or login.
[CmdletBinding()]
param([string]$CompilerPath, [string]$ClientDirectory, [ValidateSet("hot-switch", "item-hit", "occlusion", "run-cadence", "npc-shadow", "east-shelter-shadow")][string]$Case)
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
if (!$CompilerPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $CompilerPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1
}
if (!$CompilerPath -or !(Test-Path -LiteralPath $CompilerPath)) { throw 'C# compiler not found.' }
if (!$ClientDirectory) { $ClientDirectory = Join-Path $repositoryRoot '..\Debug\Client' }
$ClientDirectory = (Resolve-Path -LiteralPath $ClientDirectory).Path
$client = Join-Path $clientDirectory 'Zircon.exe'
if (!(Test-Path -LiteralPath $client)) { throw 'Build Client Debug first.' }
$testDirectory = Join-Path ([IO.Path]::GetTempPath()) ('ZirconSmoothMovementTests-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testDirectory) | Out-Null
try {
    Copy-Item -LiteralPath $client -Destination $testDirectory
    Get-ChildItem -LiteralPath $clientDirectory -Filter '*.dll' | Copy-Item -Destination $testDirectory
    $executable = Join-Path $testDirectory 'SmoothMovementTests.exe'
    & $CompilerPath /nologo /target:exe /platform:x86 /unsafe+ /warnaserror+ /r:System.Drawing.dll /r:System.Windows.Forms.dll ('/r:' + $client) ('/r:' + (Join-Path $clientDirectory 'Library.dll')) ('/r:' + (Join-Path $clientDirectory 'SlimDX.dll')) ('/out:' + $executable) (Join-Path $PSScriptRoot 'SmoothMovementTests.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Smooth movement test compilation failed.' }
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'ImageManager\app.config') -Destination ($executable + '.config')
    Push-Location -LiteralPath $testDirectory
    try { if ($Case) { & $executable $Case } else { & $executable }; if ($LASTEXITCODE -ne 0) { throw 'Smooth movement tests failed.' } }
    finally { Pop-Location }
} finally {
    $resolved = [IO.Path]::GetFullPath($testDirectory)
    $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if (!$resolved.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($resolved) -notmatch '^ZirconSmoothMovementTests-[a-f0-9]{32}$') { throw 'Refusing cleanup outside generated smooth movement test directory.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
