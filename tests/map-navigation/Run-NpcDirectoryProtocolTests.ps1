[CmdletBinding()]
param([string]$CompilerPath, [string]$MSBuildPath)
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (!$CompilerPath) { $CompilerPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1 }
if (!$MSBuildPath) { $MSBuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1 }
if (!$CompilerPath -or !$MSBuildPath) { throw 'Visual Studio MSBuild and C# compiler are required.' }
$testDirectory = Join-Path ([IO.Path]::GetTempPath()) ('ZirconNpcDirectoryTests-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($testDirectory) | Out-Null
try {
    $outputDirectory = Join-Path $testDirectory 'bin'
    $intermediateDirectory = Join-Path $testDirectory 'obj'
    & $MSBuildPath (Join-Path $repositoryRoot 'Library/Library.csproj') /nologo /verbosity:minimal /p:Configuration=Debug /p:Platform=AnyCPU ('/p:OutputPath=' + $outputDirectory + '\') ('/p:IntermediateOutputPath=' + $intermediateDirectory + '\')
    if ($LASTEXITCODE -ne 0) { throw 'Library build failed.' }

    # Compile the actual server handshake and enum with state fixtures, without
    # initializing sockets, databases, WinForms or DevExpress server components.
    $connectionSource = Get-Content -LiteralPath (Join-Path $repositoryRoot 'Server/Envir/SConnection.cs') -Raw
    $stageMatch = [regex]::Match($connectionSource, 'public enum GameStage\s*\{[^}]+\}')
    $handshakeMatch = [regex]::Match($connectionSource, '(?s)        public void Process\(G\.Connected p\).*?(?=        public void Process\(G\.Ping p\))')
    if (!$stageMatch.Success -or !$handshakeMatch.Success) { throw 'Production stage/handshake source could not be located.' }
    $handshakeSource = Join-Path $testDirectory 'ProductionHandshake.cs'
    $compiledHandshake = "using Library; using Library.Network; using G = Library.Network.GeneralPackets;`nnamespace Server.Envir {`n" + $stageMatch.Value + "`npublic sealed partial class SConnection {`n" + $handshakeMatch.Value + "`n} }"
    [IO.File]::WriteAllText($handshakeSource, $compiledHandshake, [Text.UTF8Encoding]::new($true))

    # Also compile production client handshake methods verbatim. UI and socket
    # boundaries are replaced by fixtures; CheckVersion hashes the test executable.
    $clientSource = Get-Content -LiteralPath (Join-Path $repositoryRoot 'Client/Envir/CConnection.cs') -Raw
    $clientHandshakeMatch = [regex]::Match($clientSource, '(?s)        public void Process\(G\.Connected p\).*?(?=        public void Process\(G\.Ping p\))')
    $challengeFieldMatch = [regex]::Match($clientSource, 'private bool versionChallengeAnswered;')
    if (!$clientHandshakeMatch.Success -or !$challengeFieldMatch.Success) { throw 'Production client handshake source could not be located.' }
    $clientHandshakeSource = Join-Path $testDirectory 'ProductionClientHandshake.cs'
    $clientFixture = @(
        'using System.Collections.Generic; using System.IO; using System.Security.Cryptography; using System.Windows.Forms;',
        'using Library; using Library.Network; using Client.Controls; using Client.Scenes;',
        'using G = Library.Network.GeneralPackets; using C = Library.Network.ClientPackets;',
        'namespace Client.Envir { public sealed class CConnection {',
        'public bool ServerConnected, Disconnecting;',
        'public readonly List<Packet> Sent = new List<Packet>(); public G.Disconnect LastDisconnect;',
        'public void Enqueue(Packet packet) { Sent.Add(packet); }',
        'public void SendDisconnect(Packet packet) { LastDisconnect = (G.Disconnect)packet; Disconnecting = true; }',
        'public void Process(G.Disconnect packet) { LastDisconnect = packet; Disconnecting = true; }'
    ) -join "`n"
    [IO.File]::WriteAllText($clientHandshakeSource, $clientFixture + "`n" + $challengeFieldMatch.Value + "`n" + $clientHandshakeMatch.Value + "`n} }", [Text.UTF8Encoding]::new($true))

    # Verify bumping the Revision constant alone changes compatibility, using a
    # second compilation of the production helper with only its type name/revision changed.
    $compatibilitySource = Get-Content -LiteralPath (Join-Path $repositoryRoot 'Library/Network/ProtocolCompatibility.cs') -Raw
    $revisionMatch = [regex]::Match($compatibilitySource, 'public const int Revision = (\d+);')
    if (!$revisionMatch.Success) { throw 'Production protocol revision could not be located.' }
    $nextRevision = ([int]$revisionMatch.Groups[1].Value) + 1
    $probeSource = Join-Path $testDirectory 'ProtocolRevisionProbe.cs'
    $probe = $compatibilitySource.Replace('public static class ProtocolCompatibility', 'internal static class ProtocolCompatibilityRevisionProbe').Replace($revisionMatch.Value, ('public const int Revision = ' + $nextRevision + ';'))
    [IO.File]::WriteAllText($probeSource, $probe, [Text.UTF8Encoding]::new($true))

    $executable = Join-Path $outputDirectory 'NpcDirectoryProtocolTests.exe'
    & $CompilerPath /nologo /target:exe /r:System.Drawing.dll /r:System.Windows.Forms.dll ('/r:' + (Join-Path $outputDirectory 'Library.dll')) ('/out:' + $executable) (Join-Path $PSScriptRoot 'NpcDirectoryProtocolTests.cs') (Join-Path $repositoryRoot 'Server/Envir/SConnection.MapNpcDirectory.cs') $handshakeSource $clientHandshakeSource $probeSource
    if ($LASTEXITCODE -ne 0) { throw 'NPC directory protocol/server test compilation failed.' }
    & $executable
    if ($LASTEXITCODE -ne 0) { throw 'NPC directory protocol/server tests failed.' }
} finally {
    $resolved = [IO.Path]::GetFullPath($testDirectory)
    $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if (!$resolved.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($resolved) -notmatch '^ZirconNpcDirectoryTests-[a-f0-9]{32}$') { throw 'Refusing cleanup outside generated NPC directory test directory.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}