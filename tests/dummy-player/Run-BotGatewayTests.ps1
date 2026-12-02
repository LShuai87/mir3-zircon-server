[CmdletBinding()]
param([string]$CompilerPath, [string]$MSBuildPath)
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (!$CompilerPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $CompilerPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1
}
if (!$CompilerPath -or !(Test-Path -LiteralPath $CompilerPath)) { throw 'VS Roslyn compiler not found.' }
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('ZirconBotTests-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testRoot) | Out-Null
if (!$MSBuildPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $MSBuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
}
& $MSBuildPath (Join-Path $repositoryRoot 'BotService\BotService.csproj') /t:Rebuild ('/p:OutDir=' + $testRoot + '\package\') ('/p:BaseIntermediateOutputPath=' + $testRoot + '\obj\$(MSBuildProjectName)\') /v:minimal /nologo
if ($LASTEXITCODE -ne 0) { throw 'Independent BotService build failed.' }
$executable = Join-Path $testRoot 'BotGatewayTests.exe'
$sources = @('BotContracts\Protocol.cs', 'BotContracts\Configuration.cs', 'BotContracts\Gameplay.cs', 'Server\Bots\BotCoordinator.cs', 'Server\Bots\BotGateway.cs', 'diagnostics\BotRuntimeTrace.cs', 'tests\dummy-player\BotGatewayTests.cs') | ForEach-Object { Join-Path $repositoryRoot $_ }
& $CompilerPath /nologo /langversion:7.3 /target:exe /r:System.Web.Extensions.dll ('/out:' + $executable) $sources
if ($LASTEXITCODE -ne 0) { throw 'Bot gateway test compilation failed.' }
Push-Location $testRoot
try {
    & $executable (Join-Path $testRoot 'package\BotService.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Bot gateway regression failed.' }
} finally { Pop-Location }
Write-Output ('Isolated test output: ' + $testRoot)
