#!/usr/bin/env python3
"""T20.2: compile real decision classes and replay bounded, explicit reconstructions.

No services, map changes or load runs. --check compares deterministic output bytes.
The fixture also runs a separate --require-local-progress invocation: return code 2
is required on the archived baseline, preserving a red regression for T20.3.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
EVIDENCE = ROOT / 'docs/design/evidence'
OUTPUT = EVIDENCE / 't20.2-decision-replay.json'
SOURCES = [
    'BotService/GameplayBrain.cs', 'BotService/GameplayDispatch.cs',
    'BotService/GameplayScheduler.cs', 'BotContracts/Protocol.cs',
    'BotContracts/Gameplay.cs', 'BotContracts/Configuration.cs',
    'tools/analysis/t20_2_replay/Program.cs',
    'tools/analysis/t20_2_replay/T20.2.Replay.csproj',
    'tools/analysis/replay_dummy_player_t20.py',
]


def fingerprint(path: Path) -> dict:
    raw = path.read_bytes()
    return {'path': path.relative_to(ROOT).as_posix(), 'sha256': hashlib.sha256(raw).hexdigest(), 'bytes': len(raw)}


def read(path: Path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def prepare() -> tuple[dict, list]:
    archive = read(EVIDENCE / 't20.1-role-causality.json')
    # Reject mixed historical sources. Inputs retain their canonical archived hashes.
    for key in ('trace', 'fixture', 'brain', 'dispatch', 'scheduler'):
        expected = archive['sourceIndex'][key]
        actual = fingerprint(ROOT / expected['path'])
        assert actual['sha256'] == expected['sha256'], f'archived baseline mismatch: {actual["path"]}'
    rows = [json.loads(line) for line in (EVIDENCE / 'navigation-fifty-combat-trace.jsonl').read_text(encoding='utf-8').splitlines()]
    plan = read(EVIDENCE / 'navigation-fifty-combat-bots.json')['Plans'][0]['Gameplay']

    def observation_before(role: int, index: int):
        for i in range(index - 1, -1, -1):
            for o in rows[i].get('observations') or []:
                if o['CharacterId'] == role:
                    return i, o
        raise AssertionError(f'no prior observation: {role} line {index + 1}')

    def command(role: int, seq: int):
        indices = [i for i, r in enumerate(rows) if r['operation'] == 'Command' and r['role'] == role and r['sequence'] == seq]
        assert indices
        first, last = indices[0], indices[-1]
        start, end = rows[first], rows[last]
        oi, obs = observation_before(role, first)
        results = end.get('results') or []
        assert len(results) == 1
        request = {'Operation': 'Command', 'CharacterId': role, 'CommandSeq': seq,
                   'CommandId': f'reconstructed-{role}:{seq}', 'Action': start['action'], 'Payload': start['payload']}
        terminal = dict(results[0], CommandId=request['CommandId'], CommandSeq=seq)
        return {'FirstMs': start['elapsedMs'], 'LastMs': end['elapsedMs'], 'Request': request,
                'Terminal': terminal, 'SeedObservation': obs, 'FirstRef': f'trace:{first+1}',
                'LastRef': f'trace:{last+1}', 'SeedRef': f'trace:{oi+1}'}

    role18 = next(r for r in archive['roles'] if r['role'] == 18)
    cases = []
    for ms, prior_seq in ((29961, 4), (41627, 5)):
        ao = next(o for o in role18['observations'] if o['fixtureMs'] == ms)
        idx = ao['ref']['line'] - 1
        raw_observation = rows[idx]['observations'][0]
        assert raw_observation['CharacterId'] == 18 and rows[idx]['elapsedMs'] == ms
        owners = []
        for candidate in ao['candidates']:
            for peer in candidate['peerLatestRunningReceipts']:
                ri = peer['ref']['line'] - 1
                rr = rows[ri]
                assert rr['results'][0]['State'] == 'Running'
                assert rr['role'] == peer['role'] and rr['sequence'] == peer['sequence']
                assert json.loads(rr['payload'])['TargetId'] == candidate['ObjectId']
                cmd = command(peer['role'], peer['sequence'])
                # Owner input stops at the last receipt available at the subject snapshot.
                cmd['LastMs'] = rr['elapsedMs']
                cmd['LastRef'] = f'trace:{ri+1}'
                cmd['Terminal'] = dict(rr['results'][0], CommandId=cmd['Request']['CommandId'], CommandSeq=peer['sequence'])
                # The archive's link must still be this role's latest command receipt.
                assert not any(r['operation'] == 'Command' and r['role'] == peer['role'] for r in rows[ri+1:idx])
                assert cmd['FirstMs'] <= rr['elapsedMs'] <= ms
                pi, pos = observation_before(peer['role'], idx)
                owners.append({'Role': peer['role'], 'Command': cmd, 'LastRunningMs': rr['elapsedMs'],
                               'RunningRef': f'trace:{ri+1}', 'LastPosition': pos,
                               'LastPositionMs': rows[pi]['elapsedMs'], 'PositionRef': f'trace:{pi+1}'})
        assert len({o['Role'] for o in owners}) == len(owners)
        prior = command(18, prior_seq)
        assert prior['Terminal']['State'] == 'Succeeded'
        cases.append({'Id': f'role18-T{ms}', 'AtMs': ms, 'Observation': raw_observation,
                      'ObservationRef': f'trace:{idx+1}', 'Prior': prior,
                      'Expected': command(18, prior_seq+1), 'Owners': owners})
    rejections = [command(20, s) for s in (4, 5, 6)]
    assert all(c['Terminal']['State'] == 'Rejected' and c['Terminal']['Code'] == 'Blocked' for c in rejections)
    sources = [fingerprint(ROOT / archive['sourceIndex'][k]['path']) for k in ('trace', 'fixture')]
    sources.append(fingerprint(EVIDENCE / 't20.1-role-causality.json'))
    return {'Plan': plan, 'Cases': cases, 'Rejections': rejections}, sources


def msbuild_path(explicit: str | None) -> str:
    if explicit:
        return explicit
    existing = shutil.which('MSBuild.exe') or shutil.which('msbuild')
    if existing:
        return existing
    vswhere = Path(os.environ.get('ProgramFiles(x86)', r'C:\Program Files (x86)')) / 'Microsoft Visual Studio/Installer/vswhere.exe'
    result = subprocess.run([str(vswhere), '-latest', '-products', '*', '-requires', 'Microsoft.Component.MSBuild', '-find', r'MSBuild\Current\Bin\MSBuild.exe'], check=True, capture_output=True, text=True, encoding='utf-8')
    paths = result.stdout.strip().splitlines()
    if not paths:
        raise RuntimeError('MSBuild not found; pass --msbuild PATH')
    return paths[0]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--check', action='store_true')
    parser.add_argument('--msbuild')
    parser.add_argument('--require-local-progress', action='store_true', help='Exit with the actual red progress gate status (2 on this baseline).')
    args = parser.parse_args()
    inputs, historical_sources = prepare()
    source_before = [fingerprint(ROOT / p) for p in SOURCES]
    with tempfile.TemporaryDirectory(prefix='ZirconT20.2Replay-') as temp:
        directory = Path(temp)
        input_path, result_path = directory / 'input.json', directory / 'result.json'
        input_path.write_text(json.dumps(inputs, ensure_ascii=False), encoding='utf-8')
        project = ROOT / 'tools/analysis/t20_2_replay/T20.2.Replay.csproj'
        builder = msbuild_path(args.msbuild)
        subprocess.run([builder, str(project), '/t:Rebuild', '/p:Configuration=Debug',
                        f'/p:OutDir={directory / "bin"}\\', f'/p:BaseIntermediateOutputPath={directory / "obj"}\\',
                        '/p:WarningLevel=0', '/v:minimal', '/nologo'], cwd=ROOT, check=True)
        exe = directory / 'bin/T20.2.Replay.exe'
        subprocess.run([str(exe), str(input_path), str(result_path)], cwd=directory, check=True)
        result = read(result_path)
        first = result_path.read_bytes()
        # Repeat the full replay byte for byte, then run the separate dynamic red gate.
        subprocess.run([str(exe), str(input_path), str(result_path)], cwd=directory, check=True)
        assert result_path.read_bytes() == first, 'repeat replay produced different evidence'
        gate_path = directory / 'progress-gate.json'
        failed = subprocess.run([str(exe), str(input_path), str(gate_path), '--require-local-progress'], cwd=directory)
        assert failed.returncode == 2, f'expected deterministic progress failure (2), got {failed.returncode}'
        gate = read(gate_path)
        assert len(gate['progressGate']['failures']) == 2 and not gate['progressGate']['passed']
        # Check that the red gate observes real behavior rather than a constant failure.
        # This deliberately simplistic mutant exists only in the temporary directory;
        # it is an oracle-sensitivity control, not the T20.3 implementation or approval.
        before = '(Pending!=null || now<focusUntil)'
        after = '(now<focusUntil)'
        original_brain = (ROOT / 'BotService/GameplayBrain.cs').read_text(encoding='utf-8-sig')
        assert original_brain.count(before) == 1
        mutant = directory / 'GameplayBrain.expiring-claim.cs'
        mutant.write_text(original_brain.replace(before, after), encoding='utf-8')
        subprocess.run([builder, str(project), '/t:Rebuild', '/p:Configuration=Debug',
                        f'/p:GameplayBrainSource={mutant}', f'/p:OutDir={directory / "control-bin"}\\',
                        f'/p:BaseIntermediateOutputPath={directory / "control-obj"}\\',
                        '/p:WarningLevel=0', '/v:minimal', '/nologo'], cwd=ROOT, check=True)
        control_path = directory / 'control-gate.json'
        subprocess.run([str(directory / 'control-bin/T20.2.Replay.exe'), str(input_path),
                        str(control_path), '--require-local-progress'], cwd=directory, check=True)
        control = read(control_path)
        assert control['progressGate']['passed'] and not control['progressGate']['failures']
        oracle_sensitivity = {'temporaryMutantOnly': True, 'changedExpression': {'before': before, 'after': after},
                              'sourceSha256': hashlib.sha256(mutant.read_bytes()).hexdigest(),
                              'purpose': 'Demonstrate the red gate turns green when long pending claims expire; not an approved fix or load acceptance.',
                              'exitCode': 0, 'decisionEvents': control['events']}
    assert [fingerprint(ROOT / p) for p in SOURCES] == source_before, 'replay modified sources'
    assert historical_sources == [fingerprint(ROOT / p['path']) for p in historical_sources], 'replay modified historical evidence'
    document = {
        'schemaVersion': 1, 'task': 'T20.2', 'date': '2026-11-17',
        'baseline': '66a9fcd3afb8fcfeeca60a00f8bb3f16096b4838',
        'scope': 'Offline deterministic decision replay of captured role18 observations and role20 receipts; no gameplay behavior fix or load run.',
        'sources': historical_sources + source_before,
        'reconstruction': {
            'historical': ['raw observation fields and candidate order', 'plan', 'command action and payload', 'Running and terminal receipt State/Code', 'fixture elapsedMs and trace line references'],
            'explicitAssumptions': ['Hunt state, no earlier rejection/avoided history for role18 and owners',
                'focus seeded by real Decide using the recorded MoveTo goal as the only synthetic candidate',
                'owner retains reconstructed Pending from recorded command admission until subject decision; peer Running is supporting evidence, not historical Complete proof',
                'local CommandId/envelope identity is synthetic; trace does not contain the original ID',
                'fresh observation at fixture elapsedMs and immediate Complete at terminal elapsedMs replace unknown client processing times'],
            'limits': ['No exact historical claims/focus/avoided/Pending dump exists.',
                'Last observed owner position is stale and is not its decision-time position or server progress.',
                'Role20 navigation geometry is archived in T20.1, not simulated here; this replay tests rejection consumption.',
                'GameplayScheduler stop console/release boundary is source-reviewed, not executed by this fixture.',
                'No bounded production brain recorder was added; the replay itself records complete inputs and private state for these conditional paths.']},
        'validation': {'compiledActualDecisionClasses': ['GameplayBrain', 'GameplayDispatch', 'GameplayBudget'],
                       'repeatIdenticalBytes': True, 'expectedProgressFailureExitCode': 2,
                       'serverStarted': False, 'loadRerun': False, 'productionCodeChanged': False},
        'input': inputs, 'result': result, 'separateProgressGate': gate, 'oracleSensitivityControl': oracle_sensitivity,
    }
    content = (json.dumps(document, ensure_ascii=False, indent=2) + '\n').encode('utf-8')
    if args.check:
        assert OUTPUT.read_bytes() == content, 'T20.2 evidence differs; regenerate without --check'
        print('T20.2 deterministic evidence byte check passed.')
    else:
        OUTPUT.write_bytes(content)
        print(f'Wrote {OUTPUT.relative_to(ROOT)} ({len(content)} bytes).')
    if args.require_local_progress:
        raise SystemExit(failed.returncode)


if __name__ == '__main__':
    main()
