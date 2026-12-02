#!/usr/bin/env python3
"""T20.3: red-before/green-after captured decisions and bounded-claim safety.

Compiles actual Brain/Dispatch classes in temporary directories. Verifies T20.1/2
unchanged against pinned historical sources, then tests both baseline/current code.
"""
from __future__ import annotations
import argparse
import json
from pathlib import Path
import subprocess
import tempfile

import replay_dummy_player_t20 as replay
import verify_dummy_player_t20_history as history

ROOT = Path(__file__).resolve().parents[2]
OUTPUT = ROOT / 'docs/design/evidence/t20.3-minimal-behavior-fix.json'
SOURCES = [
    'BotService/GameplayBrain.cs', 'BotService/GameplayDispatch.cs',
    'BotService/GameplayScheduler.cs', 'BotService/BotService.csproj',
    'BotContracts/Protocol.cs', 'BotContracts/Gameplay.cs', 'BotContracts/Configuration.cs',
    'tests/dummy-player/GameplayTests.cs', 'tests/dummy-player/Run-GameplayTests.ps1',
    'tools/analysis/t20_2_replay/Program.cs', 'tools/analysis/t20_2_replay/T20.2.Replay.csproj',
    'tools/analysis/t20_3_replay/Program.cs', 'tools/analysis/t20_3_replay/T20.3.Replay.csproj',
    'tools/analysis/replay_dummy_player_t20.py', 'tools/analysis/archive_dummy_player_t20_roles.py',
    'tools/analysis/verify_dummy_player_t20_history.py', 'tools/analysis/replay_dummy_player_t20_fix.py',
]


def build(builder, project, brain, directory, assembly):
    subprocess.run([builder, str(project), '/t:Rebuild', '/p:Configuration=Debug',
                    f'/p:GameplayBrainSource={brain}', f'/p:OutDir={directory / "bin"}\\',
                    f'/p:BaseIntermediateOutputPath={directory / "obj"}\\',
                    '/p:WarningLevel=0', '/v:minimal', '/nologo'], cwd=ROOT, check=True)
    return directory / 'bin' / (assembly + '.exe')


def run(exe, inputs, output, gate=False):
    command = [str(exe), str(inputs), str(output)]
    if gate:
        command.append('--require-local-progress')
    result = subprocess.run(command, cwd=output.parent)
    assert result.returncode in (0, 2), f'Fixture failed unexpectedly: {result.returncode}'
    return result.returncode, history.read(output)


def recorded_functional_runs():
    """Index separately executed runs; this replay does not launch the full suite."""
    runs = []
    for traced, name, code, passed in [
            (False, 't20.3-functional.txt', 1, 474),
            (True, 't20.3-functional-traced.txt', 0, 479)]:
        path = ROOT / 'docs/design/evidence' / name
        text = path.read_text(encoding='utf-8-sig')
        lines = text.splitlines()
        assert sum(line.startswith('ok ') for line in lines) == passed
        assert 'FIXTURE RUNTIME: serverGC=True processors=16 CLR=4.0.30319.42000' in text
        assert 'Gameplay fixture GC mode: Default; requestedGCNoAffinitize: False;' in text
        assert '\\service\\BotService.exe' in text and '\\bin\\Server.exe' in text
        if code:
            assert 'Timeout: explicit run can restart stopped role' in text
            assert 'Command/MoveTo 12268ms' in text and 'Session lost: SessionExpired' in text
            assert not any(line.startswith('PASS:') for line in lines)
        else:
            assert 'PASS: 478 B gameplay assertions using isolated real maps, rules and assets.' in lines
        runs.append({'command': 'tests/dummy-player/Run-GameplayTests.ps1 -FunctionalOnly' + (' -RuntimeTrace' if traced else ''),
                     'observedExitCode': code, 'successfulCheckLines': passed,
                     'reportedFinalAssertions': 478 if code == 0 else None,
                     'suitePassed': code == 0, 'runtimeTrace': traced,
                     'gcMode': 'Default', 'gcNoAffinitizeOverride': False,
                     'log': replay.fingerprint(path),
                     'proxyErrorLogged': 'PROXY ERROR:' in text,
                     'independentBotServiceBuildPassed': True})
    trace_root = ROOT / 'docs/design/evidence/t20.3-functional-trace'
    artifacts = [replay.fingerprint(path) for path in sorted(trace_root.iterdir()) if path.is_file()]
    assert len(artifacts) == 4 and all(a['bytes'] > 0 for a in artifacts)
    return {'runs': runs, 'tracedRunArtifacts': artifacts,
            'metrics': history.read(trace_root / 'process-metrics.json'),
            'status': 'One untraced timeout, one traced pass; intermittent timeout remains unexplained under T20.4.',
            'thisRunnerOnlyVerifiesRecordedLogs': True}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--check', action='store_true')
    parser.add_argument('--msbuild')
    args = parser.parse_args()
    builder = replay.msbuild_path(args.msbuild)
    before = [replay.fingerprint(ROOT / p) for p in SOURCES]
    immutable_paths = ['docs/design/evidence/t20.1-role-causality.json',
                       'docs/design/dummy-player-t20.1-role-causality.md',
                       'docs/design/evidence/t20.2-decision-replay.json']
    immutable = [replay.fingerprint(ROOT / p) for p in immutable_paths]
    historical = history.read(ROOT / immutable_paths[-1])
    functional = recorded_functional_runs()
    with tempfile.TemporaryDirectory(prefix='ZirconT20.3Replay-') as temp:
        directory = Path(temp)
        archived_root = directory / 'historical'
        historical_check = history.verify(archived_root, builder)
        inputs = directory / 'input.json'
        inputs.write_text(json.dumps(historical['input'], ensure_ascii=False), encoding='utf-8')
        results = {}
        for label, brain in [('before', archived_root / 'BotService/GameplayBrain.cs'),
                             ('after', ROOT / 'BotService/GameplayBrain.cs')]:
            gate_exe = build(builder, ROOT / 'tools/analysis/t20_2_replay/T20.2.Replay.csproj',
                             brain, directory / (label + '-gate'), 'T20.2.Replay')
            gate_path = directory / (label + '-gate.json')
            gate_exit, gate = run(gate_exe, inputs, gate_path, True)
            safety_exe = build(builder, ROOT / 'tools/analysis/t20_3_replay/T20.3.Replay.csproj',
                               brain, directory / (label + '-safety'), 'T20.3.Replay')
            safety_path = directory / (label + '-safety.json')
            safety_exit, safety = run(safety_exe, inputs, safety_path)
            results[label] = {'brainSha256': history.digest(brain.read_bytes()),
                              'progressExitCode': gate_exit, 'progress': gate,
                              'safetyExitCode': safety_exit, 'safety': safety}
            if label == 'after':
                for exe, path, is_gate in [(gate_exe, gate_path, True), (safety_exe, safety_path, False)]:
                    first = path.read_bytes()
                    code, _ = run(exe, inputs, path, is_gate)
                    assert code == 0, 'Current fixture failed; see its FAILED output'
                    assert first == path.read_bytes(), 'Current replay not deterministic'
        assert results['before']['progressExitCode'] == results['before']['safetyExitCode'] == 2
        assert len(results['before']['progress']['progressGate']['failures']) == 2
        expected_red = {'pending movement expires exactly at 3000ms',
                        'Accepted and Running do not renew movement ownership',
                        'nearby peer can attack after moving advisory claim expires'}
        expected_red.update('MoveTo ' + mode + ' unsent claim follows action lifetime' for mode in ('requests', 'elapsed', 'maintenance'))
        assert set(results['before']['safety']['failed']) == expected_red, results['before']['safety']['failed']
        assert results['after']['progressExitCode'] == results['after']['safetyExitCode'] == 0
        assert results['after']['progress']['progressGate']['passed'] and not results['after']['safety']['failed']
        decisions = [event for event in results['after']['progress']['events'] if event['phase'] == 'after-decision']
        assert [(e['data']['selected']['Action'], json.loads(e['data']['selected']['Payload'])['TargetId']) for e in decisions] == [('Attack', 70), ('Attack', 157)]
        second = next(e for e in results['after']['progress']['events'] if e['scenario'] == 'role18-T41627' and e['phase'] == 'before-decision')
        candidates = {c['candidate']['ObjectId']: c for c in second['data']['candidates']}
        assert all(candidates[target]['excludedReason'] == 'ClaimedByPeer' for target in (178, 182)), 'Recent movement claims must remain protected'
    assert before == [replay.fingerprint(ROOT / p) for p in SOURCES], 'Source changed during replay'
    assert immutable == [replay.fingerprint(ROOT / p) for p in immutable_paths], 'Historical artifact changed'
    assert functional == recorded_functional_runs(), 'Recorded functional artifacts changed during replay'
    dependencies = (ROOT / 'BotService/BotService.csproj').read_text(encoding='utf-8-sig')
    assert all(x not in dependencies for x in ('Server.csproj', 'Library.csproj', 'MirDB.csproj'))
    document = {
        'schemaVersion': 1, 'task': 'T20.3', 'date': '2026-11-17', 'baseline': history.BASELINE,
        'scope': 'Bound pending MoveTo advisory claims by existing focus TTL; retain unresolved Attack/Loot ownership and Pending envelopes.',
        'historicalVerification': historical_check, 'sources': before, 'historicalArtifacts': immutable,
        'input': historical['input'], 'reconstruction': historical['reconstruction'], 'results': results,
        'recordedFunctionalValidation': functional,
        'validation': {'beforeProgressExitCode': 2, 'afterProgressExitCode': 0,
                       'beforeSafetyFailureCount': len(results['before']['safety']['failed']),
                       'afterSafetyChecksPassed': len(results['after']['safety']['passed']),
                       'repeatCurrentIdenticalBytes': True, 'recentNearClaimsRetained': [178, 182],
                       'independentBotServiceDependencies': True,
                       'serverStartedByThisRunner': False, 'loadRerun': False,
                       'limitations': ['Conditional peer state reconstruction; not unique historical root-cause proof.',
                                       'This deterministic fixture does not model navigation geometry or execute Scheduler release.',
                                       'Functional runs were executed separately; this runner verifies their preserved logs and trace artifact hashes.',
                                       'No T20.5 load acceptance or B release implied.']}}
    content = (json.dumps(document, ensure_ascii=False, indent=2) + '\n').encode('utf-8')
    if args.check:
        assert OUTPUT.read_bytes() == content, 'T20.3 evidence differs; regenerate without --check'
        print('T20.3 evidence byte check passed.')
    else:
        OUTPUT.write_bytes(content)
        print(f'Wrote {OUTPUT.relative_to(ROOT)} ({len(content)} bytes).')


if __name__ == '__main__':
    main()
