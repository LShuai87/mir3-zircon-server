[CmdletBinding()]
param([string]$MSBuildPath)
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (!$MSBuildPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $MSBuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
}
if (!$MSBuildPath -or !(Test-Path -LiteralPath $MSBuildPath)) { throw 'MSBuild not found.' }
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('ZirconBotProvisionTests-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testRoot) | Out-Null
$marker = [guid]::NewGuid().ToString('N')
[IO.File]::WriteAllText((Join-Path $testRoot '.fixture'), $marker)
$source = [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'ProvisioningTests.cs'))
$baseline = [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'InternalSessionTests.cs'))
$targets = Join-Path $testRoot 'Fixture.targets'
$xml = @'
<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
 <PropertyGroup Condition="'$(MSBuildProjectName)' == 'Server'"><StartupObject>ProvisioningTests</StartupObject><OutputType>Exe</OutputType></PropertyGroup>
 <ItemGroup Condition="'$(MSBuildProjectName)' == 'Server'"><Compile Include="SOURCE"/><Compile Include="BASELINE"/></ItemGroup>
</Project>
'@
[IO.File]::WriteAllText($targets, $xml.Replace('SOURCE', $source).Replace('BASELINE', $baseline))
& $MSBuildPath (Join-Path $repositoryRoot 'Server\Server.csproj') /t:Rebuild /p:Configuration=Debug ('/p:OutDir=' + $testRoot + '\bin\') ('/p:CustomAfterMicrosoftCommonTargets=' + $targets) ('/p:BaseIntermediateOutputPath=' + $testRoot + '\obj\$(MSBuildProjectName)\') /v:minimal /nologo
if ($LASTEXITCODE -ne 0) { throw 'Provisioning fixture build failed.' }
& $MSBuildPath (Join-Path $repositoryRoot 'BotService\BotService.csproj') /t:Rebuild ('/p:OutDir=' + $testRoot + '\service\') ('/p:BaseIntermediateOutputPath=' + $testRoot + '\service-obj\$(MSBuildProjectName)\') /v:minimal /nologo
if ($LASTEXITCODE -ne 0) { throw 'Independent BotService fixture build failed.' }
Push-Location $testRoot
try {
    & (Join-Path $testRoot 'bin\Server.exe') $testRoot $marker (Join-Path $testRoot 'service\BotService.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Provisioning fixture failed.' }
} finally { Pop-Location }
Write-Output ('Isolated fixture retained: ' + $testRoot)
