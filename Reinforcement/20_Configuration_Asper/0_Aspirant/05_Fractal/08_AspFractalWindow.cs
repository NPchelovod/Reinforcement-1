// AUDIT 2026-12-19. UI покрывает геометрию, линейный расчёт, сценарии и показ.
// Нет вкладок проверок, оптимизации, динамики и импорта испытаний.
// См. 05_Fractal/AUDIT.md, P0.3–P0.4 и P1.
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
            foreach (var section in new[] { GeometryFields, LoadFields, MaterialFields, CalculationFields })
                section.Children.Clear();
            var geometry = new ComboBox { ItemsSource = new[] { "Плоская решётка", "Купол" }, SelectedIndex = (int)settings.Geometry };
            AddField(GeometryFields, "Форма", geometry);
            var familyName = new TextBox
            {
                Text = settings.BeamFamilyName, Padding = new Thickness(4, 2, 4, 2),
                ToolTip = "Имя загруженного семейства в браузере проекта."
            };
            AddField(GeometryFields, "Имя семейства стержней", familyName, 150);
            _readFields.Add(value =>
            {
                value.BeamFamilyName = familyName.Text.Trim();
                if (value.BeamFamilyName.Length == 0)
                    throw new InvalidOperationException("Укажите имя загруженного семейства стержней.");
            });
            _readFields.Add(value => value.Geometry = (FractalGeometry)geometry.SelectedIndex);
            var trussMode = AddCheck(GeometryFields, "Шарнирная ферма и оптимизация по уровням", settings.TrussMode, (s, v) => s.TrussMode = v);

            AddInteger(GeometryFields, "Глубина дробления (0–5)", settings.Depth, 0, 5, (s, v) => s.Depth = v);
            AddNumber(GeometryFields, "Строительная высота, мм", settings.StructuralDepthMm, 0, (s, v) => s.StructuralDepthMm = v);
            AddCheck(GeometryFields, "Строить вниз, опоры в верхнем поясе", settings.BuildDownward,
                (s, v) => s.BuildDownward = v);
            AddNumber(GeometryFields, "Стрела купола, мм (0 — авто)", settings.RiseMm, 0, (s, v) => s.RiseMm = v, true);
            AddNumber(GeometryFields, "Ферма: допуск опор, мм", settings.TrussSupportToleranceMm, 0,
                (s, v) => s.TrussSupportToleranceMm = v, true);
            AddCheck(GeometryFields, "Рама: подбирать трубу по сортаменту", settings.UsePipeCatalog, (s, v) => s.UsePipeCatalog = v);
            AddNumber(GeometryFields, "Базовый диаметр, мм", settings.DiameterMm, 1, (s, v) => s.DiameterMm = v);
            AddNumber(GeometryFields, "Базовая стенка, мм", settings.WallMm, 0.5, (s, v) => s.WallMm = v);
            AddNumber(GeometryFields, "Плотность, кг/м³", settings.DensityKgM3, 0, (s, v) => s.DensityKgM3 = v);
            AddCheck(LoadFields, "Учитывать собственный вес", settings.IncludeSelfWeight, (s, v) => s.IncludeSelfWeight = v);
            AddNumber(LoadFields, "Постоянная, кПа", settings.PermanentLoadKPa, 0, (s, v) => s.PermanentLoadKPa = v, true);
            AddNumber(LoadFields, "Временная, кПа", settings.AreaLoadKPa, 0, (s, v) => s.AreaLoadKPa = v, true);
            AddInteger(LoadFields, "Сектор временной (0 — вся плита)", settings.VariableLoadSector, 0, 6, (s, v) => s.VariableLoadSector = v);
            AddNumber(LoadFields, "Узловая добавка, Н", settings.NodeLoadN, 0, (s, v) => s.NodeLoadN = v, true);

            AddNumber(MaterialFields, "Базовый E, МПа", settings.E_MPa, 1, (s, v) => s.E_MPa = v);
            AddNumber(MaterialFields, "Коэффициент Пуассона ν", settings.PoissonRatio, -1,
                (s, v) => s.PoissonRatio = v, maximum: 0.5);
            var levels = Enumerable.Range(0, 6).Select(level => new FactorEntry("Уровень L" + level, settings.GetLevelFactor(level))).ToArray();
            var roles = Roles.Select(role => new FactorEntry(AspBarRow.RoleName(role), settings.GetRoleFactor(role))).ToArray();
            LevelFactors.ItemsSource = levels;
            RoleFactors.ItemsSource = roles;
            _readFields.Add(value =>
            {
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
            AddField(CalculationFields, "Решатели", solver, 220);
            _readFields.Add(value => value.Solver = (AspSolverKind)solver.SelectedValue);
            var timeLimit = AddInteger(CalculationFields, "Лимит поиска, с (0 — без лимита)", settings.ExhaustiveSeconds, 0, 86400,
                (s, v) => s.ExhaustiveSeconds = v, 78);
            timeLimit.ToolTip = "1800 секунд = 30 минут. Лимит включает фрактальный старт.";
            var workers = AddInteger(CalculationFields, "Потоки поиска (0 — авто)", settings.ExhaustiveWorkers, 0, 256,
                (s, v) => s.ExhaustiveWorkers = v, 78);
            workers.ToolTip = "1 — последовательный поиск. Авто использует до четырёх логических процессоров.";
            var seed = AddCheck(CalculationFields, "Использовать фрактальное приближение", settings.ExhaustiveUseFractalSeed,
                (s, v) => s.ExhaustiveUseFractalSeed = v);
            var seedKind = new ComboBox
            {
                ItemsSource = new[] { "Готовая фрактальная схема", "Иерархия EA без удаления" },
                SelectedIndex = (int)settings.FractalStartKind,
                ToolTip = "Готовая схема берёт подобранные трубы и раскосы. Иерархия сохраняет исходные стержни и назначает непрерывные площади по уровню."
            };
            AddField(CalculationFields, "Тип старта", seedKind, 190);
            _readFields.Add(value => value.FractalStartKind = (AspFractalStartKind)seedKind.SelectedIndex);
            var removal = AddCheck(CalculationFields, "Разрешить удаление прочих стержней", settings.ExhaustiveRemoveOtherBars,
                (s, v) => s.ExhaustiveRemoveOtherBars = v);
            var intact = AddCheck(CalculationFields, "Только целая схема (без отказов)", settings.IntactOnly,
                (s, v) => s.IntactOnly = v);
            var pullDown = AddCheck(CalculationFields, "Отказ PullDown", settings.FailurePullDown,
                (s, v) => s.FailurePullDown = v);
            pullDown.ToolTip = "Приложить к двум узлам усилия, противоположные действию удалённого стержня до отказа. Эквивалентный статический расчёт.";
            var lossMode = new ComboBox
            {
                ItemsSource = new[] { "Сохранение всех узлов", "Допустимая локальная потеря" },
                SelectedIndex = (int)settings.NodeLossMode
            };
            AddField(CalculationFields, "Критерий отказа", lossMode, 200);
            _readFields.Add(value => value.NodeLossMode = (AspNodeLossMode)lossMode.SelectedIndex);
            var maxLostNodes = AddInteger(CalculationFields, "Потерянных узлов, максимум", settings.MaxLostNodes, 1,
                AspTrussSolver.LocalLossLimit, (s, v) => s.MaxLostNodes = v, 72);
            var maxLostLoad = AddNumber(CalculationFields, "Потерянная нагрузка, %", settings.MaxLostVerticalLoadPercent,
                0, (s, v) => s.MaxLostVerticalLoadPercent = v, true, 100, 72, true);
            maxLostLoad.ToolTip = "Доля суммы модулей вертикальных узловых нагрузок, снятой при потере узлов. От 0 до 100%.";
            var autoScenarios = AddInteger(CalculationFields, "Автосценарии отказа (0–12)", settings.FailureScenarioCount, 0, 12,
                (s, v) => s.FailureScenarioCount = v);
            var sp16 = AddCheck(CalculationFields, "По СП 16", settings.TrussCheckSp16, (s, v) => s.TrussCheckSp16 = v);
            sp16.ToolTip = "Осевое усилие, общая устойчивость и гибкость круглых труб шарнирной фермы.";
            AddNumber(CalculationFields, "Ферма: сопротивление Ry, МПа", settings.TrussResistanceMPa, 0,
                (s, v) => s.TrussResistanceMPa = v);
            var gammaC = AddNumber(CalculationFields, "СП 16: коэффициент γc", settings.Sp16GammaC, 0,
                (s, v) => s.Sp16GammaC = v, false, 1.1, 122, true);
            gammaC.ToolTip = "Коэффициент условий работы по таблице 1 СП 16. По умолчанию 1,0.";
            var lengthFactor = AddNumber(CalculationFields, "СП 16: множитель длины μ", settings.Sp16LengthFactor, 0,
                (s, v) => s.Sp16LengthFactor = v);
            lengthFactor.ToolTip = "Расчётная длина в обеих плоскостях равна μ × длина между узлами. По умолчанию μ = 1.";
            var euler = AddNumber(CalculationFields, "Ферма: запас к силе Эйлера", settings.TrussBucklingReserve, 0,
                (s, v) => s.TrussBucklingReserve = v);

            void UpdateSolverFields()
            {
                var method = solver.SelectedItem as AspTrussMethod;
                bool budgeted = method?.SupportsBudget == true;
                timeLimit.IsEnabled = workers.IsEnabled = removal.IsEnabled = budgeted;
                seed.IsEnabled = method?.SupportsFractalStart == true;
                seedKind.IsEnabled = seed.IsEnabled && seed.IsChecked == true;
                bool checkFailures = intact.IsChecked != true;
                autoScenarios.IsEnabled = checkFailures && !budgeted;
                pullDown.IsEnabled = checkFailures;
                sp16.IsEnabled = trussMode.IsChecked == true;
                gammaC.IsEnabled = lengthFactor.IsEnabled = sp16.IsEnabled && sp16.IsChecked == true;
                euler.IsEnabled = sp16.IsEnabled && sp16.IsChecked != true;
                lossMode.IsEnabled = checkFailures && trussMode.IsChecked == true;
                maxLostNodes.IsEnabled = maxLostLoad.IsEnabled = lossMode.IsEnabled && lossMode.SelectedIndex == (int)AspNodeLossMode.AllowLocalLoss;
            }
            solver.SelectionChanged += (sender, args) => UpdateSolverFields();
            seed.Checked += (sender, args) => UpdateSolverFields();
            seed.Unchecked += (sender, args) => UpdateSolverFields();
            lossMode.SelectionChanged += (sender, args) => UpdateSolverFields();
            trussMode.Checked += (sender, args) => UpdateSolverFields();
            trussMode.Unchecked += (sender, args) => UpdateSolverFields();
            intact.Checked += (sender, args) => UpdateSolverFields();
            intact.Unchecked += (sender, args) => UpdateSolverFields();
            sp16.Checked += (sender, args) => UpdateSolverFields();
            sp16.Unchecked += (sender, args) => UpdateSolverFields();
            UpdateSolverFields();
            AddInteger(CalculationFields, "Ферма: максимум типоразмеров на уровень", settings.TrussPipeTypesPerLevel, 1, 16,
                (s, v) => s.TrussPipeTypesPerLevel = v);
            AddCheck(CalculationFields, "Ферма: ограничить подбор сортаментом", settings.TrussUseCatalog,
                (s, v) => s.TrussUseCatalog = v);
            AddNumber(CalculationFields, "Ферма: множитель EA соседнего уровня", settings.TrussLevelRatio, 0, (s, v) => s.TrussLevelRatio = v);
            AddNumber(CalculationFields, "Ферма: предел перемещения, мм", settings.TrussDisplacementMm, 0, (s, v) => s.TrussDisplacementMm = v);
            AddCheck(CalculationFields, "Покадровая анимация деформации", settings.AnimateDeformation, (s, v) => s.AnimateDeformation = v);
            AddInteger(CalculationFields, "Кадры (0 — без показа)", settings.Frames, 0, 200, (s, v) => s.Frames = v);
            AddNumber(CalculationFields, "Интервал кадров, с", settings.IntervalSeconds, 0.2, (s, v) => s.IntervalSeconds = v,
                true, int.MaxValue / 1000.0);
            AddCheck(CalculationFields, "Автомасштаб деформаций", settings.AutoScale, (s, v) => s.AutoScale = v);
            AddNumber(CalculationFields, "Предел масштаба", settings.MaxScale, 0, (s, v) => s.MaxScale = v);
        }

        private TextBox AddNumber(Panel panel, string label, double initial, double minimum, Action<AspFractalSettings, double> apply,
            bool includeMinimum = false, double maximum = double.PositiveInfinity, double width = 122, bool includeMaximum = false)
        {
            var input = new TextBox { Text = initial.ToString("R", CultureInfo.CurrentCulture), Padding = new Thickness(4, 2, 4, 2) };
            AddField(panel, label, input, width);
            _readFields.Add(settings => apply(settings, ReadNumber(label, input.Text, minimum, includeMinimum, maximum, includeMaximum)));
            return input;
        }

        private TextBox AddInteger(Panel panel, string label, int initial, int minimum, int maximum,
            Action<AspFractalSettings, int> apply, double width = 122)
        {
            var input = new TextBox { Text = initial.ToString(CultureInfo.CurrentCulture), Padding = new Thickness(4, 2, 4, 2) };
            AddField(panel, label, input, width);
            _readFields.Add(settings =>
            {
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

        private static void AddField(Panel panel, string label, Control input, double width = 122)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            input.Width = width;
            DockPanel.SetDock(input, Dock.Right);
            row.Children.Add(input);
            row.Children.Add(new Label { Content = label, Target = input, Padding = new Thickness(0, 2, 4, 2) });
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
                    AspArchiveFiles.SaveLira(path, run.Nodes, run.Bars, scenario?.ExcludedBar ?? -1,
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

        private async void Import_Click(object sender, RoutedEventArgs args)
        {
            bool excel = sender == ImportExcel;
            if (_fileBusy) return;
            var dialog = new OpenFileDialog { Filter = FileFilter(excel), CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return;
            SetFileBusy(true);
            StatusText.Text = "Чтение и проверка архива…";
            try
            {
                var archive = await Task.Run(() => AspArchiveFiles.Load(dialog.FileName, excel));
                if (_closed) return;
                Run(document => AspFractalSession.Import(document.Document, archive), result =>
                {
                    GeometryMode.SelectedIndex = 0;
                    Tabs.SelectedItem = BarsTab;
                    StatusText.Text = $"Импорт завершён. Обновлено балок: {result.Updated}, создано: {result.Created}.";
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

        private AspCalculation ActiveRun => (CalculationTabs.SelectedItem as TabItem)?.Tag as AspCalculation;

        private void LoadScheme(AspFractalSession.DocumentScheme scheme)
        {
            _scheme = scheme;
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
                CalculationTabs.Items.Clear();
                CalculationTabs.Items.Add(new TabItem { Header = "Исходные данные" });
                if (_scheme != null)
                    foreach (var run in _scheme.Archive.Calculations.OrderBy(run => run.Number))
                        CalculationTabs.Items.Add(new TabItem { Header = run.Title, Tag = run });
                CalculationTabs.SelectedItem = CalculationTabs.Items.Cast<TabItem>()
                    .First(item => ReferenceEquals(item.Tag, selected));
            }
            finally { _changingRuns = false; }
            RefreshCases();
            RefreshGraphRuns();
        }

        private void Runs_Changed(object sender, SelectionChangedEventArgs args)
        {
            if (!_changingRuns && ReferenceEquals(args.OriginalSource, CalculationTabs)) RefreshCases();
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
