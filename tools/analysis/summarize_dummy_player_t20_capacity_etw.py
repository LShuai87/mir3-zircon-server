#!/usr/bin/env python3
"""Join verified one-role capacity diagnostic traces, without launching a fixture."""
import argparse
from collections import defaultdict
import hashlib
import json
from pathlib import Path

from investigate_dummy_player_t20_etw import intervals, owned_lifetime, read, rows
from investigate_dummy_player_t20_startup import digest, write
from summarize_dummy_player_t20_etw import gc_pauses, ms


def trace_digest(path):
    with path.open('rb') as stream:
        sha256 = hashlib.file_digest(stream, 'sha256').hexdigest()
    return {'sha256': sha256, 'bytes': path.stat().st_size}


def slow_queue_evidence(request, events, slot, server):
    qpc = request['stagesQpc']
    begin, end = qpc.get('gateway-queued'), qpc.get('gateway-execute-begin')
    if begin is None or end is None or ms(begin, end) < 100:
        return None
    tid, pid = server['mainTidFromClrStart'], server['pid']
    waits = [w for w in intervals(events, tid) if w['outQpc'] < end and begin < w['inQpc']
             and w['milliseconds'] >= 50]
    relevant = [e for e in events if e['pid'] == pid and e['tid'] == tid]
    images = [e for e in events if e['pid'] == pid and e['name'] in ('Image/Load', 'Image/DCStart', 'Image/Unload')]
    keys = {w['outQpc'] for w in waits}
    with (slot / 'wait-stacks.jsonl').open(encoding='utf8') as stream:
        stacks = {e['qpc']: e['frames'] for e in map(json.loads, stream) if e['oldTid'] == tid and e['qpc'] in keys}
    for w in waits:
        w['blockingStack'] = stacks.get(w['outQpc'], [])
        # A nearby completion is an association; retain the raw event for inspection.
        w['synchronousPagingReads'] = [e for e in relevant if w['readyQpc'] is not None
            and abs(ms(e['qpc'], w['readyQpc'])) <= 1 and e['name'] == 'DiskIO/Read'
            and 'SynchronousPagingIO' in e['payload']['IrpFlags']]
        w['hardFaults'] = []
        for fault in relevant:
            if fault['name'] != 'Memory/HardFault' or abs(ms(fault['qpc'], w['inQpc'])) > 1:
                continue
            address = int(fault['payload']['VirtualAddress'], 0)
            image = next((e for e in reversed(images) if e['qpc'] <= fault['qpc']
                          and (base := int(e['payload']['ImageBase'], 0)) <= address
                          < base + int(e['payload']['ImageSize'], 0)), None)
            w['hardFaults'].append({'event': fault, 'mappedImage': image if image and image['name'] != 'Image/Unload' else None})
    return {'queueMilliseconds': ms(begin, end), 'serverMainTid': tid, 'offCpuWindowsAtLeast50Ms': waits}


WINDOW_MARKS = ('format-begin', 'format-end', 'write-begin', 'write-end')
PROXY_MARKS = ('write-begin', 'write-end', 'close-begin', 'close-end')


def probe_timing(server_app, grouped):
    prefix = 'fixture-combat-window-'
    console = sorted((e for e in server_app if e['stage'].startswith(prefix)), key=lambda e: e['qpc'])
    windows, incomplete_window, responses, incomplete_proxy = [], [], [], []
    for i in range(0, len(console), len(WINDOW_MARKS)):
        group = console[i:i + len(WINDOW_MARKS)]
        if tuple(e['stage'] for e in group) != tuple(prefix + mark for mark in WINDOW_MARKS):
            incomplete_window.extend(group)
            continue
        a, b, c, d = [e['qpc'] for e in group]
        windows.append({'stagesQpc': [a, b, c, d], 'formatMilliseconds': ms(a, b), 'writeMilliseconds': ms(c, d)})
    for correlation, group in grouped.items():
        qpc = {name: group['proxy-client-' + name]['qpc'] for name in PROXY_MARKS if 'proxy-client-' + name in group}
        if not qpc:
            continue
        if len(qpc) != len(PROXY_MARKS):
            incomplete_proxy.append({'correlationId': correlation, 'stagesQpc': qpc,
                                     'proxyError': group.get('proxy-error'), 'clientError': group.get('client-error')})
            continue
        a, b, c, d = [qpc[name] for name in PROXY_MARKS]
        read_qpc = group['proxy-forward-end']['qpc']
        assert read_qpc <= a <= b <= c <= d
        responses.append({'correlationId': correlation, 'stagesQpc': qpc,
                          'replyReadToWriteBeginMilliseconds': ms(read_qpc, a),
                          'writeMilliseconds': ms(a, b), 'closeMilliseconds': ms(c, d),
                          'replyReadToCloseEndMilliseconds': ms(read_qpc, d)})
    if not (console or responses or incomplete_proxy):
        return None
    keys = ('replyReadToWriteBeginMilliseconds', 'writeMilliseconds', 'closeMilliseconds', 'replyReadToCloseEndMilliseconds')
    return {'consoleWindows': windows, 'incompleteConsoleMarkers': incomplete_window,
            'completeProxyResponses': len(responses), 'incompleteProxyResponses': incomplete_proxy,
            'longestProxyPhases': {k: max(responses, key=lambda r: r[k], default=None) for k in keys}}


def analyze(root, run):
    game = root / run['id']
    slot = root / 'etw' / run['slot']
    fixture = read(game / 'run.json')
    metrics = read(game / 'combat-1.json')
    capture = read(slot / 'capture.json')
    ready = read(slot / 'ready.json')
    decode = read(slot / 'decode.json')
    stack = read(slot / 'stack-decode.json')
    events = sorted(rows(slot / 'events.jsonl'), key=lambda e: e['qpc'])
    trace = slot / 'trace.etl'
    assert fixture['args'] == ['--combat-only', '1', '60'] and fixture['inputHashesVerified'] and fixture['serverGC']
    assert fixture['passed'] == run['passed'] and fixture['exitCode'] == run['exitCode']
    assert capture == run['capture'] and not capture['error'] and not capture['timedOut']
    assert ready['session'] == capture['session'] and trace.stat().st_size < ready['circularMegabytes'] * 1024**2
    assert {ready['qpcFrequency'], capture['qpcFrequency'], decode['qpcFrequency']} == {10_000_000}
    assert set(run['targets']) == set(decode['targets']) == set(stack['targets']) and len(run['targets']) == 2
    assert decode['eventsLost'] == stack['eventsLost'] == 0 and decode['completeTrace'] and stack['withStacks'] > 0
    assert (len(events), events[0]['qpc'], events[-1]['qpc']) == (decode['count'], decode['firstQpc'], decode['lastQpc'])
    assert all(digest(game / name) == expected for name, expected in fixture['artifacts'].items())
    grouped, processes, by_role = defaultdict(dict), [], {}
    for path in sorted((game / 'runtime-trace').glob('runtime-*.jsonl')):
        app = rows(path)
        pid = app[0]['pid']
        assert pid in run['targets'] and all(e['pid'] == pid for e in app)
        assert app[0]['qpcFrequency'] == decode['qpcFrequency']
        own = [e for e in events if e['pid'] == pid]
        role = 'Server' if pid == fixture['serverPid'] else 'BotService'
        exe = Path(fixture['command'][0 if role == 'Server' else 3])
        process_start, runtime, process_stop, own = owned_lifetime(own, exe)
        begin, end = process_start['qpc'], process_stop['qpc']
        assert ready['readyQpc'] <= begin <= runtime['qpc'] <= end <= capture['endQpc']
        assert begin <= min(e['qpc'] for e in app) <= max(e['qpc'] for e in app) <= end
        if role == 'Server':
            server_app = app
        assert role not in by_role
        pauses = by_role[role] = gc_pauses(own, pid)
        assert all(begin <= p['beginQpc'] <= p['endQpc'] <= end for p in pauses)
        gap = max((e for e in app if e['stage'] == 'runtime-sample'), key=lambda e: e['gapMilliseconds'])
        waits = [w for w in intervals(events, runtime['tid']) if begin <= w['outQpc'] <= w['inQpc'] <= end]
        processes.append({'name': role, 'pid': pid, 'processStartQpc': begin, 'processStopQpc': end,
                          'mainTidFromClrStart': runtime['tid'], 'longestSampleGap': gap, 'pauseCount': len(pauses),
                          'longestClrPause': max(pauses, key=lambda p: p['milliseconds'], default=None),
                          'mainLongestMeasuredReadyToRun': max((w for w in waits if w['readyMilliseconds'] is not None
                              and 0 <= w['readyMilliseconds'] <= w['milliseconds']),
                              key=lambda w: w['readyMilliseconds'], default=None)})
        for event in app:
            if event.get('id'):
                grouped[event['id']][event['stage']] = event
    assert set(by_role) == {'Server', 'BotService'}
    def request(key, group):
        begin = group['client-begin']['qpc']
        terminal = group.get('client-error') or group['client-end']
        end = terminal['qpc']
        read_qpc = group.get('proxy-forward-end', {}).get('qpc')
        return {'correlationId': key, 'operation': terminal['operation'], 'terminal': terminal['stage'],
                'result': terminal['detail'], 'milliseconds': ms(begin, end),
                'proxyReadToClientEndMilliseconds': ms(read_qpc, end) if read_qpc is not None and read_qpc <= end else None,
                'stagesQpc': {s: entry['qpc'] for s, entry in group.items()},
                'overlappingClrPauses': {role: [p for p in pauses if p['beginQpc'] < end and begin < p['endQpc']]
                                         for role, pauses in by_role.items()}}
    spans = [request(key, group) for key, group in grouped.items() if 'client-begin' in group
             and ('client-end' in group or 'client-error' in group)]
    longest = max(spans, key=lambda r: r['milliseconds'])
    server = next(p for p in processes if p['name'] == 'Server')
    is_probe = run['id'] == 'combat-probe' or run['id'].startswith('combat-probe-')
    has_probe_timing = is_probe or run['id'] == 'combat-baseline'
    probe = probe_timing(server_app, grouped) if has_probe_timing else None
    if run['id'] == 'combat-baseline':
        assert probe is None, 'Baseline unexpectedly contains probe events'
    elif is_probe and run['passed']:
        assert probe and probe['consoleWindows'] and probe['completeProxyResponses'] > 0
        assert not probe['incompleteConsoleMarkers'] and not probe['incompleteProxyResponses']
        assert len(probe['consoleWindows']) == sum(l.startswith(b'COMBAT WINDOW:') for l in (game / 'console.txt').read_bytes().splitlines())
    return {'id': run['id'], 'passed': run['passed'], 'wallSeconds': run['wallSeconds'],
            'assertions': fixture['assertionsPassed'], 'metrics': metrics, 'trace': trace_digest(trace),
            **({'probeTiming': probe} if has_probe_timing else {}),
            'processes': processes, 'eventsLost': decode['eventsLost'], 'withBlockingStacks': stack['withStacks'],
            'contextSwitchRecords': stack['count'], 'longestRequest': longest,
            'longestRequestQueueEvidence': slow_queue_evidence(longest, events, slot, server),
            'clientErrors': [r for r in spans if r['terminal'] == 'client-error'],
            'requestsWithoutTerminal': [key for key, group in grouped.items() if 'client-begin' in group
                                        and 'client-end' not in group and 'client-error' not in group]}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('manifest', type=Path)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    manifest = read(args.manifest)
    assert manifest['status'] == 'diagnostics-completed' and not manifest['acceptance']
    assert manifest['baselineDigest'] == digest(Path(manifest['baseline']))
    assert manifest['runs'] and all(r['captureVerified'] for r in manifest['runs'])
    root = args.manifest.parent
    data = {'diagnosticsOnly': True, 'manifest': digest(args.manifest),
            'runs': [analyze(root, r) for r in manifest['runs']]}
    out = root / 'etw-summary.json'
    if args.check:
        assert read(out) == data
    else:
        if out.exists():
            raise FileExistsError(out)
        write(out, data)
    print(out)


if __name__ == '__main__':
    main()
