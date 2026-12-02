#!/usr/bin/env python3
"""Correlate the full functional startup phases with ETW and HTTP evidence (offline only)."""
import argparse
from collections import defaultdict
import json
from pathlib import Path

from investigate_dummy_player_t20_etw import intervals, owned_lifetime, read, rows
from investigate_dummy_player_t20_startup import digest
from summarize_dummy_player_t20_capacity_etw import trace_digest
from summarize_dummy_player_t20_etw import gc_pauses, ms
from summarize_dummy_player_t20_passive import runtime_rows

PHASES = (
    'explicit plan retries busy role startup without permanent suppression',
    'explicit plan reenable restarts reviewed role',
    'plan can be explicitly enabled after offline cleanup',
    'explicit run can restart stopped role',
)


def analyze(path):
    m = read(path)
    run, = m['runs']
    assert m['status'] == 'diagnostics-completed' and not m['acceptance'] and run['captureVerified']
    root = path.parent / run['id']
    slot = path.parent / 'etw' / run['slot']
    sources = ('ready.json', 'capture.json', 'decode.json', 'stack-decode.json', 'events.jsonl', 'wait-stacks.jsonl', 'trace.etl')
    inputs = {name: trace_digest(slot / name) for name in sources}
    fixture = read(root / 'run.json')
    assert fixture['args'] == ['--functional-only'] and fixture['inputHashesVerified'] and fixture['serverGC']
    assert all(digest(root / name) == expected for name, expected in fixture['artifacts'].items())
    events = sorted(rows(slot / 'events.jsonl'), key=lambda e: e['qpc'])
    ready, captured, decoded, stacks = [read(slot / name) for name in sources[:4]]
    assert ready['qpcFrequency'] == captured['qpcFrequency'] == decoded['qpcFrequency'] == 10_000_000
    assert ready['session'] == captured['session'] and captured == run['capture'] and not captured['error'] and not captured['timedOut']
    assert decoded['eventsLost'] == stacks['eventsLost'] == 0 and decoded['completeTrace'] and stacks['withStacks']
    assert inputs['trace.etl']['bytes'] < ready['circularMegabytes'] * 1024**2
    assert set(run['targets']) == set(decoded['targets']) == set(stacks['targets'])
    assert (len(events), events[0]['qpc'], events[-1]['qpc']) == (decoded['count'], decoded['firstQpc'], decoded['lastQpc'])
    processes, all_app, spans = [], [], []
    for pid in run['targets']:
        server = pid == fixture['serverPid']
        exe = Path(fixture['command'][0 if server else 3])
        start, rt, stop, own = owned_lifetime([e for e in events if e['pid'] == pid], exe)
        a, b = start['qpc'], stop['qpc']
        assert ready['readyQpc'] <= a <= rt['qpc'] <= b <= captured['endQpc']
        app_file, = (root / 'runtime-trace').glob(f'runtime-{pid}-*.jsonl')
        app, integrity = runtime_rows(app_file)
        assert integrity['complete'] and all(a <= e['qpc'] <= b and e['pid'] == pid for e in app)
        assert app[0]['qpcFrequency'] == 10_000_000 and not any(e['stage'] == 'runtime-limit' or e.get('dropped') for e in app)
        all_app.extend(app)
        if server:
            for phase in PHASES:
                found = [e for e in app if e.get('detail') == phase and e['stage'] in ('fixture-until-begin', 'fixture-until-end')]
                assert [e['stage'] for e in found] in ([], ['fixture-until-begin'], ['fixture-until-begin', 'fixture-until-end'])
                if not found:
                    spans.append({'phase': phase, 'status': 'not-reached'})
                    continue
                begin, end = found[0]['qpc'], found[-1]['qpc'] if len(found) == 2 else b
                spans.append({'phase': phase, 'status': 'recorded' if len(found) == 2 else 'end-missing',
                              'beginQpc': begin, 'endQpc': end, 'milliseconds': ms(begin, end)})
        pauses = gc_pauses(own, pid)
        sample = max((e for e in app if e['stage'] == 'runtime-sample'), key=lambda e: e['gapMilliseconds'], default=None)
        processes.append({'pid': pid, 'image': exe.name, 'mainTid': rt['tid'], 'startQpc': a, 'endQpc': b,
                          'longestSampleGap': sample, 'gcPauses': sorted(pauses, key=lambda p: p['milliseconds'], reverse=True)[:10]})
    app_by_id = defaultdict(list)
    for e in sorted(all_app, key=lambda event: event['qpc']):
        if e.get('id'):
            app_by_id[e['id']].append(e)
    failures = []
    for key, records in app_by_id.items():
        error = next((e for e in records if e['stage'] == 'client-error'), None)
        if not error:
            continue
        start, = [e for e in records if e['stage'] == 'client-begin']
        failures.append({'id': key, 'operation': error['operation'], 'detail': error['detail'],
                         'beginQpc': start['qpc'], 'endQpc': error['qpc'], 'milliseconds': ms(start['qpc'], error['qpc']),
                         'stages': records})
    windows = [w for w in spans if 'beginQpc' in w]
    windows += [f for f in failures if f['detail'] == 'Timeout']
    for p in processes:
        tid, pid = p['mainTid'], p['pid']
        waits = [w for w in intervals(events, tid) if w['milliseconds'] >= 100
                 and p['startQpc'] <= w['outQpc'] <= w['inQpc'] <= p['endQpc']
                 and any(w['outQpc'] <= x['endQpc'] and x['beginQpc'] <= w['inQpc'] for x in windows)]
        keys = {w['outQpc'] for w in waits}
        blocking = {}
        if keys:
            with (slot / 'wait-stacks.jsonl').open(encoding='utf8') as stream:
                blocking = {r['qpc']: r['frames'] for r in map(json.loads, stream) if r['oldTid'] == tid and r['qpc'] in keys}
        io = [e for e in events if e['pid'] == pid and e['tid'] == tid and e['name'] in ('DiskIO/Read', 'Memory/HardFault')]
        for w in waits:
            w['blockingFrames'] = blocking.get(w['outQpc'], [])
            w['nearbyHardFaults'] = [e for e in io if e['name'] == 'Memory/HardFault' and abs(ms(e['qpc'], w['inQpc'])) <= 1]
            w['nearbyPagingReads'] = [e for e in io if e['name'] == 'DiskIO/Read' and w['readyQpc'] is not None
                and abs(ms(e['qpc'], w['readyQpc'])) <= 1 and 'SynchronousPagingIO' in e['payload'].get('IrpFlags', '')]
        p['mainWaitsAtLeast100MsInWindows'] = waits
    for phase in spans:
        if 'beginQpc' in phase:
            phase['overlappingClientErrors'] = [f['id'] for f in failures
                if f['beginQpc'] <= phase['endQpc'] and phase['beginQpc'] <= f['endQpc']]
    console = (root / 'console.txt').read_text(encoding='utf-8-sig', errors='replace')
    return {'manifestDigest': digest(path), 'fixtureRunDigest': digest(root / 'run.json'), 'etwInputs': inputs,
            'passed': fixture['passed'], 'assertionsPassed': fixture['assertionsPassed'], 'wallSeconds': fixture['wallSeconds'],
            'failure': next((line for line in console.splitlines() if line.startswith('System.Exception: ')), None),
            'startupPhases': spans, 'clientErrors': failures, 'processes': processes}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('manifest', type=Path)
    manifest = parser.parse_args().manifest.resolve()
    result = analyze(manifest)
    payload = (json.dumps(result, indent=2) + '\n').encode('utf8')
    output = manifest.with_name('startup-summary.json')
    if output.exists():
        assert output.read_bytes() == payload
    else:
        with output.open('xb') as stream:
            stream.write(payload)
    print(f"Verified startup timings in {output}")
