#!/usr/bin/env python3
"""Recover a sealed ETW export offline; never changes the captured attempt."""
from __future__ import annotations
import argparse
from datetime import datetime
from pathlib import Path
import shutil
import uuid
import investigate_dummy_player_t20_etw as etw
import investigate_dummy_player_t20_startup as shared
import investigate_dummy_player_t20_snapshots as snap

ROOT=shared.ROOT

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--manifest',type=Path,required=True)
    p.add_argument('--slot',required=True)
    a=p.parse_args();original=a.manifest.resolve();m=etw.read(original);source=original.parent/a.slot
    assert source.parent==original.parent and source.is_dir()
    assert m['status']=='incomplete' and 'TimeoutExpired' in m['error']
    toolroot=Path(m['toolRoot'])
    for rel,expected in m['toolDigests'].items():assert shared.digest(toolroot/rel)==expected
    output=ROOT/'docs/design/evidence/t20.4-wait-decode-recovery'/(datetime.now().strftime('%Y%m%d-%H%M%S')+'-'+uuid.uuid4().hex[:8]);output.mkdir(parents=True)
    manifest={'kind':'T20.4-offline-wait-decode-recovery','startUtc':shared.utc(),'status':'exporting','gameLaunched':False,
              'originalManifest':{'path':str(original.relative_to(ROOT)),**shared.digest(original)},
              'slot':a.slot,'sourceArtifacts':{},'script':{'path':str(Path(__file__).resolve().relative_to(ROOT)),**shared.digest(Path(__file__))}}
    shared.write(output/'manifest.json',manifest);print('RECOVERY '+str(output),flush=True)
    shutil.copyfile(Path(__file__),output/'executed-script.py')
    try:
        for name in ['trace.etl','targets.json','ready.json','capture.json']:
            assert shared.digest(source/name)==m['artifactDigests'][str((source/name).relative_to(original.parent))]
            manifest['sourceArtifacts'][name]=shared.digest(source/name)
            shutil.copy2(source/name,output/name)
        for mode,seconds in [('decode',600),('stacks',300),('symbols',300)]:
            print('OFFLINE '+mode,flush=True)
            manifest[mode]=snap.run_command([toolroot/'etw/EtwTool.exe',mode,output,output/'targets.json'],output/(mode+'-console.txt'),timeout=seconds)
            assert manifest[mode]['exitCode']==0,(mode,manifest[mode])
            shared.write(output/'manifest.json',manifest)
        manifest['status']='complete'
    except Exception as error:manifest['status']='incomplete';manifest['error']=repr(error)
    finally:
        manifest['endUtc']=shared.utc()
        manifest['artifactDigests']={str(f.relative_to(output)):shared.digest(f) for f in output.rglob('*') if f.is_file() and f.name!='manifest.json'}
        shared.write(output/'manifest.json',manifest)
    print(manifest['status']+' '+str(output/'manifest.json'),flush=True)
    return 0 if manifest['status']=='complete' else 1
if __name__=='__main__':raise SystemExit(main())
