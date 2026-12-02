[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$FixtureRoot,[Parameter(Mandatory=$true)][string]$OutputPath,[ValidateRange(1,300)][int]$DurationSeconds=180)
$ErrorActionPreference='Stop'
$taskRoot=[IO.Path]::GetFullPath($FixtureRoot).TrimEnd('\')+'\'
if (!(Test-Path -LiteralPath (Join-Path $FixtureRoot '.fixture'))) { throw 'Requires a marked fixture.' }
function Read-Threads($taskProcess) {
    $taskThreads=@()
    foreach($taskThread in $taskProcess.Threads) {
        try {
            $taskState=$taskThread.ThreadState.ToString()
            $taskWait=if($taskState -eq 'Wait') {$taskThread.WaitReason.ToString()} else {$null}
            $taskThreads+=@{id=$taskThread.Id;state=$taskState;wait=$taskWait;cpuMilliseconds=$taskThread.TotalProcessorTime.TotalMilliseconds}
        } catch { }
    }
    return ,$taskThreads
}
# Warm the actual inspection/serialization paths before declaring readiness.
$taskSelf=[Diagnostics.Process]::GetCurrentProcess()
$taskWarm=Read-Threads $taskSelf
@{processes=@(@{pid=$taskSelf.Id;threads=$taskWarm});stage='warmup'}|ConvertTo-Json -Depth 7 -Compress|Out-Null
$taskSelf.Dispose()
foreach($taskName in @('Server','BotService')) { foreach($taskP in [Diagnostics.Process]::GetProcessesByName($taskName)) { $taskP.Dispose() } }
$taskWriter=[IO.StreamWriter]::new($OutputPath,$false,[Text.UTF8Encoding]::new($false))
$taskClock=[Diagnostics.Stopwatch]::StartNew()
$taskPrevious=[Diagnostics.Stopwatch]::GetTimestamp()
$taskSeen=$false;$taskMissing=0
try {
    $taskWriter.WriteLine((@{stage='observer-start';utc=[DateTime]::UtcNow.ToString('O');qpc=[Diagnostics.Stopwatch]::GetTimestamp();qpcFrequency=[Diagnostics.Stopwatch]::Frequency;observerPid=$PID;intervalMilliseconds=250;threadSuspension=$false;warmupComplete=$true;fixtureRoot=$taskRoot}|ConvertTo-Json -Compress))
    $taskWriter.Flush()
    while($taskClock.Elapsed.TotalSeconds -lt $DurationSeconds) {
        $taskBegin=[Diagnostics.Stopwatch]::GetTimestamp();$taskRecords=@()
        foreach($taskName in @('Server','BotService')) {
            foreach($taskProcess in [Diagnostics.Process]::GetProcessesByName($taskName)) {
                try {
                    if(!$taskProcess.MainModule.FileName.StartsWith($taskRoot,[StringComparison]::OrdinalIgnoreCase)) {continue}
                    $taskSeen=$true;$taskProcess.Refresh();$taskReadBegin=[Diagnostics.Stopwatch]::GetTimestamp()
                    $taskThreads=Read-Threads $taskProcess
                    $taskRecords+=@{pid=$taskProcess.Id;cpuMilliseconds=$taskProcess.TotalProcessorTime.TotalMilliseconds;workingSet=$taskProcess.WorkingSet64;threads=$taskThreads;readBeginQpc=$taskReadBegin;readEndQpc=[Diagnostics.Stopwatch]::GetTimestamp()}
                } catch { } finally { $taskProcess.Dispose() }
            }
        }
        $taskEnd=[Diagnostics.Stopwatch]::GetTimestamp()
        $taskWriter.WriteLine((@{stage='observer-sample';qpc=$taskBegin;endQpc=$taskEnd;utc=[DateTime]::UtcNow.ToString('O');gapMilliseconds=($taskBegin-$taskPrevious)*1000.0/[Diagnostics.Stopwatch]::Frequency;collectionMilliseconds=($taskEnd-$taskBegin)*1000.0/[Diagnostics.Stopwatch]::Frequency;processes=$taskRecords}|ConvertTo-Json -Depth 7 -Compress))
        $taskWriter.Flush();$taskPrevious=$taskBegin
        if($taskSeen -and $taskRecords.Count -eq 0) {$taskMissing++} else {$taskMissing=0}
        if($taskMissing -ge 4) {break}
        Start-Sleep -Milliseconds 250
    }
} finally {$taskWriter.Dispose()}
