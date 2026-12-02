#!/usr/bin/env python3
"""One preregistered full functional diagnostic with conditional external dumps."""
from __future__ import annotations
import argparse
from datetime import datetime
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import uuid
from xml.sax.saxutils import escape
import investigate_dummy_player_t20_snapshots as snap
import investigate_dummy_player_t20_startup as shared

ROOT=shared.ROOT
SELF='tools/analysis/investigate_dummy_player_t20_functional_snapshots.py'
ANALYZER='tools/analysis/summarize_dummy_player_t20_functional_snapshots.py'

def sources():
    return {**snap.sources(),**{p:shared.digest(ROOT/p) for p in [SELF,ANALYZER]}}

def replace(text,old,new):
    assert text.count(old)==1,(old,text.count(old))
    return text.replace(old,new)

def prepare(output,buildroot):
    directory=output/'instrumented-sources';directory.mkdir()
    tool=(snap.HERE/'SnapshotTool.cs').read_text(encoding='utf-8-sig')
    tool=replace(tool,'long start=Now(),previous=start;','long start=Now(),previous=start,validatedQpc=0;')
    tool=replace(tool,'target=Process.GetProcessById(pid);','target=Process.GetProcessById(pid);validatedQpc=Now();')
    tool=replace(tool,'bool phase=live?.Label.StartsWith', 'if(live==null && target!=null) live=new Live(-1,validatedQpc,target.Id,0,false,"before-first-live");\n                bool phase=live?.Label.StartsWith')
    tool=replace(tool,'double threshold=phase?4000:2000;','double threshold=live?.Label.StartsWith("wait-long-",StringComparison.Ordinal)==true?16000:phase?4000:2000;')
    tool=replace(tool,'phaseWaitTriggerMilliseconds=4000,maximumDumps=2','phaseWaitTriggerMilliseconds=4000,longWaitTriggerMilliseconds=16000,preLiveTriggerMilliseconds=2000,maximumDumps=2')
    toolpath=directory/'SnapshotTool.cs';toolpath.write_text(tool,encoding='utf-8')
    project=directory/'SnapshotTool.csproj';shutil.copyfile(snap.HERE/'SnapshotTool.csproj',project)
    shutil.copyfile(snap.HERE/'packages.lock.json',directory/'packages.lock.json')
    calibration=(snap.HERE/'SnapshotCalibration.cs').read_text(encoding='utf-8-sig')
    calibration=replace(calibration,'        LiveInitialization.Initialize(root);','        Thread.Sleep(6000); // Synthetic pre-publication delay, calibration only.\n        LiveInitialization.Initialize(root);')
    (directory/'SnapshotCalibration.cs').write_text(calibration,encoding='utf-8')
    text=(ROOT/'tests/dummy-player/GameplayTests.cs').read_text(encoding='utf-8-sig')
    begin='        BotRuntimeTrace.Event("fixture-until-begin", detail: description);'
    text=replace(text,begin,'        int waitId=++functionalWait;\n        bool startup=description.Contains("registers") || description.Contains("explicit run") || description.Contains("plan retries") || description.Contains("plan reenable") || description.Contains("plan can be explicitly");\n        string label=(startup?"wait-startup-":"wait-long-")+waitId;\n        long begin=Stopwatch.GetTimestamp(); bool passed=false;\n        LiveInitialization.Publish(label,false);\n        try {\n'+begin)
    end='        if (!done()) throw new Exception("Timeout: " + description + Environment.NewLine + service); Assert(true, description);'
    text=replace(text,end,end+'\n        passed=true;\n        } finally {\n            long finish=Stopwatch.GetTimestamp();\n            LiveInitialization.Publish("until-end-"+waitId,false);\n            functionalWaits.Add(new {id=waitId,label,description,beginQpc=begin,endQpc=finish,passed,thresholdMilliseconds=startup?4000:16000,servicePid=service==null?0:service.Process.Id});\n        }')
    text=replace(text,'    static void Until(Action pump,', '    static int functionalWait;\n    internal static readonly List<object> functionalWaits=new List<object>();\n    static void Until(Action pump,')
    sequence='Setup(); if(args.Length==3 || args[3]=="--functional-only") { Validation(); Assets(); BoundsAndRecovery(); TargetArrival(); Combat(); BrainPolicy(); EmptyHuntRecovery(); BatchPolicy(); DispatchPolicy(); BrainLoop(); world.Shutdown(); Processes(); } else world.Shutdown();'
    methods=['Setup','Validation','Assets','BoundsAndRecovery','TargetArrival','Combat','BrainPolicy','EmptyHuntRecovery','BatchPolicy','DispatchPolicy','BrainLoop']
    marked=lambda name:'LiveInitialization.Publish("section-'+name+'",false); '+name+'();'
    new=marked('Setup')+' if(args.Length==3 || args[3]=="--functional-only") { '+' '.join(marked(n) for n in methods[1:])+' world.Shutdown(); LiveInitialization.Publish("section-Processes",false); Processes(); } else world.Shutdown();'
    text=replace(text,sequence,new)
    # Label the original fixed pump/sleep loops so a completed Until is not
    # mistaken for an unexplained 2-second section stall. Loop bodies unchanged.
    lines=text.splitlines(); fixed=0
    for index,line in enumerate(lines):
        if any(line.rstrip().endswith('for(int n=0;n<'+str(count)+';n++) { pump(); Thread.Sleep(10); }') for count in [80,240,30]):
            fixed+=1
            lines[index]='                LiveInitialization.Publish("wait-long-fixed-'+str(fixed)+'",false); '+line.lstrip()+' LiveInitialization.Publish("section-Processes",false);'
    assert fixed==4
    text='\n'.join(lines)+'\n'
    fixture=directory/'GameplayTests.cs';fixture.write_text(text,encoding='utf-8')
    entry='using System;\nusing System.IO;\nusing System.Diagnostics;\nusing BotContracts;\ninternal static class T204FunctionalEntry {\n public static int Main(string[] args) {\n  if(args.Length!=4 || args[3]!="--functional-only") return 1;\n  string root=Path.GetFullPath(args[0]);\n  if(Path.GetDirectoryName(root)!=Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) || !Path.GetFileName(root).StartsWith("ZirconBotGameplayTests-") || !File.Exists(Path.Combine(root,".fixture")) || File.ReadAllText(Path.Combine(root,".fixture"))!=args[1]) return 1;\n  int code=1; LiveInitialization.Initialize(root);\n  try { code=GameplayTests.Main(args); return code; }\n  finally {\n   File.WriteAllText(Path.Combine(root,"functional-waits.json"),Protocol.Json().Serialize(new {qpcFrequency=Stopwatch.Frequency,exitCode=code,waits=GameplayTests.functionalWaits.ToArray()}));\n   LiveInitialization.Complete();\n  }\n }\n}\n'
    (directory/'FunctionalEntry.cs').write_text(entry,encoding='utf-8')
    return directory

def build_game(directory,buildroot,output):
    vswhere=Path(os.environ['ProgramFiles(x86)'])/'Microsoft Visual Studio/Installer/vswhere.exe'
    builder=subprocess.check_output([str(vswhere),'-latest','-products','*','-requires','Microsoft.Component.MSBuild','-find',r'MSBuild\Current\Bin\MSBuild.exe'],text=True).strip().splitlines()[0]
    files=[directory/'GameplayTests.cs',directory/'FunctionalEntry.cs',snap.HERE/'LiveInitialization.cs']+[ROOT/p for p in ['tests/dummy-player/InternalSessionTests.cs','tests/dummy-player/CombatLoadTests.cs','BotService/GameplayBrain.cs','BotService/GameplayDispatch.cs','BotService/PlanBatch.cs']]
    targets=buildroot/'Fixture.targets'
    targets.write_text('<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><PropertyGroup Condition="\'$(MSBuildProjectName)\' == \'Server\'"><StartupObject>T204FunctionalEntry</StartupObject><OutputType>Exe</OutputType></PropertyGroup><ItemGroup Condition="\'$(MSBuildProjectName)\' == \'Server\'">'+''.join('<Compile Include="'+escape(str(p))+'"/>' for p in files)+'</ItemGroup></Project>',encoding='utf-8')
    commands=[[builder,ROOT/'Server/Server.csproj','/t:Rebuild','/p:Configuration=Debug',f'/p:OutDir={buildroot / "bin"}\\',f'/p:CustomAfterMicrosoftCommonTargets={targets}',f'/p:BaseIntermediateOutputPath={buildroot / "obj"}\\$(MSBuildProjectName)\\','/v:minimal','/nologo'],[builder,ROOT/'BotService/BotService.csproj','/t:Rebuild',f'/p:OutDir={buildroot / "service"}\\',f'/p:BaseIntermediateOutputPath={buildroot / "service-obj"}\\$(MSBuildProjectName)\\','/v:minimal','/nologo']]
    result=[snap.run_command(c,output/f'build-{n}.txt') for n,c in enumerate(commands,1)]
    shutil.copyfile(targets,output/'Fixture.targets');return result

def main():
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--etw-preflight',type=Path,required=True);args=parser.parse_args()
    etw=json.loads(args.etw_preflight.read_text(encoding='utf-8-sig'))
    starts={r['tool']:r['exitCode'] for r in etw['records'] if r['tool'] in ['logman','wpr']}
    assert set(starts)=={'logman','wpr'} and all(v!=0 for v in starts.values())
    runid=datetime.now().strftime('%Y%m%d-%H%M%S')+'-'+uuid.uuid4().hex[:8]
    output=ROOT/'docs/design/evidence/t20.4-functional-snapshots'/runid;output.mkdir(parents=True)
    buildroot=Path(tempfile.mkdtemp(prefix='ZirconT204Functional-build-'))
    manifest={'schemaVersion':1,'kind':'T20.4-full-functional-conditional-snapshot','startUtc':shared.utc(),'sourceFiles':sources(),'gitHead':subprocess.check_output(['git','rev-parse','HEAD'],cwd=ROOT,text=True).strip(),'buildRoot':str(buildroot),'matrixDeclaredBeforeBuild':[{'id':'01-full-functional-trace-1','diagnostics':True,'mode':'--functional-only'}],'runs':[],'status':'preparing','gcMode':'Default','gcNoAffinitizeOverride':False,'phaseWaitMilliseconds':20000,'watchdogSeconds':180,'maximumDumpsPerProcess':2,'thresholdMilliseconds':{'preLive':2000,'section':2000,'startupWait':4000,'otherUntil':16000},'etwStatus':'Original failed preflight retained; no scheduler/CLR events.','limitations':['Capture can pause target; timings after capture are perturbed.','Before-first-live dump has no published main TID; calibration recovers a known managed frame only.','Only target Server stacks captured; BotService/proxy I/O waits need their own synchronized evidence.','RuntimeTrace and live observer enabled; one diagnostic run is not stability or capacity acceptance.'],'dac':{'path':str(snap.DAC),**shared.digest(snap.DAC)}}
    shared.write(output/'manifest.json',manifest);shutil.copyfile(args.etw_preflight,output/'etw-preflight.json')
    for rel in manifest['sourceFiles']:
        dest=output/'executed-sources'/rel;dest.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(ROOT/rel,dest)
    print('EVIDENCE '+str(output),flush=True)
    try:
        directory=prepare(output,buildroot)
        manifest['instrumentedSources']={str(p.relative_to(output)):shared.digest(p) for p in directory.iterdir() if p.is_file()}
        shared.write(output/'manifest.json',manifest)
        manifest['toolBuild']=snap.run_command(['dotnet','build',directory/'SnapshotTool.csproj','--configuration','Release','--output',buildroot/'tools','-p:RestoreLockedMode=true',f'-p:BaseIntermediateOutputPath={buildroot / "tool-obj"}/','--nologo','--verbosity','minimal'],output/'tool-build.txt')
        tool=buildroot/'tools/SnapshotTool.exe'
        root,marker=snap.fixture();(root/'bin').mkdir()
        compiler=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
        manifest['calibrationBuild']=snap.run_command([compiler,'/nologo','/target:exe','/platform:x64',f'/out:{root / "bin/Server.exe"}','/r:System.Web.Extensions.dll',snap.HERE/'LiveInitialization.cs',directory/'SnapshotCalibration.cs'],output/'calibration-build.txt')
        manifest['status']='calibrating';shared.write(output/'manifest.json',manifest)
        result=snap.execute(root,[root/'bin/Server.exe',root,marker],output/'calibration',tool);manifest['calibrationRun']=result
        assert result.get('exitCode')==0 and result.get('observerExitCode')==0 and not result.get('harnessError')
        manifest['calibrationAnalysis']=snap.analyze_dumps(output/'calibration',tool)
        events=[json.loads(l) for l in (output/'calibration/snapshots.jsonl').read_text().splitlines()]
        triggers=[e for e in events if e['stage']=='capture-begin'];assert [e['trigger']['Label'] for e in triggers]==['before-first-live','calibration-lock-wait']
        for capture,method in zip(triggers,['SnapshotCalibration.Run','WaitForCalibrationLock']):
            stacks=json.loads((output/'calibration'/capture['dump']).with_suffix('.stacks.json').read_text())
            assert any(method in (f.get('method') or '') for r in stacks['runtimes'] for t in r['threads'] for f in t['frames'])
        manifest['calibrationVerified']={'preLiveKnownMethodRecovered':True,'knownLockWaitRecovered':True,'schedulerOrClrSuspensionCalibrated':False}
        manifest['status']='building-game';shared.write(output/'manifest.json',manifest)
        manifest['builds']=build_game(directory,buildroot,output)
        root,marker=snap.fixture()
        for name in ['bin','service']:shutil.copytree(buildroot/name,root/name)
        for name in ['bots.example.json','bots.gameplay.example.json']:shutil.copyfile(ROOT/'BotService'/name,root/name)
        env=os.environ.copy();env['ZIRCON_BOT_TRACE_DIRECTORY']=str(root/'runtime-trace')
        manifest['status']='running';shared.write(output/'manifest.json',manifest)
        result=snap.execute(root,[root/'bin/Server.exe',root,marker,root/'service/BotService.exe','--functional-only'],output/'01-full-functional-trace-1',tool,env)
        for pattern in ['functional-waits.json','process-metrics.json']:
            for p in root.glob(pattern):shutil.copyfile(p,output/'01-full-functional-trace-1'/p.name)
        manifest['runs'].append({'id':'01-full-functional-trace-1',**result});shared.write(output/'manifest.json',manifest)
        manifest['dumpAnalyses']=snap.analyze_dumps(output/'01-full-functional-trace-1',tool)
        manifest['status']='finished' if result.get('exitCode')==0 and result.get('observerExitCode')==0 and not result.get('harnessError') else 'stopped-on-failure'
    except Exception as error:
        manifest['status']='incomplete';manifest['error']=repr(error);print('RETAINED FAILURE '+repr(error),flush=True)
    finally:
        manifest['endUtc']=shared.utc();manifest['sourcesUnchangedThroughoutMatrix']=manifest['sourceFiles']==sources()
        manifest['artifactDigests']={str(p.relative_to(output)):shared.digest(p) for p in sorted(output.rglob('*')) if p.is_file() and p.name!='manifest.json'}
        shared.write(output/'manifest.json',manifest)
    print('COMPLETE '+str(output/'manifest.json'),flush=True)
    return 0 if manifest['status']=='finished' else 1

if __name__=='__main__':raise SystemExit(main())
