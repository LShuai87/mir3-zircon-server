#!/usr/bin/env python3
"""Recover only missing ETW cells against the original frozen matrix build."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time
import traceback
from datetime import datetime
import investigate_dummy_player_t20_startup as shared
import investigate_dummy_player_t20_etw as etw
import retest_dummy_player_t20_recovery as matrix

base = Path(sys.argv[1]).resolve()
original = etw.read(base)
output = base.parent.parent / (datetime.now().strftime('%Y%m%d-%H%M%S') + '-etw-recovery')
output.mkdir()
trace = output / 'etw'
build = Path(original['buildRoot'])
exe = build / 'etw/EtwTool.exe'
items = [r for r in original['matrixDeclaredBeforeBuild'] if r['diagnostics']]
manifest = {'status':'preflight', 'baseManifest':{'path':str(base), **shared.digest(base)}, 'startUtc':shared.utc(),
            'matrixDeclaredBeforeExecution':items,'frozenBuildFiles':original['frozenBuildFiles'], 'runs':[],
            'limits':original['limits'], 'sourceHashes':{str(Path(__file__)):shared.digest(Path(__file__)),
            str(Path(matrix.__file__)):shared.digest(Path(matrix.__file__))}}
path = output/'manifest.json'
shared.write(path,manifest)
print('EVIDENCE '+str(output),flush=True)
launcher = None
try:
    assert all(shared.digest(build/rel)==value for rel,value in original['frozenBuildFiles'].items()), 'Frozen build drift'
    for directory in [trace,trace/'calibration',*[trace/r['capture'] for r in items]]:
        directory.mkdir(exist_ok=True)
        (directory/'.t204-etw').touch()
    shared.write(trace/'repetitions.json',len(items))
    env={**os.environ,'ZIRCON_T204_ETW_TOOL':str(exe),'ZIRCON_T204_ETW_DIR':str(trace)}
    ps='$ErrorActionPreference="Stop"; $p=Start-Process -FilePath $env:ZIRCON_T204_ETW_TOOL -ArgumentList @("sequence", ("`""+$env:ZIRCON_T204_ETW_DIR+"`"")) -Verb RunAs -WindowStyle Hidden -PassThru; $p.Id'
    with (output/'collector-launch.txt').open('wb') as log:
        launcher=subprocess.Popen(['powershell.exe','-NoProfile','-Command',ps],env=env,stdout=log,stderr=subprocess.STDOUT,creationflags=subprocess.CREATE_NO_WINDOW)
        limit=time.monotonic()+150
        print('Waiting for ETW collector UAC, bounded at 150 seconds',flush=True)
        while launcher.poll() is None and time.monotonic()<limit:
            time.sleep(.25)
        if launcher.poll() is None:
            launcher.terminate()
            launcher.wait(timeout=5)
            raise TimeoutError('Collector UAC/launch did not complete within 150 seconds')
    assert launcher.returncode==0, 'Collector launch error'
    manifest['calibration']=matrix.calibrate(exe,build,trace/'calibration')
    manifest['status']='running'
    shared.write(path,manifest)
    print('Calibrated; recovering four ETW cells on frozen build',flush=True)
    for item in items:
        capture=trace/item['capture']
        (trace/(item['capture']+'-authorized')).touch()
        etw.wait_file(capture/'ready.json',25)
        try:
            run=matrix.run_one(build,output,item,original['frozenBuildFiles'])
            manifest['runs'].append(run)
        finally:
            capture_result=etw.stop_capture(capture)
        run['etwCapture']=capture_result
        shared.write(path,manifest)
    for run in manifest['runs']:
        capture=trace/run['capture']
        matrix.decode(exe,capture,[run['serverPid'],run['servicePid']])
        run['etwDecoded']=True
        shared.write(path,manifest)
    manifest['status']='captured-awaiting-analysis'
except Exception:
    manifest['status']='incomplete'
    manifest['error']=traceback.format_exc()
finally:
    (trace/'cancel').touch()
    for directory in [trace/'calibration',*[trace/r['capture'] for r in items]]:
        (directory/'stop').touch()
    manifest['baseManifestUnchanged']=shared.digest(base)=={k:manifest['baseManifest'][k] for k in ('sha256','bytes')}
    manifest['endUtc']=shared.utc()
    manifest['evidenceFiles']={str(p.relative_to(output)):shared.digest(p) for p in sorted(output.rglob('*')) if p.is_file() and p!=path}
    shared.write(path,manifest)
    print(manifest['status']+': '+str(path),flush=True)