import math
import csv
import sys
from collections import Counter
from pathlib import Path


def samples(path):
    with path.open(newline='') as handle:
        return [dict(T=float(row.pop('ClockMs')), **{k:int(v) for k,v in row.items()}) for row in csv.DictReader(handle)]


def percentile(x, fraction):
    return round(sorted(x)[math.ceil(len(x)*fraction)-1], 3)


def analyze(path):
    frames = samples(path/'Frames.csv')
    route = samples(path/'Route.csv')
    warm = [f for f in frames if f['Phase'] == 5]
    for name, seq in [('fresh-process', frames), ('warm', warm)]:
        end = next(i for i, f in enumerate(seq) if f['T']-seq[0]['T'] >= 30000)
        seq=seq[:end+1]
        gaps=[s['T']-p['T'] for p,s in zip(seq,seq[1:])]
        same = [(p,s) for p,s in zip(seq,seq[1:]) if (p['X'],p['Y']) == (s['X'],s['Y']) and p['Moving'] and s['Moving']]
        jumps = [(s,abs(s['OffsetX']-p['OffsetX'])+abs(s['OffsetY']-p['OffsetY'])) for p,s in same]
        off_tick = [delta for s,delta in jumps if not s['MoveTick'] and delta]
        offset_delta = Counter(delta for _,delta in jumps if delta)
        world = lambda f: (f['X']*48 + f['OffsetX'],f['Y']*32 + f['OffsetY'])
        boundaries = Counter(sum(abs(a-b) for a,b in zip(world(p),world(s))) for p,s in zip(seq,seq[1:]) if (p['X'],p['Y']) != (s['X'],s['Y']))
        start = seq[0]['T']
        slow = [(round(s['T']-start,1),round(g,2),s['Step']) for s,g in zip(seq[1:],gaps) if g>=25]
        print(f'{path.name} {name}: sec={(seq[-1]["T"]-start)/1000:.3f} n={len(gaps)} P50/95/99={[percentile(gaps,p) for p in (.5,.95,.99)]} max={max(gaps):.3f} >=25ms={len(slow)} >=33.3ms={sum(g>=33.3 for g in gaps)}')
        if name=='warm':
            print('  >25ms timestamps (window ms, duration ms, step):', slow)
            print('  nonzero pixel delta hist:', sorted(offset_delta.items()), 'off-move-tick changes:', len(off_tick), 'at grid transitions:', sorted(boundaries.items()))
            axis_pixels = {"horizontal":Counter(), "vertical":Counter()}
            for p,s in same:
                gap=s['T']-p['T']
                if not (13 <= gap <= 20): continue
                if p['OffsetX'] and s['OffsetX']: axis_pixels['horizontal'][abs(s['OffsetX']-p['OffsetX'])]+=1
                if p['OffsetY'] and s['OffsetY']: axis_pixels['vertical'][abs(s['OffsetY']-p['OffsetY'])]+=1
            print('  segment interior at 13-20 ms (pixel delta histogram per axis):', {axis:sorted(values.items()) for axis,values in axis_pixels.items()})
    print('  routes:', [(r['Phase'], r['Step'],r['X'],r['Y']) for r in route if r['Phase']==5][:12], 'measured:', sum(r['Phase']==5 for r in route))
    # Stop just before measured run 49. This includes the same four complete loops
    # even if one clock window captures one extra run at its trailing boundary.
    common_end = next(i for i, f in enumerate(warm) if f['Step'] == 72 and (f['X'],f['Y']) != (165,233))
    common = warm[:common_end]
    gaps = [s['T']-p['T'] for p,s in zip(common,common[1:])]
    print(f"  four common loops before step 49: sec={(common[-1]['T']-common[0]['T'])/1000:.3f} n={len(gaps)} P95={percentile(gaps, .95):.3f}ms")
    return [(r['Phase'],r['Step'],r['X'],r['Y']) for r in route]


root=Path(sys.argv[1])
for resolution in ('1024','1920'):
    both=[]
    for mode in ('off','on'):
        path=root/f'{resolution}-{mode}'
        if (path/'Frames.csv').exists(): both.append(analyze(path))
    if len(both)==2:
        common_count=min(map(len,both))
        assert both[0][:common_count]==both[1][:common_count], 'routes differ before the trailing boundary'
        print(f'{resolution} identical steps through {common_count} moves (including 24 warmup); total moves: {[len(r) for r in both]}')
