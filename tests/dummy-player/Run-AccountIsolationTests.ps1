[CmdletBinding()]
param([string]$MSBuildPath)
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (!$MSBuildPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $MSBuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
}
if (!$MSBuildPath -or !(Test-Path -LiteralPath $MSBuildPath)) { throw 'MSBuild not found.' }
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('ZirconBotAccountTests-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testRoot) | Out-Null
$marker = [guid]::NewGuid().ToString('N')
[IO.File]::WriteAllText((Join-Path $testRoot '.fixture'), $marker)
$source = [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'AccountIsolationTests.cs'))
$targets = Join-Path $testRoot 'Fixture.targets'
$xml = @'
<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
 <PropertyGroup Condition="'$(MSBuildProjectName)' == 'Server'"><StartupObject>AccountIsolationTests</StartupObject><OutputType>Exe</OutputType></PropertyGroup>
 <ItemGroup Condition="'$(MSBuildProjectName)' == 'Server'"><Compile Include="SOURCE"/></ItemGroup>
</Project>
'@
[IO.File]::WriteAllText($targets, $xml.Replace('SOURCE', $source))
& $MSBuildPath (Join-Path $repositoryRoot 'Server\Server.csproj') /t:Rebuild /p:Configuration=Debug ('/p:OutDir=' + $testRoot + '\bin\') ('/p:CustomAfterMicrosoftCommonTargets=' + $targets) ('/p:BaseIntermediateOutputPath=' + $testRoot + '\obj\$(MSBuildProjectName)\') /v:minimal /nologo
if ($LASTEXITCODE -ne 0) { throw 'Account isolation fixture build failed.' }
Push-Location $testRoot
try {
    & (Join-Path $testRoot 'bin\Server.exe') $testRoot $marker
    if ($LASTEXITCODE -ne 0) { throw 'Account isolation fixture failed.' }
} finally { Pop-Location }
Write-Output ('Isolated fixture retained: ' + $testRoot)
