# Контекст: «Округление отверстий в перекрытиях»

Файл рядом с командой: `Reinforcement/11_Configuration_KR/CopyTask/30_RoundDistanceForOpeningsInSlabs.cs`.
Этот документ — рабочие заметки по команде, чтобы не разбирать её заново при следующей правке.

---

## 1. Что делает команда

Обрабатывает экземпляры семейства кубиков-отверстий в перекрытиях:

1. Находит кубики (выделение / активный вид / весь проект).
2. При необходимости округляет координаты X/Y/Z.
3. Приводит ориентацию в плане: длина — вдоль Y, ширина — вдоль X.
4. Поднимает кубики, лежащие низом вверх, и снимает зеркальность.
5. При повороте на 90° меняет местами длину и ширину, чтобы габариты по X/Y не менялись.
6. При необходимости округляет ширину/длину (шаг или разрешённые значения).
7. Показывает отчёт и умеет сохранять CSV.

Команда немодальная: окно настроек не блокирует Revit, обработка запускается через `ExternalEvent`.

---

## 2. Связанные файлы

| Файл | Роль |
|---|---|
| `30_RoundDistanceForOpeningsInSlabs.cs` | Сама команда, сессия, обработчик, отчёт |
| `31_RoundOpeningsSettings.cs` | Статические настройки команды |
| `RoundOpeningsSettingsWindow.xaml` | Окно настроек (WPF) |
| `RoundOpeningsSettingsWindow.xaml.cs` | Сохранение/загрузка настроек окна |
| `_past_RoundDistanceForOpeningsInSlabs.cs` | Старая версия команды (для сравнения) |
| `D:/ИИ_Создатель/Revit/RoundDistanceForOpeningsInSlabs.cs` | Совсем старый вариант (без настроек) |

Классы в `30_...`:

- `RoundDistanceForOpeningsInSlabs : IExternalCommand` — точка входа, открывает окно.
- `RoundOpeningsSession` — сессия на документ, владеет окном и `ExternalEvent`.
- `RoundOpeningsHandler : IExternalEventHandler` — вызывает `RunProcessing` в контексте Revit.
- `RoundDistanceForOpeningsInSlabs.RunProcessing(app, doc)` — вся обработка.
- `FamilyInstanceSelectionFilter` — фильтр выбора по имени семейства.

---

## 3. Поток выполнения

```
IExternalCommand.Execute
  -> RoundOpeningsSession.Get(app, doc).OpenWindow(...)
       -> окно настроек (немодальное)
       -> кнопка «Продолжить»
            -> ExternalEvent.Raise()
                 -> RoundOpeningsHandler.Execute
                      -> RoundDistanceForOpeningsInSlabs.RunProcessing(...)
```

`RunProcessing`:

1. Проверяет активный документ.
2. Создаёт `RoundingMemory` для координат и размеров.
3. Определяет семейство и область поиска.
4. Собирает кубики (`CollectCubes`).
5. В одной транзакции «Округление позиций кубов» проходит по кубикам.
6. Показывает `ShowResultDialog`; CSV — `SaveReportCsv`.

---

## 4. Настройки (`31_RoundOpeningsSettings.cs`)

- `RoundCoordinates` — по умолчанию `false`.
- `CoordinateStepMm` — 5 мм.
- `RotateCubes` — по умолчанию `true`.
- `RoundCubeSizes` — по умолчанию `false`.
- `CubeSizeStepMm` — 5 мм.
- `MinWidthMm`, `MinLengthMm` — 100 мм.
- `SkipIfSmallerThanMin` — по умолчанию `false`.
- `UseAllowedWidths/Lengths`, `AllowedWidthsMm/LengthsMm` — списки разрешённых значений.
- `FamilyNamePart` — `Кубик_Перекрытие_Прямоугольный`.
- `LengthParamName` = `Длина`, `WidthParamName` = `Ширина`.
- `TakeFamilyFromSelection` — брать семейство у выделенного.
- `Scope` — `Selection` / `CurrentView` / `WholeProject`.

Настройки статические, в файл настроек плагина не пишутся (в отличие от `PluginSettings`).

---

## 5. Поиск кубиков

- `CollectCubesFromSelection`: если есть выделение — фильтрует по семейству; если пусто — просит выбрать рамкой (`PickElementsByRectangle`).
- `CollectCubesInActiveView`: только текущий вид; листы/спецификации не подходят.
- `CollectCubesInProject`: весь проект.
- `LooksLikeCube`: есть оба параметра `Ширина` и `Длина`.
- `FamilyInstanceSelectionFilter` сравнивает имя семейства по вхождению подстроки.

---

## 6. Ориентация — самое важное

### 6.1. Оси

Для семейства:

- `FacingOrientation` — локальная ось Y, то есть **длина**;
- `HandOrientation` — локальная ось X, то есть **ширина**;
- `BasisZ` — «верх» кубика.

Цель: `Facing` ≈ `+Y`, `Hand` ≈ `+X`, `BasisZ.Z > 0`.

### 6.2. Подъём перевёрнутого кубика

Если `Transform.BasisZ.Z < -0.5` и `|Transform.BasisY.Z| < 0.5`:

```csharp
Line uprightAxis = Line.CreateUnbound(newPosition, XYZ.BasisY);
ElementTransformUtils.RotateElement(doc, cube.Id, uprightAxis, Math.PI);
doc.Regenerate();
```

Поворот на 180° вокруг Y меняет верх/низ, длина остаётся вдоль Y. После поворота обязателен `doc.Regenerate()`, иначе `FacingOrientation` ниже будет старым.

### 6.3. Зеркальность

Признаки:

- `FamilyInstance.Mirrored` — **главный** признак; может быть `true`, когда `FacingFlipped`/`HandFlipped` оба `false`;
- `FacingFlipped`, `HandFlipped`;
- `GetTransform().Determinant < 0`.

Порядок:

1. Если `CanFlipFacing` — `flipFacing()`.
2. Если `CanFlipHand` — `flipHand()`.
3. Если после этого кубик всё ещё зеркальный (или `Determinant < 0`), и `CanMirrorElement` — `ElementTransformUtils.MirrorElement` через плоскость с нормалью `XYZ.BasisX` и точкой `newPosition`.
4. `doc.Regenerate()`.

Важно: у level-based кубиков `CanFlipFacing` и `CanFlipHand` могут быть **false** — тогда остаётся только `MirrorElement`. Пересоздание кубика — крайний случай: меняется `ElementId`, ломается история/отчёты/связи.

### 6.4. Доворот в плане

**Нельзя** сравнивать `FacingOrientation` через `IsAlmostEqualTo` и нельзя брать жёсткий допуск `1e-5`: у реальных кубиков бывает перекос в сотые доли градуса.

Правильный расчёт:

```csharp
XYZ facing = cube.FacingOrientation;
double angle = 0;

if (RoundOpeningsSettings.RotateCubes && Math.Abs(facing.Z) < 0.5)
{
    double raw = Math.Atan2(facing.X, facing.Y);
    double abs = Math.Abs(raw);
    const double snap = 0.035; // ~2°

    bool nearAxis = abs <= snap
        || Math.Abs(abs - Math.PI / 2) <= snap
        || Math.Abs(abs - Math.PI) <= snap;

    if (nearAxis) angle = raw; // точный угол, убирает и перекос
}

bool swapSizes = Math.Abs(Math.Abs(angle) - Math.PI / 2) <= 0.035;
```

Что это даёт:

- `+X` -> `+90°`;
- `-X` -> `-90°`;
- `-Y` -> `~180°`;
- `+Y` -> `~0°`;
- небольшой перекос устраняется, потому что поворот идёт на точный `Atan2`-угол.

Поворот выполняется вокруг `newPosition` (целевой точки после округления), иначе кубик уедет:

```csharp
Line axis = Line.CreateUnbound(newPosition, XYZ.BasisZ);
ElementTransformUtils.RotateElement(doc, cube.Id, axis, angle);
```

### 6.5. Обмен длины и ширины

Только при повороте, близком к 90°:

```csharp
double targetWidth  = swapSizes ? lNow : wNow;
double targetLength = swapSizes ? wNow : lNow;
```

При 180° обмен не нужен.

---

## 7. Проверенный проблемный кубик (14.12.2026)

Модель: `C:/Users/KVinogradov/Documents/КР_Дом 4_1_отсоединено_KVinogradov.rvt`
`id = 13577068`, семейство `Кубик_Перекрытие_Прямоугольный`.

Данные из Revit:

```
Mirrored=False  FacingFlipped=False  HandFlipped=False
CanFlipFacing=False  CanFlipHand=False
Facing=(0.000312, -1, 0)
Hand=(-1, -0.000312, 0)
BasisX=(-1, -0.000312, 0)
BasisY=(0.000312, -1, 0)
BasisZ=(0, 0, 1)
Det=1
Ширина=150  Длина=200  Толщина плиты=200
CanMirror=True
```

Вывод: кубик **не зеркальный**, а развёрнут на 180° с перекосом 0,018°.
`IsAlmostEqualTo(-XYZ.BasisY)` и допуск `1e-5` не срабатывали из-за `0.000312`.

После нового расчёта:

```
ANGLE_DEG=179.98214
AFTER Facing=(0, 1, 0)  Hand=(1, 0, 0)
```

То есть поворот на точный угол поставил кубик ровно и убрал перекос.

---

## 8. Отчёт

- В отчёт попадают только реально изменённые кубики: перемещены / повёрнуты / изменены размеры / отражены.
- Кубики без изменений считаются в `unchangedCount` и в отчёт не добавляются.
- Сводка: `Кубиков в отчёте: N. перемещено: ... повёрнуто: ... изменены размеры: ... отражено: ... без изменений: ...`.
- `BuildAction(moved, rotated, sized, mirrored)` формирует «перемещён; повёрнут; изменены размеры; отражён».
- CSV: `Id; Семейство; Тип; Что сделано; ...; Угол поворота; Ширина до/после; Длина до/после`.
- Если всё без изменений — окно пишет «Все кубики уже соответствуют настройкам — изменений нет».

---

## 9. Подводные камни

1. **Не использовать `IsAlmostEqualTo` для ориентации** — только `Atan2` + допуск.
2. **`Mirrored` важнее флагов**: проверять `cube.Mirrored || FacingFlipped || HandFlipped || Determinant < 0`.
3. **`CanFlip*` может быть false** — нужен fallback `MirrorElement`.
4. **`doc.Regenerate()`** после поворота/отражения, иначе следующие чтения ориентации старые.
5. **Поворот вокруг `newPosition`**, а не старой `location.Point`.
6. **Обмен размеров только для 90°**, не для 180°.
7. **Отчёт по Id**: пересоздание кубика ломает историю; лучше отражение/поворот.
8. **Revit блокирует DLL**: сборка с пост-билдом не скопируется, пока Revit открыт.
9. **`RoundCoordinates=false`** не означает «ничего не делать»: ориентация и размеры всё равно обрабатываются.
10. **`swapSizes` и допуск**: если угол 89,98°, допуск 0,035 рад (2°) обязателен, иначе обмен не сработает.

---

## 10. Сборка и проверка

Debug (без копирования/подписи):

```powershell
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" `
  "C:\Users\KVinogradov\Source\Repos\Reinforcement-1\Reinforcement\Reinforcement.csproj" `
  /p:Configuration=Debug /p:Platform=AnyCPU /p:SignPlugin=false /p:PostBuildEvent= `
  /v:q /nologo /clp:ErrorsOnly
```

Release (подпись + копирование в Addins, требует закрытого Revit):

```powershell
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe" `
  "C:\Users\KVinogradov\Source\Repos\Reinforcement-1\Reinforcement\Reinforcement.csproj" `
  /p:Configuration=Release /p:Platform=AnyCPU /p:SignPlugin=true `
  /v:q /nologo /clp:ErrorsOnly
```

Проверка после правки ориентации:

1. Открыть модель с проблемным кубиком.
2. Запустить «Округление отверстий в перекрытиях».
3. Убедиться, что в отчёте есть «повёрнут» / «отражён», а не «без изменений».
4. Для точечной проверки можно временно вывести `FacingOrientation`, `HandOrientation`, `Mirrored`, `FacingFlipped`, `HandFlipped`, `Transform.BasisZ`, `Determinant`.

---

## 11. Быстрый чек-лист перед изменением ориентации

- [ ] Кубик — `FamilyInstance` с `LocationPoint`?
- [ ] `RotateCubes` включён?
- [ ] `BasisZ.Z` отрицательный? -> поднять вокруг Y.
- [ ] `Mirrored`/`FacingFlipped`/`HandFlipped`/`Determinant < 0`? -> отражение.
- [ ] `Facing` в пределах 2° от оси? -> `Atan2`-поворот.
- [ ] Угол ~90°? -> обмен ширины/длины.
- [ ] После изменений `doc.Regenerate()`.
- [ ] В отчёт добавить только при реальном изменении.
