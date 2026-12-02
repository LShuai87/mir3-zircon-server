#!/usr/bin/env python3
"""Revisit the original startup/restart phases on the repaired build with ETW."""
import argparse
from datetime import datetime
import json
import os
from pathlib import Path
import shutil
import tempfile
import traceback
import uuid

import retest_dummy_player_t20_recovery as matrix
from retest_dummy_player_t20_recovery_pairs import hashes, probe
from summarize_dummy_player_t20_recovery_etw import analyze_run
from summarize_dummy_player_t20_recovery_matrix import verify_artifacts

etw, shared, snap = matrix.etw, matrix.shared, matrix.snap
ROOT = shared.ROOT
EVIDENCE = ROOT / 'docs/design/evidence/t20.4-recovery-matrix'
BASE = EVIDENCE / '20261118-215807-pairs-4688d296/manifest.json'


def run():
    output = EVIDENCE / (datetime.now().strftime('%Y%m%d-%H%M%S') + '-post-repair-etw-' + uuid.uuid4().hex[:8])
    output.mkdir()
    build = Path(tempfile.mkdtemp(prefix='ZirconT204PostRepair-'))
    planned = [{'id': f'{n:02d}-{route}', 'route': route, 'diagnostics': True, 'capture': f'game-{n:02d}'}
               for n, route in enumerate(('direct', 'proxy', 'direct', 'proxy'), 1)]
    baseline = etw.read(BASE)
    trace = output / 'etw'
    captures = [trace / item['capture'] for item in planned]
    path = output / 'manifest.json'
    manifest = {'status': 'preflight', 'startedUtc': shared.utc(), 'buildRoot': str(build),
                'matrixDeclaredBeforeBuild': planned, 'runs': [], 'limits': baseline['limits'],
                'faultInjection': False, 't205Executed': False,
                'baseline': {'path': str(BASE.relative_to(ROOT)), **shared.digest(BASE)}}
    shared.write(path, manifest)
    print('EVIDENCE ' + str(output), flush=True)
    try:
        manifest['host'] = probe()
        assert not manifest['host']['admin'] and not manifest['host']['processes'], 'Require an isolated non-elevated runner'
        assert not any(k.upper().startswith(('COMPLUS_GC', 'DOTNET_GC')) for k in os.environ), 'Unexpected GC override'
        inputs = dict(baseline['sourceHashes'])
        extra = [Path(__file__).resolve(), *[Path(module.__file__).resolve() for module in (matrix, etw, snap, shared, matrix.init)],
                 matrix.STACK.parent / 'summarize_dummy_player_t20_recovery_etw.py']
        inputs.update({key: value for key, value in hashes(ROOT, extra).items() if key not in inputs})
        manifest['sourceHashes'] = inputs
        assert all(shared.digest(ROOT / p) == digest for p, digest in inputs.items()), 'Source drift from repaired pair'
        matrix.build_fixture(build, output)
        for name in ('bin/Server.exe.config', 'service/BotService.exe.config'):
            assert shared.digest(build / name) == baseline['fixtureBuildFiles'][str(Path(name))], 'Config drift: ' + name
        shutil.copyfile(build / 'bin/Server.exe.config', output / 'Server.exe.config')
        binaries = hashes(build, (p for folder in ('bin', 'service') for p in sorted((build / folder).rglob('*'))))
        manifest['frozenBuildFiles'] = binaries
        exe = matrix.build_collector(build, output)
        manifest['status'] = 'etw-preflight'
        shared.write(path, manifest)
        print('ETW: requesting UAC for the bounded collector only', flush=True)
        manifest['collectorPid'] = matrix.launch_collector(exe, trace, captures)
        manifest['calibration'] = matrix.calibrate(exe, build, trace / 'calibration')
        assert etw.read(trace / 'calibration/stack-decode.json')['eventsLost'] == 0
        manifest['status'] = 'capturing'
        shared.write(path, manifest)
        for item, capture in zip(planned, captures):
            assert not any(p['ProcessName'] != 'EtwTool' for p in probe()['processes']), 'Conflicting fixture process'
            (trace / (item['capture'] + '-authorized')).touch()
            etw.wait_file(capture / 'ready.json', 25)
            try:
                result = matrix.run_one(build, output, item, binaries)
                manifest['runs'].append(result)
            finally:
                receipt = etw.stop_capture(capture)
            result['etwCapture'] = receipt
            shared.write(path, manifest)
        for result, capture in zip(manifest['runs'], captures):
            try:
                targets = capture / 'targets.json'
                shared.write(targets, [result['serverPid'], result['servicePid']])
                for mode in ('decode', 'stacks'):
                    snap.run_command([exe, mode, capture, targets], capture / (mode + '.txt'), timeout=600)
                result['etwDecoded'] = True
            except Exception:
                result['etwDecodeError'] = traceback.format_exc()
            shared.write(path, manifest)
        manifest['sourceHashesVerifiedAfterRuns'] = all(shared.digest(ROOT / p) == digest for p, digest in inputs.items())
        manifest['status'] = 'runs-completed'
    except Exception:
        manifest['failedStage'] = manifest['status']
        manifest['status'] = 'incomplete'
        manifest['error'] = traceback.format_exc()
    finally:
        if trace.exists():
            (trace / 'cancel').touch()
            for capture in (trace / 'calibration', *captures):
                if capture.is_dir():
                    (capture / 'stop').touch()
        manifest['finishedUtc'] = shared.utc()
        manifest['evidenceFiles'] = hashes(output, (p for p in sorted(output.rglob('*')) if p != path))
        shared.write(path, manifest)
    print(f"{manifest['status']}: {len(manifest['runs'])}/{len(planned)} attempts, {path}", flush=True)
    return path


def verify(path):
    manifest = etw.read(path)
    verify_artifacts(path.parent, manifest)
    assert manifest['baseline'] == {'path': str(BASE.relative_to(ROOT)), **shared.digest(BASE)}
    if manifest['status'] != 'runs-completed':
        print(manifest['error'], flush=True)
        return 1
    assert manifest['sourceHashesVerifiedAfterRuns']
    planned, runs = manifest['matrixDeclaredBeforeBuild'], manifest['runs']
    assert [{k: r[k] for k in p} for p, r in zip(planned, runs, strict=True)] == planned
    if not all(r.get('etwDecoded') for r in runs):
        print('Incomplete ETW decode; see manifest', flush=True)
        return 1
    reports = [analyze_run(path.parent, r, path.parent / 'etw' / r['capture']) for r in runs]
    assert all(max(p['stop']['qpc'] for p in a['processes']) < min(p['start']['qpc'] for p in b['processes'])
               for a, b in zip(reports, reports[1:]))
    summary = path.with_name('etw-summary.json')
    data = (json.dumps({'manifestDigest': shared.digest(path), 'runs': reports}, indent=2) + '\n').encode('utf8')
    if summary.exists():
        assert summary.read_bytes() == data
    else:
        with summary.open('xb') as file:
            file.write(data)
    print(f"Verified {len(reports)} captures and {sum(r['passed'] for r in reports)} functional passes")
    return 0 if all(r['passed'] for r in reports) else 1


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--verify', type=Path, help='Verify an existing run without launching fixtures')
    args = parser.parse_args()
    raise SystemExit(verify(args.verify.resolve() if args.verify else run()))
