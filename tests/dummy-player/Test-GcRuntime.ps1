[CmdletBinding()]
param(
    [string]$MSBuildPath,
    [string]$ProbeExecutable,
    [ValidateSet('Both', 'Server', 'Workstation')][string]$GcMode = 'Both',
    [ValidateRange(1, 300)][int]$TimeoutSeconds = 45,
    [ValidateRange(1, 60000)][int]$MaxPauseMilliseconds = 1000,
    [ValidateRange(1, 5)][int]$Iterations = 1,
    [switch]$DisableServerGcAffinity
)
$ErrorActionPreference = 'Stop'
if ($DisableServerGcAffinity -and $GcMode -eq 'Workstation') { throw 'GC affinity control requires Server or Both mode.' }
if (![Environment]::Is64BitOperatingSystem) { throw 'The diagnostic probe requires x64 Windows.' }
$root = Join-Path ([IO.Path]::GetTempPath()) ('ZirconBotGcProbe-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory((Join-Path $root 'bin')) | Out-Null
# Packaged diagnostics run without Visual Studio or a targeting pack; source checkout builds only when no prebuilt probe is supplied.
if (!$ProbeExecutable -and (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'GcRuntimeProbe.exe') -PathType Leaf)) {
    $ProbeExecutable = Join-Path $PSScriptRoot 'GcRuntimeProbe.exe'
}
if ($ProbeExecutable) {
    $ProbeExecutable = (Resolve-Path -LiteralPath $ProbeExecutable).ProviderPath
    if (!(Test-Path -LiteralPath $ProbeExecutable -PathType Leaf)) { throw 'ProbeExecutable must name a prebuilt GC probe.' }
    Copy-Item -LiteralPath $ProbeExecutable -Destination (Join-Path $root 'bin\GcRuntimeProbe.exe')
} else {
    if (!$MSBuildPath) {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        $MSBuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
    }
    if (!$MSBuildPath -or !(Test-Path -LiteralPath $MSBuildPath)) { throw 'MSBuild not found; pass -ProbeExecutable to use a prebuilt diagnostic.' }
    foreach ($name in @('GcRuntimeProbe.cs', 'GcRuntimeProbe.csproj')) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $root $name) }
    & $MSBuildPath (Join-Path $root 'GcRuntimeProbe.csproj') /t:Build /v:minimal /nologo
    if ($LASTEXITCODE -ne 0) { throw 'GC probe build failed.' }
}
$hostInfo = [ordered]@{ computerName = [Environment]::MachineName; os = [Environment]::OSVersion.VersionString; logicalProcessors = [Environment]::ProcessorCount; diagnosticShell = $PSVersionTable.PSVersion.ToString(); probeSha256 = (Get-FileHash -LiteralPath (Join-Path $root 'bin\GcRuntimeProbe.exe') -Algorithm SHA256).Hash.ToLowerInvariant() }
try {
    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
    $hostInfo['osCaption'] = $os.Caption; $hostInfo['osBuild'] = $os.BuildNumber
    $hostInfo['dotNetFullRelease'] = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -Name Release -ErrorAction Stop).Release
    $clrPath = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\clr.dll'
    $hostInfo['clrFileVersion'] = [Diagnostics.FileVersionInfo]::GetVersionInfo($clrPath).FileVersion
} catch { $hostInfo['metadataWarning'] = $_.Exception.Message }
$modes = if ($GcMode -eq 'Both') { @('Server', 'Workstation') } else { @($GcMode) }
$results = @()
for ($iteration = 1; $iteration -le $Iterations; $iteration++) {
foreach ($mode in $modes) {
    $exe = Join-Path $root ('bin\GcRuntimeProbe-' + $mode + '-' + $iteration + '.exe')
    Copy-Item -LiteralPath (Join-Path $root 'bin\GcRuntimeProbe.exe') -Destination $exe
    $enabled = ($mode -eq 'Server').ToString().ToLowerInvariant()
    $noAffinity = [bool]($DisableServerGcAffinity -and $mode -eq 'Server')
    $affinityElement = if ($noAffinity) { '<GCNoAffinitize enabled="true"/>' } else { '' }
    [IO.File]::WriteAllText(($exe + '.config'), ('<configuration><runtime><gcServer enabled="' + $enabled + '"/>' + $affinityElement + '</runtime></configuration>'))
    $stdout = Join-Path $root ($mode + '-' + $iteration + '.stdout.log')
    $stderr = Join-Path $root ($mode + '-' + $iteration + '.stderr.log')
    # Own the native process handle from creation. Windows PowerShell 5.1 Start-Process can lose ExitCode for a fast-exiting child.
    $startInfo = New-Object Diagnostics.ProcessStartInfo
    $startInfo.FileName = $exe; $startInfo.WorkingDirectory = $root
    $startInfo.UseShellExecute = $false; $startInfo.CreateNoWindow = $true
    $startInfo.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $startInfo.RedirectStandardOutput = $true; $startInfo.RedirectStandardError = $true
    $process = New-Object Diagnostics.Process
    $process.StartInfo = $startInfo
    $started = $false
    try {
        $started = $process.Start()
        if (!$started) { throw 'GC probe process failed to start.' }
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        Write-Output ('GC probe: mode=' + $mode + '; iteration=' + $iteration + '; requestedGCNoAffinitize=' + $noAffinity + '; pid=' + $process.Id)
        $completed = $process.WaitForExit($TimeoutSeconds * 1000)
        if (!$completed) {
            if (!$process.HasExited) { $process.Kill() }
            if (!$process.WaitForExit(5000)) { throw 'Owned GC probe did not terminate after timeout.' }
        }
        $text = $stdoutTask.GetAwaiter().GetResult()
        [IO.File]::WriteAllText($stdout, $text)
        [IO.File]::WriteAllText($stderr, $stderrTask.GetAwaiter().GetResult())
        Write-Output $text
        $pauses = @([regex]::Matches($text, 'GC gen=(\d) elapsedMs=([\d.Ee+-]+)') | ForEach-Object {
            [pscustomobject]@{ generation = [int]$_.Groups[1].Value; milliseconds = [double]::Parse($_.Groups[2].Value, [Globalization.CultureInfo]::InvariantCulture) }
        })
        $actualMode = 'ServerGC=' + $enabled
        $modeMatches = $text.IndexOf($actualMode, [StringComparison]::OrdinalIgnoreCase) -ge 0
        $passed = $completed -and $process.ExitCode -eq 0 -and $modeMatches -and $pauses.Count -eq 3 -and @($pauses | Where-Object { $_.milliseconds -gt $MaxPauseMilliseconds }).Count -eq 0
        $results += [pscustomobject]@{ requestedMode = $mode; iteration = $iteration; requestedGCNoAffinitize = $noAffinity; processId = $process.Id; actualModeMatches = $modeMatches; completed = $completed; exitCode = $process.ExitCode; passed = $passed; pauses = $pauses; stdout = $stdout; stderr = $stderr }
    } finally {
        try { if ($started -and !$process.HasExited) { $process.Kill(); if (!$process.WaitForExit(5000)) { throw 'Owned GC probe did not terminate during cleanup.' } } } finally { $process.Dispose() }
    }
}
}
$summary = [pscustomobject]@{ fixture = $root; timestampUtc = [DateTime]::UtcNow.ToString("o"); host = $hostInfo; maxPauseMilliseconds = $MaxPauseMilliseconds; timeoutSeconds = $TimeoutSeconds; iterations = $Iterations; requestedGCNoAffinitize = [bool]$DisableServerGcAffinity; affinityVerification = 'Requested via EXE runtime configuration; actual GC affinity policy is not introspected.'; results = $results }
$json = $summary | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText((Join-Path $root 'results.json'), $json)
Write-Output $json
if (@($results | Where-Object { !$_.passed }).Count -gt 0) { throw ('GC runtime check failed; evidence: ' + $root) }
