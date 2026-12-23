# Руководство по Mesh Lab

Как работать с Mesh Lab, для того, кто им пользуется. Эти же страницы открываются внутри Unity: нажмите **Guide** вверху окна Mesh Lab, и страница об открытой вкладке встанет рядом с ней.

[English version](../en/README.md)

## С чего начать

- [Первые шаги в Mesh Lab](lessons/first-steps.md): урок на пять минут. Внутри Unity он показывает нужный элемент окна и ждёт вас на каждом шаге.
- [Окно](window.md): вкладки, область просмотра, сохранение, работа в фоне.
- [Вся работа целиком](jobs.md): через какие вкладки проходит модель, в каком порядке и где сохранять.
- [Если что-то не работает](trouble.md)
- [Слова](words.md): что означают термины на вкладках.

## Работа с одной моделью

Вкладки группы **Model** в том порядке, в котором обычно идёт работа.

| Страница | Для чего | Урок |
|---|---|---|
| [Cleanup](cleanup.md) | Проверить модель и исправить её | [8 мин](lessons/cleanup.md) |
| [reStruct](restruct.md) | Изменить то, что внутри FBX: пивоты, имена, части | [5 мин](lessons/restruct.md) |
| [LOD Gen](lod-gen.md) | Сделать лёгкие копии для дальнего плана | [7 мин](lessons/lod-gen.md) |
| [UV2 Transfer](uv2-transfer.md) | Сделать развёртку для лайтмапа, одну на все уровни LOD | [7 мин](lessons/uv2-transfer.md) |
| [Collision](collision.md) | Сделать простую форму для физики | [6 мин](lessons/collision.md) |
| [LOD Setup](lod-setup.md) | Настроить, когда виден каждый уровень LOD и что в нём стоит | [7 мин](lessons/lod-setup.md) |
| [Prepare](prepare.md) | Привести много моделей к одному стандарту | [6 мин](lessons/prepare.md) |

## То, что лежит на поверхности

Вкладки группы **Surface**.

| Страница | Для чего | Урок |
|---|---|---|
| [Baking](baking.md) | Запечь тени или цвет в вершины или в текстуру | [5 мин](lessons/baking.md) |
| [Remesh & Bake](remesh-bake.md) | Собрать тяжёлую модель в один лёгкий меш | [8 мин](lessons/remesh-bake.md) |
| [Foliage Normals](foliage-normals.md) | Мягко осветить листву | [6 мин](lessons/foliage-normals.md) |
| [Texture Packer](texture-packer.md) | Собрать серые карты в каналы одной текстуры | [5 мин](lessons/texture-packer.md) |

## Уровень целиком

Вкладки группы **Level**.

| Страница | Для чего | Урок |
|---|---|---|
| [Light Probes](light-probes.md) | Расставить пробы, которые освещают движущиеся объекты | [LPMIN мин](lessons/light-probes.md) |
| [Visibility](visibility.md) | Найти то, чего игрок никогда не видит | [VISMIN мин](lessons/visibility.md) |

## Для всего проекта

- [Настройки проекта и меню](settings.md): какие вкладки показаны, как сохраняются файлы, рецепты Prepare, правила сцены.
