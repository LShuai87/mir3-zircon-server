[CmdletBinding()]
param([string]$MSBuildPath, [switch]$CapacityOnly, [switch]$FunctionalOnly, [switch]$CombatOnly, [ValidateRange(1, 50)][int]$CombatRoles = 10, [ValidateRange(15, 300)][int]$CombatSeconds = 60, [ValidateSet('Default', 'Server', 'Workstation')][string]$GcMode = 'Default', [switch]$DisableServerGcAffinity, [switch]$RuntimeTrace, [switch]$BuildOnly, [switch]$TeardownOnly)
$ErrorActionPreference = 'Stop'
if ($DisableServerGcAffinity -and $GcMode -ne 'Server') { throw 'GC affinity control requires explicit -GcMode Server.' }
if (([int][bool]$CapacityOnly + [int][bool]$FunctionalOnly + [int][bool]$CombatOnly + [int][bool]$TeardownOnly) -gt 1) { throw 'Choose only one of CapacityOnly, FunctionalOnly, CombatOnly or TeardownOnly.' }
if (!$CombatOnly -and ($PSBoundParameters.ContainsKey('CombatRoles') -or $PSBoundParameters.ContainsKey('CombatSeconds'))) { throw 'CombatRoles and CombatSeconds require CombatOnly.' }
$repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (!$MSBuildPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $MSBuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
}
if (!$MSBuildPath -or !(Test-Path -LiteralPath $MSBuildPath)) { throw 'MSBuild not found.' }
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('ZirconBotGameplayTests-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testRoot) | Out-Null
$marker = [guid]::NewGuid().ToString('N')
[IO.File]::WriteAllText((Join-Path $testRoot '.fixture'), $marker)
foreach ($example in @('bots.example.json', 'bots.gameplay.example.json')) {
    Copy-Item -LiteralPath (Join-Path $repositoryRoot ('BotService\' + $example)) -Destination (Join-Path $testRoot $example)
}
$source = [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'GameplayTests.cs'))
$baseline = [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'InternalSessionTests.cs'))
$targets = Join-Path $testRoot 'Fixture.targets'
$xml = @'
<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
 <PropertyGroup Condition="'$(MSBuildProjectName)' == 'Server'"><StartupObject>GameplayTests</StartupObject><OutputType>Exe</OutputType></PropertyGroup>
 <ItemGroup Condition="'$(MSBuildProjectName)' == 'Server'"><Compile Include="SOURCE"/><Compile Include="BASELINE"/><Compile Include="BRAIN"/><Compile Include="BATCH"/><Compile Include="COMBAT"/><Compile Include="DISPATCH"/></ItemGroup>
</Project>
'@
[IO.File]::WriteAllText($targets, $xml.Replace('SOURCE', $source).Replace('BASELINE', $baseline).Replace('BRAIN', [Security.SecurityElement]::Escape((Join-Path $repositoryRoot 'BotService\GameplayBrain.cs'))).Replace('DISPATCH', [Security.SecurityElement]::Escape((Join-Path $repositoryRoot 'BotService\GameplayDispatch.cs'))).Replace('BATCH', [Security.SecurityElement]::Escape((Join-Path $repositoryRoot 'BotService\PlanBatch.cs'))).Replace('COMBAT', [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'CombatLoadTests.cs'))))
& $MSBuildPath (Join-Path $repositoryRoot 'Server\Server.csproj') /t:Rebuild /p:Configuration=Debug ('/p:OutDir=' + $testRoot + '\bin\') ('/p:CustomAfterMicrosoftCommonTargets=' + $targets) ('/p:BaseIntermediateOutputPath=' + $testRoot + '\obj\$(MSBuildProjectName)\') /v:minimal /nologo
if ($LASTEXITCODE -ne 0) { throw 'Gameplay fixture build failed.' }
& $MSBuildPath (Join-Path $repositoryRoot 'BotService\BotService.csproj') /t:Rebuild ('/p:OutDir=' + $testRoot + '\service\') ('/p:BaseIntermediateOutputPath=' + $testRoot + '\service-obj\$(MSBuildProjectName)\') /v:minimal /nologo
if ($LASTEXITCODE -ne 0) { throw 'Independent BotService fixture build failed.' }
# Diagnostic override applies only to the generated fixture; never change Server/App.config or a release package.
if ($GcMode -ne 'Default') {
    $runtimePath = Join-Path $testRoot 'bin\Server.exe.config'
    [xml]$runtimeConfig = [IO.File]::ReadAllText($runtimePath)
    $runtimeConfig.configuration.runtime.gcServer.SetAttribute('enabled', ($GcMode -eq 'Server').ToString().ToLowerInvariant())
    if ($DisableServerGcAffinity) {
        $affinity = $runtimeConfig.configuration.runtime.GCNoAffinitize
        if ($null -eq $affinity) { $affinity = $runtimeConfig.CreateElement('GCNoAffinitize'); $runtimeConfig.configuration.runtime.AppendChild($affinity) | Out-Null }
        $affinity.SetAttribute('enabled', 'true')
    }
    $runtimeConfig.Save($runtimePath)
}
Write-Output ('Gameplay fixture GC mode: ' + $GcMode + '; requestedGCNoAffinitize: ' + [bool]$DisableServerGcAffinity + '; root: ' + $testRoot)
if ($BuildOnly) { return }
Push-Location $testRoot
$taskPreviousTraceDirectory = [Environment]::GetEnvironmentVariable('ZIRCON_BOT_TRACE_DIRECTORY')
try {
    if ($RuntimeTrace) { [Environment]::SetEnvironmentVariable('ZIRCON_BOT_TRACE_DIRECTORY', (Join-Path $testRoot 'runtime-trace')) }
    $fixtureArgs = @($testRoot, $marker, (Join-Path $testRoot 'service\BotService.exe'))
    if ($CapacityOnly) { $fixtureArgs += '--capacity-only' }
    if ($FunctionalOnly) { $fixtureArgs += '--functional-only' }
    if ($TeardownOnly) { $fixtureArgs += '--teardown-only' }
    if ($CombatOnly) { $fixtureArgs += @('--combat-only', [string]$CombatRoles, [string]$CombatSeconds) }
    & (Join-Path $testRoot 'bin\Server.exe') @fixtureArgs
    if ($LASTEXITCODE -ne 0) { throw 'Gameplay fixture failed.' }
} finally { [Environment]::SetEnvironmentVariable('ZIRCON_BOT_TRACE_DIRECTORY', $taskPreviousTraceDirectory); Pop-Location }
Write-Output ('Isolated fixture retained: ' + $testRoot)
