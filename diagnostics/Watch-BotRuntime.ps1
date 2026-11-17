[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$FixtureRoot, [Parameter(Mandatory=$true)][string]$OutputPath, [ValidateRange(1,300)][int]$DurationSeconds=180)
$ErrorActionPreference='Stop'
$taskRoot=[IO.Path]::GetFullPath($FixtureRoot).TrimEnd('\')+'\'
$taskWriter=New-Object IO.StreamWriter($OutputPath,$false,[Text.UTF8Encoding]::new($false))
$taskClock=[Diagnostics.Stopwatch]::StartNew()
$taskPrevious=[Diagnostics.Stopwatch]::GetTimestamp()
$taskSeen=$false
$taskMissing=0
try {
    $taskWriter.WriteLine((@{stage='observer-start';utc=[DateTime]::UtcNow.ToString('O');qpcFrequency=[Diagnostics.Stopwatch]::Frequency;observerPid=$PID;threadSuspension=$false;intervalMilliseconds=250;fixtureRoot=$taskRoot}|ConvertTo-Json -Compress))
    while($taskClock.Elapsed.TotalSeconds -lt $DurationSeconds) {
        $taskNow=[Diagnostics.Stopwatch]::GetTimestamp()
        $taskRecords=@()
        foreach($taskProcess in [Diagnostics.Process]::GetProcesses()) {
            try {
                if($taskProcess.ProcessName -notin @('Server','BotService')) { continue }
                if(!$taskProcess.MainModule.FileName.StartsWith($taskRoot,[StringComparison]::OrdinalIgnoreCase)) { continue }
                $taskSeen=$true
                $taskProcess.Refresh()
                $taskThreads=@()
                foreach($taskThread in $taskProcess.Threads) {
                    try {
                        $taskState=$taskThread.ThreadState.ToString()
                        $taskWait=if($taskState -eq 'Wait') {$taskThread.WaitReason.ToString()} else {$null}
                        $taskThreads+=@{id=$taskThread.Id;state=$taskState;wait=$taskWait;cpuMilliseconds=$taskThread.TotalProcessorTime.TotalMilliseconds}
                    } catch { }
                }
                $taskRecords+=@{pid=$taskProcess.Id;cpuMilliseconds=$taskProcess.TotalProcessorTime.TotalMilliseconds;workingSet=$taskProcess.WorkingSet64;threads=$taskThreads}
            } catch { } finally { $taskProcess.Dispose() }
        }
        $taskWriter.WriteLine((@{stage='observer-sample';qpc=$taskNow;utc=[DateTime]::UtcNow.ToString('O');gapMilliseconds=($taskNow-$taskPrevious)*1000.0/[Diagnostics.Stopwatch]::Frequency;processes=$taskRecords}|ConvertTo-Json -Depth 6 -Compress))
        $taskWriter.Flush()
        $taskPrevious=$taskNow
        if($taskSeen -and $taskRecords.Count -eq 0) {$taskMissing++} else {$taskMissing=0}
        if($taskMissing -ge 4) { break }
        Start-Sleep -Milliseconds 250
    }
} finally { $taskWriter.Dispose() }
