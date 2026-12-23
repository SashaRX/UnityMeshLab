# UV seam research: where the cuts should go

Status: open. The geometric phase was closed on 2026-10-04: no method tried puts the seams where the hand-made layouts have them. The next
step, learning the seams from hand-made layouts, has a trainer that runs on synthetic fixtures and no model trained on real ones.
The text below is in Russian; the conclusions come first, the experiments behind them after.

## Завершение геометрического UV-эксперимента

2026-10-04. Закрыта геометрическая фаза chart-merge Experiment #1 / PR #214.
Результат — проверенные baseline и контроль параметризации для следующего этапа
обучения. Подходящего автоматического решения на пользовательском эталоне не
получено; дальнейший перебор merge/relax/числа шелов в этой фазе прекращён.

### Выводы

1. **Расположение швов — отдельная задача.** На одинаковой ручной геометрии
   merge уменьшает количество charts с 76 до 22, но снижает recall нужных
   швов V1 с 50.12% до 30.17%. Zero overlaps и низкий stretch не подтверждают
   художественное качество разрезов.
2. **PartUV и OptCuts действительно запускались.** Полный PartUV с ABF при
   thresholds 1.1/1.25/1.5 даёт seam F1 0.189/0.188/0.145. Его PAMO GPU default
   на GTX 980 Ti не прошёл и не считается успешным тестом. Свободный OptCuts
   даёт F1 0.004; ограничения на части улучшают результат, но не восстанавливают
   авторские границы. Это результат одного бюста, не рейтинг методов вообще.
3. **Relax полезен после выбора разрезов.** Area-bounded piecewise OptCuts
   ограничивает слишком крупные charts и уменьшает дополнительное вытягивание
   UV-треугольников, но F1 остаётся около 0.36. Сам relax не перенесёт шов на
   другой путь по сетке.
4. **Внутренние overlaps требуют полного скана треугольников.** AutoUV cone
   35/50/65 имеет 51/59/42 positive-area пары внутри шеллов при согласованном
   winding. Поэтому проверка ориентации и пересечений разных шеллов недостаточна.
5. **Даже точные cuts не воспроизводят весь ручной результат.** Авторские cuts
   с заново вычисленными SLIM UV дают zero overlaps, но fill 50.45% против
   69.14% у V1. Нужно отдельно исследовать параметризацию, ориентацию, плотность
   и упаковку; ручные UV-координаты не выдавались за предсказание сети.
6. **Source-сигналы нельзя превращать в универсальные веса без проверки.**
   Предыдущий curvature/cavity/AO анализ помог распознавать hard boundaries,
   но не показал преимущества для остальных UV-разрезов. В обучении сравним
   geometry-only и geometry+source на одних независимых splits.

| Контроль на 1856-face геометрии | Seam F1 V1 | Overlap pairs | Triangle fill |
|---|---:|---:|---:|
| Ручной V1 | 1.000 | 0 | 69.14% |
| xatlas | 0.329 | 0 | 55.84% |
| merge | 0.276 | 0 | 54.63% |
| PartUV ABF 1.25 | 0.188 | 0 | 59.47% |
| Piecewise OptCuts cap 20%, Ed 4.15 | 0.361 | 0 | 51.13% |
| AutoUV cone 50 | 0.172 | 59 | 53.42%* |
| Авторские cuts → SLIM → square packing | 1.000** | 0 | 50.45% |

\* Сумма triangle areas повторно считает перекрытую площадь.

\** Швы заданы эталоном: это контроль solver, не автоматический результат.

### Финальная проверка

[CLOSURE_VALIDATION.json](LearnedSeamResearch/CLOSURE_VALIDATION.json) фиксирует
проверку 22 опубликованных quality rows: 19 различных captures, все исходные
SHA256, точные positions/connectivity и oriented face correspondence совпали.
Для 18 captures заново выполнен полный intersection scan, включая соседние
треугольники одного chart; quality metrics совпали с опубликованными CSV.
Заново проверены 26 length-weighted seam V1 rows и наличие отдельных UV PNG;
в JSON сохранены SHA256 опубликованных изображений.

Повторный Python-прогон до добавления trainer: SeamPlacementBenchmark —
18 passed; LearnedSeamBenchmark — 21 passed / 1 skipped. Пропущен symlink
fixture из-за Windows WinError 1314; реальная junction-проверка прошла.
Полная старая галерея 221 layout, сами сторонние solvers и Unity EditMode tests
заново не запускались. Production Editor/Native~/Plugins/defaults не менялись
в этой завершающей проверке. Исправлено только описание stretch в старом
отчёте: это отношение сингулярных значений, не их квадратов; числа прежние.

### Переход к обучению

Добавлены `train.py` и 8 contract tests. Итоговый LearnedSeamBenchmark:
29 passed / 1 Windows symlink fixture skipped. На GTX 980 Ti выполнены два
synthetic CUDA runs полной width-64 / 4-block модели: 4 эпохи непрерывно и
2 эпохи + resume до 4. Model, optimizer и итоговые metrics совпали точно;
partial run не оценивал test. Проверено восстановление финального JSON без
повторного test и отказ одному unassigned бюсту до создания run directory.
[Численные доказательства и SHA финальной версии](LearnedSeamResearch/TRAINER_VALIDATION.json).
Это переход к исполнимому обучению, а не подтверждение качества на реальных UV.

Первый baseline предсказывает вероятность UV-шва на геометрическом графе.
Сглаживание, изменение topology и decoder валидных цепочек/дисковых patches
будут проверяться отдельно. Классификация рёбер сама по себе ещё не unwrap.
Начальный исполнимый trainer оценивает два geometry features; это контроль
для последующего расширения признаков и сравнения с предобученным энкодером.

Два текущих UV-варианта бюста имеют одинаковую геометрию и входные features,
но разные labels на 88 рёбрах из 2784. Это один независимый asset, а не два
обучающих объекта. Без условного задания стиля нельзя требовать, чтобы одна
детерминированная сеть точно восстановила оба варианта. Бюст сохраняется как
ручной контроль; quality training требует независимых train/val/test families.
V1 проходит overlap scan; у V2 известны 16 positive-area overlap pairs внутри
двух charts. Его seam labels можно анализировать как другой вариант cuts,
но весь V2 atlas нельзя считать сертифицированным эталоном без исправления.

В первом цикле фиксируются split и hashes, normalization только по train,
выбор best checkpoint только по val и отдельный test после окончания обучения.
Проверка checkpoint/resume на синтетических fixtures подтверждает работу
trainer, но не качество швов на пользовательских моделях. RTX 3070 Ti находится
на другом ноутбуке: его время обучения и VRAM этим экспериментом не измерены.

Правила сбора исходных high→handmade low, сохранения UV/SG/текстур и предотвращения
утечек: [Learned seams](#learned-seams).

### Материалы и воспроизведение

- [AutoUV / merge / контроль с авторскими cuts](LearnedSeamResearch/index.html)
- [Полные PartUV/OptCuts метрики и методика](#where-the-seams-fall-partuv-optcuts-and-geometric-methods)
- [Source-сигналы и ограничения их переноса](#curvature-cavity-and-ao-of-the-source)
- [Команды геометрического benchmark](../../../Tools~/SeamPlacementBenchmark/README.md)
- [Подготовка и первый цикл обучения](../../../Tools~/LearnedSeamBenchmark/README.md)

## Where the seams fall: PartUV, OptCuts and geometric methods

Status: finished comparison of 2026-10-04 on one bust. None of these methods is in the package.

2026-10-04, продолжение chart-merge Experiment #1. Основная цель — швы на
нужных границах формы. Число островов, fill и отсутствие overlaps проверяются
отдельно и не заменяют эту цель. Новые методы пока исследовательские: в Unity
Unwrap/defaults они не включены.

### Сравнение на одинаковой поверхности

Оба `uvbest.fbx` содержат одинаковые 930 welded positions / 1856 triangles /
2784 manifold edges. В сравнениях сохраняется эта геометрия; чужой 5125-face
simplify capture сюда не подмешивается. Проверяются точные позиции и каноническое
соответствие всех граней. UV/нормали авторских эталонов не передаются автоматическим
методам; smoothing groups используются только для оценки результата.

Шов — разрыв UV между концами одного и того же 3D-ребра. Дублирование вершины
ради normals/tangents само по себе швом не считается. Precision измеряет долю
длины полученных швов, совпавшей с эталоном; recall — долю длины эталонных швов,
которая восстановлена. F1 объединяет их. Вес — длина ребра, а не число рёбер.
Дополнительно измерена приблизительная coverage в пределах 0.25% / 1% bbox
diagonal: 9 точек на ребро, точное расстояние до сегментов, вес по длине.

| Готовые UV на этой поверхности | Charts | Precision V1 | Recall V1 | F1 V1 | F1 V2 | Mean / worst stretch | Fill | Overlap pairs |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Текущий xatlas | 76 | 24.50% | 50.12% | 0.329 | 0.392 | 1.033 / 12.887 | 55.84% | 0 |
| Текущий merge | 22 | 25.39% | 30.17% | 0.276 | 0.302 | 1.042 / 2.058 | 54.63% | 0 |
| PartUV / ABF, threshold 1.1 | 64 | 13.80% | 29.79% | 0.189 | 0.233 | 1.070 / 2.393 | 55.95% | 0 |
| PartUV / ABF, threshold 1.25 | 24 | 16.06% | 22.63% | 0.188 | 0.195 | 1.086 / 3.347 | 59.47% | 0 |
| PartUV / ABF, threshold 1.5 | 5 | 18.16% | 12.00% | 0.145 | 0.140 | 1.241 / 8.466 | 45.33% | 0 |
| OptCuts, свободные швы | 1 | 1.32% | 0.25% | 0.004 | 0.009 | 1.436 / 10.241 | 59.94% | 0 |
| Геометрические части → отдельные OptCuts → packing | 12 | 34.97% | 36.37% | 0.357 | 0.321 | 1.260 / 7.401 | 60.68% | 0 |
| Крупные planar regions → xatlas cost 4 / iterations 4 | 93 | 27.09% | 77.11% | 0.401 | — | 1.028 / 3.089 | 49.77% | 0 |
| Crease ≥ 60° (raw proposal) | — | 46.65% | 48.38% | 0.475 | 0.494 | — | — | — |

The last row cuts every edge of 60° and more and is no finished unwrap: 291 edges in 66 pieces. It still scores higher than every
finished unwrap here, against either hand-made layout, so it is the score to beat (no V2 score of the planar regions was kept).

У V1/V2 взаимный F1 0.850: допустимые ручные варианты тоже различаются. Это
проверка сходства с двумя конкретными художественными решениями на одном asset,
а не универсальная оценка качества UV.

**Merge действительно ухудшает нужные границы на этом примере.** Recall V1
падает 50.12% → 30.17%, V2 — 52.45% → 29.80%. Доля сохранённой длины hard
boundaries падает 52.55% → 33.71%; пропущены 88 из 163 рёбер. Relax уменьшает
distortion внутри chart, но не восстанавливает другой путь шва.

### Что именно запущено

**[PartUV](https://github.com/EricWang12/PartUV)**: официальный Linux wheel 0.1.2
cp312, native core SHA256
`41a3feacb3a14d758c20df98c300cee25dfc75471decb1425ccc1cd1dcd641aa`.
PartField features получены на Windows / GTX 980 Ti из официального Objaverse
checkpoint, strict state loading, seed 42, 10 face samples, batch 256. Checkpoint
SHA256 `463efc8a3afd3913142aa025e0125c00f16ef452b8de6a132ebe32bbe7877ee4`.
Авторский hierarchy builder из commit
`46bad07092a9396f00d7e04ea90369ded7de3d18` строит дерево на всех 1856 faces.
Далее настоящий native `pipeline_numpy` выполняет recursive part selection,
ABF с 5 итерациями и собственные split/merge решения. Это полный unwrap pipeline,
не ранний PartField + наш фиксированный Ward clustering.

Для WSL PAMO выключен штатным `unwrap.pamo: false`: исходный default-run
выдавал CUDA 801/invalid argument. Его результаты не считаются успешным GPU
benchmark. Три CPU-варианта завершились без этих ошибок. Упаковка отдельно
через vendored xatlas, 512 / padding 3 / bilinear / rotation; это не платный
UVPackMaster из авторских part-based packing примеров. Все source faces сохранены.
API возвращает один combined component, но фактических UV charts внутри него
64/24/5; счётчик components нельзя использовать как счётчик шелов.

**[OptCuts](https://github.com/liminchen/OptCuts)** commit
`cd2302671af7954f263b0ea93d8419aa943d54be`.
Собран MSVC 19.44 / CMake, только platform/build adaptations, без изменения
оптимизационной энергии. Headless method 0, weight 0.999, symmetric Dirichlet
bound 4.5, bijectivity on, farther two-point initialization. Это минимум длины
шва при ограничении distortion, а не модель художественного выбора границ.
127 iterations; финальная поверхность сопоставлена по каждому ordered corner.
На другом запуске обязательные 12 planar regions решаются по отдельности;
несвязные incident fans на границах разделены без движения source corners.

Порог OptCuts 4.5 и пороги PartUV не равны нашему `mean/worstStretch`:
в таблице stretch = отношение singular values, усреднение по
3D-площади. У свободного OptCuts оно 1.436 / 10.241; у piecewise — 1.260 / 7.401.
Отсутствие overlaps не означает приемлемого distortion или правильных швов.

### Piecewise OptCuts: устранение слишком крупного шела

В первом piecewise результате один chart занимал 63.54% 3D-площади поверхности.
В нём объединялись различные кривые области; средний symmetric Dirichlet bound
не ограничивал локальное растяжение. Введён новый автоматический вариант:
авторское semantic hierarchy PartUV делится по 3D-площади, пересекается с
обязательными planar boundaries, затем каждый connected patch решается OptCuts.
Distortion bound снижен с 4.5 до 4.15. 3D positions/triangulation сохранены.

| Вариант | Charts | Крупнейший chart, 3D-площадь | Mean / worst stretch | V1 recall / F1 | F1 V2 | Overlaps |
|---|---:|---:|---:|---:|---:|---:|
| Первый piecewise | 12 | 63.54% | 1.260 / 7.401 | 36.37% / 0.357 | 0.321 | 0 |
| Area cap 15%, Ed 4.15 | 28 | 12.45% | 1.084 / 3.764 | 49.74% / 0.347 | 0.330 | 0 |
| Area cap 20%, Ed 4.15 | 25 | 16.55% | 1.076 / 3.716 | 49.74% / 0.361 | 0.342 | 0 |
| Area cap 30%, Ed 4.15 | 17 | 24.09% | 1.099 / 3.674 | 38.60% / 0.321 | 0.296 | 0 |
| Area cap 20%, Ed 4.05 | 25 | 16.55% | 1.158 / 3.416 | 51.93% / 0.367 | 0.352 | 0 |

Это совместное изменение partitioning и distortion bound; таблица не выделяет
их независимый причинный вклад. Структурные швы не удаляются ради cap. Если
одна исходная грань превышает лимит, это явный leaf exception; на этой сетке
исключений нет.

Triangle aspect определяется как `sqrt(3)*longestSide²/(4*area)` (equilateral = 1).
На этой исходной сетке 37 faces уже имеют aspect >10. Дополнительное UV-вытягивание
выделяется, когда UV aspect >10 и >1.5× собственного 3D aspect: первый piecewise
даёт 20 таких faces, cap 20% — 5, ручной V1 — тоже 5. Их доля 3D-площади
0.187% → 0.072% (ручной V1 0.035%). Худший UV aspect остаётся около 52, потому
что такие треугольники есть в самой сетке. Это diagnostic threshold, не критерий
художественного качества всех швов.
Сходство швов остаётся неполным; вариант исследовательский и пока не Unity default.

Дополнительный прогон с теми же partitions cap 20%, но Ed 4.05, уменьшил
UV-induced slivers до 2 (0.014% 3D-площади) и улучшил worst stretch 3.716 → 3.416.
Однако mean stretch ухудшился 1.076 → 1.158, fill снизился 51.13% → 49.05%.
Seam F1 повысился лишь 0.361 → 0.367. Это не безусловно лучший preset:
ограничение энергии OptCuts не является ограничением нашей отдельной stretch
метрики. UV relax сам по себе
не изменит художественно неверный путь шва. Следующее улучшение должно выбирать
разрезы по структурным границам и локальному distortion, а не одной площади шела.

### Другие проверки и вывод для следующего изменения

Отдельно реализованы geometry-only normal-proxy graph cuts, shape-thickness
segmentation (25 inward rays), planar patches и crease thresholds/components.
Они не используют авторские labels или source classifier, обученный на этом же
asset. Это собственные исследовательские методы, не запуск CGAL VSA/SDF.
Границы каждого region proposal проверены в настоящем xatlas с обязательным
`faceMaterialData`; xatlas может добавлять внутренние разрезы. Контроль без
regions воспроизводит текущий baseline точно по UV-метрикам.

216 таких unwrap runs включают 24 ранних normal-proxy варианта без spatial suffix;
они сохранены для просмотра и не служат выбором нового алгоритма. Актуальный
`relocate.py` генерирует имена с `spatial0/25/100`. Локальная полная галерея
содержит 221 исходный render плюс отдельный обзор полноценных PartUV/OptCuts.
Raw proposal F1 не смешивается с F1 окончательных UV.

В исследовательском xatlas cost 2 / iterations 4 улучшил fill 55.84% → 59.57%
и worst 12.89 → 2.24, но ухудшил seam F1 0.329 → 0.289. Cost 4 / iterations 4 /
roundness 0.01 повысил F1, однако создал 3 intra-chart overlaps. Поэтому новый
набор defaults не принят только по fill или chart count.

Следующая архитектура должна сначала планировать и защищать структурные границы,
затем выбирать дополнительные разрезы и параметризовать каждый patch. Для
PartUV требуется оценивать реальное расположение semantic boundaries; для
OptCuts — задавать обязательные/предпочтительные cut constraints, иначе его
целевая функция удаляет нужные художественные разрезы. Пока ни один испытанный
вариант не воспроизвёл пользовательский эталон достаточно хорошо для замены
Unity Unwrap по умолчанию.

Полный PartUV включает компоненты NVIDIA с non-commercial research/education
use limitation в [LICENSE](https://github.com/EricWang12/PartUV/blob/main/LICENSE).
Локальный исследовательский запуск не означает возможность включить весь этот
pipeline в распространяемый commercial Unity package. Чужой код/weights/DLL
в PR не добавлены.

### Проверка и рендеры

Финальный повтор 2026-10-04: 18 Python checks passed. Проверяются geometry correspondence, UV continuity при duplicate normals,
truncated captures, closed manifold gate, length weighting, near-segment distance,
graph-cut exhaustive oracle/energy decrease, adjacent intra-chart folds и boundary
fan splitting, surface-area hierarchy bound и scale-invariant triangle aspect.
Standalone C++ probe собран успешно. Для каждого полного UV
проверены positive-area triangle intersections, mixed winding, zero area и bounds.
Это не новый Unity Editor test run: production Editor/Native~/Plugins не менялись.

Tools: [SeamPlacementBenchmark](../../../Tools~/SeamPlacementBenchmark/README.md).
Локально `_results~/seam-placement/preferred-renders/index.html` показывает
PartUV/OptCuts и оба эталона, а `renders/index.html` — все геометрические прогоны.
Каждый PNG содержит параметры, реальные UV, validation и SHA256 capture;
обзорные листы и `quality.csv` лежат рядом. Приватные meshes/captures остаются локально.

## Curvature, cavity and AO of the source

Status: finished experiment of 2026-10-04 on one asset. The source's signals help to find hard edges and add nothing for the UV seams off them; no weight was changed.

2026-10-04, продолжение chart-merge Experiment #1. Проверка на source
`Meshy_AI_Distinguished_Bust_0925154648_texture`, двух сохранённых версиях
`uvbest.fbx` и actual simplify input из предыдущих прогонов.

**В текущем Unwrap/merge source curvature, cavity и AO не корректируют веса.**
Source AO используется в bake. xatlas получает позиции/индексы simplify,
усреднённые normals этой сетки и общие chart weights; переданные в IndexedMesh
normals не передаются через нынешний native unwrap ABI. Поэтому геометрические
normal-deviation costs косвенно учитывают форму simplify, но high-poly source
не даёт им дополнительных деталей. Merge работает с UV-швом, stretch,
overlap и packing. Смена production/default weights в этом исследовании не введена.

Измерения показывают дополнительную информацию для smoothing boundaries.
После удаления hard edges преимущество для оставшихся UV-швов исчезает.
Это не доказательство, что source бесполезен для UV; это отсутствие подтверждения
достаточного правила выбора авторских разрезов на этом asset.

### Что сопоставлено

- High-poly: 30288 triangles, 16847 indexed vertices / 15146 position-welded vertices.
- Ручной target: общая исправленная геометрия 1856 triangles / 2784 manifold edges.
  V1: 204 UV seam edges, V2: 270; обе версии имеют 163 hard smoothing edges.
  Общие UV seam edges: 193, union 281, Jaccard 0.687. Source и геометрия одинаковы,
  поэтому различие швов не может объясняться только изменением source-сигналов.
- Actual simplify: 1997 triangles / 1001 vertices / 2990 manifold edges; current
  merged layout имеет 472 UV seam edges на них. Non-manifold edges не являются
  двусторонними edge samples в этом сравнении.

Source захвачен через production `RemeshSource.Capture(... geometryOnly:true)`.
Его позиции нормализованы по bounds diagonal. Ориентация source/reference совпала:
перестановка XYZ и знаки +++; ICP/deformation registration не применялись.
Для reference используется его нормализация по bounds; actual simplify
использует точно сохранённый source root frame. Медиана ближайшей source vertex
для reference — 0.195% diagonal; это только alignment check, не ошибка проекции
на треугольную поверхность. Сглаживание извлечено из raw FBX masks, сопоставление
triangle centroids после axis conversion: max residual 2.52e-8 normalized units.

На каждой стороне каждого edge использованы t=0.2/0.5/0.8 и небольшой сдвиг
5% к face centroid. Результат — 16704 samples reference и 17940 samples simplify.
Проекция использует production fitted cage: distance 0.02 diagonal,
smoothing 2, fitted reach; facing-filtered ray из наружной cage через target,
затем production bounded nearest fallback. Source winding probe = +1.
Source features интерполируются barycentric на найденной source face.

Проверены:

- Signed cotangent mean-curvature estimate и его absolute value на welded source.
- Signed area-weighted normal height (cavity/convexity proxy) и local normal
  variation на радиусах 1%, 3%, 7% source diagonal.
- Геометрический AO на source через actual `SourceAoBaker` на радиусах 1%, 5%,
  20%. 128 sphere directions (приблизительно половина в выбранной hemisphere),
  cosine weighting, linear distance falloff, bias 0.0001, intensity 1, ground off.
  В таблицах AO-сигнал — occlusion=`1-visibility`.
- Расстояние projection hit и расхождение source normal с simplify face normal.

Текстурные curvature/cavity/AO и source normal map в этом сравнении не участвуют.
Это геометрические source-сигналы с импортированными vertex normals. Значения
сняты в нескольких samples, а не по полной поверхности каждого triangle.

### Projection confidence

| Измерение | Reference | Actual simplify |
|---|---:|---:|
| Samples | 16704 | 17940 |
| Bounded nearest fallback | 33 | 37 |
| Misses | 0 | 0 |
| Median hit distance / source diagonal | 0.0729% | 0.0565% |
| P95 distance | 0.2625% | 0.3142% |
| Max distance | 1.978% | 10.606% |
| Median dot(source normal, target face normal) | 0.976 | 0.975 |
| P05 normal dot | 0.585 | 0.531 |
| Samples с distance >2% | 0 | 10 |
| Samples с source/target normal dot <0 | 121 | 123 |

Нулевой miss не гарантирует правильную correspondence. Фitted cage может принять
далёкий hit; normal mismatch может означать потерю формы при simplify, ошибочную
correspondence или проблемную shading normal. На simplify 132 samples (0.74%)
имеют distance>2% или normal dot<0. Перед изменением production weights нужен
confidence/fallback; эти флаги — диагностика, не уже внедрённый reject threshold.

### Связь с ручными границами

Для каждого edge агрегированы mean, max absolute value, std и difference двух
сторон каждого source field, плюс projection distance/normal disagreement.
Контроль: dihedral angle и edge length исправленного ручного low-poly target.
Классификация границ выполняется на общей геометрии двух эталонов; actual simplify
проверен отдельно по качеству проекции и source-сигналам, без переноса ручных edge
labels на его другую топологию. Пять GroupKFold folds над
5×5×5 spatial cells, в данных 88 непустых blocks. Соседи внутри block всегда
в одной fold. На границах blocks spatial exclusion buffer не вводился.
Зависимые features, включая AO больших радиусов, могут пересекать blocks.

Все feature families используют одну заранее фиксированную конфигурацию Random
Forest: 180 trees, max depth 6, min leaf 12, max features 0.7, balanced class
weights, seed 73. Это исследовательский классификатор, не production seam planner.
ROC AUC измеряет ранжирование positive/negative edges, **не процент правильных
границ**. Average precision учитывает редкость положительных labels.

| Target | Low angle + length | + source AO | + source curvature/cavity | + source и projection |
|---|---:|---:|---:|---:|
| Hard smoothing boundaries | 0.844 | 0.880 | 0.898 | **0.903** |
| Все UV-швы V1 | 0.808 | 0.816 | 0.825 | **0.827** |
| Все UV-швы V2 | 0.801 | 0.805 | **0.832** | 0.830 |

Average precision для low → all source: hard 0.279→0.424, UV V1
0.285→0.390, UV V2 0.327→0.485. AO увеличивает precision некоторых верхних
кандидатов, но общий AUC для UV меняет мало; на V2 добавление AO/projection
к curvature family не улучшает AUC. Source fields не заменяют low geometry:
source/projection family без dihedral/length даёт 0.890 / 0.803 / 0.815.

500 paired spatial-block bootstrap resamples для изменения AUC low → all source:

| Target | Δ AUC | 2.5–97.5 percentiles | Δ average precision | 2.5–97.5 percentiles |
|---|---:|---:|---:|---:|
| Hard boundaries | +0.059 | +0.032 … +0.088 | +0.145 | +0.051 … +0.226 |
| UV V1 | +0.020 | −0.013 … +0.048 | +0.105 | +0.024 … +0.160 |
| UV V2 | +0.029 | +0.006 … +0.051 | +0.157 | +0.099 … +0.205 |

Это интервалы при resampling blocks **этого asset** с уже полученными OOF scores,
не доказательство переносимости на другие модели и не повторное обучение во
всех bootstrap samples. Для V1 диапазон AUC включает отсутствие преимущества.
Среди отдельных source признаков заметны normal variation на радиусе 1%,
source/target normal disagreement и cavity/convexity magnitude на радиусе 3%.
Необработанная curvature на одном vertex не стала достаточным правилом шва.

Alone, for hard edges (AUC): the edge angle 0.847, source / target normal mismatch 0.805, cavity at a radius of 3% 0.766, normal variation at 1%
0.761. The UV seams of both layouts rank them much the same, normal variation ahead of cavity. The gain in average precision stays above zero for
all three targets, the gain in AUC does not for V1.

### Критический контроль: UV-швы на smooth edges

V1: 161 из 204 UV-швов уже совпадают с hard edges; V2: 155 из 270.
Поэтому общий UV score частично вознаграждает предсказание сглаживания.
Все 163 hard edges удалены; осталось 2621 edges и 43/115 UV-швов:

| Target на smooth edges | Low | + AO | + curvature/cavity | + all source |
|---|---:|---:|---:|---:|
| UV V1 | 0.530 | 0.567 | 0.522 | 0.505 |
| UV V2 | 0.703 | 0.694 | 0.694 | 0.690 |

Для V1 дополнительно остаётся очень мало positive examples. Для V2 average
precision вырастает 0.118→0.174, но AUC не улучшается. Сигналы помогают
выделить часть кандидатов; они не восстановили авторские мягкие разрезы.
Число совпавших hard edges в top-163 OOF candidates выросло 54→74, UV V1
в top-204 — 76→83, UV V2 в top-270 — 117→137. Даже top-K не даёт готовой
структуры islands. Эти classifier checks не проверяют disk topology, длину
необходимых cuts, overlap-free parameterization или final atlas packing.

### Следствие для алгоритма

Измерения поддерживают мягкий source prior для smoothing boundaries на этом asset.
Source-aware оценка потери формы/normal variation при simplify с projection confidence
остаётся перспективным направлением, но её влияние на конечную сетку не проверено.
Curvature/cavity можно проверять как вес сохранения деталей и stretch penalty,
AO — как дополнительный visibility prior при выборе между допустимыми cuts.
Это кандидаты для следующего controlled experiment, а не уже доказанные defaults.

Выбор UV-разрезов требует отдельно учитывать связность, допустимую topology chart,
структуру протяжённых cuts и параметризацию. Высокая curvature/AO не означает
обязательный UV-шов; низкая curvature не разрешает merge, который закрывает
необходимый cut и создаёт непараметризуемый или пересекающийся chart. Порог для
повторения artist layout не выбран. Подгонка весов по двум версиям одного бюста
пока не оправдывает включение новых production/default weights.

### Проверка и файлы

Unity 6000.2.6f2: все projection/AO arrays reference и actual simplify повторены
бит-в-бит с фиксированными samples/seed. Portable helper scripts повторили
alignment, labels, projection и исходные CV scores. Runtime Editor/Native/Plugins
не менялись. Гарантии валидности прежнего merge не заменены классификатором.

- [Протокол и переносимый harness](../../../Tools~/SourceSignalsBenchmark/README.md).

Все сырые source/reference meshes, per-edge feature tables, query и projection
buffers остались локально в scratch-проекте. Оба ручных FBX — версии одной модели, не независимый
train/test набор. Второй reference сохраняет известные 16 intra-chart overlaps;
labels отражают его швы, а не сертификат идеальности. Изменение source materials,
AO radius, sample count, feature estimators или target registration требует
отдельной повторной проверки.

## Learned seams

Status: open. No model has been trained on real layouts; the rules for collecting them are below.

2026-10-04, продолжение chart-merge Experiment #1 / PR #214.

Геометрическая фаза завершена. [Итог, финальные проверки и переход к обучению](#завершение-геометрического-uv-эксперимента).

Добавлен первый исполнимый `train.py`: независимые train/val/test, проверка
hashes/geometry, train-only normalization, val-only checkpoint/threshold и
сохранение/resume состояния. [Команды для ноутбука](../../../Tools~/LearnedSeamBenchmark/README.md#first-local-training-cycle).
Проверка на synthetic fixtures подтверждает механику trainer; художественная
UV-сеть на пользовательском наборе ещё не обучалась, FBX/SG ingestion остаётся
следующим этапом. [CUDA-проверка](LearnedSeamResearch/TRAINER_VALIDATION.json).

Переходим к обучению расположения швов на авторских примерах. Это обоснованная
гипотеза, но пока не доказано, что она даст нужное качество или является единственным
решением. Текстовая LLM для первого прототипа не требуется: вход и выход удобно
представить графом рёбер меша. Маленькая графовая сеть уже проверена на локальной
видеокарте, **без обучения**. Production Unwrap и его defaults этим исследованием
не изменены.

### Что проверено на бюсте

Все новые UV-прогоны используют одну поверхность: 930 геометрических вершин,
1856 треугольников, 2784 рёбер. Авторские UV не передаются автоматическому AutoUV.
Позиции, связность и winding новых AutoUV/SLIM outputs проверены точно. В контроле
SLIM авторские UV используются только для восстановления cut topology; все
координаты строятся заново. Это **контроль с заданными швами**, а не автоматическое
предсказание и не доказанный оптимум.

| Метод | Charts | Seam F1 V1 | Triangle fill | Mean / worst stretch | Overlap pairs внутри chart |
|---|---:|---:|---:|---:|---:|
| Ручной V1 | 18 | 1.000 | 69.14% | 1.081 / 5.699 | 0 |
| Прежний merge | 22 | 0.276 | 54.63% | 1.042 / 2.058 | 0 |
| AutoUV cone 35° | 13 | 0.213 | 42.26% | 1.236 / 11.953 | **51** |
| AutoUV cone 50° | 12 | 0.172 | 53.42% | 1.337 / 50.729 | **59** |
| AutoUV cone 65° | 9 | 0.240 | 43.95% | 1.344 / 43.618 | **42** |
| Авторские cuts → AutoUV solver | 18 | 1.000 | 46.38% | 1.079 / 6.323 | **9** |
| Авторские cuts → SLIM → square xatlas packing | 18 | 1.000 | 50.45% | 1.105 / 4.523 | **0** |

F1 взвешен длиной рёбер и оценивает совпадение с конкретным V1, не универсальное
художественное качество. Triangle fill — сумма UV-площадей треугольников;
для вариантов с overlaps она считает перекрытую площадь повторно. Stretch —
отношение сингулярных значений локального отображения, среднее взвешено 3D-площадью;
оно не оценивает все виды area distortion. Ни один новый автоматический вариант
не принят как замена Unwrap.

Полный intersection scan включает соседние и несоседние треугольники одного
шелла, а также разные шеллы. Нулевая площадь контакта разрешена. Численные пороги:
overlap area > max(1e-16, min(triangle areas) × 1e-8); zero-area |cross| ≤ 1e-14.
У всех семи outputs ноль mixed-winding faces, zero-area faces и UV vertices вне
атласа. Поэтому одной проверки winding недостаточно: AutoUV даёт внутренние
пересечения при согласованной ориентации всех треугольников.

Сохранены [все отдельные UV PNG](LearnedSeamResearch/README.md),
[HTML-галерея](LearnedSeamResearch/index.html),
[полные quality metrics с SHA256](LearnedSeamResearch/quality.csv),
[оценки расположения швов](LearnedSeamResearch/scores.csv).

![Реальные UV на одинаковой геометрии](LearnedSeamResearch/overview-01.png)

![Точные швы на графе; прозрачная модель показывает также обратную сторону](LearnedSeamResearch/SEAM_PLACEMENT.png)

#### Контроль параметризации и упаковки

AutoUV — отдельный исполняемый геометрический baseline, исходники автора
`f0e0ff8963210b35e362a15eaf56d88d07fdd778`. Проверены max_cone_deg 35/50/65,
weld=False, requested resolution 512, padding 3; остальные настройки автора
сохранены. Код и приватные captures не включены в пакет.
[Официальный AutoUV](https://github.com/visualbruno/AutoUV).

Для SLIM все 18 authored charts проверены как диски: chi=1, одна boundary loop,
manifold edge incidence. Граница помещена на окружность; внутренние вершины
решаются положительным uniform Laplacian. Затем свободная граница и symmetric
Dirichlet SLIM, checkpoints 10/20/30. После каждого checkpoint — полный скан
пересечений, при отказе сохраняется предыдущий валидный результат. На этом
бюсте все charts приняли checkpoint 30. Итоговый packed float32 atlas проходит
отдельный полный gate перед записью успешного JSON.
[Точный отчёт контроля](LearnedSeamResearch/SLIM_CONTROL.json).

Упаковка тоже оказалась отдельной проблемой. Skyline AutoUV масштабирует padding
вместе с атласом: для SLIM получено около 1.86 px между bbox вместо заявленных
3 px при 512. Его packFill означает **bbox coverage**, например 82.87% при
реальном triangle fill 46.38% у AutoUV solver control. Эти величины не смешиваются.

Standalone xatlas выдаёт прямоугольный raster 462×366. Деление U/V отдельно на
width/height растягивало острова: mean stretch 1.103 → 1.302. Добавлен режим
`pack-square`, который делит обе координаты на max(width,height). Он сохраняет
форму, но оставляет свободную полосу в квадрате: fill 50.45%, mean 1.105.
Raster padding 3 соответствует примерно 3.325 px в конечной текстуре 512².
Режим `pack` сохраняет прежнее поведение; Unity/native plugins не менялись.

Даже с точными швами форма островов и упаковка не воспроизводят эталон. Один
круговой seed и 30 итераций не устанавливают нижнюю границу возможного distortion.
Ручной V1 также имеет chart density CV 11.78% против 0.53% у нового контроля:
авторское распределение масштаба островов — ещё одна отдельная степень свободы.

### Какие обучаемые методы можно использовать

Доступность проверена 2026-10-04; сведения ниже могут измениться после релиза.
Числа из статей не считаются нашими результатами на бюсте.

| Метод | Полезная идея | Доступность для нового теста |
|---|---|---|
| GraphSeam | Обучение GNN на желаемом авторском стиле швов, графовый postprocess | Подтверждена постановка в статье; официальный исполняемый релиз не найден |
| SeamFlow | Генерация согласованных seam probabilities непосредственно на рёбрах | Официальная страница показывает Code soon / Models soon; модель около 712M parameters |
| SeamGen | Локальное внимание по графу + глобальный mesh context, заданные/запрещённые швы | Статья доступна; официальный код/веса для воспроизводимого запуска не установлены |
| MeshTailor reproduction | Pointer decoder строит цепочки по соседним вершинам существующего меша | Неофициальные training/inference исходники и checkpoint доступны; обучение на одежде |

[GraphSeam](https://arxiv.org/abs/2011.13748) прямо рассматривает создание
собственного artist dataset. Это наиболее близкое подтверждение самой идеи
обучения на ваших работах.
[SeamFlow: страница авторов](https://meshy-dev.github.io/seamflow/),
[архитектура в Appendix A](https://arxiv.org/html/2609.04751v1),
[SeamGen](https://arxiv.org/html/2607.12379v1).

У оригинального [MeshTailor](https://meshtailor.github.io/) код пока TBA.
У [неофициальной репродукции](https://github.com/Xinghan-Wang/meshtailor) есть
checkpoint ~1.14 GB, обученный на 100k garments. Это размер файла, не требуемая
VRAM. Автор проверял RTX 5080 16 GB, требуется отдельный Michelangelo encoder;
инференс на нашей GTX 980 Ti ещё не проверен. Предобработка по умолчанию
упрощает до 1000 faces: для честного сравнения нужны loader без decimation и
наши исходные 1856 faces. Для Maxwell нужен FP32; training reproduction требует
адаптации без обязательного BF16. MIT у reproduction не заменяет GPL-3.0/отдельные
terms upstream encoder. Веса в этом исследовании не скачивались.

ArtUV, SeamGPT и SeamCrafter проверены, но подтверждённого публичного полного
inference с весами для нашего запуска пока нет:
[ArtUV repo](https://github.com/chenyg59/ArtUV),
[SeamGPT project](https://victorcheung12.github.io/seamgpt/),
[SeamCrafter repo](https://github.com/chenyg59/SeamCrafter).

### Маленький локальный baseline

Добавлен `Tools~/LearnedSeamBenchmark/model_probe.py`: 4 residual message blocks,
width 64, masked mean/max соседних рёбер; binary-logit head получает также global
mean/max. **79 169 parameters**. На реальном графе бюста 2784 edges × 2 geometry
features, batch 1, FP32 прошли forward/backward с конечными logits/gradients.

Локальный замер: GTX 980 Ti 6 GB / CC 5.2, Torch 2.5.1+cu118 / CUDA 11.8.
Peak allocated 53.7 MiB; peak reserved 78 MiB; incremental peak 37.0 MiB.
Счётчики относятся к PyTorch tensors после warmup, исключают CUDA context и
другие приложения. Это один проход **без optimizer, обновления параметров,
обучения или UV prediction**. Он подтверждает вычислительную выполнимость такого
baseline, а не достаточность архитектуры и не память полноценного обучения.
[Исходные численные показания и hashes](LearnedSeamResearch/MODEL_CAPACITY.json).

Два текущих признака — edge length / bbox diagonal и dihedral angle — нужны
для capacity probe. Для обучения семантическим границам потребуется проверить
более богатые признаки: положение/нормали в нормализованном object frame,
контекст нескольких масштабов, curvature/thickness; source AO/cavity добавлять
отдельной ablation с confidence проекции. Предыдущий
[source-signal эксперимент](#curvature-cavity-and-ao-of-the-source) не показал улучшения общих
UV-разрезов после исключения hard edges, поэтому source weights не принимаются
вслепую. Smoothing groups и UV seams — отдельные targets.

### Данные и следующий проверяемый этап

#### Требования к сбору: UV, сглаживание и топология

Основной набор — существующие пары **high-poly → авторский low-poly**, даже если
low-poly построен с нуля. История `simplify_before → artist_corrected` не
обязательна. Такая пара даёт эталон поверхности, топологии, UV и сглаживания;
она не содержит соответствия индексов вершин или записи операций редактора.
Для первого UV/SG пилота достаточно авторского low-poly с готовой развёрткой,
правильными hard/soft границами и финальными normals. Предпочтительный переносимый
формат — FBX; оригинальную `.max`-сцену сохраняем вместе с экспортом, если есть.
Для начала удобны target meshes примерно 500–10000 triangles; это ограничение
первого эксперимента, не фильтр для удаления более крупных моделей из архива.
Source может иметь гораздо больше faces и обрабатываться отдельно.

На первой партии из 5–10 разных объектов проверяем импорт и сохранение labels.
Для первого обучения ориентир 20–50 независимых объектов со сходной задачей;
сначала приоритет органике. Конструкционные объекты помечаются отдельно и не
заменяют органические примеры. Ни одно из этих чисел не гарантирует качество.
Размер независимого test важнее количества LOD/UV-вариантов одного объекта.

| Файл на объект | Для чего | Обязательность |
|---|---|---|
| `source.*` и исходная сцена | High-poly, материалы и исходное состояние объекта | Для source-aware обучения и регенерации плохих входов |
| `artist_final.fbx` | Авторская low-poly геометрия, все UV channels, SG/explicit normals, material IDs | Минимум для UV/SG |
| `artist_editable.max` и другие native files | Quad/ngon structure, stack, turned edges и редактируемое состояние | Сохранить всё доступное вместе с экспортом |
| `textures/` и внешние зависимости | Base color, normal, height/displacement, opacity, masks, decals, исходники карт, XRefs/proxies | Сохранить всё доступное сейчас; для geometry-only пилота карты не обязательны |
| `variants/` | LOD, другие хорошие UV/топологии, позы | Сохранить и отметить основной вариант |
| `raw_remesh`, `simplify_before`, `artist_corrected` | История реального исправления, если уже существует | Дополнительные данные; специально восстанавливать историю не нужно |
| `notes.txt` | Связь high/low, общий исходник/семейство, основной хороший вариант, намеренные отверстия/stacking | Краткие сведения, если известны |

Одна папка — один исходный asset. Имена файлов условные: существующие файлы
можно сохранить с исходными именами и указать роли в manifest, не экспортировать
повторно весь архив. Если один файл выполняет несколько ролей, это отмечаем
в описании объекта. Варианты одного объекта кладём в его `variants/`,
помечаем основной рекомендованный вариант; противоречивые seam labels разных
авторских решений не усредняем в единственную цель. Все варианты остаются
в одном train/val/test group.

Пример структуры — **протокол сбора**, не уже поддерживаемый FBX manifest:

```text
dataset/
  bust_001/
    artist_final.fbx
    artist_editable.max
    source.fbx
    source_editable.max
    notes.txt
    variants/
    textures/
    dependencies/
```

Сбор разделён на **неизменяемый архив оригиналов** и производные данные. В архив
копируем исходные байты без weld, нормализации, Reset XForm или повторного
сохранения сцены. Сохраняем оба представления topology — редактируемые polygons
и фактическую triangulation; все UV channels и per-corner indices, SG face masks,
explicit corner normals, material face IDs/параметры, units/axes, node transforms,
иерархию/instances. В native scene сохраняются также stack, rig/weights и поза,
если они есть. Только FBX не гарантирует сохранение всего состояния Max.

Normal/displacement/opacity maps могут содержать детали, которых нет в source
geometry; поэтому их отсутствие не мешает geometry-only пилоту, но потеря при
сборе ограничит будущие эксперименты. Сохраняем также исходники текстур и внешние
зависимости сцены. Архивирование явно перечисленных папок не обнаруживает
автоматически XRefs, proxies или texture paths за их пределами. Полноту пакета
нужно проверить при сборе зависимостей в исходном DCC; неизвестные и отсутствующие
зависимости отмечаем явно, а не считаем комплект полным.

[`archive.py`](../../../Tools~/LearnedSeamBenchmark/archive.py) копирует явно указанные
файлы/папки в новый архив и фиксирует roles, исходные пути и SHA256 каждого файла.
Это сохранение оригиналов, не FBX/Max importer и не извлечение всех полей сцены;
dependency discovery и completeness verification остаются false.
[`README`](../../../Tools~/LearnedSeamBenchmark/README.md) описывает отдельный archival
manifest. Приватные модели остаются вне Git. Поиск по всему диску не запускается.

Не нужно вручную запекать curvature/AO, собирать NPZ или рендерить картинки.
Автоматические import/QA/correspondence/features/rendering нужно дополнить
в коллекторе; нынешний `prepare.py` принимает внутренние captures. Curvature,
AO и остальные вычисляемые поля получат отдельные версии/config/hash и смогут
пересчитываться из сохранённого source без нового обхода диска. Отсутствующие
данные исключают только соответствующий вид supervision: хороший FBX без source
пригоден для UV/SG, source + final пригодны для оценки/обучения качества topology,
но не восстанавливают конкретные ручные действия.

В FBX exporter включаем Smoothing Groups и сохраняем explicit normals, выбранный
UV channels и material assignments. Для машинной triangle-копии фиксируем
триангуляцию и сохраняем turned edges; редактируемую quad-версию не уничтожаем.
После первой экспортной партии проверяем roundtrip по faces/UV/SG. В Max
Preserve edge orientation может конвертировать Editable Poly в triangulated
Editable Mesh; настройки и проверка описаны в
[Autodesk FBX Geometry](https://help.autodesk.com/cloudhelp/2025/ENU/3DSMax-Interoperability/files/GUID-249100FE-67BE-43B8-AF12-D20703CDF8D1.htm).

Все стадии одной пары сохраняются в общей системе координат с известными units
и transforms. Не применять независимый Reset XForm/центрирование к каждому
файлу перед сбором. Нормализацию и axis conversion проводим согласованно после
сохранения оригиналов. Анимация/rig для статического пилота не нужны; если модель
skinned, сохраняем исходник и отдельную статическую копию выбранной позы.

Хороший target: осмысленные швы, приемлемый distortion/density, правильное
сглаживание, отсутствие случайных дыр, duplicate/degenerate faces и overlaps.
Открытые поверхности допустимы: отмечаем намеренные boundaries. Для первого
атласного пилота предпочтительны UV в 0–1 без stacking; намеренные mirror/tiling/
UDIM cases сохраняем и помечаем отдельно, иначе QA ошибочно сочтёт их браком.
Существующие плохие meshes сохраняем без исправления. Нынешний seam preparer
отклоняет обнаруженные duplicate/degenerate/nonmanifold и inconsistent-winding
случаи, но принимает manifold open meshes: он не отличает случайную дырку от
намеренной границы и помечает её как forced boundary. Поэтому дефект/намерение
нужно хранить отдельно; source-aware hole QA и topology ingestion ещё предстоит
реализовать. Задача QA — сохранить метки дефектов, а не стереть причину.

#### Комплексные данные и разделение задач обучения

План расширения dataset включает geometry graph, vertex/edge/face normals,
площади/длины/углы/aspect, connected components, boundaries, manifold/Euler
checks; авторские UV cuts/parts, local UV Jacobians и chart density; отдельные
hard/soft edge и explicit-normal targets. SG IDs и chart IDs сами по себе
произвольны: учим отношения/границы, а не номер группы.
Авторские SG/explicit normals не подаются как скрытая готовая подсказка модели,
которая их предсказывает: входные normals для этого baseline вычисляются из
геометрии/source. Пользовательские locks — отдельное явное условие.

При наличии source рассчитываем curvature/cavity, normal variation и AO на
нескольких радиусах, проверяем полезность AO с обеих сторон, оцениваем thickness,
source distance/normal error. Эти поля проецируются геометрически в samples
текущего входного mesh с confidence; draft UV для такой проекции не требуется.
Для raw/повреждённого входа нельзя брать feature sampling positions/normals
с авторского teacher: его данные используются для labels/loss/QA, а не входных
подсказок. High-poly source может быть входом, поскольку доступен в pipeline.
Texture normal map не заменяет физическую source geometry. Пиксельные признаки
материалов оставляем отдельным дополнительным каналом: цвет сам по себе не
задаёт topology. Не каждый из перечисленных признаков будет полезен модели —
это проверяется на фиксированных splits, geometry-only против source-aware.

**Сейчас реализованы** capture→edge graph/seam labels и два geometry features;
source projection/curvature/cavity/AO проверялись в отдельном
`SourceSignalsBenchmark`. Их общей автоматической подготовки для набора,
FBX/SG ingestion и topology trainer пока нет. План расширения не следует
принимать за уже существующий сбор всех параметров.

Планируемый первый trainer — supervised graph model с двумя отдельными edge targets:
UV cut и hard/soft boundary, weighted BCE/контроль дисбаланса positives.
Обучение FP32 с AdamW; LR/regularization и early stopping выбираем по validation.
Связность швов обеспечивается отдельным decoder и проверкой topology charts,
а не одним threshold. Авторские junctions допустимы: требовать degree=2 везде
было бы неверно. Затем валидный solver/relax и packing; случайный номер острова,
его перенос/поворот в атласе не являются координатной regression-целью.
Это первый baseline, не гарантия воспроизведения авторского стиля; при
противоречивых layouts понадобится conditioning/генерация нескольких вариантов.

Topology correction — отдельный следующий эксперимент. Исходная авторская
low-poly служит эталоном формы/feature preservation/edge flow и качества, а не
обязательной сеткой с тем же количеством/индексами вершин. Начальный подход —
ранжирование допустимых local edge flips/collapse/split и source-constrained
vertex moves. При изменении connectivity MSE по одноимённым индексам не подходит;
нужны surface correspondence и сравнение ошибок/границ/качества треугольников.
Оценку candidates строим по source fidelity и авторскому quality reference,
а не единственной цели инвертировать edit log искусственной порчи.
Нельзя требовать точного совпадения с high-poly: допустимая ошибка зависит от
poly budget и выбранного авторского упрощения. Одного уменьшения source distance
недостаточно для оценки художественного качества topology.

#### Реальные плохие входы и искусственная порча

**Основной поток:** запускаем сохранённый high-poly через реальный voxel/remesh/
simplify с несколькими настройками и бюджетами. Это даёт реальные ошибки нашего
пайплайна без требования к пользователю сохранять историю моделирования.
Фиксируем версию pipeline, параметры и выходные стадии. Авторский low-poly
служит независимым эталоном; ручные UV/SG на другой connectivity требуют
проекции цепочек и confidence. Неоднозначную проекцию не выдаём за точный label;
нужное отсутствующее ребро остаётся задачей topology, а не UV threshold.

**Дополнительный поток:** сначала восстанавливаем геометрическую connectivity
из native topology/доверенных исходных связей, устраняя render-vertex splits от
UV/SG/normals. Действительно раздельные совпадающие поверхности остаются раздельными;
слепой global weld неверен. При неоднозначной connectivity пример требует проверки.
Только затем портим копии несколькими независимыми
способами: локальное tangential/normal displacement, smoothing, edge flips с
плохими диагоналями, разные decimation/remeshing методы и локальное изменение
плотности. Интенсивность зависит от масштаба и кривизны; значения ещё нужно
калибровать по реальным ошибкам, готовых проверенных defaults нет. Один генератор
порчи не должен стать единственным источником обучения.

Обычные аугментации проходят gates: не создают случайных holes, nonmanifold,
degenerates, foldovers и новых boundaries; сохраняют намеренные компоненты/края.
Удаление faces, плохие fans и другие topology defects — отдельный набор для
ремонта, который нельзя автоматически считать чистым UV/SG примером. Нынешний
seam preparer отклоняет invalid fans, но может принять случайную manifold дырку;
defect metadata и source-aware hole проверка нужны отдельно. Будущая
проверка должна подтвердить исправление дефекта и отсутствие новых повреждений;
заполнять отверстие без свидетельства source surface нельзя. Ни генераторы,
ни topology trainer, ни перенос labels между разными topology ещё не реализованы.

Нельзя гарантировать, что сеть не выучит обратный принцип генератора. Это частный
случай [shortcut learning](https://arxiv.org/abs/2004.07780): успех на похожих
искусственных данных может не переноситься на реальную задачу. Протокол ниже —
инженерная проверка этого риска, не доказательство его полного устранения:

1. Разделяем исходные asset/family на train/val/test **до** генерации вариантов.
   Все LOD, UV-версии, реальные pipeline outputs и повреждения одного семейства
   сохраняют общий split. Один бюст с тысячей повреждений остаётся одним объектом.
2. Резервируем отдельные способы порчи и их сочетания, которых нет в train.
   При оценке UV/SG убираем из входа авторские UV, SG и explicit normals;
   геометрические normals рассчитываем заново. Attribute-induced vertex splits
   устраняем **до** порчи: независимый jitter дублей оставил бы cracks точно вдоль
   авторских seams. Exact-position weld нынешнего preparer не восстановит уже
   разошедшиеся дубли. Generator IDs, edit logs, названия
   файлов и target-derived features не поступают в модель. Перестановка vertex/
   face IDs не должна менять геометрический результат.
3. Сравниваем real-pipeline-only, synthetic-only и смешанное обучение на одинаковых
   исходных семействах и сопоставимых бюджетах. Преимущество на синтетическом
   validation само по себе не оправдывает внедрение.
4. Главная проверка — реальные необработанные outputs нашего remesh/simplify на
   новых объектах, без добавленной искусственной порчи. Оцениваем отверстия,
   валидность topology, source fidelity, slivers, положение швов, overlaps,
   distortion/density и пользовательскую оценку. Исправленная авторская сетка
   в качестве единственного test input эту проверку не заменяет.

При нескольких хороших решениях сначала выбираем основной авторский вариант,
позднее сравниваем conditional/несколько кандидатов. Объединение всех seam masks
через OR создаёт новое, не утверждённое автором решение и не является target.

#### Время: измеренная скорость и оценка разработки

Дополнительный локальный microbenchmark использует реальный граф/UV labels,
временную случайную модель 79169 parameters и AdamW: 10 warmup + 50 measured
steps, FP32 batch 1, 2784 edges, GTX 980 Ti. Median wall step **10.899 ms**,
p90 **13.654 ms** в первом запуске; повторный запуск дал median **31.955 ms**,
p90 **34.813 ms**. Это измеренный разброс двух коротких запусков на общем
пользовательском компьютере, а не гарантированная скорость. Peak allocated с
gradients/optimizer states **54.31 MiB**,
reserved 78 MiB; CUDA context/прочие приложения исключены.
[Повторный timing JSON](LearnedSeamResearch/TRAIN_STEP_TIMING.json),
[первый timing JSON](LearnedSeamResearch/TRAIN_STEP_TIMING_FIRST.json).
Параметры обновлялись только в этом временном процессе; checkpoint и качество
обученного решения не сохранялись/не проверялись.

Для **похожих графов и этого baseline** 50 training objects × 200 epochs ×
0.010899–0.031955 s ≈109–320 s (округлённо **2–6 минут**) чистых optimizer steps.
Это не время полного обучения/поиска:
не включены FBX import, source field sampling, decoder, solver, full validation,
renders, checkpoint IO. Более крупные meshes, богатые features и новый decoder
нужно измерить заново. Ускоренный microbenchmark не предсказывает сходимость.

Предварительная оценка от получения готовой первой партии: несколько рабочих
дней (ориентир **3–7**) до дополненного коллектора, первого UV/SG baseline и
отчёта на независимом test. Это оценка инженерной работы, не измеренная ETA и
не обещание хорошего production результата. Исправление topology и перенос на
разные классы объектов — последующие итерации; надёжную длительность нельзя
установить по одному бюсту. После проверки 5–10 полных комплектов оценку нужно
уточнить по времени импорта/source sampling и размерам графов.

Набор ещё предстоит собрать пользователю. Подготовщик `prepare.py` уже извлекает
метки из готовых geometry+UV captures; массового обхода диска/FBX importer пока
нет. Два варианта бюста дают **2 captures, 1 independent model, 1 split group**;
geometry SHA256 `1d4ab4b18bb89b6563f02de715ec222a0eb2b7d50a7ef60bccebb0c0b200214a`.
Внутренних cuts 204/270, forced open boundaries 0/0. Из второго варианта нельзя
делать независимый test set. V2 имеет найденные ранее UV overlaps, поэтому его
layout нельзя автоматически использовать как безусловно чистую цель; seam labels
и валидность исходной параметризации нужно учитывать отдельно.

Для сбора сохраняем оригинальные FBX с ручными UV/SG и отдельные source модели,
если они есть. Все LOD, UV-варианты и аугментации одного объекта получают один
asset_id; family_id объединяет общий исходник/шаблон, а не всю категорию organic.
Исходные модели не перезаписываются. Пары source→target и версия ручного решения
нужны явно, особенно когда ручная коррекция изменила триангуляцию.

Подготовщик проверяет degenerate/duplicate faces, winding, nonmanifold edges и
vertex fans; отделяет UV discontinuity от splits ради normals. Forced boundary
не используется как обучаемая положительная метка. Конфликт train/val/test через
asset, exact geometry или family отклоняется до записи файлов. Выходная папка
должна быть новой/пустой. Приватные captures/NPZ/manifest остаются в `_results~`.
Captures не хранят явную UV topology: совпадающий по координатам разрез восстановить
нельзя; будущий FBX importer должен сохранять per-corner UV indices и SG.

Первый pilot можно начать с 20–50 различных объектов одной категории, но это
рабочая оценка для эксперимента, не гарантия достаточности данных. До подбора
признаков/настроек резервируем test по независимым семействам; random edge split
и UV-вариант того же бюста в test недопустимы.

Последовательность после сбора: (1) labels/QA и family split, (2) geometry-only
против geometry+source на одинаковых splits, (3) decoder непрерывных цепочек,
(4) cut topology → валидный solver → packing, (5) отдельный held-out тест.
Независимый threshold per edge не гарантирует цепочки/диски и может снова
порождать случайные островки. Предсказанные и добавленные ради валидности швы
считать отдельно. Пользовательские seam/no-seam locks должны ограничивать
decoder, а невозможность выполнить их валидно должна быть видна.

Главные критерии: авторская оценка положения швов, exact/near seam precision и
recall, нарушения locks, длина safety cuts, полный intra/inter-shell overlap
scan, distortion и actual triangle fill. Число shells остаётся вторичным.
На другой Simplify topology label transfer требует доверенной проекции цепочек
и пути по её графу; отсутствующее нужное ребро нельзя восстановить простым UV
merge. Результаты на вручную исправленной сетке не доказывают качество на raw
voxel/simplify.

### Воспроизведение и проверки

Команды и optional dependencies:
[SeamPlacementBenchmark](../../../Tools~/SeamPlacementBenchmark/README.md),
[LearnedSeamBenchmark](../../../Tools~/LearnedSeamBenchmark/README.md).
Standalone probe собран из текущих Tools~ + vendored xatlas, без установки DLL.
Ранее 18 seam/control tests прошли без skips, рендеры визуально проверены.
Текущий LearnedSeamBenchmark: 22 checks запущены, 21 passed, 1 skipped — Windows
не разрешил создание symlink fixture; реальная junction-проверка прошла.
Проверены SHA/структура архива, сохранение input/existing output при ошибках,
отказ до создания output при missing/collision/self-copy, graph/label/loss guards.
Реальные пользовательские модели в этих тестах не архивировались.
Это Python/native research validation; новый Unity EditMode прогон
не выполнялся, поскольку production C#/assets/plugins не менялись.
