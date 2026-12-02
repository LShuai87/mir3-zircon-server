#!/usr/bin/env python3
"""T20.4 initialization substages in temporary source copies; fixed four-run diagnostic."""
from __future__ import annotations
import argparse
from datetime import datetime
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
import uuid
from xml.sax.saxutils import escape
import investigate_dummy_player_t20_startup as shared

ROOT=shared.ROOT
HERE=ROOT/'tools/analysis/t20_4_startup'
FILES=['tools/analysis/investigate_dummy_player_t20_initialization.py','tools/analysis/t20_4_startup/InitializationTiming.cs','tools/analysis/t20_4_startup/Watch-StartupInitialization.ps1']

def replace_once(text, old, new):
    assert text.count(old)==1, f'Instrumentation anchor changed: {old}'
    return text.replace(old,new)

def instrument(buildroot, output, checkpoint_detail=False):
    patches={
        'tests/dummy-player/GameplayTests.cs':[
            ('InternalSessionTests.Initialize(root);', 'InitializationTiming.Mark("internal-initialize-begin"); InternalSessionTests.Initialize(root); InitializationTiming.Mark("internal-initialize-end");'),
            ('        var pre=manager.Execute(new Request{Operation="Preflight",Configuration=configuration},true);', '        InitializationTiming.Mark("management-preflight-begin"); var pre=manager.Execute(new Request{Operation="Preflight",Configuration=configuration},true);'),
            ('        character=SEnvir.BotCharacterInfoList.Binding.Single(b=>b.InstanceKey=="alpha").Character;', '        InitializationTiming.Mark("management-provision-end"); character=SEnvir.BotCharacterInfoList.Binding.Single(b=>b.InstanceKey=="alpha").Character;'),
            ('            Process.Start(); Process.BeginOutputReadLine(); Process.BeginErrorReadLine();', '            InitializationTiming.Mark("service-process-start-begin"); Process.Start(); InitializationTiming.Mark("service-process-start-end"); Process.BeginOutputReadLine(); Process.BeginErrorReadLine(); InitializationTiming.Mark("service-output-readers-ready");')],
        'tests/dummy-player/InternalSessionTests.cs':[
            ('        database = new Session(SessionMode.Both,', '        InitializationTiming.Mark("database-session-begin"); database = new Session(SessionMode.Both,'),
            ('        var get = typeof(Session).GetMethods()', '        InitializationTiming.Mark("database-session-end"); var get = typeof(Session).GetMethods()'),
            ('        Config.BotServiceId = "fixture";\n        SEnvir.Now = origin;', '        InitializationTiming.Mark("database-collections-end"); Config.BotServiceId = "fixture";\n        SEnvir.Now = origin;'),
            ('        File.WriteAllBytes(Config.MapPath + "fixture.map", terrain);', '        InitializationTiming.Mark("terrain-write-begin"); File.WriteAllBytes(Config.MapPath + "fixture.map", terrain); InitializationTiming.Mark("terrain-write-end");'),
            ('        map = new Map(info); map.Load(); SEnvir.Maps.Add(info, map);', '        InitializationTiming.Mark("map-load-begin"); map = new Map(info); map.Load(); SEnvir.Maps.Add(info, map); InitializationTiming.Mark("map-load-end");')],
        'tools/analysis/t20_4_startup/StartupHarness.cs':[
            ('            fixtureValidated=true;', '            fixtureValidated=true; InitializationTiming.Mark("fixture-validated");'),
            ('            Setup(); world.Shutdown();', '            InitializationTiming.Mark("setup-begin"); Setup(); InitializationTiming.Mark("setup-end"); world.Shutdown(); InitializationTiming.Mark("old-world-shutdown-end");'),
            ('            var timer=Stopwatch.StartNew();', '            InitializationTiming.Mark("configuration-write-end"); var timer=Stopwatch.StartNew();'),
            ('            using(var gateway=new BotGateway(', '            InitializationTiming.Mark("new-coordinator-ready"); using(var gateway=new BotGateway('),
            ('                gateway.Start();', '                InitializationTiming.Mark("gateway-proxy-constructed"); gateway.Start(); InitializationTiming.Mark("gateway-started");'),
            ('                    Console.WriteLine("STARTUP SERVICE PID: "+service.Process.Id);', '                    InitializationTiming.Mark("service-created"); Console.WriteLine("STARTUP SERVICE PID: "+service.Process.Id);'),
            ('                    StartupWait(pump,()=>service.Has("Registered:"),"register",service);', '                    InitializationTiming.Mark("register-wait-begin"); StartupWait(pump,()=>service.Has("Registered:"),"register",service); InitializationTiming.Mark("register-wait-end");')]
    }
    if checkpoint_detail:
        patches['tests/dummy-player/GameplayTests.cs'].extend([
            ('\n        manager=new BotManagement(policy,SEnvir.BotCheckpoint);', '\n        manager=new BotManagement(policy,InitializationTiming.Checkpoint);'),
            ('Assert(pre.Code==Codes.Ok,"gameplay config validates real maps/NPC/goods: "+pre.Message);', 'Assert(pre.Code==Codes.Ok,"gameplay config validates real maps/NPC/goods: "+pre.Message); InitializationTiming.Mark("management-preflight-end");'),
            ('Assert(active.Code==Codes.Ok,"gameplay config activated");', 'Assert(active.Code==Codes.Ok,"gameplay config activated"); InitializationTiming.Mark("management-activation-end");'),
            ('        foreach(var i in configuration.Instances) Assert(manager.Execute(new Request{Operation="Provision",InstanceKey=i.Key,ProvisioningRequestId=i.ProvisioningRequestId,ConfigurationDigest=active.ConfigurationDigest},true).Code==Codes.Ok,"provision "+i.Key);', '        foreach(var i in configuration.Instances) { InitializationTiming.Mark("provision-"+i.Key+"-begin"); Assert(manager.Execute(new Request{Operation="Provision",InstanceKey=i.Key,ProvisioningRequestId=i.ProvisioningRequestId,ConfigurationDigest=active.ConfigurationDigest},true).Code==Codes.Ok,"provision "+i.Key); InitializationTiming.Mark("provision-"+i.Key+"-end"); }')])
    copies={}
    for rel,changes in patches.items():
        text=(ROOT/rel).read_text(encoding='utf-8-sig')
        for old,new in changes: text=replace_once(text,old,new)
        target=output/'instrumented-sources'/rel
        target.parent.mkdir(parents=True,exist_ok=True);target.write_text(text,encoding='utf-8')
        copies[rel]=target
    return copies

def build(buildroot, output, copies):
    vswhere=Path(os.environ['ProgramFiles(x86)'])/'Microsoft Visual Studio/Installer/vswhere.exe'
    builder=subprocess.check_output([str(vswhere),'-latest','-products','*','-requires','Microsoft.Component.MSBuild','-find',r'MSBuild\Current\Bin\MSBuild.exe'],text=True).strip().splitlines()[0]
    includes=['tests/dummy-player/GameplayTests.cs','tests/dummy-player/InternalSessionTests.cs','tests/dummy-player/CombatLoadTests.cs','BotService/GameplayBrain.cs','BotService/GameplayDispatch.cs','BotService/PlanBatch.cs','tools/analysis/t20_4_startup/StartupHarness.cs','tools/analysis/t20_4_startup/InitializationTiming.cs']
    targets=buildroot/'Fixture.targets'
    targets.write_text('<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><PropertyGroup Condition="\'$(MSBuildProjectName)\' == \'Server\'"><StartupObject>T204InitialEntry</StartupObject><OutputType>Exe</OutputType></PropertyGroup><ItemGroup Condition="\'$(MSBuildProjectName)\' == \'Server\'">'+''.join('<Compile Include="'+escape(str(copies.get(p,ROOT/p)))+'"/>' for p in includes)+'</ItemGroup></Project>',encoding='utf-8')
    commands=[
        [builder,str(ROOT/'Server/Server.csproj'),'/t:Rebuild','/p:Configuration=Debug',f'/p:OutDir={buildroot / "bin"}\\',f'/p:CustomAfterMicrosoftCommonTargets={targets}',f'/p:BaseIntermediateOutputPath={buildroot / "obj"}\\$(MSBuildProjectName)\\','/v:minimal','/nologo'],
        [builder,str(ROOT/'BotService/BotService.csproj'),'/t:Rebuild',f'/p:OutDir={buildroot / "service"}\\',f'/p:BaseIntermediateOutputPath={buildroot / "service-obj"}\\$(MSBuildProjectName)\\','/v:minimal','/nologo']]
    records=[]
    for n,command in enumerate(commands,1):
        start=shared.utc()
        with (output/f'build-{n}.txt').open('wb') as log: result=subprocess.run(command,cwd=ROOT,stdout=log,stderr=subprocess.STDOUT,timeout=180)
        records.append({'command':command,'startUtc':start,'endUtc':shared.utc(),'exitCode':result.returncode})
        shared.write(output/'build.json',records)
        if result.returncode: raise RuntimeError('Build failed; original logs retained')
    shutil.copyfile(targets,output/'Fixture.targets')
    return records

def run_one(buildroot,output,item):
    root=Path(tempfile.gettempdir())/('ZirconBotGameplayTests-'+uuid.uuid4().hex);root.mkdir()
    marker=uuid.uuid4().hex;(root/'.fixture').write_text(marker,encoding='utf-8')
    for name in ['bin','service']:shutil.copytree(buildroot/name,root/name)
    dest=output/item['id'];dest.mkdir();observer=None;observer_log=None
    record={**item,'root':str(root),'startUtc':shared.utc(),'timeoutSeconds':180,'watchdogExpired':False}
    env=os.environ.copy();env.pop('ZIRCON_BOT_TRACE_DIRECTORY',None)
    if item['diagnostics']:env['ZIRCON_BOT_TRACE_DIRECTORY']=str(root/'runtime-trace')
    shared.write(dest/'run.json',record)
    try:
        if item['diagnostics']:
            observer_log=(dest/'observer-console.txt').open('wb')
            observer=subprocess.Popen(['powershell.exe','-NoProfile','-ExecutionPolicy','Bypass','-File',str(HERE/'Watch-StartupInitialization.ps1'),'-FixtureRoot',str(root),'-OutputPath',str(root/'observer.jsonl')],stdout=observer_log,stderr=subprocess.STDOUT)
            deadline=time.monotonic()+30
            while not ((root/'observer.jsonl').exists() and (root/'observer.jsonl').stat().st_size>0):
                if observer.poll() is not None or time.monotonic()>deadline:raise RuntimeError('Warmed observer readiness failed')
                time.sleep(.05)
            record['observerReadyUtc']=shared.utc()
        record['command']=[str(root/'bin/Server.exe'),str(root),marker,str(root/'service/BotService.exe'),item['route']]
        record['fixtureLaunchUtc']=shared.utc();start=time.monotonic()
        with (dest/'console.txt').open('wb') as log:
            try:
                result=subprocess.run(record['command'],cwd=root,env=env,stdout=log,stderr=subprocess.STDOUT,timeout=180)
                record['exitCode']=result.returncode
            except subprocess.TimeoutExpired:
                record['exitCode']=None;record['watchdogExpired']=True;shared.stop_owned(root)
        record['wallMilliseconds']=(time.monotonic()-start)*1000
    except Exception as error:
        record['harnessError']=repr(error);shared.stop_owned(root)
    finally:
        if observer:
            try:observer.wait(timeout=8)
            except subprocess.TimeoutExpired:observer.terminate();observer.wait(timeout=5);record['observerTerminatedAtBound']=True
            record['observerExitCode']=observer.returncode
        if observer_log:observer_log.close()
        for pattern in ['startup-phases.json','initialization-timings.json','service-*.log','proxy-*.json','proxy-*.log','observer.jsonl','runtime-trace/*.jsonl']:
            for source in root.glob(pattern):
                target=dest/source.relative_to(root);target.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(source,target)
        for name in ['bin/Server.exe','bin/Server.exe.config','service/BotService.exe','service/BotService.exe.config']:
            source=root/name
            if source.exists():
                record.setdefault('binariesAndConfigs',{})[name]=shared.digest(source)
                if name.endswith('.config'):
                    target=dest/'configs'/name;target.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(source,target)
        record['endUtc']=shared.utc();shared.write(dest/'run.json',record)
    print(item['id']+' exit='+str(record.get('exitCode'))+' ms='+str(round(record.get('wallMilliseconds',0))),flush=True)
    return record

def source_hashes():
    return {**shared.sources(),**{p:shared.digest(ROOT/p) for p in FILES}}

def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--etw-preflight',type=Path,required=True);parser.add_argument('--checkpoint-detail',action='store_true');args=parser.parse_args()
    preflight=json.loads(args.etw_preflight.read_text(encoding='utf-8-sig'))
    starts={r['tool']:r['exitCode'] for r in preflight['records'] if r['tool'] in ['logman','wpr']}
    if set(starts)!={'logman','wpr'} or any(c==0 for c in starts.values()):raise RuntimeError('Integrate and calibrate any available ETW before continuing')
    runid=datetime.now().strftime('%Y%m%d-%H%M%S')+'-'+uuid.uuid4().hex[:8]
    output=ROOT/'docs/design/evidence/t20.4-initialization'/runid;output.mkdir(parents=True)
    shutil.copyfile(args.etw_preflight,output/'etw-preflight.json')
    buildroot=Path(tempfile.gettempdir())/('ZirconT204Init-build-'+uuid.uuid4().hex);buildroot.mkdir()
    cells=[('proxy',True),('proxy',False)] if args.checkpoint_detail else [('direct',True),('proxy',True),('proxy',False),('direct',False)]
    matrix=[{'id':f'{n:02d}-{route}-diag-{int(diag)}','route':route,'diagnostics':diag} for n,(route,diag) in enumerate(cells,1)]
    manifest={'schemaVersion':1,'kind':'T20.4-initialization-substage-diagnostic-not-capacity','gitHead':subprocess.check_output(['git','rev-parse','HEAD'],cwd=ROOT,text=True).strip(),'startUtc':shared.utc(),'buildRoot':str(buildroot),'sourceFiles':source_hashes(),'matrixDeclaredBeforeBuild':matrix,'runs':[],'phaseWaitMilliseconds':20000,'watchdogSeconds':180,'gcMode':'Default','gcNoAffinitizeOverride':False,'etwStatus':'Previously confirmed unavailable in this session; original preflight copied, no event collection or calibration.','limitations':['All groups include common initialization timing; this is a new fixture identity, not a repeated acceptance sample.','Warmed observer uses non-atomic snapshots with per-process read brackets; no suspend, scheduling events or stacks.','No historical root cause proven by passing attempts or GC counter absence.'],'stopOnFirstFailure':True,'checkpointDetail':args.checkpoint_detail}
    shared.write(output/'manifest.json',manifest)
    for rel in manifest['sourceFiles']:
        dest=output/'executed-sources'/rel;dest.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(ROOT/rel,dest)
    copies=instrument(buildroot,output,args.checkpoint_detail)
    manifest['instrumentedSources']={str(p.relative_to(output)):shared.digest(p) for p in copies.values()}
    shared.write(output/'manifest.json',manifest);print('EVIDENCE '+str(output),flush=True)
    manifest['builds']=build(buildroot,output,copies);shared.write(output/'manifest.json',manifest)
    for item in matrix:
        result=run_one(buildroot,output,item);manifest['runs'].append(result);shared.write(output/'manifest.json',manifest)
        if result.get('exitCode')!=0 or result.get('harnessError') or result.get('watchdogExpired'):break
    manifest['endUtc']=shared.utc();manifest['sourcesUnchangedThroughoutMatrix']=manifest['sourceFiles']==source_hashes()
    manifest['buildOutputDigests']={str(p.relative_to(buildroot)):shared.digest(p) for p in sorted(buildroot.rglob('*')) if p.is_file() and p.suffix in {'.exe','.dll','.config'}}
    manifest['artifactDigests']={str(p.relative_to(output)):shared.digest(p) for p in sorted(output.rglob('*')) if p.is_file() and p.name!='manifest.json'}
    shared.write(output/'manifest.json',manifest);print('COMPLETE '+str(output/'manifest.json'),flush=True)
    return 0 if len(manifest['runs'])==len(matrix) and all(r.get('exitCode')==0 for r in manifest['runs']) else 1

if __name__=='__main__':raise SystemExit(main())
