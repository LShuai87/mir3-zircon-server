#!/usr/bin/env python3
"""Verify frozen recovery ETW receipts and join failed requests on the QPC clock."""
import argparse
import json
from pathlib import Path

import investigate_dummy_player_t20_etw as etw
import investigate_dummy_player_t20_startup as shared
from investigate_dummy_player_t20_wait_stacks import verify_stacks
from summarize_dummy_player_t20_etw import gc_pauses, worker_delays
from summarize_dummy_player_t20_passive import ms, runtime_rows
from summarize_dummy_player_t20_recovery_matrix import verify_artifacts


def analyze_run(root, run, slot):
    game = root / run['id']
    ready = etw.read(slot / 'ready.json')
    capture = etw.read(slot / 'capture.json')
    decode = etw.read(slot / 'decode.json')
    stack = etw.read(slot / 'stack-decode.json')
    phases = etw.read(game / 'startup-phases.json')
    assert run['passed'] == (run['exitCode'] == 0) == phases['passed']
    assert run['frozenInputsVerified'] and run['runtime']['serverGC'] and run['runtime']['runtimeTrace']
    assert run['runtime']['mode'] == run['route']
    assert capture == run['etwCapture'] and not capture['error'] and not capture['timedOut']
    assert ready['session'] == capture['session'] and ready['beginQpc'] == capture['beginQpc']
    assert {doc['qpcFrequency'] for doc in (ready, capture, decode, phases)} == {10000000}
    assert decode['eventsLost'] == stack['eventsLost'] == 0 and decode['completeTrace']
    assert stack['withStacks'] > 0 and (slot / 'trace.etl').stat().st_size < ready['circularMegabytes'] * 1024**2
    targets = {run['serverPid']: 'Server.exe', run['servicePid']: 'BotService.exe'}
    assert set(targets) == set(decode['targets']) == set(stack['targets'])
    events = sorted(etw.rows(slot / 'events.jsonl'), key=lambda e: e['qpc'])
    assert (len(events), events[0]['qpc'], events[-1]['qpc']) == (decode['count'], decode['firstQpc'], decode['lastQpc'])
    spans = phases['phases']
    app, processes, checkpoints = [], [], []
    stack_rows = etw.rows(slot / 'wait-stacks.jsonl')
    assert len(stack_rows) == stack['count'] and sum(bool(r['frames']) for r in stack_rows) == stack['withStacks']
    for pid, image in targets.items():
        own = [e for e in events if e['pid'] == pid]
        if run.get('verifyByExecutable'):
            relative = 'bin' if pid == run['serverPid'] else 'service'
            exe = Path(run['fixtureRoot']) / relative / image
            start, runtime, stop, _ = etw.owned_lifetime(own, exe)
        else:
            start, = [e for e in own if e['name'] == 'Process/Start' and e['payload']['ImageFileName'] == image]
            stop, = [e for e in own if e['name'] == 'Process/Stop' and e['payload']['ImageFileName'] == image]
            runtime, = [e for e in own if e['name'] == 'Runtime/Start']
        a, b = start['qpc'], stop['qpc']
        assert ready['readyQpc'] <= a <= runtime['qpc'] <= b <= capture['endQpc']
        if pid == run['serverPid']:
            for span in spans:
                assert a <= span['beginQpc'] <= span['endQpc'] <= b
                assert abs(span['elapsedMilliseconds'] - ms(span['beginQpc'], span['endQpc'])) < 0.00001
        trace, = (game / 'runtime-trace').glob(f'runtime-{pid}-*.jsonl')
        records, integrity = runtime_rows(trace)
        assert integrity['complete'] and all(a <= e['qpc'] <= b and e['pid'] == pid for e in records)
        first, = [e for e in records if e['stage'] == 'runtime-start']
        assert first['qpcFrequency'] == 10000000 and runtime['qpc'] <= first['qpc']
        assert not any(e['stage'] == 'runtime-limit' or e.get('dropped') for e in records)
        app.extend(records)
        samples = sorted(e['qpc'] for e in records if e['stage'] == 'runtime-sample')
        pauses = gc_pauses([e for e in events if a <= e['qpc'] <= b] if run.get('verifyByExecutable') else events, pid)
        for pause in pauses:
            if pause['milliseconds'] >= 1000:
                window = [e for e in events if pause['beginQpc'] <= e['qpc'] <= pause['endQpc']]
                pause['workerReadyDelays'] = worker_delays(window, pause)
                pause['mainThreadWaits'] = [
                    {**w, 'blockingFrames': next((row['frames'] for row in stack_rows
                         if row['oldTid'] == runtime['tid'] and row['qpc'] == w['outQpc']), [])}
                    for w in etw.intervals(events, runtime['tid']) if w['milliseconds'] >= 1000
                    and w['outQpc'] < pause['endQpc'] and w['inQpc'] > pause['beginQpc']]
        processes.append({'pid': pid, 'image': image, 'start': start, 'stop': stop, 'runtimeStart': runtime,
                          'maxSampleGapMilliseconds': max((ms(a, b) for a, b in zip(samples, samples[1:])), default=None),
                          'gcPauses': pauses})
    app.sort(key=lambda e: e['qpc'])
    pending = None
    for event in app:
        if event['stage'] == 'fixture-checkpoint-begin':
            assert pending is None
            pending = event
        elif event['stage'] == 'fixture-checkpoint-end':
            assert pending is not None
            checkpoints.append({'begin': pending, 'end': event, 'milliseconds': ms(pending['qpc'], event['qpc'])})
            pending = None
    errors = []
    for error in [e for e in app if e['stage'] == 'client-error']:
        assert error['id']
        stages = [e for e in app if e.get('id') == error['id']]
        begin, = [e for e in stages if e['stage'] == 'client-begin']
        errors.append({'operation': error['operation'], 'detail': error['detail'],
                       'milliseconds': ms(begin['qpc'], error['qpc']), 'stages': stages})
    console = (game / 'console.txt').read_text(encoding='utf-8-sig', errors='replace')
    return {'id': run['id'], 'route': run['route'], 'passed': run['passed'], 'exitCode': run['exitCode'],
            'wallMilliseconds': run['wallMilliseconds'], 'phases': spans,
            'assertionsPassed': sum(line.startswith('ok ') for line in console.splitlines()),
            'failure': next((line for line in console.splitlines() if line.startswith('System.Exception: ')), None),
            'etwEvents': decode['count'], 'eventsLost': decode['eventsLost'], 'blockingStacks': stack['withStacks'],
            'processes': processes, 'failedRequests': errors, 'checkpoints': checkpoints}


def summarize(path, offline_path):
    m = etw.read(path)
    verify_artifacts(path.parent, m)
    base = Path(m['baseManifest']['path'])
    assert m['baseManifestUnchanged'] and shared.digest(base) == {k: m['baseManifest'][k] for k in ('sha256', 'bytes')}
    original = etw.read(base)
    assert m['limits'] == original['limits'] and m['frozenBuildFiles'] == original['frozenBuildFiles']
    planned = [r for r in original['matrixDeclaredBeforeBuild'] if r['diagnostics']]
    assert m['matrixDeclaredBeforeExecution'] == planned
    assert [{k: r[k] for k in item} for item, r in zip(planned, m['runs'], strict=True)] == planned
    calib = path.parent / 'etw' / 'calibration'
    metas = [etw.read(p) for p in sorted(calib.glob('calibration-*.json'))]
    assert etw.read(calib / 'stack-decode.json')['eventsLost'] == 0
    calibration = {'schedulerAndGc': etw.verify_calibration(calib, metas), 'stacks': verify_stacks(calib, metas)}
    assert calibration == m['calibration']
    pending = [r for r in m['runs'] if not r.get('etwDecoded')]
    slots = {r['capture']: path.parent / 'etw' / r['capture'] for r in m['runs']}
    offline_receipt = None
    if pending:
        assert offline_path and m['status'] == 'incomplete'
        offline = etw.read(offline_path)
        verify_artifacts(offline_path.parent, offline)
        assert offline['status'] == 'decoded'
        assert offline['rawManifest'] == {'path': str(path.relative_to(shared.ROOT)), **shared.digest(path)}
        assert offline['runs'] == [{'slot': r['capture'], 'targets': [r['serverPid'], r['servicePid']]} for r in pending]
        for r in pending:
            source = slots[r['capture']]
            export = offline_path.parent / r['capture']
            for name in ('ready.json', 'capture.json', 'trace.etl'):
                assert offline['evidenceFiles'][str((export / name).relative_to(offline_path.parent))] == \
                       m['evidenceFiles'][str((source / name).relative_to(path.parent))]
            slots[r['capture']] = export
        offline_receipt = {'path': str(offline_path.relative_to(shared.ROOT)), **shared.digest(offline_path)}
    else:
        assert m['status'] == 'captured-awaiting-analysis' and not offline_path
    runs = [analyze_run(path.parent, r, slots[r['capture']]) for r in m['runs']]
    assert len({p['pid'] for r in runs for p in r['processes']}) == len(runs) * 2
    assert all(max(p['stop']['qpc'] for p in a['processes']) < min(p['start']['qpc'] for p in b['processes'])
               for a, b in zip(runs, runs[1:]))
    return {'manifest': str(path.relative_to(shared.ROOT)), 'manifestDigest': shared.digest(path),
            'offlineManifest': offline_receipt, 'limits': m['limits'], 'calibration': calibration, 'runs': runs}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('manifest', type=Path)
    parser.add_argument('--offline', type=Path)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    manifest = args.manifest.resolve()
    result = summarize(manifest, args.offline.resolve() if args.offline else None)
    data = (json.dumps(result, ensure_ascii=False, indent=2) + '\n').encode('utf8')
    summary = manifest.with_name('etw-summary.json')
    if args.check:
        assert summary.read_bytes() == data
    else:
        with summary.open('xb') as output:
            output.write(data)
    print(f"Verified {len(result['runs'])} ETW captures; {sum(r['passed'] for r in result['runs'])} functional passes")
