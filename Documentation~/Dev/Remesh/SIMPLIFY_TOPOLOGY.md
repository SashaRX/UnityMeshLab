# Remesh / Simplify: отверстия после Trim и схлопнутые лепестки

Дополнение: [подгонка и перестройка voxel triangles по source](SURFACE_REFINE.md)
устраняет часть grid diagonal/sliver artifacts, сохраняя описанные ниже topology gates.

2026-10-04, продолжение диагностики входной геометрии Experiment #1.

## Причина на бюсте

Проверен source `Meshy_AI_Distinguished_Bust_0925154648_texture` в изолированном
Unity 6000.2.6f2. Параметры повторяют скриншот: voxel 128, fit/trim включены,
min part 0.043, min rod 0.8, Simplify target 1600, maximum error 0.0041,
Regularize None, Preserve folds / Remove small parts включены.

| Стадия до исправления | Faces | Boundary edges | Non-manifold edges | Duplicate face pairs | Euler V−E+F |
|---|---:|---:|---:|---:|---:|
| Source, position-welded | 30288 | 0 | 0 | 0 | 2 |
| Raw voxel remesh | 51616 | 0 | 0 | 0 | 2 |
| Trim output | 51612 | 12 | 0 | 0 | −2 |
| Simplify output | 1901 | 3 | 3 | 3 | 4 |

Trim удалял три лица как back of a sheet и одно как rim/no source на **замкнутом
source**. Ориентация маленькой fitted voxel face в резком углу не обязательно
совпадает с нормалью ближайшей исходной грани. Такой тест подходит для удаления
обратной стороны открытого листа, но здесь открывал четыре отверстия.

Native `simplifyWithUpdate` отдельно создавал три пары совпадающих треугольников
с противоположным winding. Каждый такой плоский лепесток был прикреплён к сетке
одним ребром с четырьмя соседними faces. Это не обычная ошибка отображения UV.
Сохранённый предыдущий replay на 1997 faces тоже имеет 3 boundary edges,
2 non-manifold edges и 2 duplicate pairs; он не выдаётся за точный snapshot
скриншота на 1883 faces.

## Исправление

`RemeshTopology` проверяет связность по точным геометрическим позициям, независимо
от splits normals/UV: repeated triangles, нулевую площадь в double precision,
число/направление соседей ребра и разорванные vertex fans. Для connected
components измеряется Euler characteristic.

1. Trim выделяет ориентированные замкнутые source components с ненулевым объёмом.
   Их поверхность сохраняется без sheet-facing reject. В смешанном source
   ближайшая source face определяет принадлежность к закрытому component;
   поиск ограничен прежним maxDistance. Открытые sheets сохраняют прежнюю
   facing-классификацию. Две противоположные копии плоского треугольника не
   считаются замкнутым объёмом.
2. Simplify проверяет вход и фиксирует существующие boundary vertices через
   native LockBorder. Независимые флаги и сохранённые настройки не переименованы.
3. После native Simplify удаляются только opposite-winding duplicate pairs,
   прикреплённые к основной поверхности. На каждом из трёх рёбер после удаления
   должно остаться ноль соседей или два с согласованным winding. Удаляется пара
   целиком, без изменения оставшихся positions/triangles, затем unused vertices
   compacted. Изолированные двойные sheets и пары, удаление которых откроет
   соседнюю грань, не принимаются как безопасный repair.
4. Postflight требует валидную локальную topology, **точно тот же набор boundary
   segments** и сохранение Euler characteristics компонентов. Prune разрешает
   сокращение multiset component characteristics; topology check не разрешает
   исчезновение настоящих открытых borders. Такие prune candidates отклоняются.
5. Неприемлемый/пустой результат повторяется с меньшей ошибкой и большим triangle
   budget, всегда от исходного input. После шести неудач сохраняется копия input
   с error=0 и предупреждением. Некорректный вход отклоняется с сообщением;
   одиночное удаление плохой грани для скрытия ошибки не выполняется.

Это managed postflight на том же native Simplify ABI. `Native~/` и `Plugins/`
не менялись. Source asset, serialized settings и UV-merge алгоритм не изменены.

## Измеренный результат

| Стадия после исправления | Vertices | Faces | Boundary | Non-manifold | Duplicates | Zero / near-zero area | Euler |
|---|---:|---:|---:|---:|---:|---:|---:|
| Trim | 25810 | 51616 | 0 | 0 | 0 | 0 / 0 | 2 |
| Simplify None | 945 | 1886 | 0 | 0 | 0 | 0 / 0 | 2 |
| Simplify Light | 1592 | 3180 | 0 | 0 | 0 | 0 / 0 | 2 |
| Simplify Strong | 5923 | 11842 | 0 | 0 | 0 | 0 / 0 | 2 |

Near-zero threshold для независимого Python check соответствует native Clean:
area ≤ maxExtent² × float32 epsilon. У None/Light удалены 6 fin faces;
у Strong таких пар нет. Все три режима сохраняют один замкнутый component.
Девять вызовов Simplify (три на режим) дали бит-идентичные position/index buffers.
None достигает error 0.00402533 при заданном limit 0.0041; эта ошибка относится
к native simplification, не к trim и не к полной ошибке source→voxel→simplify.

На исправленном None output Unwrap даёт 72 islands без merge и 46 с merge,
в обоих случаях полный UV overlap scan чистый, каждый source corner сохранён.
Это проверка работоспособности downstream, не паритет с ручным artist layout.

## Проверка и воспроизведение

192/192 связанных Unity EditMode tests passed, skipped 0. Включены:

- sharp-corner trim в двух масштабах и смешанный source volume + open sheet;
- безопасные fins, splits по совпадающим positions и unsafe duplicate pairs;
- disconnected vertex fans и закрытый torus против sphere topology;
- aggressive/empty simplification, native Clean на очень тонком замкнутом input;
- настоящий open grid с неизменными borders, cancellation;
- существующие bake, normals, hierarchy, merge/relax и UV diagnostics tests.

C# compile check проходит с FBX exporter define и без него.

Developer harness: [SimplifyTopologyReplay.cs](../../../Tools~/SimplifyTopologyReplay.cs).
Скопировать в `Assets/Editor` изолированного Unity-проекта, подключённого к этой
версии package, импортировать readable source как `Assets/Bust.fbx`, запустить
`-batchmode -executeMethod SimplifyTopologyReplay.Run`. Harness создаёт временную
копию FBX, получает snapshots source/raw/trim/simplify, проверяет три режима
и Unwrap; EditorPrefs и source asset не меняет. Geometry buffers остаются
локально в `PROJECT/simplify-topology/`, не публикуются в Git.

Независимая проверка требует NumPy:

```text
python Tools~/analyze_simplify_topology.py PROJECT/simplify-topology/raw-0.bin PROJECT/simplify-topology/trim-0.bin PROJECT/simplify-topology/simplify-0.bin
```

В существующей Unity-сессии нужно заново выполнить **Remesh → Simplify → Unwrap**:
старый trimmed snapshot уже содержит отверстия, и его реальные borders нельзя
отличить от намеренных отверстий лишь по сетке.

Проверки topology/UV не являются полным поиском геометрических self-intersections
в 3D и не устанавливают пределы формы по high-poly source. Euler characteristics
не идентифицируют spatial correspondence компонентов. Исправление устраняет
воспроизведённые отверстия и fins, сохраняет реальные borders и не обещает
исправлять произвольную повреждённую исходную сетку или все skinny triangles.

## No relative area floor in the Simplify cleanup

Status: fixed on 2026-10-06, the same rule as [in the voxel cleanup](SOLID_RECOVERY.md#no-relative-area-floor-in-the-voxel-cleanup).

The log from package `e3fe309f8c4f` shows all six native collapse attempts
rejected on `LongGunShelf_close_1`, both before and after source refinement.
The trimmed input is closed and valid. Capture:
`remesh_20261006_012203_413_7e4691.bin` (voxel 64, target 1600,
maximum error 0.01, preserve folds and prune small parts enabled).

### Cause and fix

Native `Simplify` called `Clean` with a model-relative area floor of
`extent² * FLT_EPSILON`. Four positive-area faces of the 1600-triangle result
fell below the floor. Their deletion opened 12 boundary edges. Reducing the
collapse error did not help; the next two larger targets lost eight and
seventeen faces respectively, also opening the surface.

Cleanup now removes only exactly collapsed faces. Native vertex positions,
collapse error and algorithm settings are unchanged by this fix. The managed
boundary, component, winding and vertex-fan checks remain enabled.
Staged Unwrap uses the same zero-area cleanup limit: charting may split vertices
but may not silently remove a positive-area surface face.

### Reproduction and verification

Direct native replay, with the exact managed retry target sequence:

| Attempts | Target | Old triangles / boundary edges | Fixed triangles / boundary edges |
| --- | ---: | ---: | ---: |
| 0–3 | 1600 | 1596 / 12 | 1600 / 0 |
| 4 | 2849 | 2840 / 24 | 2848 / 0 |
| 5 | 5698 | 5681 / 49 | 5698 / 0 |

First-attempt native collapse error is unchanged: `0.00010516667680349201`.
All fixed outputs have zero non-manifold or inconsistently oriented edges.

Isolated Unity 6000.2.6f2 runs replay the same captured source, trimmed mesh and
settings through the full source-aware Simplify pipeline and then Unwrap:

| Build | Simplify wall time, two runs | Final triangles |
| --- | --- | ---: |
| Previous published native plugin | 2282.5 / 2250.7 ms | 11396 |
| Fixed local native build | 1526.9 / 1551.6 ms | 1600 |

Both complete fixed Simplify and Unwrap outputs have zero boundary edges,
duplicate/degenerate faces, non-manifold edges, winding errors and disconnected
vertex fans. These timings cover Simplify only. They do not establish a general
GPU or bake speedup, and the final mesh differs because collapse now succeeds.

A native regression uses a closed tetrahedron with apex height `1e-8` at scales
1 and 0.001. Its no-op Simplify must retain all four faces and closed oriented
edges. The test fails against the previously published DLL and passes with the
fix. Managed tests exercise the raw simplifier without its fallback, input
immutability, and the guarded stage. Native CTest and targeted Unity topology,
bake, hierarchy and review-regression suites validate integration.

### Remaining limits

An extremely thin positive-area face can be below xatlas's own numerical area
threshold. Staged Unwrap now reports an invalid mapping for such input instead
of succeeding with a hole; it does not invent UVs or deform geometry to bypass
that limit. The full shelf replay above succeeds after the existing source fit.

The first, unnamed 33-second Simplify run in the supplied log has no associated
capture in that attachment. Its cleanup failure is plausible but has not been
reproduced on its exact input. The separate Cooler raw-voxel non-manifold issue
documented in `SOLID_RECOVERY.md` is not fixed by this change.

The same log also reports `Save All` failing to create
`Assets/UnityMeshLab/Output`: both inspected user projects lack its parent.
Folder creation now walks each path component through AssetDatabase. Tests
check missing parents, existing GUIDs, invalid paths and a file blocking a
parent. No user project assets were changed during validation.

Local replay inputs, JSON and Unity logs are in ignored
`_results~/simplify-cleanup/`. Published native binaries must come from
`build-native.yml`; scratch builds are only for local verification.
