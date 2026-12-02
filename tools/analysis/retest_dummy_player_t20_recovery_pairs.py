#!/usr/bin/env python3
"""Controlled direct/proxy recovery pairs on a frozen baseline or repaired BotService."""
import argparse
from datetime import datetime
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import traceback
import uuid
from xml.sax.saxutils import escape

import investigate_dummy_player_t20_startup as shared
from investigate_dummy_player_t20_initialization import replace_once

ROOT = shared.ROOT
GATEWAY = 'Server/Bots/BotGateway.cs'
TEST = 'tests/dummy-player/GameplayTests.cs'
HARNESS = 'tools/analysis/t20_4_startup/RecoveryPairHarness.cs'
REPAIR_INPUTS = {'BotService/GameplayBrain.cs', 'BotService/GameplayDispatch.cs', TEST}


def build_fixture(build, output, rebuild_service):
    generated = output / 'fixture-sources'
    generated.mkdir()
    shutil.copyfile(ROOT / HARNESS, generated / 'RecoveryPairHarness.cs')
    gateway = replace_once((ROOT / GATEWAY).read_text(encoding='utf-8-sig'),
        'try { work.Done.TrySetResult(coordinator.Execute(work.Request)); }',
        'try { work.Done.TrySetResult(global::PairHooks.Execute(coordinator, work.Request, work.TraceId)); }')
    gateway = replace_once(gateway, 'Send(context, await work.Done.Task.ConfigureAwait(false), 200);',
        '''var reply = await work.Done.Task.ConfigureAwait(false);
                if (!global::PairHooks.ViaProxy && global::PairHooks.Withhold(traceId))
                {
                    BotRuntimeTrace.Event("fixture-equip-withheld", traceId, request.Operation, request.CharacterId);
                    await Task.Delay(4600).ConfigureAwait(false);
                    context.Response.Abort(); return;
                }
                Send(context, reply, 200);''')
    (generated / 'BotGateway.cs').write_text(gateway, encoding='utf8')
    gameplay = replace_once((ROOT / TEST).read_text(encoding='utf-8-sig'),
        'Trace?.Invoke(request,reply);', '''Trace?.Invoke(request,reply);
                    if(global::PairHooks.Withhold(traceId))
                    {
                        BotRuntimeTrace.Event("fixture-equip-withheld",traceId,request.Operation,request.CharacterId);
                        Thread.Sleep(4600); context.Response.Abort(); continue;
                    }''')
    (generated / 'GameplayTests.cs').write_text(gameplay, encoding='utf8')
    includes = [ROOT / p for p in ('tests/dummy-player/InternalSessionTests.cs', 'tests/dummy-player/CombatLoadTests.cs',
                 'BotService/GameplayBrain.cs', 'BotService/GameplayDispatch.cs', 'BotService/PlanBatch.cs')]
    includes += sorted(generated.glob('*.cs'))
    targets = build / 'Fixture.targets'
    targets.write_text('''<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
<PropertyGroup Condition="'$(MSBuildProjectName)' == 'Server'"><StartupObject>T204PairEntry</StartupObject><OutputType>Exe</OutputType></PropertyGroup>
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Server'"><Compile Remove="Bots\\BotGateway.cs"/>'''
        + ''.join(f'<Compile Include="{escape(str(p))}"/>' for p in includes) + '</ItemGroup></Project>', encoding='utf8')
    shutil.copyfile(targets, output / 'Fixture.targets')
    vswhere = Path(os.environ['ProgramFiles(x86)']) / 'Microsoft Visual Studio/Installer/vswhere.exe'
    msbuild = subprocess.check_output([vswhere, '-latest', '-products', '*', '-requires',
        'Microsoft.Component.MSBuild', '-find', r'MSBuild\Current\Bin\MSBuild.exe'], text=True).splitlines()[0]
    server_command = [msbuild, str(ROOT / 'Server/Server.csproj'), '/t:Rebuild', '/p:Configuration=Debug',
        f'/p:OutDir={build / "bin"}\\', f'/p:CustomAfterMicrosoftCommonTargets={targets}',
        f'/p:BaseIntermediateOutputPath={build / "obj"}\\$(MSBuildProjectName)\\', '/v:minimal', '/nologo']
    commands = {'server': server_command}
    if rebuild_service:
        commands['service'] = [msbuild, str(ROOT / 'BotService/BotService.csproj'), '/t:Rebuild', '/p:Configuration=Debug',
            f'/p:OutDir={build / "service"}\\', f'/p:BaseIntermediateOutputPath={build / "service-obj"}\\$(MSBuildProjectName)\\',
            '/v:minimal', '/nologo']
    shared.write(output / 'build-command.json', commands)
    for name, command in commands.items():
        with (output / f'build-{name}.txt').open('wb') as log:
            subprocess.run(command, cwd=ROOT, stdout=log, stderr=subprocess.STDOUT, check=True, timeout=180)


def probe():
    ps = '''$p=[Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent();
@{admin=$p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator); host=$env:COMPUTERNAME;
os=[Environment]::OSVersion.Version.ToString(); processes=@(Get-Process Server,BotService,EtwTool -ErrorAction SilentlyContinue |
Select-Object Id,ProcessName,Path)} | ConvertTo-Json -Depth 4 -Compress'''
    return json.loads(subprocess.check_output(['powershell.exe', '-NoProfile', '-Command', ps], text=True, timeout=20))


def hashes(folder, files):
    return {str(p.relative_to(folder)): shared.digest(p) for p in files if p.is_file()}


def run_pair(build, evidence, item, binaries):
    assert not probe()['processes'], 'Conflicting process before fixture launch'
    root = Path(tempfile.mkdtemp(prefix='ZirconBotGameplayTests-')).resolve()
    marker = uuid.uuid4().hex
    (root / '.fixture').write_text(marker, encoding='utf8')
    for folder in ('bin', 'service'):
        shutil.copytree(build / folder, root / folder)
    dest = evidence / item['id']
    dest.mkdir()
    assert all(shared.digest(root / name)==value for name, value in binaries.items()), 'Copied binary drift'
    run = {**item, 'root': str(root), 'startUtc': shared.utc(), 'inputHashesVerified': True}
    env = {**os.environ, 'ZIRCON_BOT_TRACE_DIRECTORY': str(root / 'runtime-trace')}
    command = [str(root / 'bin/Server.exe'), str(root), marker, str(root / 'service/BotService.exe'), item['route']]
    try:
        with (dest / 'console.txt').open('wb') as log:
            with subprocess.Popen(command, cwd=root, env=env, stdout=log, stderr=subprocess.STDOUT,
                                  creationflags=subprocess.CREATE_NO_WINDOW) as proc:
                run['serverPid'] = proc.pid
                try:
                    run['exitCode'] = proc.wait(timeout=180)
                except (subprocess.TimeoutExpired, KeyboardInterrupt):
                    run['forcedCleanup'] = True
                    shared.stop_owned(root)
                    run['exitCode'] = proc.wait(timeout=10)
    finally:
        owned = [p for p in probe()['processes'] if p['Path'] and Path(p['Path']).resolve().is_relative_to(root)]
        run['leftoverProcesses'] = owned
        if owned:
            run['forcedCleanup'] = True
            shared.stop_owned(root)
        for pattern in ('pair-checks.json', 'ingress.jsonl', 'service/*.config', 'service-*.log',
                        'runtime-trace/*.jsonl', 'proxy-timeline-*.log', 'b-bots.json'):
            for source in root.glob(pattern):
                target = dest / source.relative_to(root)
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(source, target)
        checks = dest / 'pair-checks.json'
        run['outcome'] = json.loads(checks.read_text(encoding='utf8')) if checks.is_file() else None
        run['notes'] = {label: json.loads(body) for label, body in re.findall(r'^PAIR NOTE: (\S+) (.*)$',
            (dest / 'console.txt').read_text(encoding='utf-8-sig', errors='replace'), re.M)}
        run['endUtc'] = shared.utc()
        run['passed'] = run.get('exitCode')==0 and not run.get('forcedCleanup') and bool(run['outcome'] and run['outcome']['clean'])
        shared.write(dest / 'run.json', run)
        print(item['id'], [(c['name'], c['passed']) for c in (run['outcome'] or {}).get('checks', [])], flush=True)
    return run


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('baseline', type=Path)
    parser.add_argument('--rebuild-service', action='store_true', help='Freeze the repaired client; permit only the Equip repair inputs to differ.')
    args = parser.parse_args()
    base = args.baseline.resolve()
    baseline = json.loads(base.read_text(encoding='utf-8-sig'))
    evidence = base.parent.parent / (datetime.now().strftime('%Y%m%d-%H%M%S') + '-pairs-' + uuid.uuid4().hex[:8])
    evidence.mkdir()
    matrix = [{'id': f'{n+1:02d}-{route}', 'route': route} for n, route in enumerate(('direct','proxy','direct','proxy'))]
    build = Path(tempfile.mkdtemp(prefix='ZirconT204PairBuild-'))
    manifest = {'status': 'preflight', 'startedUtc': shared.utc(), 'buildRoot': str(build),
                'matrixDeclaredBeforeBuild': matrix, 'runs': [], 't205Executed': False,
                'limits': baseline['limits'], 'faultInjection': True,
                'gitHead': subprocess.check_output(['git','rev-parse','HEAD'], cwd=ROOT, text=True).strip(),
                'baselineManifest': {'path': str(base), **shared.digest(base)}}
    path = evidence / 'manifest.json'
    shared.write(path, manifest)
    print('EVIDENCE ' + str(evidence), flush=True)
    try:
        manifest['host'] = probe()
        assert not manifest['host']['processes'], 'Conflicting process outside fixture'
        gc_keys = [k for k in os.environ if k.upper().startswith(('COMPLUS_GC','DOTNET_GC'))]
        manifest['host']['gcOverrideNames'] = gc_keys
        assert not gc_keys, 'Unexpected GC override'
        manifest['etw'] = {'captured': False, 'reason': 'No administrator token for kernel ETW' if not manifest['host']['admin'] else 'Collector not configured'}
        inputs = {name: shared.digest(ROOT / name) for name in baseline['sources']}
        changed = {name: value for name,value in inputs.items() if baseline['sources'][name]!=value}
        assert set(changed)==(REPAIR_INPUTS if args.rebuild_service else set()), f'Unexpected baseline source delta: {list(changed)}'
        manifest['baselineSourceDelta'] = {name: {'before': baseline['sources'][name], 'after': value} for name,value in changed.items()}
        inputs.update({HARNESS: shared.digest(ROOT / HARNESS),
                       str(Path(__file__).resolve().relative_to(ROOT)): shared.digest(Path(__file__))})
        manifest['sourceHashes'] = inputs
        frozen = Path(baseline['buildRoot'])
        expected = baseline['frozenBuildFiles']
        assert all(shared.digest(frozen / name)==value for name,value in expected.items()), 'Baseline binary drift'
        build_fixture(build, evidence, args.rebuild_service)
        assert shared.digest(build / 'bin/Server.exe.config')==expected[str(Path('bin/Server.exe.config'))], 'Server GC configuration drift'
        if not args.rebuild_service:
            shutil.copytree(frozen / 'service', build / 'service')
        binaries = hashes(build, (p for folder in ('bin','service') for p in sorted((build / folder).rglob('*'))))
        assert binaries['service\\BotService.exe.config']==expected['service\\BotService.exe.config'], 'Service config drift'
        if args.rebuild_service:
            assert binaries['service\\BotService.exe']['sha256']!=expected['service\\BotService.exe']['sha256'], 'Expected repaired BotService'
        else:
            assert all(binaries.get(name)==value for name,value in expected.items() if Path(name).parts[0]=='service')
        manifest['serviceBuild'] = 'repaired' if args.rebuild_service else 'original'
        manifest['frozenServiceVerified'] = True
        manifest['fixtureBuildFiles'] = binaries
        manifest['status'] = 'running'
        shared.write(path, manifest)
        for item in matrix:
            print('BEGIN '+item['id'], flush=True)
            manifest['runs'].append(run_pair(build, evidence, item, binaries))
            shared.write(path, manifest)
        manifest['sourceHashesVerifiedAfterRuns'] = all(shared.digest(ROOT / name)==value for name,value in inputs.items())
        manifest['status'] = 'runs-completed'
    except Exception:
        manifest['status'] = 'incomplete'
        manifest['error'] = traceback.format_exc()
        print(manifest['error'], flush=True)
    finally:
        manifest['endUtc'] = shared.utc()
        manifest['finalIsolation'] = probe()
        manifest['evidenceFiles'] = hashes(evidence, (p for p in sorted(evidence.rglob('*')) if p!=path))
        shared.write(path, manifest)
        print(manifest['status']+': '+str(path), flush=True)
    return 0 if (manifest['status']=='runs-completed' and manifest['sourceHashesVerifiedAfterRuns'] and
                 not manifest['finalIsolation']['processes'] and all(run['passed'] for run in manifest['runs'])) else 1


if __name__=='__main__':
    raise SystemExit(main())
