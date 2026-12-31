# Merging UV charts after the Remesh unwrap

Status: living reference. "What the code does now" was read from `Editor/Geometry/UvChartMerge.cs` on 2026-12-23; the sections after it are
the measurements of 2026-10-04 it came from, the last two in Russian.

**Merge islands** (`mergeCharts`, off by default) joins neighbouring islands of the Remesh & Bake atlas and packs it again. It makes fewer islands. It does not
put the seams where an artist would: see the [seam research](SEAM_RESEARCH.md).

## What the code does now

- Two candidates are made from the same baseline, each on its own copy. The narrow one joins charts whose seam fits within 2% of the
  acceptor's UV diagonal, with a local worst stretch of at most 4; the broad one within 10% and 6. The broad one is taken only when it leaves
  fewer islands, or fewer small ones, with neither count higher, and keeps the narrow one's packing.
- Pairs are tried in the order of how much of the smaller chart's border the join removes. A join measures the joined chart and its seams
  again. A pair that was refused is tried again only once one of its two charts was joined: nothing but the two decides, so the result is
  that of trying every pair after each join.
- All charts are then relaxed (conformal, at most 50 iterations, the last safe checkpoint kept) and packed.
- The atlas has to pass: a complete scan without overlaps; mean stretch at most max(1.15, 1.1 × the reference) and worst at most
  max(4, 1.1 × the reference), the reference being the baseline for the narrow candidate and the narrow result for the broad one; at least 95%
  of the baseline's filled area; a density CV of at most max(0.02, 1.1 × the baseline).
- A refused atlas is tried again from the baseline with fewer joins. With fast packing up to 512 px there are at most six attempts: three
  quarters of the refused number, then halfway between the last that passed and the lowest that was refused. With *Best packing (slow)* or a
  larger texture the number is halved until the first that passes. The joins themselves are searched once: fewer are the first of them.
- Cancelling gives the baseline back. An attempt that fails after another has passed leaves the one that passed.

`unwrap_*.bin`, the exact input of an unwrap, is written at log level Verbose with the RemeshDiag category on; its format is under
[Packing quality gates](#packing-quality-gates).

## Relax after the merge

Status: in the package since 2026-10-04; the ground for running it after the merge and for 50 iterations.

Continuation of the [chart-merge experiment](../EXPERIMENTS.md). A guarded,
free-boundary conformal relax now runs **after a successful merge and before
repack**, over all resulting charts. Merge remains opt-in. The original xatlas
charting settings, merge-pair fit/limits and unmerged pipeline are unchanged.

### Why the merged layout needs relaxation

A similarity fit preserves each triangle's shape. The following exact seam snap
does not: it changes only the mover's seam vertices and concentrates deformation
near the new seam. The old local gate permits worst stretch up to 4, so valid,
overlap-free merged islands can still contain highly distorted triangles.
Repeated greedy merges can accumulate this deformation. Candidate direction is
chosen by seam residual, moved vertex count and chart id, not by a whole-chart
distortion optimum.

Moving the free UV vertices after joining the charts lets the deformation spread
through the chart. The new pass minimizes conformal distortion against the
original 3D triangle shapes. It is comparable in purpose to 3ds Max's
[Relax By Edge/Face Angles](https://help.autodesk.com/cloudhelp/2023/ENU/3DSMax-Modifiers/files/GUID-48B2004C-9A5C-43BE-9040-5EE34E3F38E3.htm),
whose boundary can move to reduce distortion. It is our own solver, not an
implementation of Autodesk's proprietary algorithm.

### Solver and acceptance

For each triangle, express its 3D edges in a local orthonormal frame and form
the UV Jacobian `J`. The MIPS quantity `trace(JᵀJ) / |det J| = κ + 1/κ`
uses the singular-value ratio `κ`, the same conformal distortion reported by
`UvChartQuality`; 1 is ideal. The underlying scale-independent measure is from
[Hormann and Greiner, MIPS (2000)](https://www.inf.usi.ch/hormann/papers/Hormann.2000.MAE.pdf).

Our objective sums `z + 0.25 z²`, where `z = MIPS - 2`. Triangle weights are
90% normalized 3D area plus 10% uniform weight, so small faces with large
distortion are not ignored. L-BFGS keeps six correction pairs and runs at most
**50 iterations**, with early convergence and Armijo backtracking. Before a step,
the first positive root of the quadratic determinant along that direction limits
motion to 80% of the fold threshold. Checking only the endpoint determinant would
allow jumping across an inverted interval.

The solver retains improving checkpoints every five iterations. A late proposal
may have a global self-intersection despite positive local determinants; its
rejection must not discard an earlier safe result. Each checkpoint is tried at
full strength and by halving down to 1/32. Acceptance requires:

- No increase in either chart mean or worst stretch (relative numerical slack
  `1e-6`); an actual decrease of mean by `1e-5` or worst by `1e-4` is required.
- Uniform winding, finite/nondegenerate triangles and a **complete, zero-overlap**
  chart scan, including shared-edge neighbours.
- Preservation of each chart's total UV triangle area by uniform scaling,
  rather than shrinking an island to hide distortion. Rigid alignment keeps its
  orientation/centre close to the input; packing decides final placement.
- A second stretch check against every original source corner position, since
  positional welding has a tolerance.

Normal/tangent duplicates and both copies of a joined seam share one UV unknown
and receive bit-identical coordinates. Existing ambiguous cuts inside a chart
are skipped; closed/disconnected charts and non-manifold edges are skipped.
The source positions, indices, normals, chart assignments and chart count are
not changed by relax. Tangents and final shading are rebuilt after packing.
No local injectivity assumption replaces the final full-atlas overlap and
existing merge quality gates. Rejection restores the original chart.

UV changes are committed together after all chart proposals complete.
Cancellation in merge now also restores the complete pre-merge geometry before
rethrowing; previously cancellation bypassed rollback after an accepted merge.

### Measured comparison

Unity 6000.2.6f2, Windows/DirectX, the same native binaries and fixed corpus as
the [xatlas defaults comparison](XATLAS_DEFAULTS.md). Bust geometry is
1997 simplified triangles; the remesh remains 30288 → 51612 triangles, 4 trimmed.
Cube, cylinder, torus and curved wave are the four additional fixtures.
The final matrix is **323 measured phase/production calls**; earlier
exploratory prototypes are not mixed into it.

Actual production `RemeshNative.Unwrap`, Merge enabled, Reduce UV fragmentation
enabled. Every result has a complete scan, **zero overlaps/invalid/degenerate/OOB
data**, and every 3D source corner is preserved.

| Bust settings | Atlas / padding | Charts / small | Before mean / worst | After mean / worst | After samples |
|---|---|---:|---:|---:|---:|
| Recommended xatlas | 512 / 2 | **28 / 14** | 1.10772 / 3.75916 | **1.05221 / 1.66454** | 10 |
| User saved xatlas | 512 / 2 | **36 / 19** | 1.18992 / 3.19396 | **1.06325 / 1.65894** | 10 |
| Recommended xatlas | 2048 / 8 | **29 / 13** | 1.03837 / 3.90045 | **1.03197 / 1.67871** | 3 |

The pass reduces distortion, rather than claiming fewer shells. At 512, total
production unwrap medians were 512 ms for the recommendation and 2364 ms for
the user settings. Relax itself costs about 40 ms on this bust. At 2048, total
unwrap is still about 11.1 seconds: the 4× oversampled native pack dominates.
Timing depends on this local machine and is not a general performance promise.

On the production recommended fixtures at 512, mean/worst becomes approximately
1.002/1.012 on the cylinder, 1.025/1.082 on the torus and 1.001/1.001 on the cube.
Their counts stay 4, 6 and 2 respectively. The one-chart wave has no accepted
merge and deliberately retains its original unwrap: no relax/repack is inserted
in that production path. Standalone all-chart benchmark rows can still relax
the wave; they are not claims about the production merge path.

### Alternatives and placement

The existing ARAP solver is retained as a developer benchmark alternative.
It can improve developable charts such as cube/cylinder/torus; preliminary
joined-chart bust runs at 5/15/50 iterations produced no accepted proposals.
Conformal optimization directly targets the measured angular distortion, and
helps the actual bust. Over all charts of the bust ARAP changes nothing at 50
iterations either: no proposal accepted in either preset.

On the fixed bust at 512, the final conformal placement comparison is:

| Placement (50 iterations) | Recommended charts / mean / worst | User charts / mean / worst |
|---|---:|---:|
| Joined charts after merge | 28 / 1.05276 / 1.66454 | 36 / 1.06494 / 2.83251 |
| **All charts after merge** | **28 / 1.05221 / 1.66454** | **36 / 1.06325 / 1.65894** |
| All charts before and after merge | 30 / 1.03580 / 1.59486 | 33 / 1.04944 / 1.72352 |

Relaxing before merge changes seam-fit candidates and is not uniformly better:
the recommendation gains two shells. The selected post-merge placement preserves
the existing fragmentation result and improves the worst triangle in both presets.
The matrix also compares the number of iterations (all charts after the merge,
mean / worst):

| Iterations | Recommended | User |
|---:|---:|---:|
| 0 | 1.108 / 3.759 | 1.190 / 3.194 |
| 5 | 1.085 / 1.762 | 1.163 / 2.097 |
| 15 | 1.055 / 1.665 | 1.113 / 1.717 |
| 30 | 1.053 / 1.665 | 1.092 / 1.663 |
| **50** | **1.052 / 1.665** | **1.063 / 1.659** |
| 100 | 1.052 / 1.665 | 1.063 / 1.659 |

Keeping safe checkpoints matters
more than blindly increasing iterations; 50 is a bounded compromise for both
presets. Future work could rank candidate merges by distortion or jointly optimize
multiple chart joins. This patch leaves the original seam residual/density limits
and greedy ordering intact.

### Validation and reproduction

The production harness repeats each 512 bust preset **10 times**, requiring
byte-identical position/UV/index/chart buffers. Both pass 10/10; other production
cases have three repeats, including default-resolution 2048. Source-corner checks
are independent of the existing native xref checks.

Regression tests cover mirrored winding, tangent/seam duplicate colocalization,
chart area preservation, source buffers, existing cuts, deterministic output,
analytic gradients versus central differences, the first-root fold barrier,
and cancellation after a real accepted merge without timing assumptions.
**165/165 related Unity EditMode tests passed** with DirectX and no skips;
C# compilation passed both FBX define variants.
Visual bake seam review and the separate Playground LODGroup GO protocol remain
outside this UV measurement.

Copy `Tools~/UvMergeRelaxBenchmark.cs` and `Tools~/XatlasDefaultsBenchmark.cs` into
the existing scratch project. Reuse its fixed `xatlas-benchmark/bust-input.bin`.
Run `-executeMethod UvMergeRelaxBenchmark.Run` for the phase comparison, or
`UvMergeRelaxBenchmark.Production` for the real entry point and corner/determinism
validation. The harness does not write EditorPrefs. Environment controls:

| Variable | Values |
|---|---|
| `MESHLAB_UV_RELAX_SOLVER` | `conformal` (default), `arap` |
| `MESHLAB_UV_RELAX_STAGE` | `merged` (joined charts), `all` (all after), `before` (50 iterations before + chosen count after) |
| `MESHLAB_UV_RELAX_RESOLUTION` | `512` (default), `2048` |
| `MESHLAB_UV_RELAX_REPEAT` | `3`, otherwise one phase sample |
| `MESHLAB_UV_RELAX_FINAL` | `1`: compare 0/50; otherwise 0/5/15/30/50/100 |
| `MESHLAB_UV_RELAX_PROFILE` | `recommended`, `user`, unset for both |
| `MESHLAB_XATLAS_CASES` | Optional comma-separated phase fixture filter |

The `before` phase always has a 50-iteration pre-pass, including when its
post-merge `iterations` column is zero. Production uses both presets at 512 and
the recommendation at 2048; it always validates all five fixtures.

```text
python Tools~/analyze_uv_merge_relax.py <scratch-project> <output-directory>
```

The script exports the measured CSV and a UV heatmap.
The recorded native/xatlas settings are the recommendation and user controls
specified in the harness and earlier defaults report. The data distinguishes
phase experiments from full production validation.

## Packing quality gates

Status: in the package since 2026-10-04: the 5% fill gate, the density gate and the rescaling before each pack.

Continuation of chart merge Experiment #1, following the poor layouts reported
on commit `10464bb`. Fewer charts and zero overlaps did not guarantee useful UVs:
merge could spend substantially less of the texture and redistribute texel density.

### Changes

- Before each UvMesh repack, normalize every chart's UV triangle area to its original
  3D triangle area using a uniform scale. The native UvMesh path explicitly sets
  `surfaceArea = parametricArea`; it cannot restore 3D density itself. Similarity
  fits permit density changes per join, which can accumulate over greedy merges.
  The separate preparation buffer preserves input UV on cancellation/failure.
  This also applies to overlap-repair repacks when Merge is off.
- Prefer seams by the fraction of the smaller chart's border they remove. Chart ids
  remain deterministic tie-breakers. Angular/stretch and exact overlap gates remain.
- Measure final packed triangle area and area-weighted chart texel-density coefficient
  of variation. Reject results that lose more than **5% relative filled area** against
  the current repaired baseline, or exceed density CV `max(0.02, baselineCV * 1.1)`.
  Five percent permits a bounded packing/relax tradeoff; it is not zero regression.
  The density metric is per chart, not a guarantee of identical density on every face.
- On failed packing/stretch gates, restart from a fresh baseline snapshot and halve
  the accepted-merge budget. Every proposal is relaxed, packed and fully validated.
  The first passing proposal wins; if none passes, keep the baseline. This is a
  bounded deterministic search, not a global layout optimum. It adds repack calls
  when full merging is harmful. Native session safety/4x oversampling stay unchanged.
- Info diagnostics print `uvArea`, `chartDensityCV`, `merge-packing-gate` and retries.
  At Verbose with RemeshDiag enabled, `unwrap_*.bin` also stores exact source positions,
  indices and settings in `%TEMP%/meshlab-uvmerge` (the remesh and re-pack captures
  need the same level); only the last five captures remain.
  Existing repack captures contain UVs only and cannot reproduce source simplification.

### Production measurements

Same fixed source geometry per before/after pair, Unity 6000.2.6f2 / DirectX.
The actual screenshot has **1883 triangles**; the available full 3D replay snapshots
have **1901** (rounded screenshot settings) and **1997** (previous saved settings).
These are representative comparisons, not a claim to reproduce the exact screenshot.
The user's two 1883-face UV-only captures were preserved locally; no 3D areas can be
reconstructed reliably from them. The new input captures make the next run exact.

| Source / settings | Version | Charts / small | Filled triangle area | Chart density CV | Mean / worst stretch |
|---|---|---:|---:|---:|---:|
| 1901, 512 / padding 3 | Previous baseline | 79 / 44 | 51.1% | 0.00982 | 1.09708 / 6.27359 |
| same | Previous merge | 32 / 18 | 42.1% | 0.13703 | 1.07322 / 1.71815 |
| same | Revised baseline | 79 / 44 | 58.8% | 0.00131 | 1.09634 / 5.76767 |
| same | **Revised merge** | **55 / 28** | **56.8%** | **0.00134** | **1.06154 / 1.66348** |
| 1997, 512 / padding 2 | Previous baseline | 82 / 47 | 59.1% | 0.03500 | 1.17660 / 2.90240 |
| same | Previous merge | 36 / 19 | 47.2% | 0.10603 | 1.06325 / 1.65894 |
| same | Revised baseline | 82 / 47 | 60.6% | 0.00595 | 1.17345 / 3.52157 |
| same | **Revised merge** | **56 / 26** | **64.6%** | **0.00498** | **1.05525 / 1.68645** |

Filled area sums UV triangle areas and excludes padding. Here every full scan is
complete with zero overlaps, so it represents occupied geometric area. Unpacked
`uvArea` does not mean atlas utilization. Small means <=8 faces per chart.
Repacking can change worst stretch on tiny charts because native ceil sizing scales
axes separately; area normalization alone is not a distortion fix. Final gates
and conformal relax remain necessary. Narrow triangles and holes already present
in source geometry can remain: improving packing does not retopologize the model.

Full merge candidates were rejected at 49.4% (1997) / 47.7% (1901); partial candidates
passed after 26 / 24 merges respectively. Compared with revised baselines, 1997
fills 6.6% more relative area; 1901 loses 3.4%, within the stated 5% tradeoff, while
worst stretch drops from 5.77 to 1.66.

Plot reproduction: `python Tools~/analyze_uv_packing.py SCRATCH_REPLAY OUTPUT_DIRECTORY`.
Source captures are local diagnostic data and are not committed.

Capture format: little endian int32 magic `0x554D4C42`, int32 version `1`,
BinaryWriter UTF-8 length-prefixed JSON settings, int32 vertex/index counts,
float32 XYZ positions, int32 indices. No mesh faces are dropped.

### Validation

- 179/179 related Unity EditMode tests pass, zero skips, DirectX backend.
- Compile-check passes with and without the FBX exporter define on an isolated
  package snapshot, keeping concurrent inspector WIP out of verification.
- Both revised source cases: 3/3 baseline and 3/3 merge runs produce byte-identical
  buffers; every source corner is preserved. Full atlas scans are complete with
  zero overlaps, invalid/degenerate faces or out-of-bounds UV vertices.
- Added regressions cover angularly perfect but poorly filled atlases, unequal
  density at equal filled area, duplicate UV corners, failed normalization and
  cancellation without input mutation.

The plotted improvement is packing utilization and measured distortion. It is
not a claim of artist-authored seams or a completed visual bake/shading review.

## Against two hand-made layouts

Status: finished comparison of 2026-10-04; the ground for the two candidates, and what the hand-made atlases still do better.

Проверено 2026-10-04 в Unity 6000.2.6f2. Две последовательно полученные версии
`uvbest.fbx` сохранены отдельно в изолированном проекте; пользовательский FBX не
изменялся и не включён в репозиторий. SHA-256:

- V1: `309DCD1FB852C76A8A173ADB36830D90736944E448CE9B322612DF60066FFC62`.
- V2: `F09EBE0CCAFFB38D41D842FFA5B4F146350EB863B63426EFEC442738E7B4B569`.

Обе версии содержат одинаковые исходные позиции и порядок углов треугольников
(проверено бит-в-бит по raw FBX). 930 control points, 1855 polygons: 1854 triangles
и один quad; после импорта 1856 triangles. Без duplicate faces, non-manifold edges,
открытых boundary edges или противоречивой намотки. Геометрия первого эталона
содержит 19 triangles с минимальным углом меньше 5°, ни одного меньше 1°.

### Результаты

Автоматический вариант получает ту же исправленную геометрию без её UV-швов;
512 px, padding 3, текущие рекомендованные chart settings. Author normals
сохраняются для анализа, но Unwrap строит свои normals из геометрии и настроек;
это сравнение развёртки, а не воспроизведение авторских smoothing groups.
Перед алгоритмом размеры нормализованы по диагонали bounds.

| Вариант | Острова | Малые (≤8 triangles) | Сумма UV-площади | Mean stretch | Worst stretch | Пересечения пар |
|---|---:|---:|---:|---:|---:|---:|
| Ручной V1 | 18 | 3 | 69.14% | 1.0810 | 5.6987 | 0 |
| Ручной V2 | 23 | 5 | 64.35% | 1.0618 | 2.2341 | 16 |
| Автоматический, merge выключен | 76 | 41 | 55.84% | 1.0332 | 12.8868 | 0 |
| Прежний merge (`ec910d0`) на V1 | 52 | 24 | 55.22% | 1.0272 | 1.6258 | 0 |
| Выбор двух merge-кандидатов на V1 | 22 | 10 | 54.63% | 1.0416 | 2.0582 | 0 |
| Выбор двух merge-кандидатов на V2 | 22 | 10 | 54.63% | 1.0416 | 2.0582 | 0 |

Все проверки пересечений завершены, без sampling. У V2 все 16 пересечений
внутри charts, между charts — ноль: 13 пар в chart 19 и 3 пары в chart 20
(нумерация с нуля в Unity capture). Их суммарная площадь по парам 0.000209714 UV².
Это сумма попарных площадей, не площадь объединения. Для V2 сумма UV-площади
не является уникальной занятой площадью из-за этих пересечений. Касание по шву
не считается overlap. Независимый Python polygon clipping подтвердил все пары
и площади из Unity diagnostics.

### Что изменено в merge

Прежний residual 2% исключал много швов между криволинейными patches ещё до relax.
Простое увеличение лимита ухудшало упаковку на другом реальном входе. Поэтому
Unwrap сравнивает два результата на независимых массивах из одного baseline:

1. Прежняя стратегия: seam residual 2% bbox diagonal, local worst stretch 4.
2. Более свободные предложения: residual 10%, local worst stretch 6.

Оба кандидата проходят прежний conformal relax, repack, точную проверку всех
пересечений и прежние global stretch / density / packing gates. Local mean limit
не менялся. Увеличенный local worst разрешает только промежуточные предложения;
финальный worst-limit остаётся `max(4, baselineWorst * 1.1)`.

Свободный кандидат должен уменьшить фрагментацию относительно строгого и
сохранить минимум 95% его заполнения с прежним density gate. Иначе выбирается
строгий результат. Исходный Geometry изменяется только после выбора; отмена
во время второго кандидата или непосредственно перед commit результата
сохраняет все исходные массивы. Native ABI, serialized settings и UI не менялись.
Merge toggle сохраняет прежний default.

| Старый фиксированный вход | Строгий кандидат | Свободный кандидат | Выбран |
|---|---|---|---|
| 1901 triangles, округлённые настройки скриншота | 55 islands / 56.78% | 53 / 57.97% | Свободный |
| 1997 triangles, сохранённые настройки | 56 islands / 64.58% | 53 / 58.60% | Строгий |

Эти входы не являются точным 1883-face состоянием пользовательского скриншота.
Каждый проверен тремя повторениями Merge off/on: все исходные 3D-углы сохранены,
позиции/UV/индексы/charts выходят бит-идентично; полные scans дают ноль overlaps,
invalid/degenerate faces и out-of-bounds vertices.

### Топология и smoothing groups

В прежнем 1901-face входе имеются три совпадающие пары faces с противоположной
намоткой и три non-manifold edges. В 1997-face входе две такие пары. Это часть
причины плохих локальных patches, но даже исправленная сетка раньше давала 52
islands. Автоматическое удаление противоположных faces здесь не вводилось:
они могут быть намеренными двумя сторонами листа.

Оба ручных FBX содержат пять smoothing masks: 1, 2, 4, 8, 16; количества polygons
152, 327, 1340, 9, 27. Разделение сглаживания и UV — независимые решения:

| Срез по raw FBX | V1 | V2 |
|---|---:|---:|
| UV seam edges | 204 | 270 |
| Hard smoothing edges | 163 | 163 |
| Smooth edges с UV-швом | 43 | 115 |
| Hard edges без UV-шва | 2 | 8 |

Hard edges имеют dihedral от 1.67° до 119°, smooth — от 0.0046° до 145.33°.
Один crease angle не может воспроизвести эти группы. Новый merge не является
переносом авторских smoothing groups и не заявляет их автоматическое восстановление.

### Подбор настроек и оставшиеся ограничения

На V1 проверены 12 комбинаций chart cost 5/10/20, normal deviation 0.5/2,
straightness 0/6, iterations 4, fragmentation reduction и merge выключены.
Они дают 72–80 islands. Это ограниченный sweep, не доказательство глобального
оптимума; увеличение cost/iterations само по себе не приближает результат к
18/23 авторским islands. Также проверены шесть merge-профилей: residual
0.02/0.05/0.1 × local mean 1.15/1.3 с local worst 6. Лучший результат по
фрагментации здесь даёт 0.1/1.15; повышение mean limit не требуется.

Количество islands существенно приблизилось к эталону, но заполнение 54.6%
остаётся ниже ручных 64–69%, и малых islands больше. Авторские UV не сопоставлялись
по одинаковому pixel padding, поэтому это прямое измерение layouts, а не
сравнение packing при доказанно одинаковых margins. Худшее растяжение V1 5.7
приходится на малую часть поверхности: P95=1.300, P99=1.528, всего 0.292%
3D-площади имеет stretch>2. Одного worst stretch недостаточно для оценки
художественного качества. Поиск двух кандидатов добавляет работу merge/relax/repack,
особенно при `Best packing`; это осознанная цена экспериментального Merge.

### Воспроизведение

`Tools~/UvReferenceBenchmark.cs` скопировать в `Assets/Editor` изолированного
Unity-проекта с этим пакетом. Указать `MESHLAB_UV_REFERENCE_FBX` и отдельный
`MESHLAB_UV_REFERENCE_TAG` для каждой версии, запустить
`-batchmode -executeMethod UvReferenceBenchmark.Run`. Harness сохраняет source hash,
author UV/normals, настройки и три повторения полного Unwrap с Merge off/on;
проверяет source corners, determinism и завершённый scan каждого автоматического
результата. Для графиков:

```text
python Tools~/analyze_uv_reference.py FIRST_CAPTURE_DIR SECOND_CAPTURE_DIR OUTPUT_DIRECTORY
```

Unity EditMode: 181/181 passed, zero skipped, включая реальный native Unwrap и
отмену на трёх этапах merge. Licence-free compile check также прошёл в обеих
конфигурациях `LIGHTMAP_UV_TOOL_FBX_EXPORTER`. Дополнительно полный production
Unwrap проверен в 44 запусках: bust (10 repeats
на профиль), wave/cylinder/torus/cube (по 3), recommended и сохранённый пользовательский
профиль. Все scans complete, zero overlaps/invalid/degenerate/out-of-bounds,
source corners сохранены, выходные geometry buffers бит-идентичны в повторениях.
Медиана полного Unwrap для bust на этой машине: 3.28 s recommended, 24.44 s
при пользовательском профиле с Best packing. Гарантии относятся к измеренным
входам; художественное соответствие авторскому эталону всё ещё неполное.

## The search for the merge budget

Status: in the package since 2026-10-04; the table of refused variants is what not to try again.

2026-10-04, Unity 6000.2.6f2. Воспроизведён именно новый пользовательский лог,
а не прежний 1883/1901/1997-face snapshot. Input SHA-256:
`2E2377BD7C621DA9A1776D935457B82A4F93462AC27FA626E873DA94A1B34340`.
Дамп содержит 2565 positions, 5125 triangles и точные настройки: voxel 256,
maximumError 0.002, target 1600, Smooth normals / smoothing 4.8, chart cost 2,
deviation 2, roundness 0.5, straightness 6, seam 4, iterations 1,
512 px / padding 3, rotation on, brute force / block alignment off.
Исходная геометрия и приватные captures в репозиторий не добавлены.

**Позднейшая проверка расположения швов:** уменьшение числа charts не доказывает
правильные границы. На одинаковой геометрии ручных эталонов merge снижает
seam recall V1 с 50.12% до 30.17%. [PartUV/OptCuts и 3D seam metrics](SEAM_RESEARCH.md#where-the-seams-fall-partuv-optcuts-and-geometric-methods).

### Причина лишней фрагментации и исправление

После overlap repair baseline имеет 147 charts. Broad merge соединяет их в 44,
relax снижает worst до 1.814; полная проверка пересечений проходит. Но fill
падает с 52.745% до 45.879%. Прежний код отменяет половину 103 слияний,
принимает первый прошедший budget 51 и останавливается: 96 charts.

Упаковка меняется скачками, поэтому такое прекращение поиска неоправданно.
Новый поиск сохраняет каждый прошедший checkpoint. После первого отказа
проверяет 3/4 merge budget, затем промежуточные бюджеты между принятым и
отвергнутым; максимум шесть попыток на стратегию. Все попытки стартуют с
исходного snapshot, а последний отказ quality/packing gate не уничтожает ранее
проверенный результат. Native/session exceptions и cancellation сохраняют
прежний безопасный rollback к baseline.
Refinement применяется при fast packing до 512 px. При brute force или большем
разрешении сохранён прежний halving / first-success путь, без дополнительных
refinement repacks. Это ограниченный поиск по детерминированному порядку слияний, не доказательство
глобального оптимума. В данном случае broad budgets 77, 90, 96 проходят,
99 и 97 отвергаются; итог берётся из budget 96.

Также соединение теперь использует только вершины общих welded edges.
Внутренний UV-разрез в другой части chart не запрещает присоединение соседа;
одинаковая 3D-позиция без общего ребра не является поводом закрывать разрез.
Неоднозначный разрез на самом предлагаемом шве по-прежнему запрещён.
Регрессионный тест присоединяет flap к развёрнутому цилиндру и проверяет
бит-идентичное сохранение существующего разреза.

| Тот же 5125-face input | Острова | Малые ≤8 faces | Fill | Mean | Worst | Overlap pairs |
|---|---:|---:|---:|---:|---:|---:|
| Прежний merge | 96 | 37 | 52.726% | 1.02726 | 1.86308 | 0 |
| Поиск checkpoint | 51 | 16 | 52.366% | 1.03097 | 1.81362 | 0 |

Цена: три measured Merge-on runs прежнего варианта 5.81–6.02 s, нового
13.72–13.84 s на этой машине. Поиск добавляет работу только после отказа
полного кандидата; Merge остаётся opt-in. Это компромисс качества и времени,
не ускорение. Fill снижается на 0.36 процентного пункта; mean слегка растёт.
Прежние final stretch, density и 95% packing gates сохранены.

### Что проверено и не принято

На том же input отдельно сравнивались альтернативы; они не попали в defaults:

| Вариант полного кандидата | Charts / small | Fill | Результат |
|---|---:|---:|---|
| Narrow, brute force | 55 / 21 | 45.414% | packing gate не проходит |
| Broad, brute force | 44 / 16 | 49.763% | packing gate не проходит |
| Relax 20 iterations после каждого join | 40 / 15 | 41.468% | хуже packing |
| То же, temporary local mean 2, residual 10% | 34 / 11 | 43.437% | хуже packing |
| То же, residual 25% | 33 / 9 | 42.373% | хуже packing |
| Приоритет по 3D compactness / balanced / gain | 41–43 / 16–18 | 42.933–46.516% | gate не проходит |
| Ограничение UV contour occupancy 0.35 / 0.5 / 0.65 | 45–58 / 16–21 | 45.833–47.681% | gate не проходит |

Шесть общих углов 0–75° вместо min-box orientation не устранили потери fill.
Fixed-square packing с явно заданной density при повышении fill дал cross-chart
overlaps в readback. Этот режим допускает несколько native atlas pages, а bridge
читает их UV в один tile; complete scan отвергает такой результат. Этот режим
не используется в production. Комбинация relax
во время роста с checkpoint search дала 54 / 13 / 53.927%: другой компромисс,
не устойчивое улучшение относительно выбранных 51 / 16.

### Проверка и оставшийся разрыв с эталоном

- 194/194 связанных Unity EditMode tests passed, skipped 0; в том числе отмена
  после сохранения прошедшего checkpoint.
- Прежний и новый алгоритмы: Merge off/on, по три повтора на точном 5125-face
  input. Все source corners сохранены, output buffers побайтово повторяемы;
  полные scans имеют zero overlap / invalid / degenerate / out-of-bounds.
- Обе версии ручного FBX повторно проверены на новом коде: по три Merge off/on
  runs, автоматический результат остаётся 22 charts / 10 small / 54.633% fill,
  zero overlaps. Их собственные UV не используются как вход автоматического
  charting. Ручной V1: 18 / 3 / 69.143%, V2: 23 / 5 / 64.354%, причём у V2
  имеются ранее подтверждённые 16 intra-chart overlap pairs.
- Compile-check обеих FBX define configurations и identifier/dependency checks
  проходят. Native source, ABI, binaries и serialized settings не изменены.

**51 islands не равны качеству ручного эталона.** Merge удаляет существующие
границы xatlas, но не планирует новые пути разрезов и не восстанавливает авторские
smoothing groups. Initial chart growth xatlas также имеет собственный жёсткий
normal-deviation cutoff, независимый от весов. Отдельные relax/packing веса не
решили этот разрыв на проверенном input. Для дальнейшего приближения требуется
проверять само разбиение поверхности и пути швов, а не объявлять уменьшение
счётчика островов художественной эквивалентностью.

### Replay

Скопировать `Tools~/UvCapturedInputReplay.cs` в `Assets/Editor` изолированного
Unity-проекта, подключённого к проверяемой версии пакета. Установить
`MESHLAB_UNWRAP_CAPTURE` в путь к сохранённому `unwrap_*.bin`,
`MESHLAB_REPLAY_OUTPUT` в локальную папку результатов и
`MESHLAB_REPLAY_TAG` в метку версии. Запустить batchmode
`-executeMethod UvCapturedInputReplay.Run`. Harness делает три повтора для
каждого положения Merge, сохраняет geometry captures и точные settings,
проверяет source corners, полный atlas scan и повторяемость.
Captures содержат модель: хранить локально, не включать в публичный PR.
