#!/usr/bin/env python3
"""Capture the original frozen failure fixture, without adding acceptance samples."""
import argparse
import json
from datetime import datetime
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
import traceback
import uuid
from xml.sax.saxutils import escape

import retest_dummy_player_t20_capacity as fixture
import retest_dummy_player_t20_recovery as capture


def verify_capture(slot, targets, game):
    ready = capture.etw.read(slot / 'ready.json')
    receipt = capture.etw.read(slot / 'capture.json')
    decode = capture.etw.read(slot / 'decode.json')
    stacks = capture.etw.read(slot / 'stack-decode.json')
    if (receipt['error'] or receipt['timedOut'] or ready['session'] != receipt['session']
            or {ready['qpcFrequency'], receipt['qpcFrequency'], decode['qpcFrequency']} != {10_000_000}
            or not decode['completeTrace'] or decode['eventsLost'] or stacks['eventsLost']
            or set(decode['targets']) != set(targets) or set(stacks['targets']) != set(targets)
            or not stacks['withStacks'] or (slot / 'trace.etl').stat().st_size >= ready['circularMegabytes'] * 1024**2):
        raise RuntimeError(f'Incomplete synchronized trace: {slot}')
    events = capture.etw.rows(slot / 'events.jsonl')
    run = capture.etw.read(game / 'run.json')
    for pid in targets:
        own = [e for e in events if e['pid'] == pid]
        exe = Path(run['command'][0 if pid == run['serverPid'] else 3])
        start, runtime, stop, _ = capture.etw.owned_lifetime(own, exe)
        if not ready['readyQpc'] <= start['qpc'] <= runtime['qpc'] <= stop['qpc'] <= receipt['endQpc']:
            raise RuntimeError(f'Incomplete process lifetime: {pid} in {slot}')


def prepare_probe_build(baseline, build, binaries, output):
    """Build only the instrumented Server fixture, reusing every other original input."""
    expected = capture.etw.read(baseline.parent / 'sources.json')
    if fixture.sources() != expected:
        raise RuntimeError('Working sources do not match the official frozen build snapshot')
    root = Path(tempfile.mkdtemp(prefix='ZirconT205Probe-'))
    saved = output / 'probe-sources'
    saved.mkdir()
    targets_text = (baseline.parent / 'Fixture.targets').read_text(encoding='utf-8-sig')
    patches = {
        'CombatLoadTests.cs': [(
            '                            Console.WriteLine("COMBAT WINDOW: elapsedMs="+(timer.ElapsedMilliseconds-started)+" kills="+kills+" pickedUp="+progress.Values.Sum(p=>p.PickedUp));',
            '                            BotDiagnostics.BotRuntimeTrace.Event("fixture-combat-window-format-begin");\n'
            '                            string windowMessage="COMBAT WINDOW: elapsedMs="+(timer.ElapsedMilliseconds-started)+" kills="+kills+" pickedUp="+progress.Values.Sum(p=>p.PickedUp);\n'
            '                            BotDiagnostics.BotRuntimeTrace.Event("fixture-combat-window-format-end");\n'
            '                            BotDiagnostics.BotRuntimeTrace.Event("fixture-combat-window-write-begin");\n'
            '                            Console.WriteLine(windowMessage);\n'
            '                            BotDiagnostics.BotRuntimeTrace.Event("fixture-combat-window-write-end");',
        )],
        'GameplayTests.cs': [(
            '                    context.Response.ContentType="application/json"; context.Response.ContentLength64=data.Length; context.Response.OutputStream.Write(data,0,data.Length); context.Response.Close();',
            '                    context.Response.ContentType="application/json"; context.Response.ContentLength64=data.Length;\n'
            '                    BotRuntimeTrace.Event("proxy-client-write-begin",traceId,request?.Operation,request?.CharacterId??0);\n'
            '                    context.Response.OutputStream.Write(data,0,data.Length);\n'
            '                    BotRuntimeTrace.Event("proxy-client-write-end",traceId,request?.Operation,request?.CharacterId??0);\n'
            '                    BotRuntimeTrace.Event("proxy-client-close-begin",traceId,request?.Operation,request?.CharacterId??0);\n'
            '                    context.Response.Close();\n'
            '                    BotRuntimeTrace.Event("proxy-client-close-end",traceId,request?.Operation,request?.CharacterId??0);',
        )],
    }
    for name, edits in patches.items():
        path = fixture.ROOT / 'tests/dummy-player' / name
        original = path.read_text(encoding='utf-8-sig')
        text = original
        for old, new in edits:
            text = capture.init.replace_once(text, old, new)
        copy = saved / name
        shutil.copyfile(path, saved / (name + '.original'))
        copy.write_text(text, encoding='utf-8', newline='\n')
        targets_text = capture.init.replace_once(targets_text, escape(str(path)), escape(str(copy)))
    targets = output / 'ProbeFixture.targets'
    targets.write_text(targets_text, encoding='utf-8')
    vswhere = Path(os.environ['ProgramFiles(x86)']) / 'Microsoft Visual Studio/Installer/vswhere.exe'
    msbuild = subprocess.check_output([vswhere, '-latest', '-products', '*', '-requires',
                                      'Microsoft.Component.MSBuild', '-find', r'MSBuild\Current\Bin\MSBuild.exe'],
                                     text=True).strip().splitlines()[0]
    command = [msbuild, str(fixture.ROOT / 'Server/Server.csproj'), '/t:Rebuild', '/p:Configuration=Debug',
               '/p:OutDir=' + str(root / 'rebuilt') + os.sep, '/p:CustomAfterMicrosoftCommonTargets=' + str(targets),
               '/p:BaseIntermediateOutputPath=' + str(root / 'obj/$(MSBuildProjectName)') + os.sep, '/v:minimal', '/nologo']
    fixture.write(output / 'probe-build-command.json', command)
    with (output / 'probe-build.txt').open('wb') as log:
        subprocess.run(command, cwd=fixture.ROOT, stdout=log, stderr=subprocess.STDOUT, timeout=180,
                       env={**os.environ, 'MSBUILDDISABLENODEREUSE': '1'}, check=True)
    if fixture.sources() != expected or fixture.hashes(build, (build / name for name in binaries)) != binaries:
        raise RuntimeError('Frozen baseline changed while compiling probe')
    replacement = {'bin/Server.exe', 'bin/Server.pdb'}
    candidate = root / 'fixture'
    for name in binaries:
        dest = candidate / name
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(root / 'rebuilt' / Path(name).name if name in replacement else build / name, dest)
    inputs = fixture.hashes(candidate, (candidate / name for name in binaries))
    if {name for name in binaries if inputs.get(name) != binaries[name]} != replacement:
        raise RuntimeError('Unexpected probe package difference')
    return candidate, inputs


def verify_probe_package(pair_path, baseline, binaries):
    pair = capture.etw.read(pair_path)
    probe, = [run for run in pair['runs'] if run['id'] == 'combat-probe']
    if (pair['status'] != 'diagnostics-completed' or pair['acceptance'] or not pair['runtimeTrace']
            or Path(pair['baseline']).resolve() != baseline or pair['baselineDigest'] != fixture.digest(baseline)
            or not probe['passed'] or not probe['captureVerified']):
        raise RuntimeError('Require an already verified probe-pair receipt for the same baseline')
    summary = capture.etw.read(pair_path.parent / 'etw-summary.json')
    timing, = [run['probeTiming'] for run in summary['runs'] if run['id'] == probe['id']]
    if (summary['manifest'] != fixture.digest(pair_path) or not timing
            or not timing['completeProxyResponses'] or not timing['consoleWindows']):
        raise RuntimeError('Require verified proxy and console probe markers')
    package = pair['probePackage']
    root, inputs = Path(package['root']), package['fixtureInputs']
    if (inputs.keys() != binaries.keys()
            or {name for name in inputs if inputs[name] != binaries[name]} != {'bin/Server.exe', 'bin/Server.pdb'}
            or fixture.hashes(root, (root / name for name in inputs)) != inputs
            or fixture.hashes(root, (p for folder in ('bin', 'service') for p in (root / folder).rglob('*')))
            != {name: value for name, value in inputs.items() if name.startswith(('bin/', 'service/'))}):
        raise RuntimeError('Verified probe package is missing, changed or has extra runtime inputs')
    return root, inputs


def first_client_timeout(game):
    return min((event for path in (game / 'runtime-trace').glob('runtime-*.jsonl')
                for event in capture.etw.rows(path)
                if event['stage'] == 'client-error' and event.get('detail') == 'Timeout'),
               key=lambda event: event['qpc'], default=None)


def memory_window_snapshot():
    ps = """$ErrorActionPreference='Stop'
$m = Get-CimInstance Win32_PerfFormattedData_PerfOS_Memory
$c = Get-CimInstance Win32_PerfFormattedData_PerfOS_Processor -Filter "Name='_Total'"
@{time=(Get-Date -Format o); availableMiB=[int]$m.AvailableMBytes; committedPercent=[int]$m.PercentCommittedBytesInUse;
  pageReadsPerSec=[int]$m.PageReadsPersec; pagesInputPerSec=[int]$m.PagesInputPersec;
  cpuPercent=[int]$c.PercentProcessorTime} | ConvertTo-Json -Compress
"""
    result = subprocess.check_output(['powershell.exe', '-NoProfile', '-Command', ps], timeout=20)
    return json.loads(result)


PROFILE_RULES = {'samples': 5, 'intervalSeconds': 2,
                 'quiet': {'required': 4, 'cpuAtMost': 12, 'pagesInputAtMost': 50},
                 'active': {'required': 3, 'cpuAtLeast': 20, 'pagesInputAtLeast': 128}}


def classify_host_profile(samples):
    if len(samples) != PROFILE_RULES['samples']:
        raise ValueError('Host profile requires five samples')
    quiet, active = PROFILE_RULES['quiet'], PROFILE_RULES['active']
    quiet_count = sum(s['cpuPercent'] <= quiet['cpuAtMost'] and s['pagesInputPerSec'] <= quiet['pagesInputAtMost'] for s in samples)
    active_count = sum(s['cpuPercent'] >= active['cpuAtLeast'] or s['pagesInputPerSec'] >= active['pagesInputAtLeast'] for s in samples)
    if quiet_count >= quiet['required']:
        return 'quiet'
    if active_count >= active['required']:
        return 'active'
    return 'unclassified'


def sample_host_profile():
    samples = []
    for i in range(PROFILE_RULES['samples']):
        if i:
            time.sleep(PROFILE_RULES['intervalSeconds'])
        samples.append(memory_window_snapshot())
    return {'profile': classify_host_profile(samples), 'samples': samples}


def main(baseline, combat_one=False, combat_rounds=1, probe_pair=False, reuse_probe=None, functional_probe_once=False,
         host_window_preflight=None, host_profile=None):
    source = capture.etw.read(baseline)
    build = Path(source['buildRoot'])
    binaries = source['fixtureInputs']
    if fixture.processes() or source['host'] != os.environ['COMPUTERNAME']:
        raise RuntimeError('Require the original target host and an isolated process window')
    if any(k.upper().startswith(('COMPLUS_', 'DOTNET_GC', 'ZIRCON_')) for k in os.environ):
        raise RuntimeError('Require the original runtime environment')
    if fixture.hashes(build, (build / name for name in binaries)) != binaries:
        raise RuntimeError('Original frozen fixture inputs changed')
    if reuse_probe:
        build, binaries = verify_probe_package(reuse_probe, baseline, binaries)
    if combat_one:
        item, = [i for i in source['matrix'] if i['id'] == 'combat-01-1']
        result, = [r for r in source['runs'] if r['id'] == item['id']]
        if (source['status'] != 'failed' or result['passed'] or item['roles'] != 1
                or item['args'] != ['--combat-only', '1', '60'] or source['gcMode'] != 'Default'
                or source['gcNoAffinitize'] or source['environmentOverrides'] or not source['runtimeTrace']):
            raise RuntimeError('Require the failed formal one-role, default-config 60-second round')
        matrix = ([{**item, 'id': name} for name in ('combat-baseline', 'combat-probe')] if probe_pair else
                  [{**item, 'id': f'combat-probe-{i:02}' if reuse_probe else f'combat-01-{i}'} for i in range(1, combat_rounds + 1)])
    elif functional_probe_once:
        item, = [i for i in source['matrix'] if i['id'] == 'functional']
        if (item['args'] != ['--functional-only'] or item['roles'] or source['gcMode'] != 'Default'
                or source['gcNoAffinitize'] or source['environmentOverrides'] or not source['runtimeTrace']):
            raise RuntimeError('Require frozen full functional fixture and the original default runtime')
        matrix = [{**item, 'id': 'functional-startup-probe'}]
    else:
        matrix = [{**source['matrix'][0], 'id': f'functional-{i:02}'} for i in (1, 2, 3)]
    tag = '-etw-probe-pair-' if probe_pair else ('-etw-combat-' if combat_one else '-etw-')
    if host_profile:
        tag = '-etw-functional-host-profile-'
    elif functional_probe_once:
        tag = '-etw-functional-startup-probe-'
    elif reuse_probe:
        tag = '-etw-probe-reuse-'
    output = baseline.parent.parent / (datetime.now().strftime('%Y%m%d-%H%M%S') + tag + uuid.uuid4().hex[:8])
    output.mkdir()
    trace = output / 'etw'
    slots = [trace / 'game'] if len(matrix) == 1 else [trace / f'game-{i:02}' for i in range(1, len(matrix) + 1)]
    manifest = {'status': 'registered', 'baseline': str(baseline), 'baselineDigest': fixture.digest(baseline),
                'matrix': matrix, 'fixtureInputsVerified': True, 'runtimeTrace': True,
                'acceptance': False, 'stopOnFirstFailure': not probe_pair, 'collectorReadyTimeoutSeconds': 120 if (combat_one or functional_probe_once) else 30,
                'startUtc': fixture.utc(), 'runs': []}
    if reuse_probe:
        manifest['reuseProbe'] = {'receipt': str(reuse_probe), 'receiptDigest': fixture.digest(reuse_probe),
                                  'root': str(build), 'fixtureInputs': binaries}
        manifest['stopOnClientTimeout'] = not functional_probe_once
    if functional_probe_once:
        manifest['purpose'] = 'Startup/restart diagnosis through full functional history, not capacity acceptance'
        manifest['expectedFaults'] = 'Full fixture retains original intentional fault injection'
    if host_window_preflight:
        manifest['hostWindow'] = {'preflight': str(host_window_preflight),
                                  'preflightDigest': fixture.digest(host_window_preflight)}
    if host_profile:
        manifest['hostProfile'] = {'host': source['host'], 'requested': host_profile, 'rules': PROFILE_RULES,
                                   'naturalLoadOnly': True, 'plannedMaximumFixtureRuns': 1}
    path = output / 'manifest.json'
    fixture.write(path, manifest)
    print('EVIDENCE ' + str(output), flush=True)
    try:
        if host_window_preflight:
            preflight = capture.etw.read(host_window_preflight)
            threshold = preflight['thresholdAvailableMiB']
            if (preflight['host'] != source['host'] or not preflight['qualified'] or len(preflight['samples']) != 5
                    or threshold != 4096 or any(s['availableMiB'] > threshold for s in preflight['samples'])):
                raise RuntimeError('Natural-memory preflight did not qualify')
        if host_profile:
            profile = manifest['hostProfile']
            profile['preflight'] = sample_host_profile()
            profile['selected'] = profile['preflight']['profile']
            fixture.write(path, manifest)
            if profile['selected'] == 'unclassified' or host_profile not in ('auto', profile['selected']):
                raise RuntimeError('Requested natural host profile not present; collector and fixture not started')
            print('Host profile preflight: ' + profile['selected'], flush=True)
        if probe_pair:
            print('Building probe fixture only', flush=True)
            probe_build, probe_binaries = prepare_probe_build(baseline, build, binaries, output)
            manifest['probePackage'] = {'root': str(probe_build), 'fixtureInputs': probe_binaries,
                                        'changedInputs': ['bin/Server.exe', 'bin/Server.pdb']}
            fixture.write(path, manifest)
        tools = Path(tempfile.mkdtemp(prefix='ZirconT205Etw-'))
        exe = capture.build_collector(tools, output)
        manifest['tool'] = str(exe)
        manifest['status'] = 'requesting-collector'
        fixture.write(path, manifest)
        print('ETW: requesting UAC for the bounded collector only', flush=True)
        pid = capture.launch_collector(exe, trace, slots)
        manifest['collectorPid'] = pid
        fixture.write(path, manifest)
        manifest['calibration'] = capture.calibrate(exe, tools, trace / 'calibration',
                                                    ready_timeout=manifest['collectorReadyTimeoutSeconds'])
        if capture.etw.read(trace / 'calibration/stack-decode.json')['eventsLost']:
            raise RuntimeError('Calibration lost events')
        manifest['status'] = 'running'
        fixture.write(path, manifest)
        for item, slot in zip(matrix, slots):
            if host_window_preflight:
                snapshot = memory_window_snapshot()
                manifest['hostWindow']['beforeCapture'] = snapshot
                fixture.write(path, manifest)
                if snapshot['availableMiB'] > threshold:
                    raise RuntimeError('Natural memory window closed; fixture not started')
            if host_profile:
                profile['beforeCapture'] = sample_host_profile()
                fixture.write(path, manifest)
                if profile['beforeCapture']['profile'] != profile['selected']:
                    raise RuntimeError('Natural host profile changed after calibration; fixture not started')
            (trace / (slot.name + '-authorized')).touch()
            capture.etw.wait_file(slot / 'ready.json', manifest['collectorReadyTimeoutSeconds'])
            print('ETW capture: ' + item['id'], flush=True)
            try:
                package = (probe_build, probe_binaries) if item['id'] == 'combat-probe' else (build, binaries)
                run = fixture.run_round(*package, output / item['id'], item, collector_pid=pid)
            finally:
                receipt = capture.etw.stop_capture(slot)
            game = output / item['id']
            targets = sorted({run['serverPid']} | {int(p.stem.split('-')[1]) for p in
                             (game / 'runtime-trace').glob('runtime-*.jsonl')} |
                             {int(p.stem.split('-')[1]) for p in game.glob('service-*.log')})
            timeout = first_client_timeout(game) if reuse_probe and not functional_probe_once else None
            manifest['runs'].append({'id': item['id'], 'passed': run['passed'], 'slot': slot.name,
                                     'exitCode': run['exitCode'], 'wallSeconds': run['wallSeconds'], 'capture': receipt,
                                     'targets': targets, **({'clientTimeout': timeout} if timeout else {})})
            print(f"{item['id']}: {'PASS' if run['passed'] else 'FAIL'} ({run['wallSeconds']}s); capture saved", flush=True)
            fixture.write(path, manifest)
            if host_window_preflight:
                try:
                    manifest['hostWindow']['afterCapture'] = memory_window_snapshot()
                except (subprocess.SubprocessError, ValueError) as error:
                    manifest['hostWindow']['afterCaptureError'] = str(error)
            if host_profile:
                try:
                    profile['afterCapture'] = memory_window_snapshot()
                except (subprocess.SubprocessError, ValueError) as error:
                    profile['afterCaptureError'] = str(error)
            if timeout:
                print(f"Diagnostic stop: client timeout on {timeout['operation']} ({timeout['id']})", flush=True)
                break
            if not run['passed'] and (manifest['stopOnFirstFailure'] or run.get('forcedCleanup') or run.get('error')):
                break
        (trace / 'cancel').touch()
        manifest['status'] = 'decoding'
        fixture.write(path, manifest)
        # Decode the decisive failed round before successful controls.
        for run in sorted(manifest['runs'], key=lambda item: item['passed'] and not item.get('clientTimeout')):
            slot = trace / run['slot']
            if combat_one or functional_probe_once:
                fixture.write(slot / 'targets.json', run['targets'])
                for mode in ('decode', 'stacks'):
                    print(f"ETW offline: {run['id']} {mode}", flush=True)
                    capture.snap.run_command([exe, mode, slot, slot / 'targets.json'],
                                             slot / (mode + '.txt'), timeout=600 if functional_probe_once else 300)
            else:
                capture.decode(exe, slot, run['targets'])
            run['decoded'] = True
            verify_capture(slot, run['targets'], output / run['id'])
            run['captureVerified'] = True
            fixture.write(path, manifest)
        manifest['status'] = 'diagnostics-completed'
    except (Exception, KeyboardInterrupt):
        manifest['status'] = 'incomplete'
        manifest['error'] = traceback.format_exc()
        print(manifest['error'], flush=True)
    finally:
        if trace.is_dir():
            (trace / 'cancel').touch()
            for slot in [trace / 'calibration', *slots]:
                if slot.is_dir():
                    (slot / 'stop').touch()
        manifest['unexecuted'] = [i['id'] for i in matrix if not (output / i['id'] / 'run.json').exists()]
        manifest['endUtc'] = fixture.utc()
        fixture.write(path, manifest)
    return 0 if manifest['status'] == 'diagnostics-completed' else 1


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('baseline', type=Path)
    parser.add_argument('--combat-one', action='store_true', help='Use the frozen failed one-role 60s scenario')
    parser.add_argument('--combat-rounds', type=int, choices=(1, 2, 3), help='Maximum serial combat diagnostic rounds')
    parser.add_argument('--combat-probe-pair', action='store_true', help='Run one frozen baseline and one probe fixture')
    parser.add_argument('--reuse-verified-probe', type=Path, metavar='PAIR_MANIFEST',
                        help='Reuse the exact verified probe package; do not rebuild the fixture')
    parser.add_argument('--functional-startup-probe-once', action='store_true',
                        help='One full functional diagnostic round with the verified proxy-observation fixture')
    parser.add_argument('--host-window-preflight', type=Path,
                        help='Bind and recheck the natural-memory window for a single functional probe')
    parser.add_argument('--host-profile', choices=('quiet', 'active', 'auto'),
                        help='Run only in a qualifying natural host profile; auto selects the observed profile')
    args = parser.parse_args()
    if (args.host_window_preflight or args.host_profile) and not args.functional_startup_probe_once:
        parser.error('Host qualification requires --functional-startup-probe-once')
    if args.host_window_preflight and args.host_profile:
        parser.error('Choose natural-memory or host-profile qualification, not both')
    if args.functional_startup_probe_once and (not args.reuse_verified_probe or args.combat_one or args.combat_probe_pair):
        parser.error('Functional startup probe requires --reuse-verified-probe and no combat flags')
    if args.reuse_verified_probe and (not (args.combat_one or args.functional_startup_probe_once) or args.combat_probe_pair):
        parser.error('--reuse-verified-probe requires --combat-one or --functional-startup-probe-once')
    if args.combat_rounds is not None and (not args.combat_one or args.combat_probe_pair):
        parser.error('--combat-rounds requires --combat-one and cannot be combined with a probe pair')
    raise SystemExit(main(args.baseline.resolve(), args.combat_one or args.combat_probe_pair,
                          args.combat_rounds or 1, args.combat_probe_pair,
                          args.reuse_verified_probe.resolve() if args.reuse_verified_probe else None,
                          args.functional_startup_probe_once,
                          args.host_window_preflight.resolve() if args.host_window_preflight else None,
                          args.host_profile))
