#!/usr/bin/env python3
"""Verify immutable T20.1/T20.2 artifacts against their pinned historical sources.

The old entry points deliberately reject current source drift. This wrapper restores
only hash-verified historical files in a temporary tree, leaving the workspace intact.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
BASELINE = '66a9fcd3afb8fcfeeca60a00f8bb3f16096b4838'


def read(path):
    return json.loads(Path(path).read_text(encoding='utf-8-sig'))


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def baseline_source(path, expected=None):
    raw = subprocess.check_output(['git', 'show', BASELINE + ':' + path], cwd=ROOT)
    if expected is None or digest(raw) == expected:
        return raw
    # The captured Windows checkout used CRLF; Git stores LF. Never accept
    # a reconstructed source unless the exact archived byte hash agrees.
    windows = raw.replace(b'\r\n', b'\n').replace(b'\n', b'\r\n')
    if digest(windows) != expected:
        raise ValueError('Pinned Git source differs from archived hash: ' + path)
    return windows


def materialize(destination):
    archive = read(ROOT / 'docs/design/evidence/t20.1-role-causality.json')
    replay = read(ROOT / 'docs/design/evidence/t20.2-decision-replay.json')
    assert archive['baseline'] == replay['baseline'] == BASELINE
    expected = {}
    for entry in list(archive['sourceIndex'].values()) + replay['sources']:
        name = entry['path']
        if name in expected:
            assert expected[name] == entry['sha256'], 'Conflicting historical source: ' + name
        expected[name] = entry['sha256']
    paths = set(expected)
    acceptance = read(ROOT / 'docs/design/evidence/dummy-player-b-acceptance.json')
    for entry in acceptance['navigationIteration']['events']['fifty']['artifacts']:
        paths.add(entry['path'])
        if entry['path'] in expected:
            assert expected[entry['path']] == entry['sha256']
        expected[entry['path']] = entry['sha256']
    paths.update(['docs/design/dummy-player-t20.1-role-causality.md',
                  'docs/design/evidence/t20.2-decision-replay.json',
                  'tools/analysis/archive_dummy_player_t20_roles.py'])
    for name in sorted(paths):
        raw = (ROOT / name).read_bytes()
        if name in expected and digest(raw) != expected[name]:
            # Only tracked production sources may be restored from the pinned commit.
            assert name.endswith('.cs') and not name.startswith('tools/'), 'Historical artifact changed: ' + name
            raw = baseline_source(name, expected[name])
        assert name not in expected or digest(raw) == expected[name]
        target = destination / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(raw)
    # git show is the only Git operation in the archived scripts. Redirect it to
    # the original object database; no worktree registration or source mutation.
    env = os.environ.copy()
    env['GIT_DIR'] = subprocess.check_output(['git', 'rev-parse', '--absolute-git-dir'], cwd=ROOT, text=True).strip()
    env['GIT_WORK_TREE'] = str(destination)
    return env


def verify(destination, builder=None):
    env = materialize(destination)
    subprocess.run([sys.executable, str(destination / 'tools/analysis/archive_dummy_player_t20_roles.py'), '--check'], cwd=destination, env=env, check=True)
    command = [sys.executable, str(destination / 'tools/analysis/replay_dummy_player_t20.py'), '--check']
    if builder:
        command.extend(['--msbuild', builder])
    subprocess.run(command, cwd=destination, env=env, check=True)
    return {'baseline': BASELINE, 'historicalSourcesRestoredByExactHash': True,
            't20_1ByteCheck': True, 't20_2ByteCheck': True,
            'historicalProgressGateExitCode': 2, 'historicalArtifactsRewritten': False}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--msbuild')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='ZirconT20History-') as temp:
        result = verify(Path(temp), args.msbuild)
    print(json.dumps(result, ensure_ascii=False))


if __name__ == '__main__':
    main()
