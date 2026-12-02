#!/usr/bin/env python3
"""Decode both startup processes and GC scheduler windows offline; never launch a game."""
import argparse
from datetime import datetime
from pathlib import Path
import re
import shutil
import tempfile
import uuid
import investigate_dummy_player_t20_startup as shared
import investigate_dummy_player_t20_snapshots as snap
import summarize_dummy_player_t20_etw as etw


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--manifest', type=Path, required=True)
    args = parser.parse_args()
    original = args.manifest.resolve()
    source = original.parent
    capture, _ = etw.verify(source)
    assert capture['scenario'] == 'startup'
    dest = shared.ROOT / 'docs/design/evidence/t20.4-startup-etw-analysis' / (datetime.now().strftime('%Y%m%d-%H%M%S') + '-' + uuid.uuid4().hex[:8])
    dest.mkdir(parents=True)
    build = Path(tempfile.mkdtemp(prefix='ZirconT204Offline-build-'))
    manifest = {'kind': 'T20.4-startup-offline-ETW-export', 'status': 'building',
                'originalManifest': {'path': str(original.relative_to(shared.ROOT)), **shared.digest(original)},
                'sources': {}, 'decodes': [], 'inputs': [], 'gameLaunched': False}
    frozen = dest / 'executed-sources'
    frozen.mkdir()
    sources = {name: source / 'executed-sources/tools/analysis/t20_4_etw' / name
               for name in ['EtwTool.cs', 'SchedulerDecode.cs', 'EtwTool.csproj', 'packages.lock.json']}
    sources[Path(__file__).name] = Path(__file__)
    for name, path in sources.items():
        shutil.copyfile(path, frozen / name)
        manifest['sources'][name] = {'path': str(path.relative_to(shared.ROOT)), **shared.digest(path)}
    for mode in ['decode', 'scheduler']:
        project = build / mode
        project.mkdir()
        for name in ['EtwTool.csproj', 'packages.lock.json']:
            shutil.copyfile(frozen / name, project / name)
        shutil.copyfile(frozen / ('EtwTool.cs' if mode == 'decode' else 'SchedulerDecode.cs'), project / 'EtwTool.cs')
        manifest[mode + 'Build'] = snap.run_command(['dotnet', 'build', project / 'EtwTool.csproj', '-c', 'Release', '-o', project / 'bin', '-p:RestoreLockedMode=true', '--nologo', '--verbosity', 'minimal'], dest / (mode + '-build.txt'))
        assert manifest[mode + 'Build']['exitCode'] == 0
    for index, run in enumerate(capture['runs']):
        slot = dest / run['id']
        slot.mkdir()
        raw = source / capture['matrixDeclaredBeforeExecution'][index]['capture']
        console = (source / run['id'] / 'console.txt').read_text(encoding='utf-8-sig')
        service = int(re.search(r'^STARTUP SERVICE PID: (\d+)$', console, re.M).group(1))
        targets = sorted([run['pid'], service])
        shared.write(slot / 'targets.json', targets)
        for name in ['trace.etl', 'ready.json']:
            shutil.copyfile(raw / name, slot / name)
            assert shared.digest(slot / name) == shared.digest(raw / name)
        decoded = snap.run_command([build / 'decode/bin/EtwTool.exe', 'decode', slot, slot / 'targets.json'], slot / 'decode.txt', timeout=180)
        assert decoded['exitCode'] == 0
        manifest['decodes'].append({'runId': run['id'], 'directory': str(slot.relative_to(dest)), 'targets': targets,
                                   'trace': {'path': str((raw / 'trace.etl').relative_to(shared.ROOT)), **shared.digest(raw / 'trace.etl')}, 'decode': decoded})
        events = etw.rows(slot / 'events.jsonl')
        windows = [{'beginQpc': p['beginQpc'], 'endQpc': p['endQpc']} for p in etw.gc_pauses(events, run['pid']) if p['milliseconds'] >= 1000]
        if windows:
            shared.write(slot / 'windows.json', windows)
            decoded = snap.run_command([build / 'scheduler/bin/EtwTool.exe', slot / 'trace.etl', slot / 'windows.json', slot / 'switches.jsonl'], slot / 'scheduler-decode.txt', timeout=180)
            assert decoded['exitCode'] == 0
            # The shared scheduler verifier expects its decoder receipt as decode.txt.
            shutil.copyfile(slot / 'decode.txt', slot / 'process-decode.txt')
            shutil.copyfile(slot / 'scheduler-decode.txt', slot / 'decode.txt')
            manifest['inputs'].append({'manifest': manifest['originalManifest'], 'trace': manifest['decodes'][-1]['trace'],
                                       'runId': run['id'], 'directory': str(slot.relative_to(dest)), 'windows': windows, 'decode': decoded})
        print('DECODED ' + run['id'], flush=True)
    manifest['status'] = 'complete'
    manifest['artifacts'] = {str(p.relative_to(dest)): shared.digest(p) for p in sorted(dest.rglob('*')) if p.is_file()}
    shared.write(dest / 'manifest.json', manifest)
    print('EXPORTED ' + str(dest / 'manifest.json'), flush=True)


if __name__ == '__main__':
    main()
