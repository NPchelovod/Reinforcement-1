using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Document = Autodesk.Revit.DB.Document;
using ElementId = Autodesk.Revit.DB.ElementId;
using UIApplication = Autodesk.Revit.UI.UIApplication;
using UIDocument = Autodesk.Revit.UI.UIDocument;

namespace Reinforcement.Aspirant
{
    public sealed partial class AspFractalWindow : Window
    {
        private static readonly FBarRole[] Roles =
        {
            FBarRole.LowerChord, FBarRole.UpperChord, FBarRole.Vertical, FBarRole.Diagonal, FBarRole.Surface
        };

        private readonly RevitModelessWindow _revit;
        private readonly List<Action<AspFractalSettings>> _readFields = new List<Action<AspFractalSettings>>();
        private AspFractalSession.DocumentScheme _scheme;
        private ListCollectionView _barView;
        private int _barCount;
        private bool _requestPending;
        private bool _fileBusy;
        private bool _changingRuns;
        private bool _calculationActive;
        private bool _buildActive;
        private bool _closed;

        private AspFractalWindow(RevitModelessWindow revit)
        {
            _revit = revit;
            InitializeComponent();
            try { FolderPath.Text = AspArchiveFiles.AutoSaveDirectory; }
            catch (System.IO.DirectoryNotFoundException error) { FolderPath.Text = error.Message; }
            Tabs.SelectionChanged += (sender, args) =>
            {
                if (ReferenceEquals(args.OriginalSource, Tabs) && BarsTab.IsSelected && _barView == null) RenderBars();
            };
            var scheme = AspFractalSession.GetScheme(revit.Document);
            if (scheme == null) InitSettings(AspFractalSettings.Load());
            Groups.ItemsSource = new[] { "Без группировки", "Роль", "Уровень", "Роль → уровень",
                "Сечение", "Коэффициент", "Статус" };
            Groups.SelectedIndex = 3;
            GeometryMode.ItemsSource = new[] { "Исходная схема", "Деформированная схема", "Выбранный расчёт без деформаций" };
            GeometryMode.SelectedIndex = 0;
            LoadScheme(scheme);
            AspFractalSession.SchemeChanged += OnSchemeChanged;
            Closing += (sender, args) =>
            {
                if ((!_calculationActive && !_buildActive) || !_revit.Document.IsValidObject) return;
                args.Cancel = true;
                AspFractalRunner.Stop(_revit.Document);
                StatusText.Text = "Остановка операции. После остановки окно можно закрыть.";
            };
            Closed += (sender, args) =>
            {
                _closed = true;
                AspFractalSession.SchemeChanged -= OnSchemeChanged;
                AspFractalRunner.Stop(_revit.Document);
            };
        }

        internal static AspFractalWindow Open(UIApplication app)
        {
            var scheme = AspFractalSession.Restore(app.ActiveUIDocument?.Document);
            var window = RevitModelessWindow.Show(app, revit => new AspFractalWindow(revit));
            if (window._scheme != scheme) window.LoadScheme(scheme);
            return window;
        }

        private void InitSettings(AspFractalSettings settings)
        {
            _readFields.Clear();
            foreach (var section in new[] { GeometryFields, SectionFields, LoadFields, MaterialFields, CalculationFields,
                FailureFields, SearchFields, DesignFields, LimitFields, DisplayFields })
                section.Children.Clear();
            var geometry = new ComboBox { ItemsSource = new[] { "Плоская решётка", "Купол" }, SelectedIndex = (int)settings.Geometry };
            AddField(GeometryFields, "Форма", geometry, 180);
            var familyName = new TextBox
            {
                Text = settings.BeamFamilyName, Padding = new Thickness(4, 2, 4, 2),
                ToolTip = "Имя загруженного семейства в браузере проекта."
            };
            AddField(GeometryFields, "Имя семейства стержней", familyName, 180);
            _readFields.Add(value =>
            {
                value.BeamFamilyName = familyName.Text.Trim();
                if (value.BeamFamilyName.Length == 0)
                    throw new InvalidOperationException("Укажите имя загруженного семейства стержней.");
            });
            _readFields.Add(value => value.Geometry = (FractalGeometry)geometry.SelectedIndex);
            var trussMode = AddCheck(GeometryFields, "Шарнирная ферма с подбором сечений", settings.TrussMode, (s, v) => s.TrussMode = v);

            AddInteger(GeometryFields, "Глубина дробления (0–5)", settings.Depth, 0, 5, (s, v) => s.Depth = v);
            var height = AddNumber(GeometryFields, "Строительная высота, мм", settings.StructuralDepthMm, 0, (s, v) => s.StructuralDepthMm = v);
            var downward = AddCheck(GeometryFields, "Строить вниз, опоры в верхнем поясе", settings.BuildDownward,
                (s, v) => s.BuildDownward = v);
            var rise = AddNumber(GeometryFields, "Стрела купола, мм (0 — авто)", settings.RiseMm, 0, (s, v) => s.RiseMm = v, true);
            var tolerance = AddNumber(GeometryFields, "Допуск опор, мм", settings.TrussSupportToleranceMm, 0,
                (s, v) => s.TrussSupportToleranceMm = v, true);
            var framePipes = AddCheck(SectionFields, "Рама: подбирать трубу по сортаменту", settings.UsePipeCatalog, (s, v) => s.UsePipeCatalog = v);
            AddNumber(SectionFields, "Базовый диаметр, мм", settings.DiameterMm, 1, (s, v) => s.DiameterMm = v);
            AddNumber(SectionFields, "Базовая стенка, мм", settings.WallMm, 0.5, (s, v) => s.WallMm = v);
            AddNumber(SectionFields, "Плотность, кг/м³", settings.DensityKgM3, 0, (s, v) => s.DensityKgM3 = v);
            AddCheck(LoadFields, "Учитывать собственный вес", settings.IncludeSelfWeight, (s, v) => s.IncludeSelfWeight = v);
            AddNumber(LoadFields, "Постоянная, кПа", settings.PermanentLoadKPa, 0, (s, v) => s.PermanentLoadKPa = v, true);
            AddNumber(LoadFields, "Временная, кПа", settings.AreaLoadKPa, 0, (s, v) => s.AreaLoadKPa = v, true);
            AddInteger(LoadFields, "Сектор временной (0 — вся плита)", settings.VariableLoadSector, 0, 6, (s, v) => s.VariableLoadSector = v);
            AddNumber(LoadFields, "Узловая добавка, Н", settings.NodeLoadN, 0, (s, v) => s.NodeLoadN = v, true);

            var separate = AddCheck(LoadFields, "Раздельные сочетания для фермы (СП 20, СП 385)",
                settings.SeparateCombinations, (s, v) => s.SeparateCombinations = v);
            separate.ToolTip = "В выключенном режиме действует прежний общий предел |U|. Включите для проверки |Uz| при эксплуатации и отказах. Узловые добавки считаются постоянными.";
            var combinations = new StackPanel();
            LoadFields.Children.Add(combinations);
            var actionType = new ComboBox { ItemsSource = new[] { "Люди · 0,35 при отказе", "Снег · 0,5 при отказе" },
                SelectedIndex = settings.SnowLoad ? 1 : 0 };
            AddField(combinations, "Источник временной Q", actionType, 198);
            _readFields.Add(s => s.SnowLoad = actionType.SelectedIndex == 1);
            var longInput = AddNumber(combinations, "Длительная D, кПа", settings.LongLoadKPa, 0, (s,v) => s.LongLoadKPa = v, true);
            longInput.ToolTip = "На весь план. Не дублируйте ту часть Q, которая учитывается пониженным значением.";
            AddNumber(combinations, "Прочность · γ для постоянной G", settings.PermanentGamma, 1, (s,v) => s.PermanentGamma = v, true);
            AddNumber(combinations, "Прочность · γ для веса труб W", settings.SteelWeightGamma, 1, (s,v) => s.SteelWeightGamma = v, true);
            AddNumber(combinations, "Прочность · γ × ψ для D", settings.LongDesignFactor, 0, (s,v) => s.LongDesignFactor = v);
            var serviceFactor = AddNumber(combinations, "Прогиб · доля Q от 0 до 1", settings.ServiceQ, 0, (s,v) => s.ServiceQ = v, true, 1, 122, true);
            serviceFactor.ToolTip = "По эксплуатационному требованию СП 20, раздел 15 и приложения Д, Л. Укажите долю для вашей задачи.";
            combinations.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = "Одна кратковременная Q. Для прочности коэффициент от людей 1,3 при Q < 2 кПа, иначе 1,2. Для снега 1,4. При отказе G, W и D входят полностью. Узловые силы относятся к G." });
            AddNumber(MaterialFields, "Базовый E, МПа", settings.E_MPa, 1, (s, v) => s.E_MPa = v);
            AddNumber(MaterialFields, "Коэффициент Пуассона ν", settings.PoissonRatio, -1,
                (s, v) => s.PoissonRatio = v, maximum: 0.5);
            var levels = Enumerable.Range(0, 6).Select(level => new FactorEntry("Уровень L" + level, settings.GetLevelFactor(level))).ToArray();
            var roles = Roles.Select(role => new FactorEntry(AspBarRow.RoleName(role), settings.GetRoleFactor(role))).ToArray();
            LevelFactors.ItemsSource = levels;
            RoleFactors.ItemsSource = roles;
            _readFields.Add(value =>
            {
                if (value.TrussMode)
                {
                    for (int i = 0; i < levels.Length; i++) value.SetLevelFactor(i, settings.GetLevelFactor(i));
                    foreach (var role in Roles) value.SetRoleFactor(role, settings.GetRoleFactor(role));
                    return;
                }
                for (int i = 0; i < levels.Length; i++)
                    value.SetLevelFactor(i, ReadNumber(levels[i].Name, levels[i].Text, 0, false, double.PositiveInfinity));
                for (int i = 0; i < roles.Length; i++)
                    value.SetRoleFactor(Roles[i], ReadNumber(roles[i].Name, roles[i].Text, 0, false, double.PositiveInfinity));
            });
            var solver = new ComboBox
            {
                ItemsSource = AspTrussMethods.All, DisplayMemberPath = nameof(AspTrussMethod.Name),
                SelectedValuePath = nameof(AspTrussMethod.Kind), SelectedValue = settings.Solver
            };
            AddField(CalculationFields, "Метод", solver, 300);
            _readFields.Add(value => value.Solver = value.TrussMode ? (AspSolverKind)solver.SelectedValue : AspSolverKind.Fractal);
            var timeLimit = AddInteger(SearchFields, "Лимит поиска, с (0 — без лимита)", settings.ExhaustiveSeconds, 0, 86400,
                (s, v) => s.ExhaustiveSeconds = v, 78);
            timeLimit.ToolTip = "1800 секунд = 30 минут. Лимит включает фрактальный старт.";
            var calls = AddInteger(SearchFields, "Вызовы МКЭ (0 — без лимита)", settings.SolveLimit, 0, int.MaxValue,
                (s, v) => s.SolveLimit = v, 96);
            calls.ToolTip = "Общий лимит для всех потоков, включая старт и сценарии. Для сравнения стартов задайте 1 поток и время 0.";
            var perStart = AddInteger(SearchFields, "МКЭ на генератор (0 — авто)", settings.GeneratorCalls,
                0, int.MaxValue, (s, v) => s.GeneratorCalls = v, 96);
            perStart.ToolTip = "Авто делит ⅔ общего лимита МКЭ между генераторами. При двух нулях действуют время и внутренние критерии. Общий лимит всегда приоритетен.";
            var refinement = AddInteger(SearchFields, "Уточнение, вариантов (48–4096)", settings.RefinementBudget,
                48, 4096, (s, v) => s.RefinementBudget = v, 78);
            refinement.ToolTip = "Общее число оценок всех ветвей. На одну оценку может потребоваться много вызовов МКЭ.";
            var sequence = AddInteger(SearchFields, "Начальное число уточнения", settings.RefinementSeed,
                0, int.MaxValue, (s, v) => s.RefinementSeed = v, 96);
            var rotation = AddCheck(SearchFields, "МАрхИ · группы по 90°, верхний пояс сохраняется",
                settings.RotateRoofGroups, (s, v) => s.RotateRoofGroups = v);
            rotation.ToolTip = "Только для сетки без альтернативных раскосов с поворотной симметрией геометрии, опор и нагрузок. Включите удаление прочих стержней. Генераторы сохраняют все связи.";
            var workers = AddInteger(SearchFields, "Потоки поиска (0 — авто)", settings.ExhaustiveWorkers, 0, 256,
                (s, v) => s.ExhaustiveWorkers = v, 78);
            workers.ToolTip = "1 — последовательный поиск. Авто использует до четырёх логических процессоров.";
            var seed = AddCheck(SearchFields, "Фрактальный старт", settings.ExhaustiveUseFractalSeed,
                (s, v) => s.ExhaustiveUseFractalSeed = v);
            var directed = AddCheck(SearchFields, "Направленный перебор труб и раскосов", settings.DirectedExhaustive,
                (s, v) => s.DirectedExhaustive = v);
            directed.ToolTip = "Сначала меняются соседние размеры у одной или двух групп труб и направления раскосов. После проб выполняется полный обход. Пробы входят в лимит МКЭ.";
            var skipMirrors = AddCheck(SearchFields, "Исключать зеркальные копии при полном обходе",
                settings.ReduceMirrors, (s, v) => s.ReduceMirrors = v);
            skipMirrors.ToolTip = "Сохраняет несимметричные варианты. Проверяет одну копию из отражений по двум осям. При несовпадении исходных данных фильтр отключится.";
            var symmetricFirst = AddCheck(SearchFields, "Сначала все симметричные варианты", settings.MirrorFirstExhaustive,
                (s, v) => s.MirrorFirstExhaustive = v);
            symmetricFirst.ToolTip = "После необязательного старта связывает раскосы и трубы по двум осям, затем проверяет остальные схемы. При лимите поиск может закончиться на первом этапе.";
            var coarse = AddCheck(SearchFields, "Крупный шаг по сортаменту с уточнением", settings.CoarseExhaustive,
                (s, v) => s.CoarseExhaustive = v);
            coarse.ToolTip = "Для проб по уровням начальный шаг равен половине ряда, с фрактальным стартом — двум позициям. Шаг уменьшается до единицы. Полный обход сохраняется.";
            var seedKind = new ComboBox
            {
                ItemsSource = new[] { "Подбор с возвратом стержней", "Иерархия EA без удаления", "Исключённые → тонкие трубы" },
                SelectedIndex = (int)settings.FractalStartKind,
                ToolTip = "Подбор сохраняет трубы и разрешает вернуть удалённые стержни. В третьем режиме они начинают с минимальной трубы. Конфликтующие раскосы остаются альтернативами."
            };
            AddField(SearchFields, "Тип старта", seedKind, 246);
            _readFields.Add(value => value.FractalStartKind = (AspFractalStartKind)seedKind.SelectedIndex);
            var removal = AddCheck(SearchFields, "Разрешить удаление прочих стержней", settings.ExhaustiveRemoveOtherBars,
                (s, v) => s.ExhaustiveRemoveOtherBars = v);
            var pipes = new TextBox { Text = settings.AllowedTrussPipes, Padding = new Thickness(4, 2, 4, 2),
                ToolTip = "Оставьте поле пустым для всего выбранного ряда. Чтобы ограничить ряд для всех решателей фермы, перечислите D×t через пробел, например 89×3 114×4 159×5." };
            AddField(DesignFields, "Только трубы D×t (необязательно)", pipes, 208);
            _readFields.Add(s => s.AllowedTrussPipes = pipes.Text.Trim());
            var mirror = AddCheck(DesignFields, "Зеркальная симметрия по двум осям", settings.MirrorFractal,
                (s, v) => s.MirrorFractal = s.Geometry == FractalGeometry.Flat && s.TrussMode && s.Solver == AspSolverKind.Fractal && v);
            mirror.ToolTip = "Прямоугольник с симметричными опорами, нагрузками и чётным числом ячеек по обеим осям. Раскосы и сечения меняются группами.";
            var perimeter = AddCheck(DesignFields, "Применять правило сохранения контура", settings.PerimeterFrameProtection,
                (s, v) => s.PerimeterFrameProtection = v);
            perimeter.ToolTip = "Не удалять при подборе несущие пояса и стойки наружного контура. Диагонали контура можно исключать.";
            var intact = AddCheck(FailureFields, "Только целая схема (без отказов)", settings.IntactOnly,
                (s, v) => s.IntactOnly = v);
            var pullDown = AddCheck(FailureFields, "Отказ PullDown", settings.FailurePullDown,
                (s, v) => s.FailurePullDown = v);
            pullDown.ToolTip = "Приложить к двум узлам усилия, противоположные действию удалённого стержня до отказа. Эквивалентный статический расчёт.";
            var lossMode = new ComboBox
            {
                ItemsSource = new[] { "Сохранение всех узлов", "Допустимая локальная потеря" },
                SelectedIndex = (int)settings.NodeLossMode
            };
            AddField(FailureFields, "Критерий отказа", lossMode, 246);
            _readFields.Add(value => value.NodeLossMode = (AspNodeLossMode)lossMode.SelectedIndex);
            var maxLostNodes = AddInteger(FailureFields, "Потерянных узлов, максимум", settings.MaxLostNodes, 1,
                AspTrussSolver.LocalLossLimit, (s, v) => s.MaxLostNodes = v, 72);
            var maxLostLoad = AddNumber(FailureFields, "Потерянная нагрузка, %", settings.MaxLostVerticalLoadPercent,
                0, (s, v) => s.MaxLostVerticalLoadPercent = v, true, 100, 72, true);
            maxLostLoad.ToolTip = "Доля суммы модулей вертикальных узловых нагрузок, снятой при потере узлов. От 0 до 100%.";
            var autoScenarios = AddInteger(FailureFields, "Автосценарии отказа (0–500)", settings.FailureScenarioCount, 0, 500,
                (s, v) => s.FailureScenarioCount = v);
            var sp16 = AddCheck(LimitFields, "Проверки стержней по СП 16", settings.TrussCheckSp16, (s, v) => s.TrussCheckSp16 = v);
            sp16.ToolTip = "Осевое усилие, общая устойчивость и гибкость круглых труб шарнирной фермы.";
            AddNumber(LimitFields, "Сопротивление Ry, МПа", settings.TrussResistanceMPa, 0,
                (s, v) => s.TrussResistanceMPa = v);
            var gammaC = AddNumber(LimitFields, "СП 16: коэффициент γc", settings.Sp16GammaC, 0,
                (s, v) => s.Sp16GammaC = v, false, 1.1, 122, true);
            gammaC.ToolTip = "Коэффициент условий работы по таблице 1 СП 16. По умолчанию 1,0.";
            var lengthFactor = AddNumber(LimitFields, "СП 16: множитель длины μ", settings.Sp16LengthFactor, 0,
                (s, v) => s.Sp16LengthFactor = v);
            lengthFactor.ToolTip = "Расчётная длина в обеих плоскостях равна μ × длина между узлами. По умолчанию μ = 1.";
            var euler = AddNumber(LimitFields, "Запас к силе Эйлера", settings.TrussBucklingReserve, 0,
                (s, v) => s.TrussBucklingReserve = v);

            var movement = AddNumber(LimitFields, "Ограничение, мм", settings.TrussDisplacementMm, 0, (s, v) => s.TrussDisplacementMm = v);
            var movementLabel = (TextBlock)((DockPanel)movement.Parent).Children.OfType<Label>().Single().Content;
            movement.ToolTip = "При раздельных сочетаниях задайте предел по применимому требованию СП 20. Значение 50 мм служит примером.";
            var span = AddNumber(LimitFields, "Отказ · расчётный пролёт L, мм", settings.FailureSpanMm, 0, (s,v) => s.FailureSpanMm = v, true);
            var hint = new TextBlock { TextWrapping = TextWrapping.Wrap };
            LimitFields.Children.Add(hint);
            void ShowSpan()
            {
                hint.Text = double.TryParse(span.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) && value > 0
                    ? $"При отказе |Uz| ≤ L/30 = {value/30:G5} мм. Проверьте применимость п. 5.4 СП 385, условия опирания и анкеровки."
                    : "Обоснуйте пролёт для L/30. Это прогиб системы относительно неподвижных опор, а не длина трубы.";
            }
            span.TextChanged += (sender, args) => ShowSpan();
            ShowSpan();
            void UpdateSolverFields()
            {
                var method = solver.SelectedItem as AspTrussMethod;
                bool truss = trussMode.IsChecked == true;
                bool flat = geometry.SelectedIndex == (int)FractalGeometry.Flat;
                height.IsEnabled = downward.IsEnabled = flat;
                rise.IsEnabled = !flat;
                tolerance.IsEnabled = truss;
                framePipes.Visibility = truss ? Visibility.Collapsed : Visibility.Visible;
                ((FrameworkElement)rise.Parent).Visibility = flat ? Visibility.Collapsed : Visibility.Visible;
                ((FrameworkElement)height.Parent).Visibility = downward.Visibility = flat ? Visibility.Visible : Visibility.Collapsed;
                ((FrameworkElement)tolerance.Parent).Visibility = truss ? Visibility.Visible : Visibility.Collapsed;
                FrameFactors.Visibility = truss ? Visibility.Collapsed : Visibility.Visible;
                DesignGroup.Visibility = LimitsGroup.Visibility = CalculationFields.Visibility =
                    truss ? Visibility.Visible : Visibility.Collapsed;
                bool budgeted = truss && method?.SupportsBudget == true;
                mirror.Visibility = truss && !budgeted && flat ? Visibility.Visible : Visibility.Collapsed;
                SearchFields.Visibility = budgeted ? Visibility.Visible : Visibility.Collapsed;
                skipMirrors.Visibility = symmetricFirst.Visibility = coarse.Visibility = directed.Visibility = method?.Kind == AspSolverKind.Exhaustive ? Visibility.Visible : Visibility.Collapsed;
                bool scaled = method?.Kind == AspSolverKind.Multiscale || method?.Kind == AspSolverKind.MultiStart || method?.Kind == AspSolverKind.MultiNtp;
                ((FrameworkElement)perStart.Parent).Visibility = ((FrameworkElement)refinement.Parent).Visibility =
                    scaled ? Visibility.Visible : Visibility.Collapsed;
                ((FrameworkElement)sequence.Parent).Visibility = rotation.Visibility = scaled || method?.Kind == AspSolverKind.Ntp ? Visibility.Visible : Visibility.Collapsed;
                workers.IsEnabled = method?.Kind != AspSolverKind.AlternatePaths && method?.Kind != AspSolverKind.Ntp && method?.Kind != AspSolverKind.MultiNtp;
                seed.IsEnabled = method?.SupportsFractalStart == true;
                seedKind.IsEnabled = seed.IsEnabled && seed.IsChecked == true;
                bool checkFailures = intact.IsChecked != true;
                separate.Visibility = truss ? Visibility.Visible : Visibility.Collapsed;
                bool split = truss && separate.IsChecked == true;
                combinations.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
                movementLabel.Text = split ? "Целая · предел |Uz|, мм" : "Общий предел |U|, мм";
                ((FrameworkElement)span.Parent).Visibility = hint.Visibility =
                    split && checkFailures ? Visibility.Visible : Visibility.Collapsed;
                ExcludePicked.IsEnabled = checkFailures && (!truss || method?.SupportsManualFailure == true);
                if (!ExcludePicked.IsEnabled) ExcludePicked.IsChecked = false;
                MethodHint.Text = !truss ? "Пространственная рама с жёсткими узлами. Для подбора труб включите шарнирную ферму и перестройте схему." :
                    method?.Kind == AspSolverKind.Exhaustive ? "Полный перебор для небольших сеток. Минимум подтверждается только после завершения перебора." :
                    method?.Kind == AspSolverKind.AlternatePaths ?
                        (intact.IsChecked == true ? "Поиск по усилиям целой схемы. Для оценки резервных путей включите отказы." :
                        "AP+DS. Оценка перераспределения усилий, возврат связей и поиск труб и раскосов. Один поток. Фрактальный старт добавляет FD.") :
                    method?.Kind == AspSolverKind.Ntp ? "НТП-У. Меняет разрешённые связи, подбирает сечения по усилиям. Для удаления вне крестов разрешите удаление прочих стержней. Один поток." :
                    method?.Kind == AspSolverKind.MultiNtp ? "До 70 % общего лимита МКЭ получает АГО-С/М-МС. НТП-У продолжает с лучшей схемы и может вернуть связи. При нулевом лимите действуют ограничения времени и числа проб." :
                    method?.Kind == AspSolverKind.Multiscale ? "АГО-С/М. Один старт от АГО-С, затем уточнение труб и разрешённых связей от групп к отдельным стержням." :
                    method?.Kind == AspSolverKind.MultiStart ? "АГО-С/М-МС. АГО-С, АГО и сопряжённый L-BFGS дают старты. После пробных шагов продолжается лучший вариант. Время и лимит МКЭ общие." :
                    method?.Kind == AspSolverKind.HybridGraph ? "АГО-С. Сопряжённый L-BFGS уточняет сечения, графовый поиск учитывает жёсткость узлов и перераспределение усилий после отказов." :
                    method?.Kind == AspSolverKind.AdaptiveGraph ? "Жёсткость узлов и результаты МКЭ направляют подбор труб и связей. Отжиг допускает временный рост массы." :
                    method?.Kind == AspSolverKind.Neighborhood ? "Локальные изменения раскосов и сечений. Поиск сохраняет лучший проверенный вариант." :
                    method?.Kind == AspSolverKind.Annealing ? "Имитация отжига меняет раскосы и трубы, допускает временный рост массы и сохраняет лучший проверенный вариант." :
                    method?.Kind == AspSolverKind.Adjoint ? "L-BFGS с сопряжённым градиентом на целой схеме. После округления проверяются реальные трубы и заданные сценарии." :
                    method?.Kind == AspSolverKind.Continuous ? "Сначала непрерывные площади, затем выбор труб и проверка дискретного варианта." :
                    "Подбор по уровням жёсткости. В истории сохраняются начальная ферма и результат подбора.";
                FailureHint.Text = !checkFailures ? "Проверяется только неповреждённая схема." :
                    budgeted ? "Для каждого принятого варианта проверяются все одиночные отказы активных стержней." :
                    "Для ручного сценария выделите один стержень в Revit. Для автоматического выбора снимите выделение.";
                ((FrameworkElement)autoScenarios.Parent).Visibility = !budgeted ? Visibility.Visible : Visibility.Collapsed;
                ExcludePicked.Visibility = !budgeted ? Visibility.Visible : Visibility.Collapsed;
                autoScenarios.IsEnabled = checkFailures && !budgeted;
                pullDown.IsEnabled = checkFailures;
                sp16.IsEnabled = trussMode.IsChecked == true;
                gammaC.IsEnabled = lengthFactor.IsEnabled = sp16.IsEnabled && sp16.IsChecked == true;
                euler.IsEnabled = sp16.IsEnabled && sp16.IsChecked != true;
                lossMode.IsEnabled = checkFailures && trussMode.IsChecked == true;
                ((FrameworkElement)lossMode.Parent).Visibility = truss ? Visibility.Visible : Visibility.Collapsed;
                ((FrameworkElement)maxLostNodes.Parent).Visibility = ((FrameworkElement)maxLostLoad.Parent).Visibility =
                    lossMode.IsEnabled && lossMode.SelectedIndex == (int)AspNodeLossMode.AllowLocalLoss ? Visibility.Visible : Visibility.Collapsed;
            }
            geometry.SelectionChanged += (sender, args) => UpdateSolverFields();
            solver.SelectionChanged += (sender, args) => UpdateSolverFields();
            seed.Checked += (sender, args) => UpdateSolverFields();
            seed.Unchecked += (sender, args) => UpdateSolverFields();
            lossMode.SelectionChanged += (sender, args) => UpdateSolverFields();
            trussMode.Checked += (sender, args) => UpdateSolverFields();
            trussMode.Unchecked += (sender, args) => UpdateSolverFields();
            intact.Checked += (sender, args) => UpdateSolverFields();
            separate.Checked += (sender, args) => UpdateSolverFields();
            separate.Unchecked += (sender, args) => UpdateSolverFields();
            intact.Unchecked += (sender, args) => UpdateSolverFields();
            sp16.Checked += (sender, args) => UpdateSolverFields();
            sp16.Unchecked += (sender, args) => UpdateSolverFields();
            UpdateSolverFields();
            AddInteger(DesignFields, "Типоразмеров на уровень (1–16)", settings.TrussPipeTypesPerLevel, 1, 16,
                (s, v) => s.TrussPipeTypesPerLevel = v);
            AddCheck(DesignFields, "Ограничить подбор сортаментом", settings.TrussUseCatalog,
                (s, v) => s.TrussUseCatalog = v);
            var ratio = AddNumber(DesignFields, "Множитель EA соседнего уровня", settings.TrussLevelRatio, 0, (s, v) => s.TrussLevelRatio = v);
            ratio.ToolTip = "1 — равномерный старт. Для иерархического старта задайте число между 0 и 1, например 0,65.";
            AddCheck(DisplayFields, "Покадровая анимация деформации", settings.AnimateDeformation, (s, v) => s.AnimateDeformation = v);
            AddInteger(DisplayFields, "Кадры (0 — без показа)", settings.Frames, 0, 200, (s, v) => s.Frames = v);
            AddNumber(DisplayFields, "Интервал кадров, с", settings.IntervalSeconds, 0.2, (s, v) => s.IntervalSeconds = v,
                true, int.MaxValue / 1000.0);
            AddCheck(DisplayFields, "Автомасштаб деформаций", settings.AutoScale, (s, v) => s.AutoScale = v);
            AddNumber(DisplayFields, "Предел масштаба", settings.MaxScale, 0, (s, v) => s.MaxScale = v);
        }

        private TextBox AddNumber(Panel panel, string label, double initial, double minimum, Action<AspFractalSettings, double> apply,
            bool includeMinimum = false, double maximum = double.PositiveInfinity, double width = 122, bool includeMaximum = false)
        {
            var input = new TextBox { Text = initial.ToString("R", CultureInfo.CurrentCulture), Padding = new Thickness(4, 2, 4, 2) };
            AddField(panel, label, input, width);
            _readFields.Add(settings => apply(settings, IsApplicable(input)
                ? ReadNumber(label, input.Text, minimum, includeMinimum, maximum, includeMaximum) : initial));
            return input;
        }

        private TextBox AddInteger(Panel panel, string label, int initial, int minimum, int maximum,
            Action<AspFractalSettings, int> apply, double width = 122)
        {
            var input = new TextBox { Text = initial.ToString(CultureInfo.CurrentCulture), Padding = new Thickness(4, 2, 4, 2) };
            AddField(panel, label, input, width);
            _readFields.Add(settings =>
            {
                if (!IsApplicable(input)) { apply(settings, initial); return; }
                int number;
                if (!int.TryParse(input.Text, out number) || number < minimum || number > maximum)
                    throw new InvalidOperationException($"«{label}» требует целого числа от {minimum} до {maximum}.");
                apply(settings, number);
            });
            return input;
        }

        private CheckBox AddCheck(Panel panel, string label, bool initial, Action<AspFractalSettings, bool> apply)
        {
            var input = new CheckBox { Content = label, IsChecked = initial, Margin = new Thickness(0, 3, 0, 5) };
            panel.Children.Add(input);
            _readFields.Add(settings => apply(settings, input.IsChecked == true));
            return input;
        }

        private static bool IsApplicable(Control input)
        {
            // IsVisible также ложно на соседней вкладке. Учитываем только скрытые
            // группы параметров, а не то, какая вкладка открыта сейчас.
            for (FrameworkElement item = input; item != null && !(item is TabItem); item = item.Parent as FrameworkElement)
                if (item.Visibility == Visibility.Collapsed || !item.IsEnabled) return false;
            return true;
        }

        private static void AddField(Panel panel, string label, Control input, double width = 122)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            input.Width = width;
            DockPanel.SetDock(input, Dock.Right);
            row.Children.Add(input);
            row.Children.Add(new Label { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, Target = input, Padding = new Thickness(0, 2, 4, 2) });
            panel.Children.Add(row);
        }

        private static double ReadNumber(string label, string input, double minimum, bool includeMinimum, double maximum,
            bool includeMaximum = false)
        {
            double number;
            if ((!double.TryParse(input, NumberStyles.Float, CultureInfo.CurrentCulture, out number) &&
                 !double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out number)) ||
                !AspFractalSettings.IsFinite(number) || (includeMinimum ? number < minimum : number <= minimum) ||
                (includeMaximum ? number > maximum : number >= maximum))
            {
                string range = (includeMinimum ? "не меньше " : "больше ") + minimum.ToString(CultureInfo.CurrentCulture);
                if (!double.IsPositiveInfinity(maximum)) range += (includeMaximum ? " и не больше " : " и меньше ") + maximum.ToString(CultureInfo.CurrentCulture);
                throw new InvalidOperationException($"«{label}» требует числа {range}.");
            }
            return number;
        }

        internal AspFractalSettings ReadSettings()
        {
            var settings = new AspFractalSettings();
            foreach (var read in _readFields) read(settings);
            settings.GetSection(out _, out _, out _, out _);
            settings.ValidateStiffness();
            if (settings.TrussMode) settings.ValidateTruss();
            return settings;
        }

        private void UseSettings(Action<AspFractalSettings> action)
        {
            try
            {
                action(ReadSettings());
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
        }

        private void Save_Click(object sender, RoutedEventArgs args) => UseSettings(settings =>
        {
            settings.Save();
            if (_scheme != null) _scheme.LastSettings = settings;
            StatusText.Text = "Параметры сохранены.";
        });

        private void Build_Click(object sender, RoutedEventArgs args) => UseSettings(settings =>
            Run(document =>
            {
                StartBuild(document, settings);
                return true;
            }, started => { }));

        internal void StartBuild(UIDocument document, AspFractalSettings settings)
        {
            AspFractalSession.CheckIdle();
            AspFractalRunner.StartBuild(document, settings, this);
            _buildActive = true;
            Progress.Value = 0;
            Progress.IsIndeterminate = true;
            StatusText.Text = "Построение запущено.";
            Tabs.SelectedItem = ReportTab;
            UpdateActions();
        }

        private void Solve_Click(object sender, RoutedEventArgs args) => UseSettings(settings =>
            Run(document =>
            {
                StartCalculation(document, settings);
                return true;
            }, started => { }));

        internal void StartCalculation(UIDocument document, AspFractalSettings settings)
        {
            if (_calculationActive)
                throw new InvalidOperationException("Дождитесь завершения расчёта.");
            AspFractalSession.CheckIdle();
            var scheme = AspFractalSession.RequireScheme(document.Document);
            var original = AspFractalSettings.FromText(scheme.Archive.Settings);
            if (!settings.SameGeometry(original))
                throw new InvalidOperationException("Изменились параметры геометрии. Сначала постройте новую сетку.");

            var selected = new HashSet<ElementId>(document.Selection.GetElementIds());
            var picked = scheme.Bindings.Where(binding => selected.Contains(binding.BeamId)).Take(2).ToList();
            bool exclude = ExcludePicked.IsChecked == true;
            if (settings.IntactOnly && exclude)
                throw new InvalidOperationException("Для целой схемы отключите ручное исключение стержня.");
            var method = AspTrussMethods.Get(settings.Solver);
            if (method.SupportsBudget && !settings.TrussMode)
                throw new InvalidOperationException($"Для метода «{method.Name}» включите режим шарнирной фермы.");
            if (exclude && !method.SupportsManualFailure)
                throw new InvalidOperationException($"Для метода «{method.Name}» отключите ручное исключение стержня.");
            if (method.SupportsManualFailure && !settings.IntactOnly && (picked.Count > 1 || (exclude && picked.Count != 1)))
                throw new InvalidOperationException("Для сценария со стержнем выделите одну балку схемы в Revit. Для автоподбора снимите выделение и отключите исключение.");
            AspFractalRunner.Start(document.Document, scheme, settings, !settings.IntactOnly && picked.Count == 1 ? picked[0].BarIndex : -1, exclude, this);
            scheme.LastSettings = settings;
            AutoSaveText.Text = "";
            _calculationActive = true;
            Progress.Value = 0;
            Progress.IsIndeterminate = true;
            StatusText.Text = "Расчёт запущен.";
            Tabs.SelectedItem = ReportTab;
            UpdateActions();
        }

        private void Stop_Click(object sender, RoutedEventArgs args)
        {
            if (AspFractalRunner.Stop(_revit.Document))
                StatusText.Text = _buildActive ? "Останавливаю построение…" : "Останавливаю расчёт…";
        }

        private void Reset_Click(object sender, RoutedEventArgs args) =>
            Run(document => AspFractalSession.ResetGeometry(document.Document), skipped =>
            {
                GeometryMode.SelectedIndex = 0;
                StatusText.Text = skipped == 0 ? "Исходная геометрия восстановлена."
                    : $"Исходная геометрия восстановлена. Пропущено балок: {skipped}.";
            });

        private void ShowGeometry_Click(object sender, RoutedEventArgs args)
        {
            var scheme = _scheme;
            var run = GeometryMode.SelectedIndex == 0 ? null : ActiveRun;
            bool deformed = GeometryMode.SelectedIndex == 1;
            var entry = run == null ? null : Cases.SelectedItem as AspResultCase;
            Run(document => AspFractalSession.ShowGeometry(document.Document, scheme, run, entry, deformed), skipped =>
            {
                string shown = run == null ? "Исходная схема." :
                    deformed ? $"{run.Title} / {entry.Name}. Показ ×{entry.Scale:G4}." :
                    $"{run.Title}. Недеформированная геометрия выбранного варианта.";
                StatusText.Text = skipped == 0 ? shown : shown + $" Пропущено балок: {skipped}.";
            });
        }

        private void ColorByForce_Click(object sender, RoutedEventArgs args) => ColorizeView(byForce: true);

        private void ColorBySection_Click(object sender, RoutedEventArgs args) => ColorizeView(byForce: false);

        private void ColorizeView(bool byForce)
        {
            var scheme = _scheme;
            if (scheme == null) return;
            var run = ActiveRun;
            var scenario = Cases.SelectedItem as AspResultCase;
            Run(document => AspFractalSession.ColorizeView(document.Document, document.ActiveView, scheme, run, scenario, byForce),
                result =>
                {
                    string basis = byForce ? $"{run.Title} / {scenario.Name}, шкала N" : $"{run?.Title ?? "Исходные данные"}, сечения";
                    ColorLegend.Header = $"Вид «{result.ViewName}». {basis}";
                    ColorLegendItems.ItemsSource = result.Colors.Legend.Select(entry => new
                    {
                        entry.Label,
                        Brush = new SolidColorBrush(Color.FromRgb(entry.Color.Red, entry.Color.Green, entry.Color.Blue))
                    }).ToArray();
                    ColorLegend.Visibility = Visibility.Visible;
                    StatusText.Text = $"На виде «{result.ViewName}» раскрашено стержней: {result.Count}.";
                });
        }

        private void MemberFactor_Click(object sender, RoutedEventArgs args)
        {
            var indices = Bars.SelectedItems.Cast<AspBarRow>().Select(row => row.Number - 1).ToArray();
            if (indices.Length == 0) return;
            try
            {
                var factor = ReadNumber("Коэффициент стержня", MemberFactorText.Text, 0, false, double.PositiveInfinity);
                var scheme = _scheme;
                Run(document =>
                {
                    AspFractalSession.SetMemberFactors(document.Document, scheme, indices, factor);
                    return indices.Length;
                }, count =>
                {
                    RenderBars();
                    StatusText.Text = $"Коэффициент сохранён для {count} стержней. Применится при следующем расчёте.";
                });
            }
            catch (InvalidOperationException ex) { ShowError(ex.Message); }
        }

        private async void Export_Click(object sender, RoutedEventArgs args)
        {
            bool excel = sender == ExportExcel;
            var archive = _scheme?.Archive;
            if (archive == null || _fileBusy) return;
            await ExportFileAsync(FileFilter(excel), excel ? ".xlsx" : ".json", "Фрактальная схема",
                path => AspArchiveFiles.Save(path, archive, excel));
        }

        private async void ExportLira_Click(object sender, RoutedEventArgs args)
        {
            var archive = _scheme?.Archive;
            if (archive == null || _fileBusy) return;
            var run = ActiveRun;
            var scenario = run == null ? null : Cases.SelectedItem as AspResultCase;
            string variant = run == null ? "Исходные данные" : run.Title;
            if (scenario?.Service == true) variant += " - эксплуатация";
            if (scenario?.ExcludedBar >= 0) variant += " - без стержня " + (scenario.ExcludedBar + 1);
            AspFractalSettings settings = null;
            if (run == null)
            {
                try { settings = ReadSettings(); }
                catch (Exception ex) { ShowError(ex.Message); return; }
            }

            await ExportFileAsync("Текстовая задача ЛИРА-САПР (*.txt)|*.txt", ".txt", "ЛИРА - " + variant, path =>
            {
                if (run != null)
                    AspArchiveFiles.SaveLira(path, archive.CaseNodes(run, scenario), run.Bars, scenario?.ExcludedBar ?? -1,
                        AspFractalSettings.FromText(run.Settings).TrussMode,
                        scenario?.Solution.RemovedNodes == null ? null : new HashSet<int>(scenario.Solution.RemovedNodes),
                        scenario?.Solution.PullDownLoads);
                else
                {
                    var model = archive.CreateModel(settings);
                    AspArchiveFiles.SaveLira(path, model.Nodes, model.Bars, -1, settings.TrussMode);
                }
            });
        }

        private async Task ExportFileAsync(string filter, string extension, string fileName, Action<string> save)
        {
            var dialog = new SaveFileDialog
            {
                Filter = filter, AddExtension = true, DefaultExt = extension, FileName = fileName
            };
            if (extension == ".json") SetJsonDirectory(dialog);
            if (dialog.ShowDialog(this) != true) return;
            string path = dialog.FileName;
            SetFileBusy(true);
            StatusText.Text = "Экспорт файла…";
            try
            {
                await Task.Run(() => save(path));
                if (!_closed) StatusText.Text = "Экспорт завершён. " + path;
            }
            catch (Exception ex) { if (!_closed) ShowError(ex.Message); }
            finally { if (!_closed) SetFileBusy(false); }
        }

        private void SetJsonDirectory(FileDialog dialog)
        {
            try
            {
                dialog.InitialDirectory = System.IO.Directory.CreateDirectory(AspArchiveFiles.AutoSaveDirectory).FullName;
            }
            catch (Exception error)
            {
                // Ручной импорт и экспорт остаются доступны даже без доступа к Документам.
                SetAutoSave(error.Message, true);
            }
        }

        private async void Import_Click(object sender, RoutedEventArgs args)
        {
            bool excel = sender == ImportExcel;
            if (_fileBusy) return;
            var dialog = new OpenFileDialog { Filter = FileFilter(excel), CheckFileExists = true };
            if (!excel) SetJsonDirectory(dialog);
            if (dialog.ShowDialog(this) != true) return;
            string path = dialog.FileName;
            SetFileBusy(true);
            StatusText.Text = "Чтение и проверка архива…";
            try
            {
                var archive = await Task.Run(() => AspArchiveFiles.Load(path, excel));
                if (_closed) return;
                Run(document => AspFractalSession.Import(document.Document, archive), result =>
                {
                    GeometryMode.SelectedIndex = 0;
                    Tabs.SelectedItem = BarsTab;
                    StatusText.Text = $"Стержней удалено {result.Removed}, обновлено {result.Updated}, создано {result.Created}.";
                    if (result.MissingSections > 0)
                        StatusText.Text += $" У {result.MissingSections} балок не удалось заполнить стороны сечения.";
                });
            }
            catch (Exception ex) { if (!_closed) ShowError(ex.Message); }
            finally { if (!_closed) SetFileBusy(false); }
        }

        private void SetFileBusy(bool busy)
        {
            _fileBusy = busy;
            Progress.IsIndeterminate = busy;
            UpdateActions();
        }

        private static string FileFilter(bool excel) => excel ? "Книга Excel (*.xlsx)|*.xlsx" : "Архив JSON (*.json)|*.json";

        private void Support_Click(object sender, RoutedEventArgs args) =>
            Run(GetInitialData.CreateBeams, created => StatusText.Text = $"Создано балок по опорам: {created}.");

        private void Points_Click(object sender, RoutedEventArgs args) =>
            Run(ShowAdaptiveBeamPoints.ReadPoints, report =>
            {
                ReportText.Text = report;
                Tabs.SelectedItem = ReportTab;
                StatusText.Text = "Точки выбранных балок прочитаны.";
            });

        private void SelectModel_Click(object sender, RoutedEventArgs args)
        {
            var scheme = _scheme;
            var selected = Bars.SelectedItems.Cast<AspBarRow>().Select(row => row.Number - 1).ToArray();
            if (scheme == null || selected.Length == 0) return;
            Run(document =>
            {
                var ids = AspFractalSession.ResolveSelection(document.Document, scheme, selected);
                if (ids.Count > 0) document.Selection.SetElementIds(ids);
                return ids.Count;
            }, count => StatusText.Text = count == 0 ? "Выбранные балки больше недоступны в модели."
                : count == selected.Length ? $"Выбрано балок в Revit: {count}."
                : $"Выбрано балок в Revit: {count} из {selected.Length}. Остальные недоступны.");
        }

        private void FindModelBars_Click(object sender, RoutedEventArgs args)
        {
            var scheme = _scheme;
            if (scheme == null) return;
            Run(document =>
            {
                var selected = document.Selection.GetElementIds();
                return (Total: selected.Count, Indices: AspFractalSession.ResolveBarIndices(document.Document, scheme, selected));
            }, result =>
            {
                if (_scheme != scheme) return;
                if (result.Indices.Count == 0)
                {
                    StatusText.Text = result.Total == 0 ? "Выделите стержни схемы в Revit." :
                        "Среди выделенных элементов нет стержней открытой схемы.";
                    return;
                }

                Tabs.SelectedItem = BarsTab;
                var matches = Bars.Items.OfType<AspBarRow>().Where(row => result.Indices.Contains(row.Number - 1)).ToList();
                if (matches.Count < result.Indices.Count && !string.IsNullOrWhiteSpace(BarFilter.Text))
                {
                    BarFilter.Clear();
                    matches = Bars.Items.OfType<AspBarRow>().Where(row => result.Indices.Contains(row.Number - 1)).ToList();
                }

                Bars.SelectedItems.Clear();
                foreach (var row in matches) Bars.SelectedItems.Add(row);
                if (matches.Count > 0)
                {
                    Bars.Focus();
                    Bars.ScrollIntoView(matches[0]);
                }
                StatusText.Text = $"Найдено строк стержней: {matches.Count} из {result.Total} выделенных элементов.";
            });
        }

        private void Run<T>(Func<UIDocument, T> work, Action<T> complete) =>
            _revit.Run(work, complete, busy => { _requestPending = busy; UpdateActions(); }, ShowError);

        private void UpdateActions()
        {
            if (BuildButton == null || SelectModelButton == null || FindModelBarsButton == null || Bars == null) return;
            bool running = _calculationActive || _buildActive;
            bool ready = !_requestPending && !_fileBusy;
            bool hasScheme = _scheme != null;
            CalculationList.IsEnabled = ready && !running && hasScheme;
            BuildButton.IsEnabled = ready && !running;
            SolveButton.IsEnabled = ready && !running && hasScheme;
            StopButton.IsEnabled = running;
            ResetButton.IsEnabled = SolveButton.IsEnabled;
            SupportButton.IsEnabled = BuildButton.IsEnabled;
            PointsButton.IsEnabled = ready && !_buildActive;
            SelectModelButton.IsEnabled = ready && !_buildActive && Bars.SelectedItems.Count > 0;
            FindModelBarsButton.IsEnabled = ready && !_buildActive && hasScheme;
            ExportJson.IsEnabled = ExportExcel.IsEnabled = ExportLira.IsEnabled = ready && !running && hasScheme;
            UpdateGraphActions();
            ImportJson.IsEnabled = ImportExcel.IsEnabled = ready && !running;
            MemberFactorButton.IsEnabled = ready && !running && ActiveRun == null && Bars.SelectedItems.Count > 0;
            ShowGeometryButton.IsEnabled = ready && !running && hasScheme &&
                (GeometryMode.SelectedIndex == 0 || (ActiveRun != null &&
                    (GeometryMode.SelectedIndex == 2 || (Cases.SelectedItem as AspResultCase)?.Solution.Converged == true)));
            ColorBySectionButton.IsEnabled = ready && !running && hasScheme;
            ColorByForceButton.IsEnabled = ColorBySectionButton.IsEnabled && ActiveRun != null &&
                (Cases.SelectedItem as AspResultCase)?.Solution?.Converged == true;
        }

        private void ShowError(string error)
        {
            StatusText.Text = error;
        }

        private void OnSchemeChanged(Document document)
        {
            if (_revit.Document.Equals(document)) LoadScheme(AspFractalSession.GetScheme(document));
        }

        private AspCalculation ActiveRun => (CalculationList.SelectedItem as ComboBoxItem)?.Tag as AspCalculation;

        private void LoadScheme(AspFractalSession.DocumentScheme scheme)
        {
            _scheme = scheme;
            ExcludePicked.IsChecked = false;
            BarFilter.Clear();
            AutoSaveText.Text = "";
            GeometryMode.SelectedIndex = 0;
            ColorLegend.Visibility = Visibility.Collapsed;
            if (scheme != null) InitSettings(scheme.LastSettings);
            StatusText.Text = scheme == null ? "Выделите плиту в Revit и постройте схему или импортируйте архив." : "Схема открыта.";
            RefreshRuns(null);
        }

        private void RefreshRuns(AspCalculation selected)
        {
            _changingRuns = true;
            try
            {
                var archive = _scheme?.Archive;
                SchemeInfo.Text = archive == null ? "Пространственная схема  ·  Сетка не построена" :
                    $"Узлов {archive.Nodes.Length:N0}    ·    Стержней {archive.Bars.Length:N0}    ·    Расчётов {archive.Calculations.Length}";
                CalculationList.Items.Clear();
                CalculationList.Items.Add(new ComboBoxItem { Content = "Исходные данные" });
                if (archive != null)
                    foreach (var run in archive.Calculations.OrderByDescending(run => run.Number))
                        CalculationList.Items.Add(new ComboBoxItem { Content = run.Title, Tag = run, ToolTip = run.Summary?.Split('\n')[0] });
                CalculationList.SelectedItem = CalculationList.Items.Cast<ComboBoxItem>()
                    .First(item => ReferenceEquals(item.Tag, selected));
            }
            finally { _changingRuns = false; }
            RefreshCases();
            RefreshGraphRuns();
        }

        private void Runs_Changed(object sender, SelectionChangedEventArgs args)
        {
            if (!_changingRuns && ReferenceEquals(args.OriginalSource, CalculationList)) RefreshCases();
        }

        private void RefreshCases()
        {
            if (Cases == null || ReportText == null) return;
            var run = ActiveRun;
            var cases = run?.Cases ?? new[] { new AspResultCase("Исходные данные", null, -1, null) };
            Cases.SelectionChanged -= Case_Changed;
            Cases.ItemsSource = cases;
            Cases.SelectedIndex = 0;
            Cases.SelectionChanged += Case_Changed;
            RenderBars();
            var build = _scheme?.Archive.Summary;
            ReportText.Text = run == null ? build ?? "" : build + "\n\n" + run.Title + "\n" + run.Summary;
            UpdateActions();
        }

        private void Case_Changed(object sender, SelectionChangedEventArgs args)
        {
            RenderBars();
            UpdateActions();
        }

        private void Mode_Changed(object sender, SelectionChangedEventArgs args) => UpdateActions();

        private void RenderBars()
        {
            if (Bars == null) return;
            if (!BarsTab.IsSelected)
            {
                _barView = null;
                Bars.ItemsSource = null;
                return;
            }
            var rows = _scheme != null ? AspBarRow.Create(_scheme, ActiveRun, ActiveRun == null ? null : Cases.SelectedItem as AspResultCase) : new List<AspBarRow>();
            _barCount = rows.Count;
            Sp16SlendernessColumn.Visibility = rows.Any(row => row.Slenderness.HasValue) ? Visibility.Visible : Visibility.Collapsed;
            var previousSort = _barView?.SortDescriptions.ToArray();
            _barView = new ListCollectionView(rows);
            using (_barView.DeferRefresh())
            {
                if (previousSort != null)
                    foreach (var sort in previousSort) _barView.SortDescriptions.Add(sort);
                _barView.Filter = MatchesSearch;
                ApplyGrouping();
            }
            Bars.ItemsSource = _barView;
            UpdateBarCount();
        }

        private bool MatchesSearch(object item)
        {
            string query = BarFilter.Text.Trim();
            if (query.Length == 0) return true;
            var row = (AspBarRow)item;
            return row.Number.ToString() == query || row.ElementId.ToString() == query ||
                ("L" + row.Level).Equals(query, StringComparison.OrdinalIgnoreCase) ||
                row.Role.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                row.Section.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                row.Status.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        private void Filter_Changed(object sender, TextChangedEventArgs args)
        {
            _barView?.Refresh();
            UpdateBarCount();
        }

        private void Group_Changed(object sender, SelectionChangedEventArgs args)
        {
            if (_barView == null) return;
            using (_barView.DeferRefresh()) ApplyGrouping();
            UpdateBarCount();
        }

        private void ApplyGrouping()
        {
            _barView.GroupDescriptions.Clear();
            switch (Groups.SelectedIndex)
            {
                case 1: AddGroup(nameof(AspBarRow.Role)); break;
                case 2: AddGroup(nameof(AspBarRow.Level)); break;
                case 3: AddGroup(nameof(AspBarRow.Role)); AddGroup(nameof(AspBarRow.Level)); break;
                case 4: AddGroup(nameof(AspBarRow.Section)); break;
                case 5: AddGroup(nameof(AspBarRow.Factor)); break;
                case 6: AddGroup(nameof(AspBarRow.Status)); break;
            }
        }

        private void AddGroup(string property) => _barView.GroupDescriptions.Add(new PropertyGroupDescription(property));

        private void Bars_SelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            UpdateActions();
            UpdateBarCount();
        }

        private void UpdateBarCount()
        {
            if (BarCount == null || _barView == null) return;
            int selected = Bars.SelectedItems.Count;
            BarCount.Text = $"Показано стержней: {_barView.Count} из {_barCount}. Выделено: {selected}.";
        }

        private void UpdateOnUi(Action update) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_closed) update();
        }));

        internal void SetAutoSave(string detail, bool failed) => UpdateOnUi(() =>
        {
            AutoSaveText.Foreground = failed ? Brushes.Firebrick : Brushes.DarkSlateGray;
            AutoSaveText.Text = (failed ? "Ошибка автосохранения JSON. " : "Автосохранение JSON  ·  ") + detail;
        });

        internal void SetStatus(string status) => UpdateOnUi(() => StatusText.Text = status);
        internal void SetDetail(string detail) => UpdateOnUi(() => ReportText.Text = detail);
        internal void SetProgress(double fraction) => UpdateOnUi(() =>
        {
            Progress.IsIndeterminate = false;
            Progress.Value = fraction;
        });
        internal void SetFinished() => UpdateOnUi(() =>
        {
            _calculationActive = false;
            _buildActive = false;
            Progress.IsIndeterminate = false;
            UpdateActions();
        });

        internal void PublishBuild(string report) => UpdateOnUi(() =>
        {
            ReportText.Text = report;
            Progress.IsIndeterminate = false;
            Progress.Value = 1;
            StatusText.Text = "Схема построена.";
        });

        internal void PublishCalculation(AspFractalSession.DocumentScheme scheme, AspCalculation run) =>
            UpdateOnUi(() =>
            {
                if (_scheme != scheme) return;
                RefreshRuns(run);
                if (run.Cases[0].Solution.Converged) GeometryMode.SelectedIndex = 1;
            });

        private sealed class FactorEntry
        {
            internal FactorEntry(string name, double value)
            {
                Name = name;
                Text = value.ToString("R", CultureInfo.CurrentCulture);
            }
            public string Name { get; }
            public string Text { get; set; }
        }
    }
}
