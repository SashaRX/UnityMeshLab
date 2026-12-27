"""Usage: python compare-fbx-save.py A.csv B.csv, A of the revision before PR 1035 (it imports a baseline on every
save), B of the one after (only where the corner tags cannot tell). No third party dependencies."""
import csv, math, statistics as stats, sys
from collections import defaultdict
from pathlib import Path

def read(path):
    groups = defaultdict(dict)
    env = set()
    with Path(path).open(encoding="utf-8-sig", newline="") as f:
        for r in csv.DictReader(f):
            env.add(tuple(r[k] for k in ("unity","batch","project","session")))
            case, i = r["scenario"], int(r["iteration"])
            row = (float(r["ms"]), *(int(r[k]) for k in ("passes","tags","baseline","model")))
            if i in groups[case] or not math.isfinite(row[0]) or min(row) < 0 or min(row[0],row[1],row[2],row[4]) <= 0:
                raise ValueError(f"Invalid sample {path} {case} {i}")
            groups[case][i] = row
    if len(env) != 1 or set(groups) != {"color","far","near","high"} or any(set(g) != set(range(20)) for g in groups.values()):
        raise ValueError(f"Incomplete or mixed run {path}")
    return env.pop(), groups

def summary(rows):
    t,p,tag,baseline,models = zip(*rows.values())
    return (stats.median(t), sorted(t)[math.ceil(.95*len(t))-1], stats.median(p),stats.median(tag),stats.median(baseline),stats.median(models))

def main(a,b):
    if Path(a).samefile(b):
        raise ValueError("Select two distinct CSVs")
    ea,ga = read(a)
    eb,gb = read(b)
    if ea != eb:
        raise ValueError(f"Environment mismatch {ea} vs {eb}")
    print("Unity / batch / project / session", *ea)
    print("scenario    p50 ms A/B       p95 ms A/B        delta p50     passes tags baseline model (A/B)")
    for case in ("color","far","near","high"):
        x,y = summary(ga[case]),summary(gb[case])
        print(f"{case:8} {x[0]:8.2f}/{y[0]:8.2f} {x[1]:8.2f}/{y[1]:8.2f} {(y[0]/x[0]-1):+10.1%}     " +
              " ".join(f"{m:g}/{n:g}" for m,n in zip(x[2:],y[2:])))
        if any(r[3]==0 for r in ga[case].values()) or any((r[3]>0)!=(case in ("near","high")) for r in gb[case].values()):
            print("  Check baseline counts and project postprocessors before interpreting timings.")
if __name__ == "__main__":
    if len(sys.argv)!=3:
        raise SystemExit(__doc__)
    main(*sys.argv[1:])
