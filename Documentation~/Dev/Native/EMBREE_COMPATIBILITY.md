# Embree with TriangleBvh's exact answers

Measured on 2026-10-14 on source base `97d8828f`, after [INTEL_LIBRARY_BENCHMARKS.md](INTEL_LIBRARY_BENCHMARKS.md). An
experiment that was removed: its sources left the repository on 2026-12-23, and commit `97e92e3` has them.

**The question.** Embree alone picks other faces at seams and corners. Can it find the candidates and leave the choice
to the managed code, so that every answer stays the same bit for bit?

**The answer.** Yes, and most of the speed is gone. The largest gain is 1.5 to 1.6 times, on the nearest points of the
largest model. Its facing rays gain 1.34, the rest little, and small batches lose. In a whole Reverse UV run nothing was
left of it: [REVERSE_QUERY_BACKEND.md](../Transfer/REVERSE_QUERY_BACKEND.md). The ray library of today gives up the
bit-for-bit rule instead: [NATIVE_RAYS.md](NATIVE_RAYS.md).

## How it kept the answers

1. Embree proposes a hit. The managed code tests it again and uses it only as a bound for the search, never as the
   answer.
2. A second Embree tree of the faces' boxes gives every face near that bound, also faces without area. The box test is a
   little too wide, never too narrow.
3. `TriangleBvh.Watertight` and `TriangleBvh.ClosestPointOnTriangle` decide among them. Order of faces, order of
   children, ties and the preference for a target are the original's.
4. More candidates than the buffer holds, or a reach that is not supported: the whole query goes to `TriangleBvh`. A cut
   list is never used.

Two things that look simpler and fail:

- **The same algorithm written in C++** does not give the same answers, even over the same tree and with `/fp:strict`.
  Small differences in the numbers choose another face.
- **A tolerance on the distance** does not help. Nearly the same distance can be another face with another UV.

## Measured

Median of nine, eight workers, milliseconds. The time of the adapter includes marshalling, sorting and the managed
tests, not the building of the trees.

| Model | Query | TriangleBvh | Adapter | Times faster |
|---|---|---:|---:|---:|
| Cafe table | ray | 0.459 | 1.710 | 0.27 |
| Cafe table | facing ray | 0.461 | 1.565 | 0.29 |
| Cafe table | ray closest to a target | 0.517 | 1.707 | 0.30 |
| Cafe table | nearest point | 0.403 | 1.536 | 0.26 |
| Cafe table | nearest point, normal filter | 0.453 | 1.649 | 0.27 |
| Kitchen | ray | 3.202 | 14.072 | 0.23 |
| Kitchen | facing ray | 3.018 | 12.477 | 0.24 |
| Kitchen | ray closest to a target | 3.824 | 11.253 | 0.34 |
| Kitchen | nearest point | 3.179 | 3.565 | 0.89 |
| Kitchen | nearest point, normal filter | 5.368 | 4.396 | 1.22 |
| Kamaz | ray | 35.689 | 39.821 | 0.90 |
| Kamaz | facing ray | 35.172 | 26.257 | 1.34 |
| Kamaz | ray closest to a target | 43.725 | 40.208 | 1.09 |
| Kamaz | nearest point | 34.888 | 22.642 | 1.54 |
| Kamaz | nearest point, normal filter | 37.490 | 23.190 | 1.62 |

Queries per mode: table 748, kitchen 3,250, Kamaz 25,694. Small batches lose, so a caller would have to choose by size.

## How it was checked

A backend that must give the same answers is worth nothing without this part. It can be used again for any other:

- 956,040 results compared by their bits: hit or miss, face, distance, weights, point.
- Beside the three models: layers that lie on each other, equal faces with other UVs, faces without area, scales of
  0.0001, 1 and 1000, an offset of 100,000 units, reaches of zero, below zero and infinite, and 1,024 equal triangles
  to fill the candidate buffer.
- Six real bakes through `RemeshBaker` with colour gradients as textures. A gradient makes a wrong UV visible; a plain
  colour hides it. Every byte of the maps and every counter had to match.
