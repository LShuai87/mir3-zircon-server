#!/usr/bin/env python3
"""One patched 1x60s response-path trace, gated on the target host's natural activity."""
from collections import defaultdict
from datetime import datetime
import json
import os
from pathlib import Path
import shutil
import sys
import tempfile
import traceback
import uuid

import diagnose_dummy_player_t20_capacity as diag
from diagnose_dummy_player_t20_capacity import capture, fixture


PHASES = {
    'proxyReadToWriteBegin': ('proxy-forward-end', 'proxy-client-write-begin'),
    'proxyWrite': ('proxy-client-write-begin', 'proxy-client-write-end'),
    'proxyClose': ('proxy-client-close-begin', 'proxy-client-close-end'),
    'proxyReadToCloseEnd': ('proxy-forward-end', 'proxy-client-close-end'),
    'proxyReadToClientHeaders': ('proxy-forward-end', 'client-response-headers'),
    'clientHeadersToFinish': ('client-response-headers', 'client-end'),
}


def stage_report(game):
    requests = defaultdict(dict)
    for path in sorted((game / 'runtime-trace').glob('runtime-*.jsonl')):
        for event in capture.etw.rows(path):
            if event.get('id'):
                stages = requests[event['id']]
                if event['stage'] in stages:
                    raise RuntimeError(f"Duplicate trace marker {event['id']} {event['stage']}")
                stages[event['stage']] = event
    requests = {k: g for k, g in requests.items() if 'client-begin' in g}
    if not requests:
        raise RuntimeError('No client requests recorded')
    maxima, counts = {}, {}
    for phase, (start, end) in PHASES.items():
        durations = [((g[end]['qpc'] - g[start]['qpc']) / 10_000, k) for k, g in requests.items()
                     if start in g and end in g]
        counts[phase] = len(durations)
        if durations:
            ms, key = max(durations)
            maxima[phase] = {'milliseconds': ms, 'id': key, 'operation': requests[key]['client-begin']['operation']}
    errors = {k: g for k, g in requests.items() if 'client-error' in g}
    target_timeouts = [k for k, g in errors.items() if g['client-error']['detail'] == 'Timeout'
                       and 'proxy-forward-end' in g and g['proxy-forward-end']['qpc'] <= g['client-error']['qpc']
                       and 'client-response-headers' not in g]
    selected = set(errors) | {v['id'] for v in maxima.values()}
    return {'requestsStarted': len(requests), 'clientCompletions': sum('client-end' in g for g in requests.values()),
            'clientErrorIds': sorted(errors), 'matchingPreHeaderTimeoutIds': target_timeouts,
            'missingTerminalIds': [k for k, g in requests.items() if not {'client-end', 'client-error'} & g.keys()],
            'phaseCounts': counts, 'maxima': maxima,
            'selectedTimelines': {k: sorted(requests[k].values(), key=lambda e: e['qpc']) for k in sorted(selected)}}


def correlate(root):
    from summarize_dummy_player_t20_etw import gc_pauses

    manifest = capture.etw.read(root / 'manifest.json')
    run, = manifest['runs']
    if manifest['status'] != 'diagnostics-completed' or not run.get('captureVerified'):
        raise RuntimeError('Whole-run ETW coverage is not verified')
    game, slot = root / run['id'], root / 'etw' / run['slot']
    report = stage_report(game)
    if capture.etw.read(root / 'reply-path-summary.json') != report:
        raise RuntimeError('Application stage report drifted')
    events = capture.etw.rows(slot / 'events.jsonl')
    source = capture.etw.read(game / 'run.json')
    processes = {}
    for pid in run['targets']:
        own = [e for e in events if e['pid'] == pid]
        exe = Path(source['command'][0 if pid == source['serverPid'] else 3])
        start, runtime, stop, lifetime = capture.etw.owned_lifetime(own, exe)
        processes[pid] = {'name': exe.stem, 'startQpc': start['qpc'], 'stopQpc': stop['qpc'],
                          'mainTid': runtime['tid'], 'gc': gc_pauses(lifetime, pid),
                          'managedMainIndexVerified': any(e['name'] == 'AppDomainResourceManagement/ThreadCreated'
                              and e['payload'].get('ManagedThreadIndex') == '1'
                              and e['payload'].get('OSThreadID') == str(runtime['tid']) for e in lifetime)}
    key = report['maxima'].get('proxyReadToClientHeaders', {}).get('id')
    targets = set(report['matchingPreHeaderTimeoutIds']) | ({key} if key else set())
    rows, wanted = [], set()
    for key in sorted(targets):
        g = {e['stage']: e for e in report['selectedTimelines'][key]}
        start = g['proxy-forward-end']
        end = g.get('client-response-headers') or g['client-error']
        begin, finish = start['qpc'], end['qpc']
        for marker in (start, end):
            process = processes[marker['pid']]
            if not process['startQpc'] <= marker['qpc'] <= process['stopQpc']:
                raise RuntimeError('Selected request does not lie in the traced process lifetimes')
        waits = {}
        for label, marker in [('proxyReadThread', start), ('clientThread', end)]:
            pid, index = marker['pid'], marker['thread']
            owner = processes[pid]
            created = [e for e in events if e['pid'] == pid and owner['startQpc'] <= e['qpc'] <= marker['qpc']
                       and e['name'] == 'AppDomainResourceManagement/ThreadCreated'
                       and e['payload'].get('ManagedThreadIndex') == str(index)]
            tids = {int(e['payload']['OSThreadID']) for e in created if e['payload'].get('OSThreadID', '0') != '0'}
            if label == 'clientThread' and index == 1:
                tid = owner['mainTid'] if not tids or tids == {owner['mainTid']} else None
                mapping = 'fixture sole synchronous request main thread / CLR Runtime/Start'
            else:
                tid = next(iter(tids)) if len(tids) == 1 and owner['managedMainIndexVerified'] else None
                mapping = 'CLR ThreadCreated index mapping, cross-checked on main thread' if tid else 'unverified'
            spans = [w for w in capture.etw.intervals(events, tid) if w['outQpc'] < finish and begin < w['inQpc']
                     and min(w['inQpc'], finish) - max(w['outQpc'], begin) >= 10_000] if tid else []
            for w in spans:
                wanted.add((tid, w['outQpc']))
            waits[label] = {'pid': pid, 'managedIndex': index, 'tid': tid, 'mapping': mapping,
                            'offCpuWithAtLeast1MsOverlap': spans}
        rows.append({'id': key, 'fromQpc': begin, 'toQpc': finish, 'terminalStage': end['stage'],
                     'milliseconds': (finish - begin) / 10_000, 'threads': waits,
                     'overlappingClrPauses': {p['name']: [g for g in p['gc'] if g['beginQpc'] < finish and begin < g['endQpc']]
                                              for p in processes.values()}})
    stacks = {}
    if wanted:
        with (slot / 'wait-stacks.jsonl').open(encoding='utf8') as stream:
            for line in stream:
                e = json.loads(line)
                if (e['oldTid'], e['qpc']) in wanted:
                    stacks[e['oldTid'], e['qpc']] = e['frames']
    for r in rows:
        for thread in r['threads'].values():
            for w in thread['offCpuWithAtLeast1MsOverlap']:
                w['blockingStack'] = stacks.get((thread['tid'], w['outQpc']), [])
    decoded = capture.etw.read(slot / 'decode.json')
    stack_meta = capture.etw.read(slot / 'stack-decode.json')
    result = {'observationsOnly': True, 'manifest': fixture.digest(root / 'manifest.json'),
              'applicationSummary': fixture.digest(root / 'reply-path-summary.json'),
              'eventLoss': {'decode': decoded['eventsLost'], 'stacks': stack_meta['eventsLost']},
              'processes': [{k: v for k, v in p.items() if k != 'gc'} for p in processes.values()],
              'preHeaderWindows': rows,
              'limitation': 'CLR, scheduling and blocking stacks do not trace individual HTTP.sys or TCP packets. '
                            'A same-window wait is not by itself a transport cause.'}
    fixture.write(root / 'reply-path-etw-correlation.json', result)
    print(root / 'reply-path-etw-correlation.json')


def main(receipt):
    candidate = capture.etw.read(receipt)
    pair = Path(candidate['baselineProbeReceipt'])
    baseline = Path(capture.etw.read(pair)['baseline'])
    formal = capture.etw.read(baseline)
    _, original = diag.verify_probe_package(pair, baseline, formal['fixtureInputs'])
    package = Path(candidate['candidatePackageRoot'])
    inputs = candidate['fixtureInputs']
    expected = {'service/BotService.exe', 'service/BotService.pdb'}
    if (candidate['status'] != 'passed' or candidate['acceptance'] or candidate['etw']
            or [r['id'] for r in candidate['runs'] if r['passed']] != ['functional', 'combat-1']
            or candidate['baselineProbeReceiptDigest'] != fixture.digest(pair)
            or inputs.keys() != original.keys() or {k for k in inputs if inputs[k] != original[k]} != expected
            or fixture.hashes(package, package.rglob('*')) != inputs
            or any(fixture.digest(fixture.ROOT / k) != v for k, v in candidate['candidateSource'].items())
            or formal['gcMode'] != 'Default' or formal['gcNoAffinitize'] or formal['environmentOverrides']):
        raise RuntimeError('Candidate package or original runtime policy could not be verified')
    if (formal['host'] != os.environ['COMPUTERNAME'] or fixture.processes()
            or any(k.upper().startswith(('COMPLUS_', 'DOTNET_GC', 'ZIRCON_')) for k in os.environ)):
        raise RuntimeError('Require target host and same isolated default runtime')
    destination = baseline.parent.parent
    if shutil.disk_usage(destination).free < 12 * 1024**3:
        raise RuntimeError('Require 12 GiB of scratch space for bounded ETW and offline exports')
    root = destination / (datetime.now().strftime('%Y%m%d-%H%M%S') + '-etw-reply-active-' + uuid.uuid4().hex[:8])
    root.mkdir()
    trace, item = root / 'etw', {'id': 'combat-probe-01', 'roles': 1, 'args': ['--combat-only', '1', '60']}
    slot = trace / 'game'
    manifest = {'status': 'registered', 'startUtc': fixture.utc(), 'host': formal['host'], 'acceptance': False,
                'candidateReceipt': str(receipt), 'candidateDigest': fixture.digest(receipt),
                'originalTimeouts': {'httpMs': 4000, 'gatewayMs': 2100, 'fixtureUntilMs': 20000, 'sessionLeaseMs': 10000},
                'baselineDigest': fixture.digest(baseline), 'matrix': [item], 'runs': [],
                'naturalWindow': {'requested': 'active', 'rules': diag.PROFILE_RULES, 'initialChecksMax': 3,
                                  'postCalibrationChecksMax': 4}, 'gameCircularMiB': 4096, 'offlineTimeoutSeconds': 900}
    path = root / 'manifest.json'
    fixture.write(path, manifest)
    print('EVIDENCE', root, flush=True)

    def active_window(phase, count):
        history = manifest['naturalWindow'][phase] = []
        for i in range(count):
            sample = diag.sample_host_profile()
            history.append(sample)
            fixture.write(path, manifest)
            print(f"Natural window {phase} {i+1}: {sample['profile']}", flush=True)
            if sample['profile'] == 'active':
                return True
        return False

    try:
        if not active_window('preflight', 3):
            manifest['status'] = 'no-natural-window'
            return 2
        tools = Path(tempfile.mkdtemp(prefix='ZirconT20ReplyEtw-'))
        exe = capture.build_collector(tools, root, wide_game_buffer=True)
        manifest.update(status='requesting-collector', tool=str(exe), collectorDigest=fixture.digest(exe))
        fixture.write(path, manifest)
        print('ETW: requesting UAC for the bounded collector only', flush=True)
        pid = capture.launch_collector(exe, trace, [slot])
        manifest['collectorPid'] = pid
        manifest['calibration'] = capture.calibrate(exe, tools, trace / 'calibration', ready_timeout=120)
        if capture.etw.read(trace / 'calibration/stack-decode.json')['eventsLost']:
            raise RuntimeError('Calibration lost events')
        if not active_window('beforeCapture', 4):
            manifest['status'] = 'no-natural-window'
            return 2
        (trace / 'game-authorized').touch()
        capture.etw.wait_file(slot / 'ready.json', 120)
        if capture.etw.read(slot / 'ready.json')['circularMegabytes'] != manifest['gameCircularMiB']:
            raise RuntimeError('Unexpected game trace buffer')
        print('ETW capture: 1 role / 60 s', flush=True)
        manifest['status'] = 'running'
        fixture.write(path, manifest)
        try:
            run = fixture.run_round(package, inputs, root / item['id'], item, collector_pid=pid)
        finally:
            session = capture.etw.stop_capture(slot)
        game = root / item['id']
        targets = sorted({run['serverPid']} | {int(p.stem.split('-')[1]) for p in
                         (game / 'runtime-trace').glob('runtime-*.jsonl')})
        manifest['runs'].append({**{k: run[k] for k in ('id', 'passed', 'exitCode', 'wallSeconds', 'assertionsPassed')},
                                 'slot': slot.name, 'targets': targets, 'capture': session})
        manifest['status'] = 'decoding'
        fixture.write(path, manifest)
        report = stage_report(game)
        fixture.write(root / 'reply-path-summary.json', report)
        print(f"Fixture {'PASS' if run['passed'] else 'FAIL'}; {report['requestsStarted']} requests; "
              f"{len(report['matchingPreHeaderTimeoutIds'])} matching timeouts", flush=True)
        fixture.write(slot / 'targets.json', targets)
        if (slot / 'trace.etl').stat().st_size >= manifest['gameCircularMiB'] * 1024**2:
            raise RuntimeError('Game ETL reached its circular size limit; whole-run coverage cannot be certified')
        for mode in ('decode', 'stacks'):
            print('ETW offline:', mode, flush=True)
            capture.snap.run_command([exe, mode, slot, slot / 'targets.json'], slot / (mode + '.txt'),
                                     timeout=manifest['offlineTimeoutSeconds'])
        diag.verify_capture(slot, targets, game)
        manifest['runs'][0]['captureVerified'] = True
        manifest['status'] = 'diagnostics-completed'
        fixture.write(path, manifest)
        return 0
    except (Exception, KeyboardInterrupt):
        manifest['status'] = 'incomplete'
        manifest['error'] = traceback.format_exc()
        print(manifest['error'], flush=True)
        return 1
    finally:
        if trace.exists():
            (trace / 'cancel').touch()
            for owned in (trace / 'calibration', slot):
                if owned.is_dir():
                    (owned / 'stop').touch()
        manifest['endUtc'] = fixture.utc()
        fixture.write(path, manifest)


if __name__ == '__main__':
    if len(sys.argv) == 3 and sys.argv[1] == "--correlate":
        correlate(Path(sys.argv[2]).resolve())
    else:
        raise SystemExit(main(Path(sys.argv[1]).resolve()))
