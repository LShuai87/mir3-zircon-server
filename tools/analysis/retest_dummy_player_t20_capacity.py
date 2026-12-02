#!/usr/bin/env python3
"""T20.5: build once, then run the pre-registered matrix up to the first failure."""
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
import xml.etree.ElementTree as ET

from investigate_dummy_player_t20_startup import ROOT, digest, stop_owned, utc, write

RUNNER = 'tools/analysis/retest_dummy_player_t20_capacity.py'
BUILD = 'tests/dummy-player/Run-GameplayTests.ps1'
EXAMPLES = ('bots.example.json', 'bots.gameplay.example.json')
TIMEOUT = 300  # Outer watchdog only; the fixture owns all acceptance deadlines.


def processes():
    ps = ('ConvertTo-Json -InputObject @(Get-Process Server,BotService,EtwTool,MSBuild '
          '-ErrorAction SilentlyContinue | Select-Object Id,ProcessName,Path) -Compress')
    return json.loads(subprocess.check_output(['powershell.exe', '-NoProfile', '-Command', ps], timeout=20))


def hashes(root, paths):
    return {p.relative_to(root).as_posix(): digest(p) for p in sorted(paths) if p.is_file()}


def sources():
    tracked = subprocess.check_output(['git', 'ls-files', '-z'], cwd=ROOT).decode().split('\0')
    suffixes = {'.cs', '.csproj', '.config', '.props', '.targets', '.resx', '.dll'}
    paths = {ROOT / p for p in tracked if Path(p).suffix.lower() in suffixes}
    paths.update(ROOT / p for p in (RUNNER, BUILD, 'tools/analysis/investigate_dummy_player_t20_startup.py'))
    paths.update(ROOT / 'BotService' / name for name in EXAMPLES)
    return hashes(ROOT, paths)


def run_round(build, binaries, dest, item, collector_pid=None):
    def other_processes():
        return [p for p in processes() if not (p['ProcessName'] == 'EtwTool' and p['Id'] == collector_pid)]

    if other_processes():
        raise RuntimeError('Conflicting process before fixture launch')
    root = Path(tempfile.mkdtemp(prefix='ZirconBotGameplayTests-')).resolve()
    marker = uuid.uuid4().hex
    (root / '.fixture').write_text(marker, encoding='ascii')
    for folder in ('bin', 'service'):
        shutil.copytree(build / folder, root / folder)
    for name in EXAMPLES:
        shutil.copyfile(build / name, root / name)
    if hashes(root, (root / p for p in binaries)) != binaries:
        raise RuntimeError('Copied fixture differs from frozen inputs')

    args = [str(root / 'bin/Server.exe'), str(root), marker, str(root / 'service/BotService.exe'), *item['args']]
    env = {**os.environ, 'ZIRCON_BOT_TRACE_DIRECTORY': str(root / 'runtime-trace')}
    run = {**item, 'command': args, 'root': str(root), 'startUtc': utc(), 'inputHashesVerified': True, 'passed': False}
    dest.mkdir()
    write(dest / 'run.json', run)
    started = time.monotonic()
    try:
        with (dest / 'console.txt').open('wb') as log:
            proc = subprocess.Popen(args, cwd=root, env=env, stdout=log, stderr=subprocess.STDOUT,
                                    creationflags=subprocess.CREATE_NO_WINDOW)
            run['serverPid'] = proc.pid
            try:
                run['exitCode'] = proc.wait(timeout=TIMEOUT)
            except (subprocess.TimeoutExpired, KeyboardInterrupt):
                run['forcedCleanup'] = True
                stop_owned(root)
                run['exitCode'] = proc.wait(timeout=10)
                raise
    except Exception:
        run['error'] = traceback.format_exc()
    finally:
        run['wallSeconds'] = round(time.monotonic() - started, 3)
        run['processesAfterExit'] = other_processes()
        if any(p['Path'] and Path(p['Path']).resolve().is_relative_to(root) for p in run['processesAfterExit']):
            run['forcedCleanup'] = True
            stop_owned(root)
        run['processesAfterCleanup'] = other_processes()
        for pattern in ('.fixture', 'bin/Server.exe.config', 'service/*.config', '*.json', '*.jsonl', '*.log', 'runtime-trace/*.jsonl'):
            for p in root.glob(pattern):
                target = dest / p.relative_to(root)
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(p, target)
        console = (dest / 'console.txt').read_bytes()
        match = re.search(rb'^PASS: (\d+) B gameplay assertions', console, re.M)
        run['assertionsPassed'] = int(match[1]) if match else None
        run['serverGC'] = b'FIXTURE RUNTIME: serverGC=True' in console
        metrics_ok = True
        if item['roles']:
            metric = dest / f"combat-{item['roles']}.json"
            data = json.loads(metric.read_bytes()) if metric.exists() else {}
            metrics_ok = (data.get('status') == 'passed' and data.get('cleanExit') and data.get('cleanRoles')
                          and data.get('roles') == item['roles'] and data.get('requestedSeconds') == 60
                          and data.get('durationMilliseconds', 0) >= 60000)
        run['passed'] = bool(run.get('exitCode') == 0 and match and run['serverGC'] and metrics_ok
                             and not run['processesAfterExit'] and not run.get('forcedCleanup'))
        run['endUtc'] = utc()
        run['artifacts'] = hashes(dest, (p for p in dest.rglob('*') if p.name != 'run.json'))
        write(dest / 'run.json', run)
    return run


def main():
    dest = ROOT / 'docs/design/evidence/t20.5-capacity' / (datetime.now().strftime('%Y%m%d-%H%M%S-') + uuid.uuid4().hex[:8])
    dest.mkdir(parents=True)
    matrix = [{'id': 'functional', 'roles': 0, 'args': ['--functional-only']}]
    matrix += [{'id': f'combat-{n:02}-{i}', 'roles': n, 'args': ['--combat-only', str(n), '60']}
               for n in (1, 10, 50) for i in (1, 2, 3)]
    command = ['powershell.exe', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', str(ROOT / BUILD), '-BuildOnly']
    overrides = sorted(k for k in os.environ if k.upper().startswith(('COMPLUS_', 'DOTNET_GC', 'ZIRCON_')))
    manifest = {'status': 'registered', 'registeredUtc': utc(), 'host': os.environ['COMPUTERNAME'],
                'head': subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip(),
                'matrix': matrix, 'runtimeTrace': True, 'gcMode': 'Default', 'gcNoAffinitize': False,
                'environmentOverrides': overrides, 'watchdogSeconds': TIMEOUT, 'buildCommand': command,
                'initialProcesses': processes(), 'runs': []}
    write(dest / 'manifest.json', manifest)
    print(dest, flush=True)
    try:
        if overrides or manifest['initialProcesses']:
            raise RuntimeError('Preflight requires default runtime environment and an isolated process window')
        snapshot = sources()
        write(dest / 'sources.json', snapshot)
        manifest['sources'] = digest(dest / 'sources.json')
        write(dest / 'manifest.json', manifest)
        with (dest / 'build.txt').open('wb') as log:
            result = subprocess.run(command, cwd=ROOT, stdout=log, stderr=subprocess.STDOUT,
                                    env={**os.environ, 'MSBUILDDISABLENODEREUSE': '1'}, timeout=TIMEOUT)
        manifest['buildExitCode'] = result.returncode
        result.check_returncode()
        text = (dest / 'build.txt').read_bytes()
        match = re.search(rb'^Gameplay fixture GC mode: Default; requestedGCNoAffinitize: False; root: ([^\r\n]+)', text, re.M)
        if not match:
            raise RuntimeError('Cannot locate the default fixture build in the build log')
        root = Path(os.fsdecode(match[1])).resolve()
        if root.parent != Path(tempfile.gettempdir()).resolve() or not (root / '.fixture').is_file():
            raise RuntimeError('Build did not return an isolated fixture')
        runtime = ET.parse(root / 'bin/Server.exe.config').getroot().find('runtime')
        if runtime.find('gcServer').get('enabled') != 'true' or runtime.find('GCNoAffinitize') is not None:
            raise RuntimeError('Built runtime config differs from the default Server GC policy')
        if sources() != snapshot:
            raise RuntimeError('Source drift during build')
        binaries = hashes(root, [*root.glob('bin/**/*'), *root.glob('service/**/*'), *(root / n for n in EXAMPLES)])
        shutil.copyfile(root / 'Fixture.targets', dest / 'Fixture.targets')
        manifest.update(status='running', buildRoot=str(root), fixtureInputs=binaries)
        write(dest / 'manifest.json', manifest)
        for item in matrix:
            print(f"Starting {item['id']}", flush=True)
            run = run_round(root, binaries, dest / item['id'], item)
            manifest['runs'].append({'id': run['id'], 'passed': run['passed'], 'exitCode': run.get('exitCode')})
            print(f"{run['id']}: {'PASS' if run['passed'] else 'FAIL'} ({run['wallSeconds']}s)", flush=True)
            write(dest / 'manifest.json', manifest)
            if not run['passed']:
                break
        manifest['sourceHashesUnchanged'] = sources() == snapshot
        manifest['status'] = 'passed' if (len(manifest['runs']) == len(matrix)
            and all(r['passed'] for r in manifest['runs']) and manifest['sourceHashesUnchanged']) else 'failed'
    except (Exception, KeyboardInterrupt):
        manifest['status'] = 'interrupted'
        manifest['error'] = traceback.format_exc()
        print(manifest['error'], flush=True)
    finally:
        manifest['endUtc'] = utc()
        manifest['unexecuted'] = [item['id'] for item in matrix if not (dest / item['id'] / 'run.json').is_file()]
        write(dest / 'manifest.json', manifest)
    return 0 if manifest['status'] == 'passed' else 1


if __name__ == '__main__':
    raise SystemExit(main())
