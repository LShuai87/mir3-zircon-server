#!/usr/bin/env python3
"""Rebuild T20.1 offline archives from immutable navigationIteration evidence.

No service, game, database or acceptance gate is modified. Python stdlib only.
Run from any directory; --check compares deterministic outputs without writing.
"""
import argparse
import bisect
import collections
import hashlib
import json
from pathlib import Path
import re
import subprocess

ROOT = Path(__file__).resolve().parents[2]
EVIDENCE = ROOT / 'docs/design/evidence'
BASELINE = '66a9fcd3afb8fcfeeca60a00f8bb3f16096b4838'
SELECTED = [6, 7, 14, 18, 19, 20, 22, 23, 32, 37, 39, 52]
NAMES = {
    'acceptance': 'dummy-player-b-acceptance.json',
    'investigation': 'navigation-investigation.json',
    'metrics': 'navigation-fifty-combat-50.json',
    'fixture': 'navigation-fifty-combat-bots.json',
    'trace': 'navigation-fifty-combat-trace.jsonl',
    'host': 'navigation-fifty-runtime-10000-002bcc0758374b96af40ac05350b6753.jsonl',
    'bot': 'navigation-fifty-runtime-29344-aae24c286fa44d9990cac0a64d360331.jsonl',
    'service': 'navigation-fifty-combat-service.log',
    'run': 'navigation-fifty.txt',
    'proxyTail': 'navigation-fifty-proxy-timeline-649dcc3a3f584008ac46dfeb7949375b.log',
}
CODE = {
    'brain': 'BotService/GameplayBrain.cs',
    'dispatch': 'BotService/GameplayDispatch.cs',
    'scheduler': 'BotService/GameplayScheduler.cs',
    'loadFixture': 'tests/dummy-player/CombatLoadTests.cs',
    'proxyFixture': 'tests/dummy-player/GameplayTests.cs',
    'world': 'Server/Bots/BotGameplayWorld.cs',
}
OUT_JSON = ROOT / 'docs/design/evidence/t20.1-role-causality.json'
OUT_MD = ROOT / 'docs/design/dummy-player-t20.1-role-causality.md'


def sha(data):
    return hashlib.sha256(data).hexdigest()


def require(condition, message):
    if not condition:
        raise ValueError(message)


def ref(source, line=None, pointer=None):
    out = {'source': source}
    if line is not None:
        out['line'] = line
    if pointer is not None:
        out['pointer'] = pointer
    return out


def read_rows(path):
    rows = []
    for number, line in enumerate(path.read_text(encoding='utf-8-sig').splitlines(), 1):
        row = json.loads(line)
        row['_ref'] = ref(next(k for k, v in NAMES.items() if v == path.name), number)
        rows.append(row)
    return rows


def build():
    source_index = {}
    original = {}
    for key, name in {**NAMES, **CODE}.items():
        path = EVIDENCE / name if key in NAMES else ROOT / name
        raw = path.read_bytes()
        original[path] = sha(raw)
        source_index[key] = {'path': path.relative_to(ROOT).as_posix(), 'sha256': sha(raw),
                             'bytes': len(raw), 'lines': len(raw.decode('utf-8-sig').splitlines())}
    acceptance = json.loads((EVIDENCE / NAMES['acceptance']).read_text(encoding='utf-8-sig'))
    iteration = acceptance['navigationIteration']
    event = iteration['events']['fifty']
    require(event['sourceSnapshotRef'] == 'validation', 'Unexpected source snapshot')
    # Verify every preserved artifact in the canonical run, including artifacts not quoted below.
    canonical_verified = []
    for artifact in event['artifacts']:
        path = ROOT / artifact['path']
        data = path.read_bytes()
        require(sha(data) == artifact['sha256'] and len(data) == artifact['bytes'],
                'Canonical artifact changed: ' + artifact['path'])
        original[path] = sha(data)
        canonical_verified.append(artifact['path'])
        for source in source_index.values():
            if source['path'] == artifact['path']:
                source['verifiedAgainst'] = 'acceptance#/navigationIteration/events/fifty/artifacts'
    for key, path in CODE.items():
        require(source_index[key]['sha256'] == iteration['sourceSnapshots']['validation']['files'][path],
                'Validation source hash changed: ' + path)
        committed = subprocess.check_output(['git', 'show', BASELINE + ':' + path], cwd=ROOT)
        normalize = lambda b: b.replace(b'\r\n', b'\n')
        require(normalize(committed) == normalize((ROOT / path).read_bytes()), 'Baseline source mismatch: ' + path)
        source_index[key]['verifiedAgainst'] = 'acceptance#/navigationIteration/sourceSnapshots/validation/files; git ' + BASELINE
    metrics = json.loads((EVIDENCE / NAMES['metrics']).read_text(encoding='utf-8-sig'))
    require(metrics == event['metrics'], 'Canonical/raw metrics differ')
    trace, host, bot = [read_rows(EVIDENCE / NAMES[k]) for k in ('trace', 'host', 'bot')]
    forward = [x for x in host if x['stage'] == 'proxy-forward-end']
    require(len(trace) == len(forward) == 3823, 'Request inventory changed')
    client_end = {x['id']: x for x in bot if x['stage'] == 'client-end'}
    client_begin = {x['id']: x for x in bot if x['stage'] == 'client-begin'}
    require(len(client_end) == 3823 and len(client_begin) == 3824, 'Unexpected client inventory')
    require(all(next(x for x in rows if x['stage'] == 'runtime-start')['qpcFrequency'] == 10000000
                for rows in (host, bot)), 'QPC frequency changed')
    lo, hi = 0, 2**63
    for row, end in zip(trace, forward):
        begin, returned = client_begin[end['id']], client_end[end['id']]
        require((row['operation'], row['role']) == (end['operation'], end['role']) ==
                (begin['operation'], begin['role']) == (returned['operation'], returned['role']),
                'Ordinal/correlation request mismatch')
        require(begin['qpc'] <= end['qpc'] <= returned['qpc'], 'Request QPC order mismatch')
        row['_begin'], row['_end'], row['_forward'] = begin, returned, end
        lo = max(lo, end['qpc'] - (row['elapsedMs'] + 1) * 10000)
        hi = min(hi, returned['qpc'] - row['elapsedMs'] * 10000)
    require(lo <= hi, 'Empty fixture-origin QPC intersection')
    def clock(qpc):
        return {'fixtureMsLower': round((qpc-hi)/10000, 4),
                'fixtureMsUpper': round((qpc-lo)/10000, 4)}
    def runtime(row, detail=False):
        out = {'stage': row['stage'], 'qpc': row['qpc'], 'utc': row['utc'],
               'time': clock(row['qpc']), 'ref': row['_ref']}
        if detail:
            out['detail'] = json.loads(row['detail'])
        return out
    successes = collections.defaultdict(dict)
    for row in trace:
        if row['operation'] == 'Command' and row['action'] == 'Loot' and row['code'] == 'Ok' and any(
                r['State'] == 'Succeeded' for r in row['results'] or []):
            successes[row['role']].setdefault(row['sequence'], row)
    offsets = []
    for metric in metrics['perRole']:
        role = metric['CharacterId']
        require(len(successes[role]) == metric['PickupActions'], 'Loot count mismatch: ' + str(role))
        if metric['PickupActions']:
            offsets.append(max(x['elapsedMs'] for x in successes[role].values()) - metric['LastPickupActionMilliseconds'])
    require(len(offsets) == 48 and set(offsets) == {9870}, 'Combat origin not independently consistent')
    origin, duration, half = offsets[0], metrics['durationMilliseconds'], metrics['requestedSeconds']*500
    def failed(m):
        return ([name for name, field in [('kills<2', 'Kills'), ('items<2', 'PickedUp'), ('loot<2', 'PickupActions')] if m[field] < 2]
                + [name for name, field in [('lastHalfKill', 'LastKillMilliseconds'), ('lastHalfItem', 'LastPickupMilliseconds'),
                                            ('lastHalfLoot', 'LastPickupActionMilliseconds')] if m[field] < half])
    require([m['CharacterId'] for m in metrics['perRole'] if failed(m)] == SELECTED, 'Failed-role union changed')
    nav = collections.defaultdict(list)
    for row in host:
        if row['stage'].startswith('navigation-'):
            d = json.loads(row['detail'])
            nav[row['role'], d['sequence']].append(runtime(row, True))
    nav_stages = collections.Counter(x['stage'] for xs in nav.values() for x in xs)
    nav_codes = collections.Counter(x['detail']['code'] for xs in nav.values() for x in xs if x['stage'] == 'navigation-end')
    require(nav_stages['navigation-start'] == 234 and nav_stages['navigation-end'] == 225,
            'Navigation start/end inventory changed')
    require(dict(nav_codes) == {'Ok': 157, 'Blocked': 52, 'Unreachable': 5, 'TimedOut': 11}, 'Navigation terminal counts changed')
    replans = [x for xs in nav.values() for x in xs if x['stage'] == 'navigation-replan']
    require(len(replans) == 319 and all(x['detail']['reason'] == 'occupancy-wait-expired' for x in replans),
            'Navigation replan inventory changed')
    commands = collections.defaultdict(dict)
    for row in trace:
        if row['operation'] != 'Command':
            continue
        role, seq = row['role'], row['sequence']
        intent = json.loads(row['payload']) if row['payload'] else None
        if seq not in commands[role]:
            commands[role][seq] = {'sequence': seq, 'action': row['action'], 'intent': intent,
                'firstReceiptFixtureMs': row['elapsedMs'], 'lastReceiptFixtureMs': row['elapsedMs'],
                'submit': runtime(row['_begin']), 'receiptChanges': [], 'polls': [],
                'navigation': nav.get((role, seq), [])}
        c = commands[role][seq]
        require((c['action'], c['intent']) == (row['action'], intent), 'Command envelope changed')
        results = [{'state': r['State'], 'code': r['Code']} for r in row['results'] or []]
        receipt = {'fixtureMs': row['elapsedMs'], 'combatMs': row['elapsedMs']-origin,
                   'responseCode': row['code'], 'results': results, 'ref': row['_ref'],
                   'forwardEnd': runtime(row['_forward']), 'clientEnd': runtime(row['_end'])}
        c['polls'].append(row['_ref'])
        if not c['receiptChanges'] or (c['receiptChanges'][-1]['responseCode'], c['receiptChanges'][-1]['results']) != (row['code'], results):
            c['receiptChanges'].append(receipt)
        c['lastReceiptFixtureMs'] = row['elapsedMs']
        c['lastReceipt'] = receipt
    observations = collections.defaultdict(list)
    latest = {}
    for row in trace:
        if row['operation'] == 'Command':
            latest[row['role']] = row
        if row['operation'] != 'Observe':
            continue
        for o in row['observations'] or []:
            role = o['CharacterId']
            if role not in SELECTED:
                continue
            candidates = []
            for candidate in (o.get('Gameplay') or {}).get('Candidates', []):
                candidate = dict(candidate)
                candidate['chebyshevDistance'] = max(abs(candidate['X']-o['X']), abs(candidate['Y']-o['Y']))
                witnesses = []
                for peer, prior in latest.items():
                    if peer == role or prior['action'] not in ('MoveTo', 'Attack', 'Loot'):
                        continue
                    payload = json.loads(prior['payload'])
                    if payload['TargetId'] == candidate['ObjectId'] and any(r['State'] == 'Running' for r in prior['results'] or []):
                        witnesses.append({'role': peer, 'sequence': prior['sequence'], 'action': prior['action'],
                                          'fixtureMs': prior['elapsedMs'], 'ref': prior['_ref']})
                candidate['peerLatestRunningReceipts'] = witnesses
                candidates.append(candidate)
            obs = {'fixtureMs': row['elapsedMs'], 'combatMs': row['elapsedMs']-origin,
                   'ref': row['_ref'], 'clientEnd': runtime(row['_end']),
                   'observation': {k: v for k, v in o.items() if k != 'Gameplay'},
                   'gameplay': {k: v for k, v in (o.get('Gameplay') or {}).items() if k != 'Candidates'},
                   'candidates': candidates,
                   'nearCandidateIds': [c['ObjectId'] for c in candidates if c['chebyshevDistance'] <= 1],
                   'nextCommandAssociation': '仅为这次观察后的首个新命令，可跨多次观察；不自动证明该命令由本快照产生。',
                   'selectability': '缺证：距离满足近身条件；未记录决策时完整 claims/avoided/focus，不保证可选。'}
            future = [c for c in commands[role].values() if c['submit']['qpc'] >= row['_end']['qpc']]
            obs['nextNewCommandSequence'] = min(future, key=lambda c: c['submit']['qpc'])['sequence'] if future else None
            observations[role].append(obs)
    require(sum(map(len, observations.values())) == 170, 'Selected-role fresh-observation inventory changed')
    begins = sorted(client_begin.values(), key=lambda x: x['qpc'])
    begin_qpcs = [x['qpc'] for x in begins]
    inputs = [runtime(x) for x in host if x['stage'] == 'fixture-input' and x['detail'] == 'bots']
    dumps = collections.defaultdict(list)
    for line_number, text in enumerate((EVIDENCE / NAMES['service']).read_text(encoding='utf-8-sig').splitlines(), 1):
        m = re.fullmatch(r'(\d+) (\w+) cycles=(\d+) deaths=(\d+) pending=(\S*)\s?(.*)', text)
        if m and int(m[1]) in SELECTED:
            role = int(m[1]); ordinal = len(dumps[role])
            dumps[role].append({'ref': ref('service', line_number), 'text': text, 'state': m[2],
                'cycles': int(m[3]), 'deaths': int(m[4]), 'pending': m[5] or None, 'reason': m[6],
                'fixtureMs': None, 'timeEvidence': '缺证：服务输出无时间戳；仅按输出顺序关联第N次 bots 输入，非采样时刻。',
                'ordinalInputInference': inputs[ordinal] if ordinal < len(inputs) else None})
    require(len(inputs) == 4 and all(len(dumps[r]) == 3 for r in SELECTED), 'Service dump inventory changed')
    roles = []
    for metric_index, m in enumerate(metrics['perRole']):
        role = m['CharacterId']
        if role not in SELECTED:
            continue
        cs = list(commands[role].values())
        outbound = next(c for c in cs if c['action'] == 'MoveTo' and c['intent']['TargetId'] == 0 and c['intent']['Range'] == 6
                        and any(r['state'] == 'Succeeded' for r in c['lastReceipt']['results']))
        arrival = outbound['lastReceipt']['clientEnd']['qpc']
        fresh = next(o for o in observations[role] if o['clientEnd']['qpc'] > arrival)
        position = fresh['observation']
        require(max(abs(position['X']-12), abs(position['Y']-12)) <= 6, 'First Hunt inference outside activity area')
        after = bisect.bisect_right(begin_qpcs, fresh['clientEnd']['qpc'])
        next_begin = begins[after]
        hunt = {'classification': '推断', 'exactTransition': None,
            'basis': '首次成功到活动区后的新观察已在半径内；Route/Visit 纯状态推进推断首次 Hunt 位于观察返回与下一次全局请求之间。未直接采样脑状态。',
            'fixtureMsLower': fresh['clientEnd']['time']['fixtureMsLower'],
            'fixtureMsUpper': clock(next_begin['qpc'])['fixtureMsUpper'],
            'refs': [fresh['ref'], fresh['clientEnd']['ref'], next_begin['_ref'], ref('brain', 123), ref('dispatch', 52)],
            'arrivalCommandSequence': outbound['sequence']}
        timeline = []
        for c in cs:
            timeline.append({'fixtureMsLower': c['submit']['time']['fixtureMsLower'], 'kind': 'command-submit',
                             'sequence': c['sequence'], 'ref': c['submit']['ref']})
            for receipt in c['receiptChanges']:
                timeline.append({'fixtureMsLower': receipt['fixtureMs'], 'kind': 'receipt-change',
                                 'sequence': c['sequence'], 'ref': receipt['ref']})
            for n in c['navigation']:
                timeline.append({'fixtureMsLower': n['time']['fixtureMsLower'], 'kind': n['stage'],
                                 'sequence': c['sequence'], 'ref': n['ref']})
        for o in observations[role]:
            timeline.append({'fixtureMsLower': o['fixtureMs'], 'kind': 'fresh-observation', 'ref': o['ref']})
        output_gaps = {}
        for field, count in [('LastKillMilliseconds', 'Kills'), ('LastPickupMilliseconds', 'PickedUp'),
                             ('LastPickupActionMilliseconds', 'PickupActions')]:
            t = m[field] if m[count] else None
            output_gaps[field] = {'classification': '事实', 'lastCombatMs': t,
                'lastFixtureMs': t+origin if t is not None else None,
                'noOutputUntilCaptureMs': duration-t if t is not None else duration,
                'hasSecondHalfEvent': t is not None and t >= half,
                'ref': ref('metrics', pointer=f'/perRole/{metric_index}/{field}')}
            if t is not None:
                timeline.append({'fixtureMsLower': t+origin, 'kind': 'metric-last-event',
                                 'metricField': field, 'ref': output_gaps[field]['ref']})
        timeline.append({'fixtureMsLower': hunt['fixtureMsLower'], 'kind': 'first-Hunt-inferred', 'refs': hunt['refs']})
        timeline.extend([{'fixtureMsLower': origin+half, 'kind': 'second-half-boundary'},
                         {'fixtureMsLower': origin+duration, 'kind': 'capture-boundary'}])
        timeline.sort(key=lambda x: x['fixtureMsLower'])
        last = cs[-1]
        last_nav = last['navigation'][-1] if last['navigation'] else None
        missing = ['首次 Hunt 精确转移、每次决策的完整 claims/avoided/focus/预算让出原因未记录。',
                   '候选只代表当次旋转/截断快照，不能把未列出的目标认定为死亡或全场无目标。',
                   '没有全部实际击杀/物品增量事件时间线，仅有总数及最后事件；Attack 回执数不能替代击杀数。',
                   '末尾精确脑 Pending、Complete 消费与 HaltReason 没有同步采样。']
        if last['action'] == 'MoveTo' and not any(n['stage'] == 'navigation-end' for n in last['navigation']):
            missing.append('最后 MoveTo 缺服务端 terminal；保留最后已记录进展，未采样部分不等于零进展。')
        role_record = {'role': role, 'metrics': m, 'metricsRef': ref('metrics', pointer=f'/perRole/{metric_index}'),
            'failedGates': failed(m), 'firstHunt': hunt, 'commands': cs, 'observations': observations[role],
            'timeline': timeline, 'outputGaps': output_gaps, 'serviceSnapshots': dumps[role],
            'endBoundary': {'classification': '事实及缺证分列', 'captureFixtureMs': origin+duration,
                'lastCommandSequence': last['sequence'], 'lastAction': last['action'],
                'lastTransportReceipt': last['lastReceipt'], 'lastRecordedNavigation': last_nav,
                'serverTerminalRecorded': any(n['stage'] == 'navigation-end' for n in last['navigation']) if last['action'] == 'MoveTo' else None,
                'exactBrainPendingAtCapture': None, 'completeConsumptionAtCapture': None,
                'caution': '最后传输回执和最后一次无时间戳状态输出均不冒充截断时刻脑内 Pending。'},
            'causality': ROLE_NOTES[role], 'missingEvidence': missing}
        roles.append(role_record)
    require([x['role'] for x in roles] == SELECTED, 'Archive roles incomplete')
    archive = {'schemaVersion': 1, 'task': 'T20.1', 'date': '2026-11-17', 'baseline': BASELINE,
        'scope': 'navigationIteration/events/fifty; offline only; T20/B remain incomplete',
        'sourceIndex': source_index,
        'clocks': {'fixtureElapsed': 'T = trace.elapsedMs, includes startup; integer floor with <1ms bin',
            'combatRelative': 't = T - 9870ms; do not use UTC subtraction or navigation logical clock',
            'combatOriginFixtureMs': origin, 'halfFixtureMs': origin+half,
            'nominalEndFixtureMs': origin+60000, 'captureFixtureMs': origin+duration,
            'durationMilliseconds': duration, 'qpcFrequency': 10000000,
            'fixtureOriginQpcInterval': [lo, hi], 'fixtureOriginIntervalWidthMs': (hi-lo)/10000,
            'derivation': 'Intersection over 3823 pairs: F-(elapsedMs+1)*10000 <= origin <= C-elapsedMs*10000; F=host forward-end, C=bot client-end. Conservative bounds, not exact stopwatch origin.',
            'combatOriginWitnessRoles': len(offsets),
            'utc': 'Runtime UTC preserved for reference; QPC orders cross-process evidence on this host.',
            'navigationClock': 'detail.clock is simulated SEnvir.Now; preserve verbatim, never compare as wall UTC.',
            'serviceDumps': 'Three untimestamped 50-role blocks; four bots input events; no observed final fourth block.'},
        'inventory': {'traceRequests': len(trace), 'clientBegin': len(client_begin), 'clientEnd': len(client_end),
            'navigationStages': dict(sorted(nav_stages.items())), 'navigationTerminalCodes': dict(sorted(nav_codes.items())),
            'navigationMissingTerminal': 234-225, 'selectedRoles': SELECTED, 'freshObservations': 170,
            'roleObservationCounts': {str(k): len(observations[k]) for k in SELECTED},
            'canonicalArtifactsVerified': canonical_verified, 'sourceSnapshotsVerified': list(CODE.values())},
        'evidenceLimits': ['导航每命令至多96条非终态加1条终态；路径仅前8步，占位对象也有上限。',
            '所有170次新观察的 Activity/Reason 均为空；不能从字段反推脑状态。',
            'proxyTail 是有界尾部；缺记录不证明请求未执行；完整请求关联使用 host/bot JSONL。',
            'Running回执关联是候选认领线索，不是实际 claims 集合或唯一根因证明。'],
        'botsInputs': inputs, 'roles': roles,
        'validation': {'status': 'passed', 'checks': ['canonical hashes/bytes and metrics equality',
            'validation source hashes and baseline source text', '3823 ordinal/correlation/QPC joins',
            '48-role distinct Loot count/origin agreement', 'failed-role union and 170 fresh observations',
            'navigation start/terminal/replan inventories', 'stable role/sequence command payloads',
            'all source references/pointers in bounds', 'all input hashes unchanged after generation']}}
    # Check every reference, including nested witnesses; JSON pointers are resolved, not just syntactically checked.
    def verify_refs(value):
        if isinstance(value, dict):
            if 'source' in value:
                source = source_index[value['source']]
                if 'line' in value:
                    require(1 <= value['line'] <= source['lines'], 'Source line outside file')
                if 'pointer' in value:
                    data = json.loads((ROOT / source['path']).read_text(encoding='utf-8-sig'))
                    for part in value['pointer'].strip('/').split('/'):
                        data = data[int(part)] if isinstance(data, list) else data[part.replace('~1', '/').replace('~0', '~')]
            for child in value.values():
                verify_refs(child)
        elif isinstance(value, list):
            for child in value:
                verify_refs(child)
    verify_refs(archive)
    require(all(o['gameplay'].get('Activity') is None and o['gameplay'].get('Reason') is None
                for r in roles for o in r['observations']), 'Unexpected decision-state observation')
    for path, digest in original.items():
        require(sha(path.read_bytes()) == digest, 'Input modified during archive: ' + str(path))
    return archive

# Interpretations are deliberately bounded by the preserved observations; reproduction belongs to T20.2.
ROLE_NOTES = {
    6: {'facts': ['首次区域移动后依次经历目标83 Blocked、132 Unreachable、178 Blocked；其间区域移动成功打断拒绝连续性。',
                  '随后目标66移动/Attack/Loot成功；末尾又提交目标321移动，最后回执Running。'],
        'inferences': ['多次长移动失败挤占输出机会；最终移动仍有未完成窗口。不能由总量确定认领是唯一原因。']},
    7: {'facts': ['目标103移动Blocked后，目标59移动/Attack/Loot成功；目标233移动最终TimedOut。'],
        'inferences': ['一次失败追逐加最后一次超时消耗主要窗口；末尾传输已是拒绝，不能继续标作运行中移动。']},
    14: {'facts': ['三杀/两物品/两Loot；最后Loot在t=29976ms，仅比后半段早24ms，物品增量在29975ms。',
                   '目标161移动TimedOut，目标237移动成功后实际Attack218；末尾Attack仍Running，但最后实际击杀在t=58726ms。'],
         'inferences': ['后半段缺的是拾取产出，不能写成完全停战；到达后目标变化需新观察解释，不能按移动目标配对击杀。']},
    18: {'facts': ['区域到达后目标80、85两次移动成功；两次新观察有近身怪物，随后均再次远行。',
                   'T29961四个近身候选70/76/119/93分别关联角色28/41/45/25先前的Running移动回执。',
                   'T41627四个近身候选157/178/78/182分别关联角色5/6/51/17先前的Running移动回执。',
                   '下一条移动分别选择远处85、118；118最终Blocked，末尾284移动无终态；全程无Attack/Loot。'],
         'inferences': ['认领过滤先于近身优先的源码与两次回执关联高度支持“近身候选被过滤后再次远行”。实际claims/avoided/focus未记录，尚未闭合唯一因果。',
                        '80/85不在到达后的近身候选中不证明抵达前已死亡；需以当次完整候选及位置判断，不追认他人后续击杀为死亡时刻。']},
    19: {'facts': ['两杀均在前半段，最后击杀t=28741ms；最后物品/Loot在30209ms，已进入后半段209ms。',
                   '随后目标166移动Blocked，目标191末尾移动Running且无导航终态。'],
         'inferences': ['后半段缺击杀但有拾取；后续移动失败和未完成移动与产出尾部空档重合。']},
    20: {'facts': ['首次区域移动成功后，105、183、295三条MoveTo依次Blocked；没有Attack/Loot。',
                   '三条终态记录steps/expansions分别15/90、13/99、8/126；并非导航完全无进展。',
                   '第三次Blocked在T68473回执，早于T69879截断；最近三次命令均拒绝，期间没有成功命令重置错误计数。'],
         'inferences': ['导航占位等待、occupancy-wait-expired重规划与最后Blocked串成可定位路径；占位对象是瞬时采样，不代表整个等待期持续占位。',
                        '若按Complete正常消费三次回执，源码会触发三拒绝HaltReason；缺同步消费/停止事件，不能宣布停脑风险消失或已实际触发。']},
    22: {'facts': ['目标54完成移动/Attack/Loot，最后击杀/物品/Loot仅t=12099/13295/13295ms。',
                   '随后目标126移动成功但未Attack126，继续移动到60并TimedOut；最后365移动Running且无终态。'],
         'inferences': ['一次到达后未交互及下一次超时导致长输出断档；快照/过滤缺证，不能直接归为目标提前死亡。']},
    23: {'facts': ['两次移动Blocked后Attack126/Loot202成功；目标216移动成功后Attack353成功。',
                   '三杀仅一物品/一次Loot；最后Attack371仍Running，实际第三杀在t=59159ms。'],
         'inferences': ['拾取不足与击杀不足不同；末尾Attack回执不足以解释全部实际击杀，不能按命令成功数计杀。']},
    32: {'facts': ['目标84移动TimedOut；随后目标193移动/Attack/Loot成功；最后255移动成功回执在T68966。'],
         'inferences': ['最后移动已成功但距截断仅约913ms；没有后续交互证据，不能标作末尾仍在移动。']},
    37: {'facts': ['区域移动成功后至新目标139移动首回执之间约15秒；139最终Blocked。',
                   '随后Attack283/Loot299成功；最后303移动Blocked。'],
         'inferences': ['早期无新命令区间须逐条检查观察/候选；空档原因未直接记录，不能把首次目标命令时间当首次Hunt。']},
    39: {'facts': ['目标91移动Blocked，194移动Unreachable；之后Attack334/Loot361成功。',
                   '最后Loot在t=59363ms；紧接393移动Running且无终态。'],
         'inferences': ['两段失败导航消耗输出机会，唯一一次拾取接近窗口末端；尾部移动进展仍需与截断区分。']},
    52: {'facts': ['首条区域移动Blocked，重试成功后才有首次Hunt推断区间。',
                   '目标60/167移动Blocked后Attack77/Loot248成功；194移动Blocked，末尾368移动Running且无终态。'],
         'inferences': ['区域重试及多次目标移动失败压缩产出窗口；不能从首条区域失败直接推断从未进入Hunt。']},
}


def render(a):
    lines = []
    def emit(text=''):
        lines.append(text)
    def link(r):
        source = a['sourceIndex'][r['source']]
        path = source['path']
        relative = path.removeprefix('docs/design/') if path.startswith('docs/design/') else '../../'+path
        suffix = f":{r['line']}" if 'line' in r else r.get('pointer', '')
        anchor = f"#L{r['line']}" if 'line' in r else ''
        return f"[{r['source']}{suffix}]({relative}{anchor})"
    def ts(t):
        return f'{(t-9870)/1000:.3f}'
    def qtime(n):
        t = n['time']
        return f"{(t['fixtureMsLower']-9870)/1000:.6f}…{(t['fixtureMsUpper']-9870)/1000:.6f}"
    def receipt(c):
        return ' → '.join('/'.join(r['state']+(':'+r['code'] if r['code'] != 'Ok' else '')
                         for r in x['results']) or x['responseCode'] for x in c['receiptChanges'])
    emit('# T20.1 逐角色因果归档')
    emit()
    emit('日期：2026-11-17。源码基线：`'+BASELINE+'`。本项完成的是原始失败样本的离线归档；T20 仍未完成，B 不整体放行。本轮未运行负载、未修改行为、地图、预算、GC 或验收门槛，未进入 T20.2。')
    emit()
    emit('结构化主档：[t20.1-role-causality.json](evidence/t20.1-role-causality.json)。重建脚本：[archive_dummy_player_t20_roles.py](../../tools/analysis/archive_dummy_player_t20_roles.py)。原始文件及 canonical 验收结果保持原样。')
    emit()
    emit('## 归档结论与证据边界')
    emit()
    emit('12 名失败角色全部归档，共 170 次新观察。JSON 包含全部唯一命令、轮询来源、回执状态变化、完整新观察候选及距离、对应角色的全部已记录导航事件、排序时间线、输出尾部空档、三次无时间戳脑状态输出、截断边界和来源行号。候选附近的其他角色最近 Running 回执也逐条关联。')
    emit()
    emit('- **事实**：角色18两次到达后看到近身怪物，接着再次远行，全程没有 Attack/Loot；角色20三次目标移动均 Blocked，第三次回执在窗口结束前返回。')
    emit('- **推断**：18 的近身候选均关联他人 Running 移动，配合“先过滤认领，再选近身”的源码，高度支持认领策略造成再次远行。还不能宣布唯一根因。')
    emit('- **缺证**：精确 Hunt 转移、完整 claims/avoided/focus、预算让出原因、回执 Complete 消费以及最终 Pending/HaltReason 未同步记录。T20.2 需用确定性回放或有界记录闭合。')
    emit('- 14 后半段仍有击杀，缺物品/Loot；19 后半段有拾取，缺击杀；23 三杀只有一次 Loot。14/23 的末尾 Attack 仍 Running，同时最后实际击杀已经发生。')
    emit()
    emit('## 统一时钟')
    emit()
    emit('`T` 是 trace.elapsedMs，含上线阶段；`t=T−9870ms` 是战斗窗口相对时间。下文表格统一用 **t 秒**；JSON 同时保留原始 T 毫秒。以全体 48 名有成功 Loot 的角色分别用“最后去重成功 Loot 的 T−指标 LastPickupActionMilliseconds”验证，全部得到 9870ms。后半段从 T39870/t30.000 开始，名义结束 T69870，实际捕获 T69879/t60.009。零指标表示没有事件，不能解释为 t=0 发生事件。')
    emit()
    lo, hi = a['clocks']['fixtureOriginQpcInterval']
    emit(f'3,823 条代理请求与 host proxy-forward-end 逐条按顺序、operation/role 校验，并以关联 id 对齐 bot client-begin/end。两进程 QPC 频率均为 10,000,000。利用 `F−(T+1)×10000 ≤ 原点 ≤ C−T×10000` 对全部请求求交，原点区间为 **[{lo}, {hi}]**，宽度 **{(hi-lo)/10000:.4f}ms**。运行时事件转换成 T 上下界，不能把区间中点当精确时刻。整数 T 的分桶仍有小于1ms的不确定性。')
    emit()
    emit('导航 detail.clock/deadline 是模拟 SEnvir.Now，不是墙上 UTC；原始值保留，跨进程排序使用 QPC。服务日志只有三组各50角色的输出，没有时间戳；host 留下四次 bots 输入。只能按输出顺序推断关联前三次输入，不能冒充精确15/30/45秒采样，也不能补造第四组末尾 Pending。')
    emit()
    emit('源码依据：'+', '.join(link(ref(s,l)) for s,l in [('loadFixture',93),('loadFixture',123),('loadFixture',138),('loadFixture',149),('proxyFixture',636),('dispatch',37),('brain',23),('brain',123),('scheduler',71),('world',290)])+'。')
    emit()
    emit('## 逐角色门槛和输出尾部')
    emit()
    emit('最后事件/断档均为战斗相对秒；断档是从最后真实输出到捕获的区间，不表示脑没有运行。')
    emit()
    emit('|角色|杀/物品/Loot|最后杀/物品/Loot（t秒）|截至捕获无杀/物品/Loot（秒）|失败条件|')
    emit('|---|---|---|---|---|')
    for r in a['roles']:
        m=r['metrics']; gs=list(r['outputGaps'].values())
        last='/'.join('无' if g['lastCombatMs'] is None else f"{g['lastCombatMs']/1000:.3f}" for g in gs)
        gap='/'.join(f"{g['noOutputUntilCaptureMs']/1000:.3f}" for g in gs)
        emit(f"|[{r['role']}](#角色-{r['role']})|{m['Kills']}/{m['PickedUp']}/{m['PickupActions']}|{last}|{gap}|{', '.join(r['failedGates'])}|")
    emit()
    emit('## 重点18：到达—新观察—再次远行')
    emit()
    emit('|新观察 T / t|位置与近身候选|他人最近 Running 回执关联|下一条命令|')
    emit('|---|---|---|---|')
    r18=next(r for r in a['roles'] if r['role']==18)
    for o in r18['observations']:
        if o['fixtureMs'] not in (29961,41627):
            continue
        near=[c for c in o['candidates'] if c['chebyshevDistance']<=1]
        cs=', '.join(f"{c['ObjectId']}@({c['X']},{c['Y']})" for c in near)
        peers='; '.join(str(c['ObjectId'])+'←'+','.join(str(w['role'])+' seq'+str(w['sequence'])+' '+link(w['ref']) for w in c['peerLatestRunningReceipts']) for c in near)
        nxt=next(c for c in r18['commands'] if c['sequence']==o['nextNewCommandSequence'])
        emit(f"|{o['fixtureMs']} / {ts(o['fixtureMs'])} {link(o['ref'])}|({o['observation']['X']},{o['observation']['Y']})：{cs}|{peers}|seq{nxt['sequence']} MoveTo {nxt['intent']['TargetId']}@({nxt['intent']['X']},{nxt['intent']['Y']})|")
    emit()
    emit('事实链在这里闭合到“观察中有近身候选→实际再次远行”。认领排除由源码及其他角色回执关联支持，但 Running 不直接证明决策时该脑仍持有认领；没有 claims 所有者、focus TTL、avoided 的完整记录。此处的可近身是 Chebyshev 距离≤1，不保证候选经策略过滤后可选。目标80/85后续被他人攻击，也不能倒推其在本角色到达前死亡。')
    emit()
    emit('## 重点20：三段失败导航与窗口边界')
    emit()
    r20=next(r for r in a['roles'] if r['role']==20)
    emit('|seq/目标|服务端起止 t秒|终态 steps/expansions/replans|等待/重规划采样数|终态证据|')
    emit('|---|---|---|---|---|')
    block_notes=[]
    for c in r20['commands']:
        if c['action']!='MoveTo' or c['intent']['TargetId']==0:
            continue
        ns=c['navigation']; end=next(n for n in ns if n['stage']=='navigation-end');d=end['detail']
        waits=sum(n['stage']=='navigation-occupancy-wait' for n in ns); replans=sum(n['stage']=='navigation-replan' for n in ns)
        emit(f"|{c['sequence']} / {c['intent']['TargetId']}|{qtime(ns[0])} → {qtime(end)}|{d['state']}:{d['code']} {d['steps']}/{d['expansions']}/{d['replans']}|{waits}/{replans}|{link(end['ref'])}；回执 {link(c['lastReceipt']['ref'])}|")
        blocks=[n for n in ns if n['stage']=='navigation-occupancy-wait']
        if blocks:
            n=blocks[-1];d=n['detail']
            point=lambda p: f"({p['X']},{p['Y']})" if p else '未记录'
            occupants='、'.join(f"{x['id']}:{x['type']} dead={x['dead']} blocking={x['blocking']}" for x in d['occupants'] or [])
            block_notes.append(f"seq{c['sequence']} 最后已记录占位等待：t={qtime(n)}，角色位置{point(d['position'])}，受阻格{point(d['cellPoint'])}，对象 {occupants}，来源 {link(n['ref'])}。")
    emit()
    for text in block_notes:
        emit(text)
        emit()
    emit('完整路径前缀、搜索占位、到达区域占位及所有重规划见 JSON 对应命令导航数组。')
    emit()
    emit('以上三段都有实际步数；occupancy-wait-expired 表示等待过期后的重规划原因，不表示整个期间同一对象持续挡路。终态 replans 计数包含失败边界计数，不能直接当成成功执行的重规划次数。第三次 Blocked 回执 T68473/t58.603 已在 T69879/t60.009 前返回；若按 Complete 消费，连续三次拒绝满足源码停脑条件。没有同步消费/停止记录，因此保持停脑风险未解除。')
    emit()
    emit('## 全部12角色的时间线')
    emit()
    emit('每行命令表示首次真实 client-begin 提交至最后已见回执；轮询仍是同一命令，不能算新行动。导航起止由 host 记录；回执 Running 后实际世界可能继续变化。观察行列出全部近身候选，括号内是其他角色最近 Running 回执关联；全部候选和关联来源见 JSON。新观察的 Activity/Reason 均为空。“下一新命令”只表示时间上之后的首个新命令，可跨多次观察；不自动证明它由该行快照产生。负数 t 表示上线阶段。')
    emit()
    for r in a['roles']:
        role=r['role'];h=r['firstHunt'];last=r['commands'][-1]
        emit(f'### 角色 {role}')
        emit()
        emit(f"首次 Hunt：**推断** t={(h['fixtureMsLower']-9870)/1000:.6f}…{(h['fixtureMsUpper']-9870)/1000:.6f}；先前成功到区域的是seq{h['arrivalCommandSequence']}。精确转移未记录。证据："+', '.join(link(x) for x in h['refs'])+'。')
        emit()
        for fact in r['causality']['facts']:
            emit('- **事实**：'+fact)
        for inference in r['causality']['inferences']:
            emit('- **推断**：'+inference)
        emit()
        emit('|t秒 / 类型|行动、观察与后续选择|进展、回执及来源|')
        emit('|---|---|---|')
        entries=[(c['submit']['time']['fixtureMsLower'],'command',c) for c in r['commands']]
        entries += [(o['fixtureMs'],'observe',o) for o in r['observations']]
        for _,kind,x in sorted(entries,key=lambda x:x[0]):
            if kind=='command':
                c=x;i=c['intent'];seq=c['sequence']
                label=c['action']
                if i:
                    label+=f" target={i['TargetId']}"
                    if c['action']=='MoveTo':label+=f" @({i['X']},{i['Y']}) range={i['Range']}"
                nav_text=''
                if c['navigation']:
                    ns=c['navigation'];ends=[n for n in ns if n['stage']=='navigation-end'];n=ends[-1] if ends else ns[-1];d=n['detail']
                    nav_text=f"；导航 {qtime(ns[0])}→{qtime(n)} {'终态' if ends else '最后采样/缺终态'} {d['steps']}步/{d['expansions']}扩展，{link(n['ref'])}"
                emit(f"|{qtime(c['submit'])}→{ts(c['lastReceiptFixtureMs'])} 命令|seq{seq} {label}|{receipt(c)}；{link(c['submit']['ref'])} / {link(c['lastReceipt']['ref'])}{nav_text}|")
            else:
                o=x;pos=o['observation'];near=[c for c in o['candidates'] if c['chebyshevDistance']<=1]
                def candidate_text(c):
                    witness=','.join(str(w['role']) for w in c['peerLatestRunningReceipts'])
                    return f"{c['ObjectId']}:{c['Kind']}@({c['X']},{c['Y']})"+(f'（关联{witness}）' if witness else '')
                near_text='、'.join(candidate_text(c) for c in near) or '快照未列近身候选'
                g=o['gameplay'];nxt=o['nextNewCommandSequence']
                emit(f"|{ts(o['fixtureMs'])} 新观察|位置({pos['X']},{pos['Y']})；{near_text}|候选{len(o['candidates'])}，截断={g.get('CandidatesTruncated')}，cursor={g.get('CandidateCursor')}；下一新命令{'seq'+str(nxt) if nxt else '未见'}；{link(o['ref'])}|")
        emit()
        emit('输出尾部：'+'；'.join(name+'最后'+('无事件' if g['lastCombatMs'] is None else f"t={g['lastCombatMs']/1000:.3f}")+
             f"，截至捕获{g['noOutputUntilCaptureMs']/1000:.3f}秒无新增" for name,g in zip(['击杀','物品','去重Loot'],r['outputGaps'].values()))+'。指标 '+link(r['metricsRef'])+'。')
        emit()
        emit('无时间戳脑状态输出（仅顺序，不充当末尾状态）：'+'；'.join('`'+s['text']+'` '+link(s['ref']) for s in r['serviceSnapshots'])+'。')
        emit()
        emit(f"截断边界：最后传输为 seq{last['sequence']} {last['action']}，t={ts(last['lastReceiptFixtureMs'])}，{receipt(last)}。**最终精确脑 Pending 与 Complete 消费：缺证**。" +
             ('末条移动没有导航终态，不能补写成功、失败或零进展。' if last['action']=='MoveTo' and not r['endBoundary']['serverTerminalRecorded'] else '最后已见回执与脑内 Pending 分开保留。'))
        emit()
    emit('## T20.2 的具体输入与未闭合项')
    emit()
    emit('|输入|本次已有事实|回放需要补齐的判定|')
    emit('|---|---|---|')
    emit('|18 两次到达后远行|T29961→seq5、T41627→seq6及全部近身候选/回执关联|实际 claims 及所有者；focus 的过期/刷新；avoided；筛选后可选集合；何时释放认领|')
    emit('|20 三次Blocked|三条导航全部进展/等待/重规划/终态及回执|占位等待与动态重规划的独立因果；第三拒绝消费至停止可见性的边界|')
    emit('|37 到区域后无新命令|成功区域移动与下一目标间逐条新观察|预算让出或空候选/认领过滤；不能仅凭时长选一种解释|')
    emit('|14/19/23/32等边界|输出种类不同、末尾回执与世界输出不同步、32尾部移动已成功|目标缺席不盲攻；到达后目标刷新；唯一Pending；连续三拒绝原规则|')
    emit()
    emit('缺证统一保留：首次 Hunt 精确转移；每次决策完整 claims/avoided/focus 和预算原因；全量实际击杀与物品增量事件；截断时精确 Pending/Complete/HaltReason。导航非终态每命令上限96条、终态额外1条，path仅前8步、occupants最多8个、arrivalOccupancy最多9格各4对象。采样缺失不能推成持续占位或无进展；CandidatesTruncated 的快照不代表全场。')
    emit()
    emit('## 来源索引与复核')
    emit()
    emit('来源行号均为1起；JSON ref.source 对应下表，pointer 对应原始 JSON。归档输出不替代原始证据。diagnostic-fifty 等其他运行没有混入本轮。原始 proxyTail 仅有界尾部，完整关联使用 host/bot JSONL。')
    emit()
    emit('|ID/文件|行数 / 字节|SHA256|')
    emit('|---|---|---|')
    for key,source in a['sourceIndex'].items():
        emit(f"|{link(ref(key))}|{source['lines']} / {source['bytes']}|`{source['sha256']}`|")
    emit()
    inv=a['inventory']
    emit('全轮导航：234 start / 225 end，9条缺终态；终态157 Ok、52 Blocked、5 Unreachable、11 TimedOut。319条重规划均为occupancy-wait-expired。仅将这组全轮数字用作完整性核对；12角色的因果结论使用各自来源。客户端3824 begin / 3823 end，存在一条最终未完成请求。')
    emit()
    emit('离线复核命令：')
    emit()
    emit('```powershell')
    emit('python tools/analysis/archive_dummy_player_t20_roles.py --check')
    emit('git diff --check')
    emit('```')
    emit()
    emit('脚本逐项校验 canonical 各原始工件摘要/长度、raw/canonical指标一致、引用源码摘要及基线文本一致、3,823请求关联、48角色Loot去重及共同时间原点、失败集合、170观察、导航计数、命令信封不变、全部行号/JSON pointer可解析，以及生成前后输入摘要不变。`--check` 重建后逐字节比较两份输出，不写文件；无编译或服务运行。')
    emit()
    return '\n'.join(lines)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--check',action='store_true',help='Verify evidence and compare generated outputs without writing')
    args=parser.parse_args()
    archive=build()
    outputs={OUT_JSON: json.dumps(archive,ensure_ascii=False,indent=2)+'\n', OUT_MD: render(archive)}
    for path,text in outputs.items():
        data=text.encode('utf-8')
        if args.check:
            require(path.is_file() and path.read_bytes()==data,'Generated output differs: '+str(path))
        else:
            path.write_bytes(data)
        print(('CHECKED ' if args.check else 'WROTE ')+path.relative_to(ROOT).as_posix()+f' ({len(data)} bytes)')
    print('PASS: 12 roles, 170 fresh observations, 3823 request joins, 48 Loot-origin witnesses; immutable inputs verified')


if __name__=='__main__':
    main()
