[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
# ProcessStartInfo preserves native stderr without PowerShell's NativeCommandError
# interrupting the evidence record on a normal nonzero collector exit.
function Invoke-CollectorCommand([string]$FileName,[string]$Arguments) {
    $taskInfo=[Diagnostics.ProcessStartInfo]::new($FileName,$Arguments)
    $taskInfo.UseShellExecute=$false
    $taskInfo.CreateNoWindow=$true
    $taskInfo.RedirectStandardOutput=$true
    $taskInfo.RedirectStandardError=$true
    $taskInfo.StandardOutputEncoding=[Text.Encoding]::GetEncoding((Get-Culture).TextInfo.ANSICodePage)
    $taskInfo.StandardErrorEncoding=$taskInfo.StandardOutputEncoding
    $taskProcess=[Diagnostics.Process]::new()
    $taskProcess.StartInfo=$taskInfo
    try {
        if(-not $taskProcess.Start()) { throw "Failed to launch $FileName" }
        $taskStdout=$taskProcess.StandardOutput.ReadToEndAsync()
        $taskStderr=$taskProcess.StandardError.ReadToEndAsync()
        if(-not $taskProcess.WaitForExit(30000)) {
            $taskProcess.Kill()
            throw "Collector command exceeded 30s: $FileName $Arguments"
        }
        return @{exitCode=$taskProcess.ExitCode;output=$taskStdout.Result+$taskStderr.Result}
    } finally { $taskProcess.Dispose() }
}
$taskRoot=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath $taskRoot) { throw 'Preflight output must be a new directory.' }
[IO.Directory]::CreateDirectory($taskRoot) | Out-Null
$taskSession='ZirconT204-'+[guid]::NewGuid().ToString('N')
$taskRecords=@()
$taskClrStarted=$false
$taskWprStarted=$false
$taskBefore=(Invoke-CollectorCommand 'wpr.exe' '-status').output
try {
    $taskResult=Invoke-CollectorCommand 'logman.exe' ('create trace '+$taskSession+' -o "'+(Join-Path $taskRoot 'clr.etl')+'" -f bincirc -max 64 -ct perf -bs 64 -nb 8 32 -p Microsoft-Windows-DotNETRuntime 0x14001 5 -ets')
    $taskOutput=$taskResult.output; $taskCode=$taskResult.exitCode; $taskClrStarted=($taskCode -eq 0)
    $taskRecords+=@{tool='logman';exitCode=$taskCode;output=($taskOutput|Out-String);session=$taskSession;clock='QPC';keywords='0x14001';maximumMegabytes=64}
    # Refuse to interfere with a pre-existing WPR recording.
    if($taskBefore -match 'WPR is not recording') {
        $taskResult=Invoke-CollectorCommand 'wpr.exe' '-start GeneralProfile'
        $taskOutput=$taskResult.output; $taskCode=$taskResult.exitCode; $taskWprStarted=($taskCode -eq 0)
        $taskRecords+=@{tool='wpr';exitCode=$taskCode;output=($taskOutput|Out-String);profile='GeneralProfile';mode='Memory'}
    } else {
        $taskRecords+=@{tool='wpr-skipped';reason='WPR was not confirmed idle; no start or stop attempted.'}
    }
} finally {
    if($taskWprStarted) {
        $taskResult=Invoke-CollectorCommand 'wpr.exe' ('-stop "'+(Join-Path $taskRoot 'kernel.etl')+'"')
        $taskRecords+=@{tool='wpr-stop';exitCode=$taskResult.exitCode;output=$taskResult.output}
    }
    if($taskClrStarted) {
        $taskResult=Invoke-CollectorCommand 'logman.exe' ('stop '+$taskSession+' -ets')
        $taskRecords+=@{tool='logman-stop';exitCode=$taskResult.exitCode;output=$taskResult.output}
    }
    $taskValue=@{utc=[DateTime]::UtcNow.ToString('O');root=$taskRoot;records=$taskRecords;wprBefore=$taskBefore;wprStatus=(Invoke-CollectorCommand 'wpr.exe' '-status').output;groups=(& whoami /groups|Out-String);privileges=(& whoami /priv|Out-String);calibration='Not performed: this is collector availability only. Successful start is not proof of event coverage.'}
    [IO.File]::WriteAllText((Join-Path $taskRoot 'preflight.json'),($taskValue|ConvertTo-Json -Depth 6),[Text.UTF8Encoding]::new($false))
}
Write-Output (Join-Path $taskRoot 'preflight.json')