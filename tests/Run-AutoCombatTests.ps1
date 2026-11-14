# Compiles actual policies, selector, settings and executor; no Client/D3D initialization.
[CmdletBinding()]
param([string]$CompilerPath)
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
if (!$CompilerPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $CompilerPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1
}
$library = [IO.Path]::GetFullPath((Join-Path $repositoryRoot '..\Debug\Client\Library.dll'))
$testDirectory = Join-Path ([IO.Path]::GetTempPath()) ('ZirconAutoCombatTests-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testDirectory) | Out-Null
try {
    Copy-Item -LiteralPath $library -Destination $testDirectory
    $sources = @('Client/Models/Automation/ActionContext.cs','Client/Models/Automation/AutomaticActionCoordinator.cs','Client/Models/Automation/AutomaticActionExecutor.cs','Client/Navigation/NavigationMoveGate.cs','Client/Navigation/NavigationSearch.cs','Client/Navigation/NavigationGrid.cs','Client/Models/Combat/AutoCombatState.cs','Client/Models/Combat/AutoCombatSettings.cs','Client/Models/Combat/AutoCombatSkillPolicy.cs','Client/Models/Combat/AutoCombatTargetSelector.cs','Client/Envir/AutoCombatSettingsStore.cs','tests/auto-combat/AutoCombatTests.cs') | ForEach-Object { Join-Path $repositoryRoot $_ }
    $executable = Join-Path $testDirectory 'AutoCombatTests.exe'
    & $CompilerPath /nologo /target:exe /platform:x86 /warnaserror+ /r:System.Drawing.dll /r:System.Web.Extensions.dll ('/r:' + $library) ('/out:' + $executable) @sources
    if ($LASTEXITCODE -ne 0) { throw 'Auto combat test compilation failed.' }
    Push-Location -LiteralPath $testDirectory
    try { & $executable; if ($LASTEXITCODE -ne 0) { throw 'Auto combat tests failed.' } } finally { Pop-Location }
} finally {
    $resolved = [IO.Path]::GetFullPath($testDirectory)
    $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if (!$resolved.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($resolved) -notmatch '^ZirconAutoCombatTests-[a-f0-9]{32}$') { throw 'Refusing cleanup outside generated test directory.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
