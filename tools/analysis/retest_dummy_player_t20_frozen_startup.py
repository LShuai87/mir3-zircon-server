#!/usr/bin/env python3
"""Bounded startup investigation using the 2026-11-18 frozen repair fixture."""
import argparse
from datetime import datetime
import os
from pathlib import Path
import tempfile
import traceback
import uuid

import retest_dummy_player_t20_recovery as capture
from retest_dummy_player_t20_recovery_pairs import hashes, probe
from retest_dummy_player_t20_post_repair_etw import EVIDENCE, ROOT, verify as verify_baseline
from summarize_dummy_player_t20_passive import runtime_rows
from summarize_dummy_player_t20_recovery_etw import analyze_run

BASELINE = EVIDENCE / '20261118-221458-post-repair-etw-cbc0032f/manifest.json'
etw, shared = capture.etw, capture.shared
MAX_ROUNDS = 8
GAP_MS = 4000  # Diagnostic stop trigger, not a new acceptance threshold.


def stop_reason(run, game):
    if not run['passed']:
        return {'kind': 'fixture-failure'}
    gaps, errors = [], []
    for pid in (run['serverPid'], run['servicePid']):
        paths = list((game / 'runtime-trace').glob(f'runtime-{pid}-*.jsonl'))
        if len(paths) != 1:
            return {'kind': 'trace-integrity', 'pid': pid}
        records, integrity = runtime_rows(paths[0])
        samples = sorted(e['qpc'] for e in records if e['stage'] == 'runtime-sample')
        if (not integrity['complete'] or not samples
                or any(e['stage'] == 'runtime-limit' or e.get('dropped') for e in records)):
            return {'kind': 'trace-integrity', 'pid': pid}
        gaps.extend({'kind': 'runtime-sample-gap', 'pid': pid, 'beginQpc': a, 'endQpc': b,
                     'milliseconds': (b - a) / 10000}
                    for a, b in zip(samples, samples[1:]) if b - a >= GAP_MS * 10000)
        errors.extend(e for e in records if e['stage'] == 'client-error')
    if errors:
        return {'kind': 'client-error', 'event': min(errors, key=lambda e: e['qpc'])}
    if gaps:
        return min(gaps, key=lambda e: e['beginQpc'])
    return None


def run():
    output = EVIDENCE / (datetime.now().strftime('%Y%m%d-%H%M%S') + '-startup-frozen-etw-' + uuid.uuid4().hex[:8])
    output.mkdir()
    manifest_path = output / 'manifest.json'
    trace = output / 'etw'
    plan = [{'id': f'{n:02d}-{route}', 'route': route, 'diagnostics': True, 'capture': f'game-{n:02d}'}
            for n, route in enumerate(('direct', 'proxy') * (MAX_ROUNDS // 2), 1)]
    slots = [trace / p['capture'] for p in plan]
    baseline = etw.read(BASELINE)
    package = Path(baseline['buildRoot'])
    inputs = baseline['frozenBuildFiles']
    m = {'status': 'preflight', 'startUtc': shared.utc(), 'baseline': {'path': str(BASELINE.relative_to(ROOT)),
         **shared.digest(BASELINE)}, 'frozenBuildRoot': str(package), 'frozenBuildFiles': inputs,
         'limits': baseline['limits'], 'plan': plan, 'runs': [], 'diagnosticGapMs': GAP_MS,
         'fixtureWatchdogSeconds': 180, 'captureMaxSecondsPerSlot': 240, 'faultInjection': False, 'acceptance': False}
    shared.write(manifest_path, m)
    print('EVIDENCE ' + str(output), flush=True)
    try:
        m['host'] = probe()
        if (m['host']['admin'] or m['host']['processes'] or m['host']['host'] != baseline['host']['host']
                or any(k.upper().startswith(('COMPLUS_', 'DOTNET_GC', 'ZIRCON_')) for k in os.environ)):
            raise RuntimeError('Require the isolated original host and default non-elevated fixture environment')
        if verify_baseline(BASELINE):
            raise RuntimeError('Historical startup baseline did not verify')
        if hashes(package, (p for folder in ('bin', 'service') for p in (package / folder).rglob('*'))) != inputs:
            raise RuntimeError('Frozen startup fixture drift')
        for name in ('bots.example.json', 'bots.gameplay.example.json'):
            rel = str(Path('BotService') / name)
            if shared.digest(ROOT / rel) != baseline['sourceHashes'][rel]:
                raise RuntimeError('Fixture input drift: ' + rel)
        m['frozenInputsVerified'] = True
        tools = Path(tempfile.mkdtemp(prefix='ZirconT204StartupEtw-'))
        exe = capture.build_collector(tools, output, max_captures=MAX_ROUNDS)
        m['collector'] = {'path': str(exe), 'files': hashes(tools, sorted((tools / 'etw').rglob('*')))}
        m['status'] = 'collector-preflight'
        shared.write(manifest_path, m)
        print('ETW: requesting UAC for the bounded collector only', flush=True)
        m['collectorPid'] = capture.launch_collector(exe, trace, slots)
        m['calibration'] = capture.calibrate(exe, tools, trace / 'calibration')
        if etw.read(trace / 'calibration/stack-decode.json')['eventsLost']:
            raise RuntimeError('Calibration lost events')
        m['status'] = 'capturing'
        shared.write(manifest_path, m)
        for item, slot in zip(plan, slots, strict=True):
            if any(p['Id'] != m['collectorPid'] for p in probe()['processes']):
                raise RuntimeError('Conflicting fixture process')
            (trace / (slot.name + '-authorized')).touch()
            print('BEGIN ' + item['id'], flush=True)
            etw.wait_file(slot / 'ready.json', 45)
            try:
                result = capture.run_one(package, output, item, inputs)
                m['runs'].append(result)
            finally:
                receipt = etw.stop_capture(slot)
            result['etwCapture'] = receipt
            result['verifyByExecutable'] = True
            reason = stop_reason(result, output / item['id'])
            if reason:
                m['stop'] = {'id': item['id'], **reason}
                print('STOP ' + reason['kind'], flush=True)
            shared.write(manifest_path, m)
            if reason:
                break
        (trace / 'cancel').touch()
        m['status'] = 'decoding'
        shared.write(manifest_path, m)
        reports = []
        # Analyze the stop-triggering round before controls, retaining all raw ETLs.
        for result in reversed(m['runs']):
            slot = trace / result['capture']
            targets = slot / 'targets.json'
            shared.write(targets, [result['serverPid'], result['servicePid']])
            print('DECODE ' + result['id'], flush=True)
            for mode in ('decode', 'stacks'):
                capture.snap.run_command([exe, mode, slot, targets], slot / (mode + '.txt'), timeout=600)
            reports.append(analyze_run(output, result, slot))
            result['etwVerified'] = True
            shared.write(output / 'etw-summary.json', {'runs': list(reversed(reports))})
            shared.write(manifest_path, m)
        m['status'] = 'diagnostics-completed'
    except (Exception, KeyboardInterrupt):
        m['failedStage'] = m['status']
        m['status'] = 'incomplete'
        m['error'] = traceback.format_exc()
        print(m['error'], flush=True)
    finally:
        if trace.exists():
            (trace / 'cancel').touch()
            for slot in (trace / 'calibration', *slots):
                if slot.is_dir():
                    (slot / 'stop').touch()
        m['unexecuted'] = [p['id'] for p in plan if not (output / p['id'] / 'run.json').is_file()]
        m['finishedUtc'] = shared.utc()
        m['evidenceFiles'] = hashes(output, (p for p in sorted(output.rglob('*')) if p != manifest_path))
        shared.write(manifest_path, m)
    print(f"{m['status']}: {len(m['runs'])}/{MAX_ROUNDS} attempts; {manifest_path}", flush=True)
    return int(m['status'] != 'diagnostics-completed')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.parse_args()
    raise SystemExit(run())
