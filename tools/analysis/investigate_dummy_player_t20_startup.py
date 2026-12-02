#!/usr/bin/env python3
"""T20.4 bounded startup matrix. Runs real game fixture + independent BotService.

This runner requires the saved local ETW preflight. An available collector must
be integrated before running: never silently omit ETW when it can be collected.
All builds finish before the serial 2x2x2 matrix. Existing evidence is immutable.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
import uuid
from datetime import datetime, timezone
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[2]
HERE = ROOT / 'tools/analysis/t20_4_startup'
EVIDENCE = ROOT / 'docs/design/evidence/t20.4-startup'
TIMEOUT = 180

def write(path, value):
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2)+'\n', encoding='utf-8')

def digest(path):
    return {'sha256':hashlib.sha256(path.read_bytes()).hexdigest(), 'bytes':path.stat().st_size}

def utc():
    return datetime.now(timezone.utc).isoformat()

def sources():
    tracked = subprocess.check_output(['git','ls-files','-z'],cwd=ROOT).decode().split('\0')
    files = {p for p in tracked if p and Path(p).suffix.lower() in {'.cs','.csproj','.config','.props','.targets'}}
    files.update(['tools/analysis/investigate_dummy_player_t20_startup.py',
                  'tools/analysis/t20_4_startup/StartupHarness.cs',
                  'diagnostics/Watch-BotRuntime.ps1'])
    return {p:digest(ROOT/p) for p in sorted(files) if (ROOT/p).is_file()}

def build(buildroot, output):
    vswhere = Path(os.environ['ProgramFiles(x86)'])/'Microsoft Visual Studio/Installer/vswhere.exe'
    builder = subprocess.check_output([str(vswhere),'-latest','-products','*','-requires','Microsoft.Component.MSBuild','-find',r'MSBuild\Current\Bin\MSBuild.exe'],text=True).strip().splitlines()[0]
    includes = ['tests/dummy-player/GameplayTests.cs','tests/dummy-player/InternalSessionTests.cs',
                'tests/dummy-player/CombatLoadTests.cs','BotService/GameplayBrain.cs',
                'BotService/GameplayDispatch.cs','BotService/PlanBatch.cs',
                'tools/analysis/t20_4_startup/StartupHarness.cs']
    targets = buildroot/'Fixture.targets'
    targets.write_text('<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><PropertyGroup Condition="\'$(MSBuildProjectName)\' == \'Server\'"><StartupObject>T204Entry</StartupObject><OutputType>Exe</OutputType></PropertyGroup><ItemGroup Condition="\'$(MSBuildProjectName)\' == \'Server\'">'+''.join('<Compile Include="'+escape(str(ROOT/p))+'"/>' for p in includes)+'</ItemGroup></Project>',encoding='utf-8')
    commands = [
        [builder,str(ROOT/'Server/Server.csproj'),'/t:Rebuild','/p:Configuration=Debug',f'/p:OutDir={buildroot / "bin"}\\',f'/p:CustomAfterMicrosoftCommonTargets={targets}',f'/p:BaseIntermediateOutputPath={buildroot / "obj"}\\$(MSBuildProjectName)\\','/v:minimal','/nologo'],
        [builder,str(ROOT/'BotService/BotService.csproj'),'/t:Rebuild',f'/p:OutDir={buildroot / "service"}\\',f'/p:BaseIntermediateOutputPath={buildroot / "service-obj"}\\$(MSBuildProjectName)\\','/v:minimal','/nologo']]
    records=[]
    for index,command in enumerate(commands):
        started=utc()
        with (output/f'build-{index+1}.txt').open('wb') as log:
            result=subprocess.run(command,cwd=ROOT,stdout=log,stderr=subprocess.STDOUT,timeout=180)
        records.append({'command':command,'startUtc':started,'endUtc':utc(),'exitCode':result.returncode})
        write(output/'build.json',records)
        if result.returncode: raise RuntimeError('Build failed; retained '+str(output))
    return records

def stop_owned(root):
    # Exact absolute fixture-root check. Never target user/server instances by name.
    resolved=root.resolve()
    if resolved.parent != Path(tempfile.gettempdir()).resolve() or not resolved.name.startswith('ZirconBotGameplayTests-') or not (resolved/'.fixture').is_file():
        raise RuntimeError('Refusing cleanup outside marked temporary fixture')
    env=os.environ.copy();env['ZIRCON_T204_CLEANUP_ROOT']=str(resolved)
    ps = "$r=[IO.Path]::GetFullPath($env:ZIRCON_T204_CLEANUP_ROOT).TrimEnd('\\')+'\\'; $owned=@(Get-Process Server,BotService -ErrorAction SilentlyContinue); foreach($p in $owned){try{$path=$p.Path}catch{continue}; if($path -and $path.StartsWith($r,[StringComparison]::OrdinalIgnoreCase)){Stop-Process -Id $p.Id -Force -ErrorAction Stop}}; exit 0"
    subprocess.run(['powershell.exe','-NoProfile','-Command',ps],env=env,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=15,check=True)

def run_one(buildroot, output, item):
    root=Path(tempfile.gettempdir())/('ZirconBotGameplayTests-'+uuid.uuid4().hex)
    root.mkdir()
    marker=uuid.uuid4().hex
    (root/'.fixture').write_text(marker,encoding='utf-8')
    for folder in ['bin','service']: shutil.copytree(buildroot/folder,root/folder)
    dest=output/item['id'];dest.mkdir()
    env=os.environ.copy();env.pop('ZIRCON_BOT_TRACE_DIRECTORY',None)
    if item['diagnostics']: env['ZIRCON_BOT_TRACE_DIRECTORY']=str(root/'runtime-trace')
    observer=None
    record={**item,'root':str(root),'startUtc':utc(),'timeoutSeconds':TIMEOUT,'etwAvailable':False}
    write(dest/'run.json',record)
    try:
        if item['diagnostics']:
            observer=subprocess.Popen(['powershell.exe','-NoProfile','-ExecutionPolicy','Bypass','-File',str(ROOT/'diagnostics/Watch-BotRuntime.ps1'),'-FixtureRoot',str(root),'-OutputPath',str(root/'observer.jsonl'),'-DurationSeconds','180'],stdout=(dest/'observer-console.txt').open('wb'),stderr=subprocess.STDOUT)
            deadline=time.monotonic()+15
            while not ((root/'observer.jsonl').exists() and (root/'observer.jsonl').stat().st_size>0):
                if observer.poll() is not None or time.monotonic()>deadline: raise RuntimeError('Observer did not become ready')
                time.sleep(.05)
            record['observerReadyUtc']=utc()
        command=[str(root/'bin/Server.exe'),str(root),marker,str(root/'service/BotService.exe'),item['route']]
        record['command']=command;record['fixtureLaunchUtc']=utc()
        start=time.monotonic()
        with (dest/'console.txt').open('wb') as log:
            try:
                result=subprocess.run(command,cwd=root,env=env,stdout=log,stderr=subprocess.STDOUT,timeout=TIMEOUT)
                record['exitCode']=result.returncode
            except subprocess.TimeoutExpired:
                record['exitCode']=None;record['watchdogExpired']=True
                stop_owned(root)
        record['wallMilliseconds']=(time.monotonic()-start)*1000
    except Exception as error:
        record['harnessError']=repr(error)
        stop_owned(root)
    finally:
        if observer:
            try: observer.wait(timeout=8)
            except subprocess.TimeoutExpired: observer.terminate();observer.wait(timeout=5);record['observerTerminatedAtBound']=True
            record['observerExitCode']=observer.returncode
        record['endUtc']=utc()
        files=[]
        for pattern in ['startup-phases.json','service-*.log','proxy-*.json','proxy-*.log','observer.jsonl','runtime-trace/*.jsonl']:
            for source in root.glob(pattern):
                target=dest/source.relative_to(root);target.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(source,target)
                files.append(str(target.relative_to(output)))
        for name in ['bin/Server.exe','bin/Server.exe.config','service/BotService.exe','service/BotService.exe.config']:
            source=root/name
            if source.exists(): record.setdefault('binariesAndConfigs',{})[name]=digest(source)
        record['artifacts']=files
        write(dest/'run.json',record)
    print(item['id']+' exit='+str(record.get('exitCode'))+' ms='+str(round(record.get('wallMilliseconds',0))),flush=True)
    return record

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--etw-preflight',type=Path,required=True)
    args=parser.parse_args()
    preflight=json.loads(args.etw_preflight.read_text(encoding='utf-8-sig'))
    starts={r['tool']:r['exitCode'] for r in preflight['records'] if r['tool'] in ['logman','wpr']}
    if set(starts)!={'logman','wpr'} or any(c==0 for c in starts.values()):
        raise RuntimeError('Requires confirmed unavailable ETW collectors; integrate available collector before this matrix')
    runid=datetime.now().strftime('%Y%m%d-%H%M%S')+'-'+uuid.uuid4().hex[:8]
    output=EVIDENCE/runid;output.mkdir(parents=True)
    shutil.copyfile(args.etw_preflight,output/'etw-preflight.json')
    for rel in ['tools/analysis/investigate_dummy_player_t20_startup.py','tools/analysis/t20_4_startup/StartupHarness.cs','diagnostics/Watch-BotRuntime.ps1','diagnostics/BotRuntimeTrace.cs']:
        target=output/'executed-sources'/rel;target.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(ROOT/rel,target)
    buildroot=Path(tempfile.mkdtemp(prefix='ZirconT204-build-'))
    # Fixed before building/running. Two rounds reverse cell order to expose drift.
    matrix=[]
    cells=[('proxy',False),('direct',False),('proxy',True),('direct',True)]
    for repeat in range(1,3):
        for route,diag in cells if repeat==1 else reversed(cells):
            matrix.append({'id':f'{len(matrix)+1:02d}-{route}-diag-{int(diag)}','repeat':repeat,'route':route,'diagnostics':diag})
    manifest={'schemaVersion':1,'kind':'T20.4-startup-diagnostic-not-capacity','startUtc':utc(),'gitHead':subprocess.check_output(['git','rev-parse','HEAD'],cwd=ROOT,text=True).strip(),'sourceFiles':sources(),'buildRoot':str(buildroot),'matrixDeclaredBeforeExecution':matrix,'gcMode':'Default','gcNoAffinitizeOverride':False,'phaseWaitMilliseconds':20000,'faultInjection':False,'runtimeTraceAndExternalObserverEnabledTogether':True,'etwStatus':'unavailable: preflight failures retained','limitations':['No CLR suspend/restart events, scheduler events, or external stacks; no root-cause proof from missing GC increments.','Focused startup transitions; does not replace full functional/Busy/lost-response suite or capacity acceptance.','Minimum common phase timing remains enabled in both diagnostic groups.'],'runs':[]}
    write(output/'manifest.json',manifest)
    print('EVIDENCE '+str(output),flush=True)
    manifest['builds']=build(buildroot,output)
    write(output/'manifest.json',manifest)
    for item in matrix:
        manifest['runs'].append(run_one(buildroot,output,item))
        write(output/'manifest.json',manifest)
    manifest['endUtc']=utc()
    manifest['sourcesUnchangedThroughoutMatrix']=manifest['sourceFiles']==sources()
    manifest['artifactDigests']={str(p.relative_to(output)):digest(p) for p in sorted(output.rglob('*')) if p.is_file() and p.name!='manifest.json'}
    write(output/'manifest.json',manifest)
    print('COMPLETE '+str(output/'manifest.json'),flush=True)
    return 0

if __name__=='__main__':
    raise SystemExit(main())