# Vertex AO A/B: целиком против частей

Скрипт `VertexAOPartsBenchmark.cs` — editor-харнесс для Unity 6000.2.6f2: им меряют изменение в том, как запекание делится на части (`Documentation~/Dev/Surface/VERTEX_PAINT.md`, «Parts»). Он ничего не меняет в пакете, к внутренностям обращается через reflection, не сохраняет сцены и ассеты.

## Установка
1. В проекте должен стоять пакет той версии, которую меряете. Скрипт сам проверяет, что нужные ему члены в ней есть.
2. Положи файл в `Assets/Editor/` чистого проекта (только синтетика) или **копии** игрового проекта (для Level_Plan).

## Запуск (без -quit и без -nographics)
Только синтетика:
```
Unity.exe -batchmode -projectPath <proj> -executeMethod VertexAOPartsBenchmark.RunBatch -aoBenchOut D:\Temp\ao-ab.json -aoBenchSamples 64 -aoBenchGpu 1 -logFile D:\Temp\ao-ab.log
```
С копией Level_Plan (2390 целей — тот же корень, что выбран в Hierarchy mode):
```
... -aoBenchScene Assets/<путь>/Level_Plan.unity -aoBenchRoot "<имя корня>" -aoBenchMaxRadius 3 -aoBenchRadiusMul 2 -aoBenchLevelFull 1 -aoBenchWindows 3 -aoBenchWindowSize 300
```
Код выхода: 0 — готово, 1 — ошибка (текст ошибки будет в отчёте). Интерактивно: Tools > Mesh Lab Bench > Vertex AO A-B.

## Что в отчёте
- Варианты на CPU: `A_whole` (одна партия с тем же набором окклюдеров), `B_parts` (как в пакете), `B_localGround` (у каждой части своя земля, как было бы без общей), `R_reference` (всё, до чего может достать луч в пределах Max Radius).
- `compare`: попарные |ΔAO| по вершинам, raw и face-corrected, отдельно для целей у границ частей и внутренних (meanAbs, rmse, p95, p99, max, доля > 0.02 и > 0.05).
- `plan`: части, их extent, наименьший и наибольший extent цели (отступ луча 0.001, ближайшее попадание 0.003 от собственного extent цели), уровень земли.
- `extentSweep`: один и тот же кластер запекается отдельно и вместе с далёкой фиктивной целью. Отступы считаются по размеру самой цели, поэтому разницы быть не должно: она значит, что размер партии снова влияет на AO.
- Время: read / bake / correct на CPU, общее время на GPU; пиковый working set и managed heap, пик памяти графического драйвера.
- Отмена: на CPU (Bake останавливается, геометрия освобождается) и на GPU (буферы, читаемые копии и reload lock освобождены), утечки Mesh-объектов, box-прокси коллизий.
- Level_Plan: план для всех целей (время сборки, части, окклюдеры), сводка о том, отказал бы бейк целиком или нет, полный бейк частями (CPU/GPU) и A/B на окнах, где бейк целиком влезает в лимиты.
