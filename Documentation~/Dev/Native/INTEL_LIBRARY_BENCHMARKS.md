# ISPC, Embree and IPP: the first trials

Measured on 2026-10-14 on source base `97d8828f`. An experiment that was removed: the sources, build options and scripts
named here left the repository on 2026-12-23, and commit `97e92e3` has them.

What followed: [EMBREE_COMPATIBILITY.md](EMBREE_COMPATIBILITY.md) made Embree give the exact answers,
[REVERSE_QUERY_BACKEND.md](../Transfer/REVERSE_QUERY_BACKEND.md) put that into Reverse UV and gained nothing there. The
package used Embree in another way until 2026-12-24, for callers that do not need `TriangleBvh`'s answer bit for bit:
[NATIVE_RAYS.md](NATIVE_RAYS.md).

## What came out

| Library | Tried for | Result |
|---|---|---|
| ISPC 1.26.0 | Masks of the UV packing | Exact, no faster |
| Embree 4.3.3 | Ray and nearest-point queries | 3 to 11 times faster, but other faces at seams and corners |
| IPP 2021.12.1 | Padding of a packing mask | Exact on bytes and 11 to 91 times slower with the conversion; the packed-bit version gave wrong results |
| oneMKL | Read about only | Packing works on integers and solves no linear system. The ARAP solver does; nobody measured it |

## ISPC in the packing

Median of three pairs, seconds. Both columns use oneTBB, so the difference is ISPC alone:

| Model | Policy | Without ISPC | With ISPC |
|---|---|---:|---:|
| Cafe table | exclusive | 0.351 | 0.348 |
| Cafe table | overlap | 0.413 | 0.450 |
| Kitchen | exclusive | 1.464 | 1.476 |
| Kitchen | overlap | 0.674 | 0.681 |
| Kamaz | exclusive | 4.122 | 4.163 |
| Kamaz | overlap | 12.453 | 12.515 |

All 74 packing requests gave the same UV bits, chart numbers and atlas sizes. The kernels were right: 1,736,652 mask
comparisons and 6,240 dilations against the reference. They only did not help, and the table in overlap mode lost 9%.

## Embree in place of TriangleBvh

Queries on the models' LOD0 from points near their coarser LODs. Median, eight workers, milliseconds:

| Model | Query | TriangleBvh | Embree | Times faster |
|---|---|---:|---:|---:|
| Kitchen | ray | 2.89 | 0.80 | 3.64 |
| Kitchen | facing ray | 3.02 | 0.79 | 3.81 |
| Kitchen | ray closest to a target | 3.76 | 0.89 | 4.23 |
| Kitchen | nearest point | 2.92 | 1.04 | 2.81 |
| Kitchen | nearest point, normal filter | 4.96 | 1.26 | 3.94 |
| Kamaz | ray | 33.99 | 3.78 | 9.00 |
| Kamaz | facing ray | 33.67 | 3.48 | 9.68 |
| Kamaz | ray closest to a target | 41.28 | 3.78 | 10.91 |
| Kamaz | nearest point | 33.96 | 5.79 | 5.87 |
| Kamaz | nearest point, normal filter | 33.54 | 5.40 | 6.21 |

Why it cannot simply replace the tree in a transfer:

- **A ray through a vertex hits or misses differently.** Table 136, kitchen 33, Kamaz 329 rays. No ray from a face's
  centre differed.
- **An almost equal distance is not the same donor.** Of 25,694 nearest points on the Kamaz 2,807 were on another face,
  and 515 took another UV. The largest UV difference was 1.03, with a largest difference in squared distance of 8.55e-8.
- Barycentric weights are not equal bit for bit even when the face is.

In overlap mode packing and its checks took 30.6 of 33.2 s on the Kamaz and projection 1.45 s. A faster query cannot
help a Reverse run much.

A trap of the harness: Embree's point query starts with the radius it is given. The first run left it at zero, and its
nearest points were worthless and still looked like a result.

## IPP for padding

Growing a mask by its eight neighbours, 200 calls each. The packing keeps bits; IPP wants bytes, so the masks are
unpacked and packed again:

| Mask | Our word loop (ms) | IPP with conversion (ms) | IPP alone (ms) |
|---|---:|---:|---:|
| 129 x 257 | 0.0009585 | 0.056303 | 0.0054815 |
| 512 x 257 | 0.002291 | 0.204526 | 0.0060155 |
| 1025 x 257 | 0.005896 | 0.423383 | 0.010094 |
| 2048 x 257 | 0.010214 | 0.828719 | 0.016036 |

IPP alone is slower too. The version on packed bits (`1u`) fails the comparison at 63 x 3; the reason was not found.
This says nothing about IPP on textures that are bytes already.

## To repeat it

Check out `97e92e3`. The sources are `Native~/src/ispc_masks.ispc` with `-DMESHLAB_ISPC_PACKING=ON` and
`Tools~/IntelLibraryBench/`. The versions were
[ISPC 1.26.0](https://github.com/ispc/ispc/releases/tag/v1.26.0),
[Embree 4.3.3](https://github.com/RenderKit/embree/releases/tag/v4.3.3) and
[Intel IPP 2021.12.1.13](https://www.nuget.org/packages/intelipp.devel.win-x64/2021.12.1.13). Build with
`MESHLAB_COPY_PLUGINS=OFF`, so that no experimental library lands in `Plugins/`.
