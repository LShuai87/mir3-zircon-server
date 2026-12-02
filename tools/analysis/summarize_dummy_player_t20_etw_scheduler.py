#!/usr/bin/env python3
"""Streaming CPU occupancy checks over the sealed, offline T20.4 scheduler export."""
from collections import Counter
import json
import investigate_dummy_player_t20_startup as shared


def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def identity(payload, prefix):
    return tuple(payload[prefix + field] for field in ('ProcessName', 'ProcessID', 'ThreadID', 'ThreadPriority'))


def analyze(root, directory, attempts):
    manifest = read(directory / 'manifest.json')
    assert manifest['status'] == 'complete'
    for rel, digest in manifest['artifacts'].items():
        assert shared.digest(directory / rel) == digest, rel
    actual = {str(p.relative_to(directory)) for p in directory.rglob('*') if p.is_file() and p.name != 'manifest.json'}
    assert actual == set(manifest['artifacts']), actual ^ set(manifest['artifacts'])
    for name, value in manifest['sources'].items():
        assert shared.digest(directory / 'executed-sources' / name) == {k: value[k] for k in ('sha256', 'bytes')}
    result = {'manifest': str((directory / 'manifest.json').relative_to(root)), 'inputs': [], 'chainDiscontinuities': 0}
    expected = {(a['manifest'], r['run']['id']): r for a in attempts for r in a['runs'] if r['longPauses']}
    seen = set()
    for source in manifest['inputs']:
        for key in ('manifest', 'trace'):
            value = source[key]
            assert shared.digest(root / value['path']) == {k: value[k] for k in ('sha256', 'bytes')}
        key = (source['manifest']['path'], source['runId'])
        assert key in expected and key not in seen, key
        seen.add(key)
        run = expected[key]
        slot = directory / source['directory']
        windows = [{'beginQpc': v['pause']['beginQpc'], 'endQpc': v['pause']['endQpc']} for v in run['longPauses']]
        assert windows == source['windows'] == read(slot / 'windows.json')
        decode = read(slot / 'decode.txt')
        assert decode['eventsLost'] == 0 and source['decode']['exitCode'] == 0
        queries = []
        for pause in run['longPauses']:
            p = pause['pause']
            whole = {'beginQpc': p['beginQpc'], 'endQpc': p['endQpc'], 'cpu': None}
            queries.append((whole, pause, 'allCpuOccupancy'))
            for delay in pause['workerReadyDelays']:
                queries.append(({'beginQpc': delay['readyQpc'], 'endQpc': delay['inQpc'], 'cpu': delay['cpu']}, delay, 'cpuOccupancy'))
        counters = [Counter() for _ in queries]
        covered = [Counter() for _ in queries]
        previous = {}
        discontinuities = []
        count = 0

        def accumulate(cpu, begin, end, thread):
            if end <= begin:
                return
            for i, (query, _, _) in enumerate(queries):
                if query['cpu'] is not None and query['cpu'] != cpu:
                    continue
                duration = max(0, min(end, query['endQpc']) - max(begin, query['beginQpc']))
                if duration:
                    counters[i][thread] += duration
                    covered[i][cpu] += duration

        with (slot / 'switches.jsonl').open(encoding='utf8') as stream:
            for line in stream:
                event = json.loads(line)
                count += 1
                qpc, cpu, payload = event['qpc'], event['cpu'], event['payload']
                assert cpu == int(payload['ProcessorNumber'])
                window = next(w for w in windows if w['beginQpc'] - 10_000_000 <= qpc <= w['endQpc'] + 10_000_000)
                old, new = identity(payload, 'Old'), identity(payload, 'New')
                prev = previous.get(cpu)
                if prev and prev[2] == window['beginQpc']:
                    assert prev[0] <= qpc
                    if prev[1][1:3] != old[1:3]:
                        discontinuities.append({'cpu': cpu, 'previousQpc': prev[0], 'qpc': qpc, 'previousNew': prev[1], 'old': old})
                    accumulate(cpu, prev[0], qpc, prev[1])
                else:
                    # All switches in this window were exported. OldThread identifies
                    # the thread occupying the prefix up to the first observed switch.
                    if prev:
                        previous_window = next(w for w in windows if w['beginQpc'] == prev[2])
                        accumulate(cpu, prev[0], previous_window['endQpc'], prev[1])
                    accumulate(cpu, window['beginQpc'], qpc, old)
                previous[cpu] = (qpc, new, window['beginQpc'])
        for cpu, (qpc, thread, begin) in previous.items():
            window = next(w for w in windows if w['beginQpc'] == begin)
            accumulate(cpu, qpc, window['endQpc'], thread)
        assert count == decode['count']
        assert not discontinuities, ('CPU thread chain discontinuities', source['directory'], discontinuities[:3])
        cpus = sorted(previous)
        assert cpus == list(range(16)), cpus
        for i, (query, target, field) in enumerate(queries):
            expected_cpus = cpus if query['cpu'] is None else [query['cpu']]
            assert set(covered[i]) == set(expected_cpus)
            assert all(covered[i][cpu] == query['endQpc'] - query['beginQpc'] for cpu in expected_cpus)
            total = sum(counters[i].values())
            target[field] = {'beginQpc': query['beginQpc'], 'endQpc': query['endQpc'], 'coveredMillisecondsByCpu': {str(k): v / 10000 for k, v in sorted(covered[i].items())}, 'idleMilliseconds': sum(v for k, v in counters[i].items() if k[1] == '0') / 10000, 'scheduledMilliseconds': total / 10000, 'threads': [{'processName': k[0], 'pid': int(k[1]), 'tid': int(k[2]), 'priority': int(k[3]), 'milliseconds': v / 10000} for k, v in counters[i].most_common(10)]}
        result['inputs'].append({'directory': source['directory'], 'events': count, 'eventsLost': 0, 'cpus': cpus, 'chainDiscontinuities': 0, 'queriesChecked': len(queries)})
    assert seen == set(expected)
    return result
