#!/usr/bin/env python3
"""Rebuild the startup ETW retest report from sealed capture and offline exports."""
import argparse
import json
from pathlib import Path
import re
import investigate_dummy_player_t20_startup as shared
import summarize_dummy_player_t20_etw as etw
import summarize_dummy_player_t20_etw_scheduler as scheduler
import summarize_dummy_player_t20_passive as passive

ROOT = shared.ROOT
DEFAULT_MANIFEST = ROOT / 'docs/design/evidence/t20.4-etw/20261118-084848-c68043fa/manifest.json'
PHASES = ['register', 'activate', 'initial-explicit-run', 'individual-stop', 'initial-plan-start',
          'suppress-plan-role', 'plan-reenable', 'plan-stop', 'plan-restart', 'stop-all',
          'explicit-run-after-stop-all', 'final-stop-all', 'service-quit']


def overlap(a, b):
    return max(0, min(a['endQpc'], b['endQpc']) - max(a['beginQpc'], b['beginQpc'])) / 10000


def analyze_run(directory, slot, run):
    original = directory / run['id']
    assert run['observerExitCode'] == 0 and not run['watchdogExpired'] and not run.get('harnessError')
    console = (original / 'console.txt').read_text(encoding='utf-8-sig')
    service = int(re.search(r'^STARTUP SERVICE PID: (\d+)$', console, re.M).group(1))
    decode = etw.read(slot / 'decode.json')
    assert set(decode['targets']) == {run['pid'], service}
    assert decode['eventsLost'] == 0 and decode['qpcFrequency'] == 10000000
    events = sorted(etw.rows(slot / 'events.jsonl'), key=lambda e: e['qpc'])
    assert len(events) == decode['count']
    assert (events[0]['qpc'], events[-1]['qpc']) == (decode['firstQpc'], decode['lastQpc'])
    phases = etw.read(original / 'startup-phases.json')
    assert phases['qpcFrequency'] == 10000000 and phases['passed'] == (run['exitCode'] == 0)
    waits = phases['phases']
    assert [p['phase'] for p in waits] == PHASES[:len(waits)]
    assert all(p['passed'] for p in waits)
    for p in waits:
        assert abs(p['elapsedMilliseconds'] - etw.ms(p['beginQpc'], p['endQpc'])) < 0.00001
    assert all(a['endQpc'] <= b['beginQpc'] for a, b in zip(waits, waits[1:]))
    if phases['passed']:
        assert len(waits) == len(PHASES) and all(p['passed'] for p in waits)
    live = etw.read(original / 'live-events.json')
    assert live['qpcFrequency'] == 10000000
    assert live['events'][0]['label'] == 'live-ready' and live['events'][-1]['label'] == 'complete'
    assert all(b['sequence'] == a['sequence'] + 2 and b['beginQpc'] >= a['endQpc']
               for a, b in zip(live['events'], live['events'][1:]))
    tids = {e['nativeThreadId'] for e in live['events']}
    assert len(tids) == 1
    tid = next(iter(tids))
    spans = etw.etw.intervals(events, tid)
    processes = []
    for pid in decode['targets']:
        own = [e for e in events if e['pid'] == pid]
        start = [e for e in own if e['name'] == 'Process/Start']
        stop = [e for e in own if e['name'] == 'Process/Stop']
        runtime = [e for e in own if e['name'] == 'Runtime/Start']
        assert len(start) == len(stop) == len(runtime) == 1, ('Incomplete lifecycle', pid)
        assert start[0]['payload']['ImageFileName'] == ('Server.exe' if pid == run['pid'] else 'BotService.exe')
        summary, _ = passive.runtime_summary(original, pid)
        assert summary['inputIntegrity']['complete']
        assert start[0]['qpc'] <= summary['firstRecordedQpc'] <= summary['lastRecordedQpc'] <= stop[0]['qpc']
        if pid == run['pid']:
            assert summary['serverGC']
            assert all(start[0]['qpc'] <= p['beginQpc'] <= p['endQpc'] <= stop[0]['qpc'] for p in waits)
        processes.append({'pid': pid, 'isServer': pid == run['pid'], 'lifetimeEvents': start + stop,
                          'runtimeStart': runtime[0], 'runtime': summary, 'gcPauses': etw.gc_pauses(events, pid)})
    traces = []
    for path in sorted((original / 'runtime-trace').glob('*.jsonl')):
        values, integrity = passive.runtime_rows(path)
        assert integrity['complete']
        traces.extend(values)
    traces.sort(key=lambda e: e['qpc'])
    errors = [e for e in traces if e['stage'] == 'client-error']
    requests = []
    for error in errors:
        group = [e for e in traces if e.get('id') == error['id']]
        begins = [e for e in group if e['stage'] == 'client-begin']
        assert len(begins) == 1 and begins[0]['qpc'] < error['qpc']
        requests.append({'id': error['id'], 'operation': error['operation'], 'detail': error['detail'],
                         'beginQpc': begins[0]['qpc'], 'endQpc': error['qpc'],
                         'milliseconds': etw.ms(begins[0]['qpc'], error['qpc']), 'stages': group})
    server = next(p for p in processes if p['isServer'])
    long_pauses = []
    for pause in server['gcPauses']:
        if pause['milliseconds'] < 1000:
            continue
        matched = [{**s, 'overlapMilliseconds': overlap(pause, {'beginQpc': s['outQpc'], 'endQpc': s['inQpc']})} for s in spans]
        matched = [s for s in matched if s['overlapMilliseconds'] > 0]
        long_pauses.append({'pause': pause, 'mainThreadInterval': max(matched, key=lambda s: s['overlapMilliseconds']) if matched else None,
                            'mainThreadOffCpuOverlapMilliseconds': sum(s['overlapMilliseconds'] for s in matched),
                            'startupPhases': [{**p, 'pauseOverlapMilliseconds': overlap(pause, p)} for p in waits if overlap(pause, p)],
                            'failedRequests': [{**r, 'pauseOverlapMilliseconds': overlap(pause, r)} for r in requests if overlap(pause, r)],
                            'workerReadyDelays': etw.worker_delays(events, pause)})
    logs = [line for path in original.glob('service-*.log') for line in path.read_text(encoding='utf-8-sig').splitlines()
            if 'NotConnected:' in line or 'Session lost:' in line]
    assert not list(original.glob('*.dmp'))
    passed = re.search(r'PASS: T20.4 startup diagnostic (\d+) assertions', console)
    assert bool(passed) == (run['exitCode'] == 0)
    return {'run': run, 'mainNativeThreadId': tid, 'servicePid': service, 'eventsLost': 0,
            'processes': processes, 'phases': waits, 'passed': phases['passed'],
            'assertionsPassed': int(passed.group(1)) if passed else None,
            'failure': passive.failure(original) if run['exitCode'] else None,
            'connectionMessages': logs, 'failedRequests': requests, 'longPauses': long_pauses,
            'longestMainOffCpu': sorted(spans, key=lambda s: s['milliseconds'], reverse=True)[:5]}


def summarize(manifest, exported):
    m, calibration = etw.verify(manifest.parent)
    assert m['scenario'] == 'startup' and len(m['runs']) == len(m['matrixDeclaredBeforeExecution']) == 2
    package = etw.read(exported)
    assert package['status'] == 'complete' and not package['gameLaunched']
    assert package['originalManifest'] == {'path': str(manifest.relative_to(ROOT)), **shared.digest(manifest)}
    runs = []
    for run in m['runs']:
        entries = [v for v in package['decodes'] if v['runId'] == run['id']]
        assert len(entries) == 1 and entries[0]['decode']['exitCode'] == 0
        slot = exported.parent / entries[0]['directory']
        index = m['runs'].index(run)
        captured = etw.read(manifest.parent / m['matrixDeclaredBeforeExecution'][index]['capture'] / 'capture.json')
        assert captured['error'] is None and not captured['timedOut'] and captured['qpcFrequency'] == 10000000
        trace = entries[0]['trace']
        assert shared.digest(ROOT / trace['path']) == {k: trace[k] for k in ['sha256', 'bytes']} == shared.digest(slot / 'trace.etl')
        analyzed = analyze_run(manifest.parent, slot, run)
        assert all(captured['beginQpc'] <= p['lifetimeEvents'][0]['qpc'] < p['lifetimeEvents'][1]['qpc'] <= captured['endQpc'] for p in analyzed['processes'])
        runs.append(analyzed)
    assert not runs[0]['passed'] and runs[1]['passed'] and runs[1]['assertionsPassed'] == 27
    assert runs[0]['failure']['message'] == 'System.Exception: FAIL: no connection/session loss in startup window'
    assert len(runs[0]['longPauses']) == len(runs[0]['failedRequests']) == 1 and not runs[1]['failedRequests']
    pause = runs[0]['longPauses'][0]['pause']
    request = runs[0]['failedRequests'][0]
    assert request['operation'] == 'Heartbeat' and request['detail'] == 'Timeout'
    assert pause['beginQpc'] < request['beginQpc'] < request['endQpc'] < pause['endQpc']
    assert all(e['qpc'] >= pause['endQpc'] for e in request['stages'] if e['stage'] in ['proxy-received', 'gateway-execute-begin', 'gateway-send-end'])
    assert [e['stage'] for e in request['stages']].count('gateway-send-end') == 1
    assert not any('Session lost:' in line for line in runs[0]['connectionMessages'])
    attempt = {'manifest': str(manifest.relative_to(ROOT)), 'runs': runs}
    scheduling = scheduler.analyze(ROOT, exported.parent, [attempt])
    return {'schemaVersion': 1, 'kind': 'T20.4-startup-ETW-retest', 'manifest': attempt['manifest'],
            'manifestDigest': shared.digest(manifest), 'exportManifest': str(exported.relative_to(ROOT)),
            'exportManifestDigest': shared.digest(exported), 'analyzerDigest': shared.digest(Path(__file__)),
            'calibration': calibration, 'originalUntilMilliseconds': m['originalUntilMilliseconds'],
            'fixedAttempts': 2, 'runs': runs, 'scheduler': scheduling,
            'historicalUntilTimeoutReproduced': any(r['failure'] and r['failure']['isUntilTimeout'] for r in runs),
            'historicalStartupRestartCauseProved': False, 'causalClosure': False,
            'productionBehaviorOrConfigurationChanged': False, 't205Executed': False,
            'limitations': ['This startup fixture is not the full gameplay suite or a capacity acceptance.',
                            'The proxy shares the suspended Server process; this is a measured fixture topology.',
                            'The new heartbeat timeout does not retroactively explain historical Until timeouts.',
                            'CPU eligibility and affinity were not captured; no unique external root cause or GC configuration fix is established.']}


def markdown(data):
    out = ['# T20.4 启动／重启 ETW 重测', '',
           '2026-11-18 固定执行两轮代理启动专项：第一轮失败，第二轮通过。两轮均通过启动、计划重启及 stop-all 后显式重启等待；没有复现原 20 秒 Until 超时。第一轮 plan-restart 内出现 6.223 秒 CLR GC 暂停，同段心跳请求超时，最终触发连接状态断言。T20.4 仍未完成。', '',
           f"原始清单：`{data['manifest']}`；独立离线双进程解码及调度清单：`{data['exportManifest']}`。旧提权启动超时清单原样保留，本次新建清单，没有追加第三轮。", '',
           '原采集器启动成功，x64/x86 人工 GC、350ms Sleep 和锁等待校准全部通过。原启动夹具未将服务 PID 发布给观察器，自动解码最初只包含 Server；本报告从冻结原 ETL 在独立目录按控制台服务 PID 重新解码，逐项核对两进程 Process/Start、Process/Stop、Runtime/Start、RuntimeTrace 与阶段 QPC。ETW 丢失事件为 0，工件与冻结源码摘要均校验；未改写原清单或原解码。', '',
           '| 轮次 | Server / BotService PID | 墙钟秒 | 结果 | 初次计划启动 ms | 计划重启 ms | 停止后显式重启 ms |',
           '| --- | --- | ---: | --- | ---: | ---: | ---: |']
    for r in data['runs']:
        phases = {p['phase']: p for p in r['phases']}
        out.append(f"| {r['run']['id']} | {r['run']['pid']} / {r['servicePid']} | {r['run']['wallMilliseconds']/1000:.3f} | {'通过，'+str(r['assertionsPassed'])+'项' if r['passed'] else '连接状态断言失败'} | {phases['initial-plan-start']['elapsedMilliseconds']:.4f} | {phases['plan-restart']['elapsedMilliseconds']:.4f} | {phases['explicit-run-after-stop-all']['elapsedMilliseconds']:.4f} |")
    out += ['', '第一轮完成 12 个阶段等待，最终断言发现 `NotConnected: Timeout; retaining registration/session identity for reconciliation.`。这是心跳请求超时后的连接状态记录；没有 `Session lost:`，不能写成注册或会话身份已经丢失。由于断言失败，第一轮未执行 service-quit 等后续正常退出检查。第二轮完成 13 个阶段与 27 项断言，包括服务退出码为 0 和普通离线清理。', '',
            '## 暂停与心跳请求因果边界', '']
    for r in data['runs']:
        for p in r['longPauses']:
            pause, main = p['pause'], p['mainThreadInterval']
            out += [f"Server PID {r['run']['pid']} / 主 TID {r['mainNativeThreadId']} 的 CLR 暂停为 **{pause['milliseconds']:.4f}ms**，`SuspendEEStart {pause['beginQpc']}` → `RestartEEStop {pause['endQpc']}`。主线程对应离 CPU {main['milliseconds']:.4f}ms，其中等待到 Ready {main['waitMilliseconds']:.4f}ms、Ready 后 {main['readyMilliseconds']:.4f}ms。暂停与 plan-restart 同段，分段及全部原始 CLR 事件保存在 JSON。", '']
            for request in p['failedRequests']:
                out += ['| 心跳阶段 | QPC |', '| --- | ---: |']
                for e in request['stages']:
                    out.append(f"| {e['stage']} | {e['qpc']} |")
                out += ['', f"该请求从 client-begin 到 client-error 为 {request['milliseconds']:.4f}ms，整个客户端请求区间处于上述 Server CLR 暂停内。GC 恢复后，代理才记录收到同一请求，随后网关执行并发送 Ok。代理与网关同处 Server 进程，因此该段服务端托管代码不能运行，可以解释本次客户端超时；不能把最后发送 Ok 写成客户端已成功收到，也不能将这一夹具结果直接外推真实独立代理部署。", '']
            out += ['| GC TID / CPU / 换入优先级 | Ready 后延迟 ms | 该 CPU 最长占用线程 | 记录优先级 | 占用 ms / 比例 |', '| --- | ---: | --- | ---: | --- |']
            for delay in p['workerReadyDelays']:
                top = delay['cpuOccupancy']['threads'][0]
                out.append(f"| {delay['tid']} / {delay['cpu']} / {delay['switchIn']['payload']['NewThreadPriority']} | {delay['readyMilliseconds']:.4f} | {top['processName']} PID{top['pid']}/TID{top['tid']} | {top['priority']} | {top['milliseconds']:.4f} / {top['milliseconds']/delay['readyMilliseconds']*100:.2f}% |")
            out += ['', f"全 CPU 暂停窗口相邻 CSwitch 身份断链为 0；同段 Idle 累计 {p['allCpuOccupancy']['idleMilliseconds']:.4f} CPU-ms，不能称整机 CPU 耗尽。表中占用是 Ready 区间内该最终换入 CPU 的完整累计。缺少亲和性和其他 CPU 运行资格，不能认定外部线程为唯一根因，未验证 GC 配置修复。", '']
    for r in data['runs']:
        if not r['longPauses']:
            pauses = next(v for v in r['processes'] if v['isServer'])['gcPauses']
            out += [f"{r['run']['id']} 未捕获超过 1000ms 的 Server CLR 暂停；实际最长为 {max((p['milliseconds'] for p in pauses), default=0):.4f}ms。阈值仅用于展开报告，不改变 Until 期限。", '']
    out += ['## 验收边界', '',
            '此次解释的是新的计划重启阶段 GC 暂停与心跳超时。历史约 20 秒计划启动／显式重启 Until、约 55 秒请求空档及旧样本 14～29 秒空档仍无同期完整 CLR／调度证据，不能倒推同因。一次通过也不能覆盖第一轮失败。', '',
            '生产行为、GC 配置、原 20 秒 Until、地图和导航预算未新增修改；未执行 T20.5 的 1/10/50 负载、部署或真实资产验收，canonical 容量结果保持原样。T20.4、T20 保持未完成，B 不整体放行。', '']
    return '\n'.join(out)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--manifest', type=Path, default=DEFAULT_MANIFEST)
    parser.add_argument('--export', type=Path, required=True)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    data = summarize(args.manifest.resolve(), args.export.resolve())
    outputs = {'docs/design/evidence/t20.4-startup-etw-retest.json': json.dumps(data, ensure_ascii=False, indent=2) + '\n',
               'docs/design/dummy-player-t20.4-startup-etw-retest.md': markdown(data)}
    for rel, text in outputs.items():
        if args.check:
            assert (ROOT / rel).read_bytes() == text.encode('utf8'), rel
        else:
            (ROOT / rel).write_bytes(text.encode('utf8'))
    print('PASS startup ETW sealed evidence and deterministic reports' if args.check else 'WROTE startup ETW retest reports')


if __name__ == '__main__':
    main()
