#!/usr/bin/env python3
"""Resolve only observed Microsoft OS/CLR blocking-stack modules offline."""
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
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--manifest',type=Path,required=True);p.add_argument('--slot',required=True);p.add_argument('--tool-manifest',type=Path,required=True);a=p.parse_args()
    original=a.manifest.resolve();m=etw.read(original);tools=etw.read(a.tool_manifest.resolve());source=original.parent/a.slot
    assert source.parent==original.parent and source.is_dir()
    toolroot=Path(tools['toolRoot'])
    for rel,expected in tools['toolDigests'].items():assert shared.digest(toolroot/rel)==expected
    output=ROOT/'docs/design/evidence/t20.4-wait-symbols'/(datetime.now().strftime('%Y%m%d-%H%M%S')+'-'+uuid.uuid4().hex[:8]);output.mkdir(parents=True)
    manifest={'kind':'T20.4-offline-wait-symbols','startUtc':shared.utc(),'status':'exporting','gameLaunched':False,
              'originalManifest':{'path':str(original.relative_to(ROOT)),**shared.digest(original)},
              'toolManifest':{'path':str(a.tool_manifest.resolve().relative_to(ROOT)),**shared.digest(a.tool_manifest.resolve())},
              'slot':a.slot,'sourceArtifacts':{},'script':{'path':str(Path(__file__).resolve().relative_to(ROOT)),**shared.digest(Path(__file__))}}
    shared.write(output/'manifest.json',manifest);print('EXPORT '+str(output),flush=True)
    try:
        for name in ['trace.etl','trace.etlx','targets.json']:
            assert shared.digest(source/name)==m['artifactDigests'][str((source/name).relative_to(original.parent))]
            manifest['sourceArtifacts'][name]=shared.digest(source/name)
            shutil.copy2(source/name,output/name)
        manifest['result']=snap.run_command([toolroot/'etw/EtwTool.exe','symbols',output,output/'targets.json'],output/'symbols-console.txt',timeout=240)
        manifest['status']='complete'
    except Exception as error:manifest['status']='incomplete';manifest['error']=repr(error)
    finally:
        manifest['endUtc']=shared.utc()
        manifest['artifactDigests']={str(f.relative_to(output)):shared.digest(f) for f in output.rglob('*') if f.is_file() and f.name!='manifest.json'}
        shared.write(output/'manifest.json',manifest)
    print(manifest['status']+' '+str(output/'manifest.json'),flush=True)
    return 0 if manifest['status']=='complete' else 1
if __name__=='__main__':raise SystemExit(main())
