# Embree inside Reverse UV

Measured on 2026-10-14 on source base `97d8828f`, with the exact adapter of
[EMBREE_COMPATIBILITY.md](../Native/EMBREE_COMPATIBILITY.md). An experiment that was removed: the backend, its tests and
its script left the repository on 2026-12-23, and commit `97e92e3` has them (`Editor/Uv/ReverseUvQueryBackend.cs`,
`Native~/src/embree_queries.cpp`, `Tools~/run-reverse-query-benchmark.ps1`).

**The question.** Does Reverse UV get faster when Embree finds the donor faces?

**The answer.** No. All results stayed equal bit for bit, and the whole run took between 3% less and 2% more, which is
the spread of the runs. Reverse UV queries `TriangleBvh` today, and its next gain has to come from packing and its
checks.

## The whole run

Median of three runs each, seconds, from the cleanup of the input to the last check of the layout:

| Model | Policy | TriangleBvh | With Embree | Change |
|---|---|---:|---:|---:|
| Cafe table | exclusive | 0.773 | 0.749 | -3.1% |
| Cafe table | overlap | 1.703 | 1.706 | +0.2% |
| Kitchen | exclusive | 6.167 | 6.188 | +0.4% |
| Kitchen | overlap | 6.285 | 6.244 | -0.6% |
| Kamaz | exclusive | 16.178 | 16.471 | +1.8% |
| Kamaz | overlap | 33.545 | 34.035 | +1.5% |

The table is too small and never used Embree, so its -3.1% shows how much two equal runs differ.

The projection alone, milliseconds:

| Model | Exclusive, without / with | Overlap, without / with |
|---|---:|---:|
| Cafe table | 21.5 / 22.5 | 9.6 / 9.4 |
| Kitchen | 322.0 / 330.6 | 386.9 / 347.6 |
| Kamaz | 1,429.9 / 1,434.0 | 1,524.6 / 1,588.1 |

Even there the gain of the isolated queries is lost. The nearest point of a face's centre is only a part of the
projection. The rest is corners, inner points, coverage and the choice for a whole island.

## What it taught about batching

- **One batch per chart does not work.** Real charts are too small to fill a batch. One tree of the whole donor and one
  batch over all charts was needed, with the candidates given back to their charts.
- **The nearest face of the whole donor must not end the search of a chart.** Each chart needs its own nearest face, or
  an island loses the anchor it had.
- **A batch pays from 512 centres and 1,024 donor faces**, by the limits this trial used.
- An overflow or a native error has to throw away the whole answer and ask again in C#. A part of an answer changes the
  result without a sign.
