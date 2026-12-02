#!/usr/bin/env python3
"""Offline scheduler export for the frozen T20.4 GC pauses; never starts a game."""
from datetime import datetime
import json
from pathlib import Path
import shutil
import tempfile
import uuid
import investigate_dummy_player_t20_startup as shared
import investigate_dummy_player_t20_snapshots as snap
import summarize_dummy_player_t20_etw as summary
ROOT=shared.ROOT

def main():
 data=summary.summarize()
 dest=ROOT/'docs/design/evidence/t20.4-etw-scheduler'/(datetime.now().strftime('%Y%m%d-%H%M%S')+'-'+uuid.uuid4().hex[:8]);dest.mkdir(parents=True)
 build=Path(tempfile.mkdtemp(prefix='ZirconT204Scheduler-build-'));source=build/'source';source.mkdir();tool=build/'tool'
 sources={'EtwTool.cs':'tools/analysis/t20_4_etw/SchedulerDecode.cs','EtwTool.csproj':'tools/analysis/t20_4_etw/EtwTool.csproj','packages.lock.json':'tools/analysis/t20_4_etw/packages.lock.json'}
 manifest={'kind':'T20.4-offline-scheduler-export','status':'building','sources':{},'inputs':[]}
 for name,rel in sources.items():
  shutil.copyfile(ROOT/rel,source/name);(dest/'executed-sources').mkdir(exist_ok=True);shutil.copyfile(ROOT/rel,dest/'executed-sources'/name);manifest['sources'][name]={'path':rel,**shared.digest(ROOT/rel)}
 manifest['build']=snap.run_command(['dotnet','build',source/'EtwTool.csproj','-c','Release','-o',tool,'-p:RestoreLockedMode=true','--nologo','--verbosity','minimal'],dest/'build.txt')
 for i,attempt in enumerate(data['attempts']):
  for j,run in enumerate(attempt['runs']):
   if not run['longPauses']:continue
   slot=dest/f'{i+1:02d}-{j+1:02d}';slot.mkdir()
   windows=[{'beginQpc':p['pause']['beginQpc'],'endQpc':p['pause']['endQpc']} for p in run['longPauses']];shared.write(slot/'windows.json',windows)
   trace=ROOT/run['capture']/'trace.etl';base=ROOT/attempt['manifest'];entry={'manifest':{'path':str(base.relative_to(ROOT)),**shared.digest(base)},'trace':{'path':str(trace.relative_to(ROOT)),**shared.digest(trace)},'runId':run['run']['id'],'directory':str(slot.relative_to(dest)),'windows':windows}
   entry['decode']=snap.run_command([tool/'EtwTool.exe',trace,slot/'windows.json',slot/'switches.jsonl'],slot/'decode.txt',timeout=90);manifest['inputs'].append(entry)
 manifest['status']='complete';manifest['artifacts']={str(p.relative_to(dest)):shared.digest(p) for p in sorted(dest.rglob('*')) if p.is_file()}
 shared.write(dest/'manifest.json',manifest);print('EXPORTED '+str(dest/'manifest.json'))
if __name__=='__main__':main()
