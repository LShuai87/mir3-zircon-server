[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$PackageRoot)
$ErrorActionPreference = 'Stop'
# Reflection-only inspection of the x86 executable requires Windows PowerShell/.NET Framework.
if ($PSVersionTable.PSEdition -eq 'Core') {
    & (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') -NoProfile -File $PSCommandPath -PackageRoot $PackageRoot
    if ($LASTEXITCODE -ne 0) { throw 'Package validation failed.' }
    return
}
$PackageRoot = (Resolve-Path -LiteralPath $PackageRoot).ProviderPath
foreach ($path in @('BotService\BotService.exe', 'BotService\BotService.exe.config', 'BotService\BotContracts.dll', 'Server\Server.exe', 'Server\BotContracts.dll', 'Server\BotProvisionPolicy.example.json')) {
    if (!(Test-Path -LiteralPath (Join-Path $PackageRoot $path) -PathType Leaf)) { throw ('Missing asset: ' + $path) }
}
[Reflection.Assembly]::LoadFrom((Join-Path $PackageRoot 'BotService\BotContracts.dll')) | Out-Null
$codec = [BotContracts.Protocol]::Json()
foreach ($name in @('bots.example.json', 'bots.gameplay.example.json')) {
    $config = $codec.Deserialize([IO.File]::ReadAllText((Join-Path $PackageRoot ('BotService\' + $name))), [BotContracts.BotConfiguration])
    if ($null -eq $config) { throw ('Empty configuration: ' + $name) }
    $config.Validate()
    Write-Output ('VALID STRUCTURE: ' + $name)
}
$assembly = [Reflection.Assembly]::ReflectionOnlyLoadFrom((Join-Path $PackageRoot 'BotService\BotService.exe'))
$references = $assembly.GetReferencedAssemblies() | ForEach-Object { $_.Name }
Write-Output ('BotService assembly references: ' + ($references -join ', '))
$allowed = @('mscorlib', 'BotContracts', 'System', 'System.Core', 'System.Configuration', 'System.Web.Extensions')
if ($references | Where-Object { $_ -notin $allowed }) { throw 'Unexpected dependency in independent BotService.' }
if ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $PackageRoot 'BotService\BotContracts.dll')).FullName -ne [Reflection.AssemblyName]::GetAssemblyName((Join-Path $PackageRoot 'Server\BotContracts.dll')).FullName) { throw 'Paired contract identities differ.' }
if (Test-Path -LiteralPath (Join-Path $PackageRoot 'Diagnostics')) {
    foreach ($asset in @('GcRuntimeProbe.exe', 'Test-GcRuntime.ps1', 'README.md', 'Watch-BotRuntime.ps1', 'RuntimeTrace.README.md')) {
        if (!(Test-Path -LiteralPath (Join-Path $PackageRoot ('Diagnostics\' + $asset)) -PathType Leaf)) { throw ('Missing diagnostic asset: ' + $asset) }
    }
    $probe = [Reflection.Assembly]::ReflectionOnlyLoadFrom((Join-Path $PackageRoot 'Diagnostics\GcRuntimeProbe.exe'))
    if ($probe.GetReferencedAssemblies() | Where-Object { $_.Name -notin @('mscorlib', 'System') }) { throw 'Standalone runtime diagnostic must not depend on game assemblies.' }
    Write-Output 'VALID DIAGNOSTICS: prebuilt standalone probe, target-machine runner and instructions.'
}
Write-Output 'PASS: independent references, paired contracts, executable and policy assets.'
