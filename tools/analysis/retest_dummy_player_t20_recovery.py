#!/usr/bin/env python3
"""Run eight serial startup retests on one frozen build, with bounded ETW."""
from datetime import datetime
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import time
import traceback
import uuid
import platform

import investigate_dummy_player_t20_etw as etw
import investigate_dummy_player_t20_initialization as init
import investigate_dummy_player_t20_snapshots as snap
import investigate_dummy_player_t20_startup as shared
from investigate_dummy_player_t20_wait_stacks import HERE as STACK, verify_stacks

ROOT = shared.ROOT
HARNESS = 'tools/analysis/t20_4_startup/StartupHarness.cs'
TEST = 'tests/dummy-player/GameplayTests.cs'


def build_fixture(build, output):
    generated = output / 'fixture-sources'
    generated.mkdir()
    harness = (ROOT / HARNESS).read_text(encoding='utf-8-sig')
    harness = init.replace_once(harness, '''                    service.Send("stop-all"); StartupWait(pump,()=>P==null,"stop-all",service);
                    started=service.Count("Gameplay started:");
                    service.Send("run "+character.Index);''', '''                    started=service.Count("Gameplay started:");
                    service.Send("stop-all"); service.Send("run "+character.Index);''')
    test = (ROOT / TEST).read_text(encoding='utf-8-sig')
    test = init.replace_once(test, '\n        manager=new BotManagement(policy,SEnvir.BotCheckpoint);', '''
        manager=new BotManagement(policy,()=>{
            BotRuntimeTrace.Event("fixture-checkpoint-begin");
            bool committed=false;
            try { return committed=SEnvir.BotCheckpoint(); }
            finally { BotRuntimeTrace.Event("fixture-checkpoint-end",detail:committed.ToString()); }
        });''')
    copies = {HARNESS: generated / 'StartupHarness.cs', TEST: generated / 'GameplayTests.cs'}
    copies[HARNESS].write_text(harness, encoding='utf8')
    copies[TEST].write_text(test, encoding='utf8')
    init.build(build, output, copies)


def build_collector(build, output, max_captures=4, wide_game_buffer=False):
    if max_captures not in (4, 8):
        raise ValueError('The collector permits only the registered capture bounds')
    source = build / 'collector-source'
    source.mkdir()
    for name in ('EtwTool.csproj', 'packages.lock.json', 'EtwCalibration.cs'):
        shutil.copyfile(STACK / name, source / name)
    text = (STACK / 'EtwTool.cs').read_text(encoding='utf-8-sig')
    text = init.replace_once(text, 'repetitions > 3', f'repetitions > {max_captures}')
    text = init.replace_once(text, 'One to three predeclared', f'One to {"four" if max_captures == 4 else "eight"} predeclared')
    if wide_game_buffer:
        text = init.replace_once(text, 'session.CircularBufferMB = 1024;',
            'int ringMiB = Path.GetFileName(root) == "calibration" ? 1024 : 4096; session.CircularBufferMB = ringMiB;')
        text = init.replace_once(text, 'circularMegabytes = 1024,', 'circularMegabytes = ringMiB,')
        text = init.replace_once(text, 'clock.Elapsed.TotalSeconds < 120', 'clock.Elapsed.TotalSeconds < 420')
    (source / 'EtwTool.cs').write_text(text, encoding='utf8')
    shutil.copytree(source, output / 'collector-source')
    snap.run_command(['dotnet', 'build', source / 'EtwTool.csproj', '-c', 'Release', '-o', build / 'etw',
                      '-p:RestoreLockedMode=true', '--nologo', '--verbosity', 'minimal'], output / 'collector-build.txt')
    compiler = Path(os.environ['WINDIR']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    for arch in ('x64', 'x86'):
        snap.run_command([compiler, '/nologo', '/target:exe', '/platform:' + arch,
                          '/out:' + str(build / ('Calibration-' + arch + '.exe')),
                          '/r:System.Web.Extensions.dll', source / 'EtwCalibration.cs'],
                         output / ('calibration-build-' + arch + '.txt'))
    return build / 'etw/EtwTool.exe'


def decode(exe, capture, pids):
    shared.write(capture / 'targets.json', pids)
    for mode in ('decode', 'stacks'):
        snap.run_command([exe, mode, capture, capture / 'targets.json'], capture / (mode + '.txt'), timeout=180)


def launch_collector(exe, trace, captures):
    for directory in (trace, trace / 'calibration', *captures):
        directory.mkdir(exist_ok=True)
        (directory / '.t204-etw').touch()
    shared.write(trace / 'repetitions.json', len(captures))
    env = {**os.environ, 'ZIRCON_T204_ETW_TOOL': str(exe), 'ZIRCON_T204_ETW_DIR': str(trace)}
    ps = '''$ErrorActionPreference='Stop'; $p=Start-Process -FilePath $env:ZIRCON_T204_ETW_TOOL -ArgumentList @('sequence', ('"'+$env:ZIRCON_T204_ETW_DIR+'"')) -Verb RunAs -WindowStyle Hidden -PassThru; $p.Id'''
    result = subprocess.run(['powershell.exe', '-NoProfile', '-Command', ps], env=env,
                            capture_output=True, text=True, errors='replace', timeout=60)
    (trace / 'launch.txt').write_text(result.stdout + result.stderr, encoding='utf8')
    result.check_returncode()
    return int(result.stdout.strip())


def calibrate(exe, build, calibration, ready_timeout=30):
    etw.wait_file(calibration / 'ready.json', ready_timeout)
    try:
        for arch in ('x64', 'x86'):
            snap.run_command([build / ('Calibration-' + arch + '.exe'), calibration],
                             calibration / ('calibration-' + arch + '.txt'), timeout=20)
    finally:
        etw.stop_capture(calibration)
    metas = [etw.read(p) for p in sorted(calibration.glob('calibration-*.json'))]
    decode(exe, calibration, [m['pid'] for m in metas])
    return {'schedulerAndGc': etw.verify_calibration(calibration, metas), 'stacks': verify_stacks(calibration, metas)}


def run_one(build, output, item, binaries):
    root = Path(tempfile.mkdtemp(prefix='ZirconBotGameplayTests-'))
    marker = uuid.uuid4().hex
    (root / '.fixture').write_text(marker, encoding='utf8')
    for folder in ('bin', 'service'):
        shutil.copytree(build / folder, root / folder)
    for name in ('bots.example.json', 'bots.gameplay.example.json'):
        shutil.copyfile(ROOT / 'BotService' / name, root / name)
    dest = output / item['id']
    dest.mkdir()
    verified = all(shared.digest(root / rel) == value for rel, value in binaries.items())
    env = os.environ.copy()
    env.pop('ZIRCON_BOT_TRACE_DIRECTORY', None)
    if item['diagnostics']:
        env['ZIRCON_BOT_TRACE_DIRECTORY'] = str(root / 'runtime-trace')
    command = [str(root / 'bin/Server.exe'), str(root), marker, str(root / 'service/BotService.exe'), item['route']]
    run = {**item, 'fixtureRoot': str(root), 'startUtc': shared.utc(), 'frozenInputsVerified': verified, 'passed': False}
    shared.write(dest / 'run.json', run)
    start = time.monotonic()
    with (dest / 'console.txt').open('wb') as log:
        with subprocess.Popen(command, cwd=root, env=env, stdout=log, stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW) as proc:
            run['serverPid'] = proc.pid
            try:
                run['exitCode'] = proc.wait(timeout=180)
            except subprocess.TimeoutExpired:
                run['watchdogExpired'] = True
                shared.stop_owned(root)
                run['exitCode'] = proc.wait(timeout=10)
    run['wallMilliseconds'] = (time.monotonic() - start) * 1000
    run['endUtc'] = shared.utc()
    for pattern in ('startup-phases.json', 'initialization-timings.json', 'service-*.log', 'proxy-*.json',
                    'runtime-trace/*.jsonl', 'service/BotService.exe.config'):
        for source in root.glob(pattern):
            target = dest / source.relative_to(root)
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source, target)
    console = (dest / 'console.txt').read_text(encoding='utf-8-sig', errors='replace')
    runtime = re.search(r'^STARTUP RUNTIME: (.*)$', console, re.M)
    service = re.search(r'^STARTUP SERVICE PID: (\d+)$', console, re.M)
    phases = dest / 'startup-phases.json'
    run['phaseResult'] = etw.read(phases) if phases.exists() else None
    run['runtime'] = json.loads(runtime.group(1)) if runtime else None
    run['servicePid'] = int(service.group(1)) if service else None
    required = {'activate', 'initial-plan-start', 'explicit-run-after-stop-all', 'service-quit'}
    observed = {p['phase'] for p in (run['phaseResult'] or {}).get('phases', [])
                if p['passed'] and p['elapsedMilliseconds'] < 20000}
    run['passed'] = bool(verified and run['exitCode'] == 0 and run['phaseResult'] and run['phaseResult']['passed']
                         and run['runtime'] and run['runtime']['serverGC'] and run['runtime']['mode'] == item['route']
                         and run['runtime']['runtimeTrace'] == item['diagnostics'] and required <= observed)
    shared.write(dest / 'run.json', run)
    print(item['id'] + f": {'PASS' if run['passed'] else 'FAIL'} ({run['wallMilliseconds']:.0f} ms)", flush=True)
    return run


def main():
    output = ROOT / 'docs/design/evidence/t20.4-recovery-matrix' / (datetime.now().strftime('%Y%m%d-%H%M%S') + '-' + uuid.uuid4().hex[:8])
    output.mkdir(parents=True)
    build = Path(tempfile.mkdtemp(prefix='ZirconT204Recovery-'))
    matrix = []
    capture_count = 0
    for route in ('proxy', 'direct'):
        for diagnostics in (True, False):
            for repeat in (1, 2):
                item = {'id': f'{len(matrix)+1:02d}-{route}-diag-{int(diagnostics)}', 'route': route,
                        'diagnostics': diagnostics, 'repeat': repeat}
                if diagnostics:
                    capture_count += 1
                    item['capture'] = f'game-{capture_count:02d}'
                matrix.append(item)
    trace = output / 'etw'
    captures = [trace / item['capture'] for item in matrix if item['diagnostics']]
    inputs = [Path(__file__).resolve(), Path(init.__file__), Path(etw.__file__), Path(snap.__file__),
              STACK.parent / 'investigate_dummy_player_t20_wait_stacks.py',
              STACK.parent / 't20_4_startup/InitializationTiming.cs', *[p for p in STACK.iterdir() if p.is_file()],
              ROOT / 'BotService/bots.example.json', ROOT / 'BotService/bots.gameplay.example.json']
    sources = {**shared.sources(), **{str(p.relative_to(ROOT)): shared.digest(p) for p in inputs}}
    manifest = {'status': 'preparing', 'startedUtc': shared.utc(), 'matrixDeclaredBeforeBuild': matrix,
                'buildRoot': str(build), 'gitHead': subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip(),
                'host': {'os': platform.platform(), 'logicalProcessors': os.cpu_count(), 'processor': os.environ.get('PROCESSOR_IDENTIFIER'),
                         'gcEnvironmentOverrides': {k: v for k, v in os.environ.items() if k.upper().startswith(('COMPLUS_GC', 'DOTNET_GC'))}},
                'sources': sources, 'runs': [], 'limits': {'phaseMs': 20000, 'httpMs': 4000, 'gatewayMs': 2100,
                'sessionAndLeaseMs': 10000, 'gcMode': 'Default'}, 'faultInjection': False, 't205Executed': False}
    path = output / 'manifest.json'
    shared.write(path, manifest)
    print('EVIDENCE ' + str(output), flush=True)
    collector = None
    try:
        build_fixture(build, output)
        binaries = {str(p.relative_to(build)): shared.digest(p) for folder in ('bin', 'service')
                    for p in sorted((build / folder).rglob('*')) if p.is_file()}
        manifest['frozenBuildFiles'] = binaries
        shutil.copyfile(build / 'bin/Server.exe.config', output / 'Server.exe.config')
        assert not manifest['host']['gcEnvironmentOverrides'], 'Unexpected host GC override'
        assert all(shared.digest(ROOT / rel) == value for rel, value in sources.items()), 'Source drift before execution'
        try:
            exe = build_collector(build, output)
            print('ETW: requesting bounded collector', flush=True)
            collector = launch_collector(exe, trace, captures)
            manifest['collectorPid'] = collector
            manifest['calibration'] = calibrate(exe, build, trace / 'calibration')
            print('ETW: CLR / scheduler / native stacks calibrated', flush=True)
        except Exception:
            manifest['etwPreflightError'] = traceback.format_exc()
            print('ETW preflight unavailable; preserving error and continuing functional runs', flush=True)
            if collector:
                (trace / 'cancel').touch()
        manifest['status'] = 'running'
        shared.write(path, manifest)
        for item in matrix:
            print('BEGIN ' + item['id'], flush=True)
            capture = trace / item['capture'] if 'capture' in item and 'calibration' in manifest else None
            etw_error = None
            if capture:
                try:
                    (trace / (item['capture'] + '-authorized')).touch()
                    etw.wait_file(capture / 'ready.json', 25)
                except Exception:
                    etw_error = traceback.format_exc()
            try:
                run = run_one(build, output, item, binaries)
            except Exception:
                run = {**item, 'passed': False, 'harnessError': traceback.format_exc()}
            if capture:
                try:
                    run['etwCapture'] = etw.stop_capture(capture)
                except Exception:
                    etw_error = (etw_error or '') + traceback.format_exc()
            if etw_error:
                run['etwError'] = etw_error
            manifest['runs'].append(run)
            shared.write(path, manifest)
        for run in manifest['runs']:
            if 'etwCapture' not in run or not run.get('servicePid'):
                continue
            capture = trace / run['capture']
            try:
                decode(exe, capture, [run['serverPid'], run['servicePid']])
                run['etwDecoded'] = True
            except Exception:
                run['etwDecodeError'] = traceback.format_exc()
            shared.write(path, manifest)
        manifest['sourceHashesVerifiedAfterRuns'] = all(shared.digest(ROOT / rel) == value for rel, value in sources.items())
        manifest['status'] = 'functional-runs-completed'
    except Exception:
        manifest['status'] = 'harness-failed'
        manifest['fatalError'] = traceback.format_exc()
    finally:
        if collector:
            (trace / 'cancel').touch()
            for directory in [trace / 'calibration', *captures]:
                (directory / 'stop').touch()
        manifest['finishedUtc'] = shared.utc()
        manifest['evidenceFiles'] = {str(p.relative_to(output)): shared.digest(p) for p in sorted(output.rglob('*'))
                                     if p.is_file() and p != path}
        shared.write(path, manifest)
        print(f"{manifest['status']}: {sum(r['passed'] for r in manifest['runs'])}/8, {path}", flush=True)
    return 0 if (len(manifest['runs']) == 8 and all(r['passed'] for r in manifest['runs']) and
                 sum(bool(r.get('etwDecoded')) for r in manifest['runs']) == 4 and manifest.get('sourceHashesVerifiedAfterRuns')) else 1


if __name__ == '__main__':
    raise SystemExit(main())
