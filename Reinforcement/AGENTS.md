# Карта проекта ЕС BIM

Проект плагина для Revit 2024. [Reinforcement.csproj](Reinforcement.csproj) задаёт .NET Framework 4.8, C# 7.3 и сборку x64. Основная точка входа — `Reinforcement.App` из [Reinforcement.addin](Reinforcement.addin). Сопоставляй эту карту с исходниками при изменениях. Для аспирантуры есть отдельный контекст с расчётными допущениями и историей проверок.

## Как найти команду по кнопке

1. В [App.cs](App.cs) найди конфигурацию в `EPanelSelf` и название панели в `DPanels`. Там же ветка по `EPanels` вызывает нужное объявление ленты. Команды переключения собраны в [App_Panel_00_Configurations.cs](App_Panel_00_Configurations.cs). Имена классов повторяют номера и названия конфигураций, например `App_Panel_11_Configuration_KR` и `App_Panel_12_Configuration_KR2`.
2. В [App_Helper_Panels.cs](App_Helper_Panels.cs) метод `GetListEPanel` связывает конфигурацию с набором панелей. `CreatePanelConfiguration` переключает их видимость.
3. Файлы `App_Panel_*.cs` лежат в корне проекта. В нужном файле найди текст кнопки, строку с полным именем класса или аргумент типа в `AddButton<TCommand>`. Затем открой `IExternalCommand.Execute`, вызываемый сервис и, если есть, окно XAML.
4. [App_Helper_Button.cs](App_Helper_Button.cs) создаёт кнопки и меню. Общие иконки подключаются через `Properties.Resources` и [Resources.resx](Properties/Resources.resx). Файлы изображений находятся в [00_Resources](00_Resources).

| Каталог или точка входа | Что здесь искать |
| --- | --- |
| [11_Configuration_KR](11_Configuration_KR) | Схематичное и детальное армирование, САПР, подложки, вставки, копирование заданий. Команды по грунтовым колонкам и соединению балок находятся в `00_OtherProjects`. |
| [11_Configuration_KR/KR_SAPR/SlabArmCalculation](11_Configuration_KR/KR_SAPR/SlabArmCalculation/README.md) | Панель «Расчёт» → «Калькулятор» → «Расчёт армирования». Немодальное окно, Q4-решатель, изополя напряжений и арматуры, пространственная схема «Дом 3D». |
| [Вариатор пилонов Дж](11_Configuration_KR/KR_SAPR/Variator/README.md) · [Контекст Дом 3D](11_Configuration_KR/KR_SAPR/Variator/CONTEXT.md) | КР → «Расчёт» → «Калькулятор» → «Вариатор». Подбор опор по стенам АР, проверка «Дом 3D», передача в расчёт плиты, заливки на плане и HTML. Команда VariatorCommand. Новая команда HouseVariatorCommand открывает «Вариатор · Дом 3D», см. HousePreview.cs, HousePreview.html, HouseField.cs (прогноз), HouseStoreys.cs (сечения и АР) и HouseLira.cs (TXT и COM) в той же папке. Вкладка КР → ЛИРА — RealWindow.cs, RealHouse.cs, RealLinks.cs, RealMesh.cs, RealResults.cs, RealForecast.cs, RealReview.cs и RealView.cs/html. |
| [11_Configuration_KR/KR_SAPR/WallArmCalculation](11_Configuration_KR/KR_SAPR/WallArmCalculation/README.md) | Расчёт армирования стены как вертикальной плиты: опоры от низа, перекрытий и несоосных стен, объединение соосных стен, вертикальная и трапецеидальная боковая нагрузка; общий Q4-решатель с расчётом плиты. |
| [App_Panel_12_0_KR2_panel.cs](App_Panel_12_0_KR2_panel.cs) | Дополнительная панель КР. «Кубики по вентшахтам» использует общий модуль [5_Cubics](21_Configuration_Shared/5_Cubics). |
| [13_Configuration_AR](13_Configuration_AR) | Марки проёмов, расчёт армирования кладки и энергоэффективности. |
| [Армирование кладки и расчёт ЭЭФ](13_Configuration_AR/2_Architecture/3_CalcAllWalls/README.md) | АР → «Армирование кладки в Excel» и «Расчёт ЭЭФ». При изменении этих команд обновляй README модуля. Записывай, что изменилось, расчётные нюансы, примеры и результаты проверок. |
| [Встроенные инструкции ENS BIM](Guides/README.md) | «Инструкция» на ленте и обе инструкции в настройках. Исходники в Guides/Pages. При изменении команд обновляй справочник и README модуля. |
| [Тепло](13_Configuration_AR/2_Architecture/4_Heat/README.md) | АР → Тепло, теплотехника и акустика. Heat.csproj собирает автономный калькулятор. |
| [14_Configuration_OV](14_Configuration_OV) | Аэродинамический расчёт. |
| [ВК](App_Panel_00_Configurations.cs) | Переключатель ВК и набор общих панелей. |
| [16_Configuration_EL](16_Configuration_EL) | Электрика, проходки, закладные и освещение. |
| [17_Configuration_General](17_Configuration_General) | Слепки видов, секущие рамки, положение вида и отметки. |
| [18_Configuration_Admin](18_Configuration_Admin) | Статистика, журнал ошибок и диагностика. Сервисы из `Administrator` также вызываются общими обработчиками. |
| [19_Configuration_Test](19_Configuration_Test) | Команды «ОВ плит» в модуле `OV_Construct`. |
| [20_Configuration_Asper](20_Configuration_Asper) | Рабочие команды фрактальной схемы. |
| [21_Configuration_Shared](21_Configuration_Shared) | Общие команды СПДС, выбора, оформления, импорта и экспорта, настройки. Здесь также правила рабочих наборов и создание кубиков по вентшахтам. |

Имена файлов панелей имеют вид `App_Panel_<конфигурация>_<позиция>_...`. Для каждого префикса нумерация своих файлов начинается с 0 и следует порядку `EPanels`. Панели с другим префиксом в этот счёт не входят. Общая панель получает номер первой конфигурации из `EPanelSelf`, в которой она доступна. Например, [App_Panel_11_0_KR_SPDS.cs](App_Panel_11_0_KR_SPDS.cs) — первая рабочая панель КР.

При переносе исходников проверь записи `Compile`, `Page`, `None` и `Content` в [Reinforcement.csproj](Reinforcement.csproj), а для рисунков также файловые ссылки в [Resources.resx](Properties/Resources.resx). Полное имя класса связывает команду с лентой. Путь файла связывает исходник и XAML с проектом.

## Общие методы

| Задача | Где искать |
| --- | --- |
| Контекст Revit, активный документ и вид | [App_00_RevitAPI.cs](App_00_RevitAPI.cs) |
| Поиск семейства и типоразмера, ключи и сброс кэша поиска | `HelperSeach`, [1HelperSeach.cs](01_Helper/1HelperSeach.cs), и [SearchQueryKey.cs](01_Helper/SearchQueryKey.cs) |
| Поиск по образцу и подбор элементов, например при нумерации свай | [11HelperSeachAllElements.cs](01_Helper/11HelperSeachAllElements.cs) |
| Чтение параметров экземпляра и типа, преобразование значений | [ParameterHelper.cs](01_Helper/ParameterHelper.cs) |
| Кэшируемый поиск параметров, нормализация имён и чтение значений | `ParameterCache.For`, `Find`, `ReadValueOrNull` в [ParameterCache.cs](01_Helper/ParameterCache.cs) |
| Сходство строк и нормализация текста | [StringSimilarity.cs](01_Helper/StringSimilarity.cs) |
| Обычная внешняя команда и итог пакетной обработки | [RevitCommandBase.cs](01_Helper/RevitCommandBase.cs) и [BatchReport.cs](01_Helper/BatchReport.cs) |
| Немодальное окно и выполнение действий в контексте Revit | `RevitModelessWindow` в [46_GenerateArmSpecificationCommand.cs](21_Configuration_Shared/KR_ExportImport/46_GenerateArmSpecificationCommand.cs) использует `ExternalEvent`. Его переиспользуют окно слепков, фрактальная схема и другие команды. |

Архивные прототипы находятся в [99_TestAndVadim](99_TestAndVadim), неиспользуемые части общих классов — в [99_TestAndVadim/Helpers](99_TestAndVadim/Helpers). Некоторые из них компилируются как `partial` с прежним именем класса. Чтобы отличить рабочую функцию от прототипа, проверь ленту, события, вызовы из кода и привязки XAML. Идеи для прототипов собраны в [списке перспективных функций](<99_TestAndVadim/Перспективные функции.md>).

## События, автозаполнение и контроль

- `App.Podpiska` в [App.cs](App.cs) подключает события и аудит кубиков. [App_11_Invokers.cs](App_11_Invokers.cs) хранит историю событий и состояние синхронизации и загрузки последних изменений. Текущая проверка — `InvokersHistory.IsCentralUpdateInProgress`.
- Автозаполнение, в том числе «ЕС_Автор», идёт через [01_AnyChange_Reg.cs](98_UpdatersInvoke/01_AnyChange_Reg.cs) → [02_AnyChange_Invoke.cs](98_UpdatersInvoke/02_AnyChange_Invoke.cs) → [04_PeriodicHandler_Process.cs](98_UpdatersInvoke/04_PeriodicHandler_Process.cs). Код апдейтера меняет элементы в исходной транзакции пользователя. Это сохраняет ожидаемое поведение Ctrl+Z. `SkipDuringSynchronization` влияет на обработку центральных обновлений.
- [App_12_InvokersDocChanged.cs](App_12_InvokersDocChanged.cs) получает имя транзакции после её фиксации. Контроль рабочих наборов вызывается здесь через `WorkNabor_Control.ControlWorkNabor`. Классификация наборов, проверка добавленных элементов и предупреждения находятся в [11_WorkNabor_Control.cs](97_WorkNabors/11_WorkNabor_Control.cs). Параметры `AlwaysCheckWorksets` и `CheckAllAddedElements` ищи на вкладке «Контроль» окна настроек. Полный порядок правил и примеры собраны в [контексте контроля рабочих наборов](97_WorkNabors/КОНТЕКСТ.md). Профили ручного назначения наборов стоят отдельно в [4_WorkNabors](21_Configuration_Shared/4_WorkNabors).
- [96_CubicsControls](96_CubicsControls) — аудит кубиков заданий и флагов «Согласовано АР», «Согласовано КР», «Согласовано ИОС». `ApprovalAudit` подписывается на события Revit, `CubeReader` читает состояние, `CubeChange.Compare` определяет изменения, `AuditLog` пишет JSON. Создание кубиков по вентшахтам находится в [15_CreateCubesAtIntersections.cs](21_Configuration_Shared/5_Cubics/15_CreateCubesAtIntersections.cs), а копирование заданий ЭЛ и округление проёмов — в [CopyTask](11_Configuration_KR/CopyTask).

## Частые задачи

| Тема | Основные точки входа |
| --- | --- |
| Слепки видов | [MemoryViewsWindow.xaml.cs](17_Configuration_General/General/MemoryViewsWindow.xaml.cs) — окно и команды. [2_Memory.cs](17_Configuration_General/General/2_Memory.cs) — `MemoryViewService`, сохранение, каталог, восстановление, переименование и удаление. [2_MemoryOnList.cs](17_Configuration_General/General/2_MemoryOnList.cs) — прежние команды. При работе с окном используй передачу смены вида через `App.OnViewActivated` → `MemoryViewsWindow.NotifyViewActivated`: прямая отписка от события Revit при закрытии WPF уже вызывала сбой вне контекста API. |
| Поиск элементов | [SelectParentElement.cs](21_Configuration_Shared/KR_Seach/SelectParentElement.cs), [README поиска](21_Configuration_Shared/KR_Seach/README_ПоискЭлементов.md) и `ParameterCache`. |
| Подложки САПФИР | КР → Импорт/Экспорт → [Подложки САПФИР](99_TestAndVadim/4_LiraSapr/README.md). Экспериментальная выгрузка планов в DWG, выбор связей АР и свай, рамки STOREY. |
| Оформление плана и разреза | КР → Оформление → [План и разрез](11_Configuration_KR/DecorViewPlan/README.md). Вход DecorViewPlan. Вызовы немодального окна через RevitModelessWindow. Размеры осей и стен в PlanDimensions, проёмов в PlanOpenings, кубиков в CubeDimensionCommand. Марки стен и кубиков в PlanTags. Общий фильтр стен DrawingOptions.IsWall. |
| Армирование оформление | КР → Оформление → [Армирование оформление](11_Configuration_KR/DecorViewPlan/ReinforcementDrawing/ReinforcementDrawingCommand.cs) → План → Точка. Два ряда копий точечного элемента узла вдоль прямой стены, расчёт в [WallPointLayout](11_Configuration_KR/DecorViewPlan/ReinforcementDrawing/WallPointLayout.cs). Вкладки «Прямая» и «Скобы» размещают копии стержней и линейных распределений по [внешнему контуру плиты](11_Configuration_KR/DecorViewPlan/ReinforcementDrawing/SlabBarPlacement.cs), расчёт в [SlabBarLayout](11_Configuration_KR/DecorViewPlan/ReinforcementDrawing/SlabBarLayout.cs). Рядом с «Планом» расположена заготовка вкладки «Разрез». |
| Спецификации | [Копирование](11_Configuration_KR/KR_SAPR/CopySelectedSchedules), [групповая правка](11_Configuration_KR/KR_SAPR/GroupSpecification), [формирование спецификации арматуры](21_Configuration_Shared/KR_ExportImport/README_Спецификация.md). |
| Округление отверстий в плитах | [30_RoundDistanceForOpeningsInSlabs.cs](11_Configuration_KR/CopyTask/30_RoundDistanceForOpeningsInSlabs.cs) и [контекст команды](11_Configuration_KR/CopyTask/30_RoundDistanceForOpeningsInSlabs_CONTEXT.md). |
| Настройки и история версий | [App_02_Settings.cs](App_02_Settings.cs) хранит параметры. [SettingsAll.xaml](21_Configuration_Shared/Opcii/SettingsAll.xaml) и [SettingsAll.xaml.cs](21_Configuration_Shared/Opcii/SettingsAll.xaml.cs) отвечают за интерфейс и сохранение. [App_00_History.cs](App_00_History.cs) и [HistoryWindow.xaml.cs](21_Configuration_Shared/Opcii/HistoryWindow.xaml.cs) связывают версии с описаниями. |
| Пути и автообновление | [App_01_Folders.cs](App_01_Folders.cs) выбирает общую рабочую папку и источники обновления. Для DLL и EXE есть отдельные альтернативные папки. `ResolveUpdateSource` сначала ищет нужный файл в корпоративном источнике, затем в альтернативном. [App_21_UpdaterPlagina.cs](App_21_UpdaterPlagina.cs) запускает обновление. |
| Установка и внешние проекты | [BuildPlugin/Program.cs](../BuildPlugin/Program.cs) собирает MSI, [UpdaterENS/Program.cs](../UpdaterENS/Program.cs) выполняет автоматическое обновление, [EnsManualUpdater/Program.cs](../EnsManualUpdater/Program.cs) — ручное обновление. |
| Фрактальная схема | Начни с [контекста аспирантуры](20_Configuration_Asper/0_Aspirant/AGENTS.md) и [инструкции модуля](20_Configuration_Asper/0_Aspirant/05_Fractal/README.md). Там перечислены входные данные, генератор, МКЭ, команды показа, форматы архива и проверки. Генерация сетки, размещение балок в Revit и показ деформации измеряются отдельно. |

## Проверка изменений

Для локальной проверки сборки используй MSBuild с `Configuration=Debug` и `Platform=x64`. Если нужна только проверка компиляции, задай отдельные `OutputPath` и `IntermediateOutputPath`, а `PostBuildEvent` передай пустым. Штатный post-build содержит операции подписи и копирования в Addins. При переносе окон проверь, что исходные `Page` собраны в BAML. Для команд с Revit API отчёт о сборке и результат проверки на модели описывай отдельно.

Расчётные проверки аспирантуры находятся в [Verification](20_Configuration_Asper/0_Aspirant/05_Fractal/Verification). Если меняется маршрут команды или расположение модуля, обнови соответствующую ссылку в этой карте и в профильном контексте.
