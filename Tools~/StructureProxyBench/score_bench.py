"""Score a StructureProxyBenchRunner output directory.

  python score_bench.py BENCH_DIR [--pixels 64] [--sheets]

BENCH_DIR holds report.json and one folder per model with source.bin and a .bin
per variant. Prints a model x variant table (triangles, silhouette error at the
far footprint, seconds or the failure) and writes scores.json next to the report.
"""
import argparse
import json
from pathlib import Path

import numpy as np

import silhouette


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('bench', type=Path)
    parser.add_argument('--pixels', type=int, default=64)
    parser.add_argument('--sheets', action='store_true', help='write <model>/sheet.png contact sheets')
    args = parser.parse_args()
    report = json.loads((args.bench / 'report.json').read_text())
    rows = report['rows']
    scores = {}
    for model_dir in sorted(p for p in args.bench.iterdir() if (p / 'source.bin').exists()):
        source = silhouette.load(model_dir / 'source.bin')
        candidates = {p.stem: silhouette.load(p) for p in sorted(model_dir.glob('*.bin')) if p.stem != 'source'}
        if not candidates:
            continue
        masks = {} if args.sheets else None
        per = silhouette.compare(source, candidates, args.pixels, masks)
        if masks is not None:
            silhouette.contact_sheet(masks, model_dir / 'sheet.png')
        scores[model_dir.name] = {name: silhouette.summarize(v) for name, v in per.items()}
    variants = []
    for r in rows:
        if r['variant'] not in variants:
            variants.append(r['variant'])
    models = []
    for r in rows:
        if r['model'] not in models:
            models.append(r['model'])
    by = {(r['model'], r['variant']): r for r in rows}
    print(f"silhouette error at {args.pixels}px (mean over 25 views) / triangles / seconds")
    print(f"{'model':12s} {'src tris':>9s} " + ' '.join(f'{v:>24s}' for v in variants))
    for m in models:
        src = next((by[(m, v)]['sourceTriangles'] for v in variants if (m, v) in by), 0)
        cells = []
        for v in variants:
            r = by.get((m, v))
            if r is None:
                cells.append(f"{'-':>24s}")
            elif r['status'] != 'ok':
                cells.append(f"{'FAIL ' + str(round(r['seconds'])) + 's':>24s}")
            else:
                s = scores.get(m, {}).get(v)
                err = f"{s['meanError'] * 100:5.2f}%" if s else '  n/a'
                cells.append(f"{err} {r['triangles']:6d}t {r['seconds']:5.1f}s".rjust(24))
        print(f"{m:12s} {src:9d} " + ' '.join(cells))
    print('\nfailures:')
    for r in rows:
        if r['status'] != 'ok':
            print(f"  {r['model']} {r['variant']}: {(r.get('error') or '')[:220]}")
    for v in variants:
        errs = [scores[m][v]['meanError'] for m in models if m in scores and v in scores[m]]
        tris = [by[(m, v)]['triangles'] for m in models if (m, v) in by and by[(m, v)]['status'] == 'ok']
        fails = sum(1 for m in models if (m, v) in by and by[(m, v)]['status'] != 'ok')
        if errs:
            print(f"{v:24s} mean err {np.mean(errs) * 100:5.2f}%  median tris {int(np.median(tris)):6d}  failed {fails}/{len(models)}")
        else:
            print(f"{v:24s} no results  failed {fails}/{len(models)}")
    (args.bench / 'scores.json').write_text(json.dumps(scores, indent=2))


if __name__ == '__main__':
    main()
