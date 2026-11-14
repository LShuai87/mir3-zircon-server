# Compile actual controller, search, gate and NPC DTO against isolated scene stubs.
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
$testDirectory = Join-Path ([IO.Path]::GetTempPath()) ('ZirconMapNavigationControllerTests-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testDirectory) | Out-Null
try {
    $executable = Join-Path $testDirectory 'MapNavigationControllerTests.exe'
    $sources = @(
        (Join-Path $repositoryRoot 'Client\Navigation\MapNavigationController.cs'),
        (Join-Path $repositoryRoot 'Client\Navigation\NavigationSearch.cs'),
        (Join-Path $repositoryRoot 'Client\Navigation\NavigationMoveGate.cs'),
        (Join-Path $repositoryRoot 'Client\Navigation\NavigationGrid.cs'),
        (Join-Path $repositoryRoot 'Client\Models\Automation\ActionContext.cs'),
        (Join-Path $repositoryRoot 'Client\Models\Automation\AutomaticActionCoordinator.cs'),
        (Join-Path $repositoryRoot 'Client\Models\Automation\AutomaticActionExecutor.cs'),
        (Join-Path $repositoryRoot 'Library\Network\MapNpcEntry.cs'),
        (Join-Path $PSScriptRoot 'map-navigation\MapNavigationControllerStubs.cs'),
        (Join-Path $PSScriptRoot 'MapNavigationControllerTests.cs')
    )
    Write-Output ('Controller SHA256: ' + (Get-FileHash -LiteralPath $sources[0] -Algorithm SHA256).Hash)
    & $CompilerPath /nologo /target:exe /platform:x86 /warnaserror+ /r:System.Drawing.dll /r:System.Windows.Forms.dll ('/out:' + $executable) @sources
    if ($LASTEXITCODE -ne 0) { throw 'Map navigation controller test compilation failed.' }
    & $executable
    if ($LASTEXITCODE -ne 0) { throw 'Controller regressions failed; see individual FAIL lines.' }
} finally {
    $resolved = [IO.Path]::GetFullPath($testDirectory)
    $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if (!$resolved.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($resolved) -notmatch '^ZirconMapNavigationControllerTests-[a-f0-9]{32}$') { throw 'Refusing cleanup outside generated controller test directory.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}