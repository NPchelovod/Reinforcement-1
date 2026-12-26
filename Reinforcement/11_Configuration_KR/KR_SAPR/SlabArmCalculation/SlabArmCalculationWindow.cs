using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using WpfColor = System.Windows.Media.Color;
using WpfGrid = System.Windows.Controls.Grid;
using WpfPanel = System.Windows.Controls.Panel;

namespace Reinforcement
{
    internal sealed class SlabArmCalculationWindow : Window
    {
        private const int MaxElements = 3000;
        private const double SupportVerticalToleranceMm = 150.0;

        private readonly RevitModelessWindow _session;
        private readonly Document _document;
        private readonly SlabContourDisplay _display;
        private readonly SlabNumberDisplay _numberDisplay;

        private readonly ComboBox _slabCombo = new ComboBox { Height = 26, MinWidth = 390 };
        private readonly ComboBox _loadCombo = new ComboBox { Height = 26, MinWidth = 180 };
        private readonly ComboBox _concreteCombo = new ComboBox { Height = 26, Width = 120 };
        private readonly ComboBox _rebarCombo = new ComboBox { Height = 26, Width = 120 };
        private readonly ComboBox _supportCombo = new ComboBox { Height = 26, Width = 230 };
        private readonly ComboBox _stressCombo = new ComboBox { Height = 26, Width = 260 };
        private readonly ComboBox _rebarSurfaceCombo = new ComboBox { Height = 26, Width = 280 };
        private readonly TextBox _thicknessBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _coverBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _barDiameterBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _loadBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _meshBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _rebarLayoutBox = new TextBox { Height = 26, MinWidth = 260 };
        private readonly CheckBox _adjacentCheck = new CheckBox
        {
            Content = "Объединять соседние плиты в одну пластину", IsChecked = true,
            ToolTip = "Поиск по цепочке боковых стыков и пересечений. Отключите для расчёта одной плиты."
        };
        private readonly CheckBox _architecturalCheck = new CheckBox
        {
            Content = "Учитывать также архитектурные колонны", Margin = new Thickness(18, 0, 0, 0),
            ToolTip = "Включайте только если колонны категории «Колонны» действительно несут перекрытие."
        };
        private readonly CheckBox _selfWeightCheck = new CheckBox { Content = "учитывать", VerticalAlignment = VerticalAlignment.Center };
        private readonly CheckBox _useInstalledCheck = new CheckBox { Content = "мозаика по сортаменту", VerticalAlignment = VerticalAlignment.Center };
        private readonly CheckBox _fillCheck = new CheckBox { Content = "Заливка", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        private readonly CheckBox _numbersCheck = new CheckBox { Content = "Числа", IsChecked = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        private readonly CheckBox _lapCheck = new CheckBox { Content = "Учитывать нахлёстку", IsChecked = false, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _statusText = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 6) };
        private readonly SlabLegend _legend = new SlabLegend();
        private readonly Button _calculateButton = new Button { Content = "Рассчитать", Height = 34, Width = 150, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Button _showStressButton = new Button { Content = "Показать", Height = 26, Width = 90 };
        private readonly Button _clearButton = new Button { Content = "Очистить изополя", Height = 26, Width = 150 };
        private readonly Button _exportButton = new Button { Content = "Экспорт в ЛИРА", Height = 26, Width = 140, IsEnabled = false };
        private readonly Button _refreshButton = new Button { Content = "Обновить", Height = 26, Width = 90 };
        private readonly Button _selectionButton = new Button { Content = "Из выделения", Height = 26, Width = 110 };
        private readonly List<Button> _reinforcementButtons = new List<Button>();
        private readonly List<SlabChoice> _choices = new List<SlabChoice>();
        private readonly PlateReport _report = new PlateReport(false);
        private readonly WpfGrid _form = new WpfGrid();
        private SlabArmResult _result;
        private SlabArmOptions _options;
        private bool _updating;
        private bool _busy;
        private bool _refreshPending;
        private string _currentFieldKey = "Sx";

        internal SlabArmCalculationWindow(RevitModelessWindow session, ElementId preselectedFloorId)
        {
            _session = session;
            _document = session.Document;
            _display = new SlabContourDisplay(_document);
            _numberDisplay = new SlabNumberDisplay(_document);
            Title = "Расчёт армирования плиты — МКЭ";
            Width = 980;
            Height = 800;
            MinWidth = 820;
            MinHeight = 560;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            BuildUi();
            LoadDefaults();
            EnableResults(false);
            PopulateLoadCases();
            RefreshSlabs(preselectedFloorId);
        }

        private void BuildUi()
        {
            var root = new StackPanel { Margin = new Thickness(14) };
            root.Children.Add(new TextBlock
            {
                Text = "Расчёт армирования плиты перекрытия",
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2)
            });
            root.Children.Add(new TextBlock
            {
                Text = "Стены выше плиты дают жёсткую связь, стены снизу и несущие колонны закрепляют вертикальное перемещение. При опирании по контуру внутренние опоры не задаются.",
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            var form = _form;
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 8; i++) form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.Children.Add(form);

            AddLabel(form, 0, 0, "Плита:");
            var slabRow = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            _slabCombo.HorizontalAlignment = HorizontalAlignment.Stretch;
            DockPanel.SetDock(_refreshButton, Dock.Right);
            DockPanel.SetDock(_selectionButton, Dock.Right);
            slabRow.Children.Add(_selectionButton);
            slabRow.Children.Add(_refreshButton);
            slabRow.Children.Add(_slabCombo);
            WpfGrid.SetRow(slabRow, 0); WpfGrid.SetColumn(slabRow, 1); WpfGrid.SetColumnSpan(slabRow, 3);
            form.Children.Add(slabRow);

            AddLabel(form, 1, 0, "Случай нагружения:");
            WpfGrid.SetRow(_loadCombo, 1); WpfGrid.SetColumn(_loadCombo, 1); form.Children.Add(_loadCombo);
            AddLabel(form, 1, 2, "q, кН/м²:");
            WpfGrid.SetRow(_loadBox, 1); WpfGrid.SetColumn(_loadBox, 3); _loadBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_loadBox);

            AddLabel(form, 2, 0, "Толщина, мм:");
            WpfGrid.SetRow(_thicknessBox, 2); WpfGrid.SetColumn(_thicknessBox, 1); _thicknessBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_thicknessBox);
            AddLabel(form, 2, 2, "Класс бетона:");
            WpfGrid.SetRow(_concreteCombo, 2); WpfGrid.SetColumn(_concreteCombo, 3); _concreteCombo.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_concreteCombo);

            AddLabel(form, 3, 0, "Защитный слой, мм:");
            WpfGrid.SetRow(_coverBox, 3); WpfGrid.SetColumn(_coverBox, 1); _coverBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_coverBox);
            AddLabel(form, 3, 2, "Ø арматуры, мм:");
            WpfGrid.SetRow(_barDiameterBox, 3); WpfGrid.SetColumn(_barDiameterBox, 3); _barDiameterBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_barDiameterBox);

            AddLabel(form, 4, 0, "Класс арматуры:");
            WpfGrid.SetRow(_rebarCombo, 4); WpfGrid.SetColumn(_rebarCombo, 1); _rebarCombo.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_rebarCombo);
            AddLabel(form, 4, 2, "Опоры:");
            WpfGrid.SetRow(_supportCombo, 4); WpfGrid.SetColumn(_supportCombo, 3); _supportCombo.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_supportCombo);

            AddLabel(form, 5, 0, "Шаг сетки, мм (0 — авто):");
            WpfGrid.SetRow(_meshBox, 5); WpfGrid.SetColumn(_meshBox, 1); _meshBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_meshBox);
            AddLabel(form, 5, 2, "Собственный вес:");
            WpfGrid.SetRow(_selfWeightCheck, 5); WpfGrid.SetColumn(_selfWeightCheck, 3); _selfWeightCheck.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_selfWeightCheck);

            AddLabel(form, 6, 0, "Арматура (s, d):");
            WpfGrid.SetRow(_rebarLayoutBox, 6); WpfGrid.SetColumn(_rebarLayoutBox, 1);
            WpfGrid.SetColumnSpan(_rebarLayoutBox, 2);
            _rebarLayoutBox.Margin = new Thickness(0, 4, 6, 4);
            form.Children.Add(_rebarLayoutBox);
            WpfGrid.SetRow(_useInstalledCheck, 6); WpfGrid.SetColumn(_useInstalledCheck, 3);
            _useInstalledCheck.Margin = new Thickness(0, 4, 0, 4);
            form.Children.Add(_useInstalledCheck);

            AddLabel(form, 7, 0, "Тип арматуры:");
            WpfGrid.SetRow(_rebarSurfaceCombo, 7); WpfGrid.SetColumn(_rebarSurfaceCombo, 1);
            WpfGrid.SetColumnSpan(_rebarSurfaceCombo, 3);
            _rebarSurfaceCombo.Margin = new Thickness(0, 4, 0, 4);
            form.Children.Add(_rebarSurfaceCombo);

            var assembly = new WrapPanel { Margin = new Thickness(0, 5, 0, 3) };
            assembly.Children.Add(_adjacentCheck);
            assembly.Children.Add(_architecturalCheck);
            root.Children.Add(assembly);

            root.Children.Add(new TextBlock
            {
                Text = "Сетка прямоугольная, ограничена " + MaxElements + " КЭ. Для всей пластины действуют введённые толщина, бетон и нагрузка. Стыки считаются монолитными, перепады отметок приводятся к одной плоскости. Проверьте состав плит и опор.",
                FontSize = 11,
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 10)
            });

            _report.BindLap(() => _rebarSurfaceCombo.SelectedIndex == 2 ? RebarSurfaceType.Smooth :
                _rebarSurfaceCombo.SelectedIndex == 1 ? RebarSurfaceType.ColdDeformed : RebarSurfaceType.HotRolled,
                RefreshCurrentField);
            root.Children.Add(_report);
            _report.Watch(InvalidateResult, _slabCombo, _loadCombo, _loadBox, _supportCombo,
                _thicknessBox, _coverBox, _barDiameterBox, _concreteCombo, _rebarCombo, _meshBox, _selfWeightCheck,
                _adjacentCheck, _architecturalCheck);
            root.Children.Add(_calculateButton);
            root.Children.Add(_statusText);
            root.Children.Add(_report.Results);

            var displayPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            displayPanel.Children.Add(new TextBlock { Text = "Отображение:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            displayPanel.Children.Add(_fillCheck);
            displayPanel.Children.Add(_numbersCheck);
            displayPanel.Children.Add(_lapCheck);
            root.Children.Add(displayPanel);
            root.Children.Add(new TextBlock
            {
                Text = "Числа — в центрах КЭ в шахматном порядке (через один КЭ). Для армирования выводится диаметр стержня при шаге 200 мм; при включённой нахлёстке — диаметр / длина нахлёстки, мм.",
                FontSize = 11,
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });

            root.Children.Add(new TextBlock
            {
                Text = "Требуемая арматура (нажмите кнопку — изополе на плите):",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 6, 0, 2)
            });
            var buttonPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            AddReinforcementButton(buttonPanel, "AsXBottom", "X низ", WpfColor.FromRgb(46, 125, 180));
            AddReinforcementButton(buttonPanel, "AsYBottom", "Y низ", WpfColor.FromRgb(32, 150, 120));
            AddReinforcementButton(buttonPanel, "AsXTop", "X верх", WpfColor.FromRgb(200, 120, 30));
            AddReinforcementButton(buttonPanel, "AsYTop", "Y верх", WpfColor.FromRgb(180, 50, 50));
            root.Children.Add(buttonPanel);

            var stressPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            stressPanel.Children.Add(new TextBlock { Text = "Напряжения/моменты:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            stressPanel.Children.Add(_stressCombo);
            _showStressButton.Margin = new Thickness(6, 0, 6, 0);
            stressPanel.Children.Add(_showStressButton);
            stressPanel.Children.Add(_clearButton);
            _exportButton.Margin = new Thickness(6, 0, 0, 0);
            stressPanel.Children.Add(_exportButton);
            root.Children.Add(stressPanel);

            root.Children.Add(_legend);

            root.Children.Add(new TextBlock
            {
                Text = "Упругая модель MITC4. Моменты по Вуду–Армеру, прямоугольная сжатая зона, минимум 0,1% от полного сечения. Требуется проверка по СП 63.13330.",
                FontSize = 11,
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0)
            });

            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = root
            };

            _slabCombo.SelectionChanged += SlabCombo_SelectionChanged;
            _refreshButton.Click += (s, e) => RefreshFromRevit();
            _selectionButton.Click += (s, e) => SelectFromSelection();
            _calculateButton.Click += (s, e) => Calculate();
            _showStressButton.Click += (s, e) => ShowSelectedStress();
            _clearButton.Click += (s, e) => ClearDisplay();
            _exportButton.Click += (s, e) => ExportToLira();
            _useInstalledCheck.Checked += (s, e) => RefreshCurrentField();
            _useInstalledCheck.Unchecked += (s, e) => RefreshCurrentField();
            _fillCheck.Checked += (s, e) => RefreshCurrentField();
            _fillCheck.Unchecked += (s, e) => RefreshCurrentField();
            _numbersCheck.Checked += (s, e) => RefreshCurrentField();
            _numbersCheck.Unchecked += (s, e) => RefreshCurrentField();
            _lapCheck.Checked += (s, e) =>
            {
                if (_numbersCheck.IsChecked != true) _numbersCheck.IsChecked = true;
                RefreshCurrentField();
            };
            _lapCheck.Unchecked += (s, e) => RefreshCurrentField();
            _rebarCombo.SelectionChanged += (s,e) =>
                _rebarSurfaceCombo.SelectedIndex = Convert.ToString(_rebarCombo.SelectedItem) == "A240" ? 2 : 0;
            _rebarSurfaceCombo.SelectionChanged += (s,e) => { _report.RefreshLap(); RefreshCurrentField(); };
            _rebarLayoutBox.LostFocus += (s, e) => RefreshCurrentField();
            _rebarLayoutBox.KeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter) RefreshCurrentField();
            };
        }

        private static void AddLabel(WpfGrid grid, int row, int column, string text)
        {
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 6, 4) };
            WpfGrid.SetRow(label, row); WpfGrid.SetColumn(label, column);
            grid.Children.Add(label);
        }

        private void AddReinforcementButton(WpfPanel panel, string key, string text, WpfColor color)
        {
            var button = new Button
            {
                Content = text,
                Width = 116,
                Height = 34,
                Margin = new Thickness(3),
                Background = new SolidColorBrush(color),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                Tag = key,
                IsEnabled = false
            };
            button.Click += (s, e) => ShowField(key);
            _reinforcementButtons.Add(button);
            panel.Children.Add(button);
        }

        private void LoadDefaults()
        {
            _concreteCombo.ItemsSource = SlabMaterialTable.Names;
            _concreteCombo.SelectedItem = "B25";
            _rebarCombo.ItemsSource = SlabRebarTable.Names;
            _rebarCombo.SelectedItem = "A500C";
            _rebarSurfaceCombo.ItemsSource = new[]
            {
                "Горячекатаная и термомеханически обработанная",
                "Холоднодеформированная периодического профиля",
                "Гладкая"
            };
            _rebarSurfaceCombo.SelectedIndex = 0;
            _supportCombo.ItemsSource = new[]
            {
                "Стены и колонны",
                "Шарнирно по контуру",
                "Жёстко по контуру"
            };
            _supportCombo.SelectedIndex = 0;
            _stressCombo.ItemsSource = new[] { "Mx", "My", "Mxy", "Sx", "Sy", "Требуемая площадь армирования" };
            _stressCombo.SelectedItem = "Sx";
            _selfWeightCheck.IsChecked = true;
            _thicknessBox.Text = "200";
            _coverBox.Text = "30";
            _barDiameterBox.Text = "12";
            _loadBox.Text = "10";
            _meshBox.Text = "400";
            _rebarLayoutBox.Text = "s200d8, s200d10, s200d12, s200d14, s200d16, s200d20, s150d20, s100d20";
            _useInstalledCheck.IsChecked = false;
            _legend.Clear("После расчёта здесь появится шкала изополя.");
            _statusText.Text = "Выберите плиту и нажмите «Рассчитать».";
        }

        private void PopulateLoadCases()
        {
            var names = new List<string> { "Равномерная нагрузка" };
            try
            {
                var cases = new FilteredElementCollector(_document)
                    .OfClass(typeof(LoadCase))
                    .Cast<LoadCase>()
                    .Select(item => item.Name)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Distinct()
                    .OrderBy(name => name)
                    .ToList();
                names.AddRange(cases);
            }
            catch
            {
            }
            _loadCombo.ItemsSource = names;
            _loadCombo.SelectedIndex = 0;
        }

        private void SlabCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updating) return;
            ApplySlabDefaults();
        }

        private void ApplySlabDefaults()
        {
            SlabChoice choice = _slabCombo.SelectedItem as SlabChoice;
            if (choice == null) return;
            _thicknessBox.Text = choice.ThicknessMm.ToString("0.#", CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(choice.ConcreteClass))
                _concreteCombo.SelectedItem = choice.ConcreteClass;
        }

        private void RefreshFromRevit()
        {
            if (_busy) return;
            _session.Run(uiDoc => BuildChoices(uiDoc.Document),
                choices => ApplyChoices(choices, null), SetBusy, ShowError);
        }

        private void SelectFromSelection()
        {
            if (_busy) return;
            _session.Run(uiDoc =>
            {
                foreach (ElementId id in uiDoc.Selection.GetElementIds())
                {
                    if (uiDoc.Document.GetElement(id) is Floor) return id;
                }
                return null;
            }, id =>
            {
                if (id == null)
                {
                    _statusText.Text = "В выделении нет плиты (Floor).";
                    return;
                }
                RefreshSlabs(id);
            }, SetBusy, ShowError);
        }

        private void RefreshSlabs(ElementId selectedId)
        {
            _updating = true;
            try
            {
                List<SlabChoice> choices = BuildChoices(_document);
                _choices.Clear();
                _choices.AddRange(choices);
                _slabCombo.ItemsSource = null;
                _slabCombo.ItemsSource = _choices;
                int index = 0;
                if (selectedId != null)
                {
                    for (int i = 0; i < _choices.Count; i++)
                    {
                        if (_choices[i].Id.Equals(selectedId)) { index = i; break; }
                    }
                }
                if (_choices.Count > 0) _slabCombo.SelectedIndex = index;
            }
            finally
            {
                _updating = false;
            }
            ApplySlabDefaults();
        }

        private void ApplyChoices(List<SlabChoice> choices, ElementId selectedId)
        {
            _updating = true;
            try
            {
                _choices.Clear();
                _choices.AddRange(choices ?? new List<SlabChoice>());
                _slabCombo.ItemsSource = null;
                _slabCombo.ItemsSource = _choices;
                int index = 0;
                if (selectedId != null)
                {
                    for (int i = 0; i < _choices.Count; i++)
                    {
                        if (_choices[i].Id.Equals(selectedId)) { index = i; break; }
                    }
                }
                if (_choices.Count > 0) _slabCombo.SelectedIndex = index;
            }
            finally
            {
                _updating = false;
            }
            ApplySlabDefaults();
        }

        private List<SlabChoice> BuildChoices(Document document)
        {
            var choices = new List<SlabChoice>();
            if (document == null) return choices;
            foreach (Floor floor in SlabRevitGeometry.GetFloors(document))
            {
                try
                {
                    SlabSlabInfo info = SlabRevitGeometry.ReadSlabSummary(floor, document);
                    choices.Add(new SlabChoice
                    {
                        Id = floor.Id,
                        Name = info.Name,
                        LevelName = info.LevelName,
                        ThicknessMm = info.ThicknessMm,
                        ConcreteClass = info.ConcreteClass
                    });
                }
                catch
                {
                    choices.Add(new SlabChoice
                    {
                        Id = floor.Id,
                        Name = SlabRevitGeometry.GetTypeName(floor),
                        LevelName = "",
                        ThicknessMm = 200.0,
                        ConcreteClass = "B25"
                    });
                }
            }
            return choices;
        }

        private void InvalidateResult()
        {
            if (_result == null) return;
            _result = null;
            _report.Clear();
            _legend.Clear("Повторите расчёт после изменения исходных данных.");
            _statusText.Text = "Расчёт устарел. Прежние изополя на виде можно убрать кнопкой «Очистить изополя».";
            EnableResults(false);
        }

        private void Calculate()
        {
            if (_busy) return;
            InvalidateResult();
            SlabChoice choice = _slabCombo.SelectedItem as SlabChoice;
            if (choice == null)
            {
                _statusText.Text = "Выберите плиту.";
                return;
            }
            string error;
            SlabArmOptions options;
            if (!TryReadOptions(out options, out error))
            {
                _statusText.Text = error;
                return;
            }
            if (!_report.Configure(options, out error))
            {
                _statusText.Text = error;
                return;
            }
            _statusText.Text = "Расчёт сетки и армирования…";
            SlabConcreteClass concrete = SlabMaterialTable.Get(Convert.ToString(_concreteCombo.SelectedItem));
            SlabRebarClass rebar = SlabRebarTable.Get(Convert.ToString(_rebarCombo.SelectedItem));
            _options = options;
            bool includeAdjacent = _adjacentCheck.IsChecked == true;
            bool architectural = _architecturalCheck.IsChecked == true;

            _session.Run(uiDoc =>
            {
                Document document = uiDoc.Document;
                Floor floor = document.GetElement(choice.Id) as Floor;
                if (floor == null) throw new InvalidOperationException("Плита не найдена в документе.");
                var parts = SlabRevitGeometry.ReadAssembly(floor, document, includeAdjacent);
                string ids = string.Join(", ", parts.Select(p => p.Floor.Id.Value));
                string summary = "Плит " + parts.Count + " (ID " + ids + ")";
                var mesh = SlabAssembly.BuildMesh(parts, options.MeshSizeMm, MaxElements);
                var walls = new List<SlabSupportWall>();
                var columns = new List<SlabColumn>();
                if (options.SupportMode == SlabSupportMode.Walls)
                {
                    foreach (var part in parts)
                    {
                        walls.AddRange(SlabRevitGeometry.ReadSupportWalls(document, part, SupportVerticalToleranceMm));
                        columns.AddRange(SlabRevitGeometry.ReadColumns(document, part, architectural));
                    }
                }
                var supports = SlabSupportBuilder.Build(mesh, options.SupportMode, walls,
                    0.5 * mesh.CharacteristicSizeMm, columns);
                if (options.SupportMode == SlabSupportMode.Walls)
                {
                    summary += " · Колонн " + supports.ColumnIds.Count;
                    if (supports.ColumnIds.Count > 0)
                        summary += " (ID " + string.Join(", ", supports.ColumnIds.OrderBy(id => id)) + ")";
                    if (supports.SnappedColumns.Count != 0)
                        summary += "\nПроверьте шаг сетки. Опора перенесена в ближайший узел КЭ для колонн ID " +
                            string.Join(", ", supports.SnappedColumns.OrderBy(id => id));
                }
                double dz = parts.Max(p => p.TopZmm) - parts.Min(p => p.TopZmm);
                if (dz > 0.01)
                    summary += string.Format("\nПерепад верха {0:0.#} мм. Эксцентриситет стыков не учитывается.", dz);
                if (parts.Skip(1).Any(p => Math.Abs(p.ThicknessMm - parts[0].ThicknessMm) > 0.1 ||
                    p.ConcreteClass != parts[0].ConcreteClass))
                    summary += "\nПроверьте сечения. В модели различаются толщины или бетон. Для всех плит приняты " +
                        options.ThicknessMm + " мм, " + options.ConcreteClass + ".";
                mesh.OpeningInfo = summary + "\n" + mesh.OpeningInfo;
                SlabArmResult result = SlabPlateSolver.Solve(mesh, supports, options, concrete, rebar);
                if (!result.Success) result.Message += "\n" + summary;
                result.SlabName = parts[0].Name;
                result.LevelName = parts[0].LevelName;
                return result;
            }, OnCalculated, SetBusy, ShowError);
        }

        private void OnCalculated(SlabArmResult result)
        {
            _result = result;
            if (result == null || !result.Success)
            {
                _statusText.Text = "Ошибка расчёта: " + (result == null ? "нет результата" : result.Message);
                EnableResults(false);
                return;
            }
            var text = new StringBuilder();
            text.AppendLine("Плита: " + result.SlabName + (string.IsNullOrEmpty(result.LevelName) ? "" : ", " + result.LevelName));
            text.AppendLine("Опоры: " + result.SupportDescription + "; узлов: жёстко " + result.RigidNodes + ", шарнирно " + result.HingedNodes);
            text.AppendLine("Сетка: " + result.ElementCount + " КЭ, " + result.NodeCount + " узлов; итераций " + result.Iterations + ", время " + result.SolveMs.ToString("0") + " мс");
            text.AppendLine("q = " + result.QTotalKnPerM2.ToString("0.##", CultureInfo.InvariantCulture) +
                            " кН/м² (собственный вес " + result.SelfWeightKnPerM2.ToString("0.##", CultureInfo.InvariantCulture) + "); h = " +
                            result.ThicknessMm.ToString("0", CultureInfo.InvariantCulture) + " мм; " +
                            result.ConcreteClass + "/" + result.RebarClass);
            text.AppendLine("Max |w| = " + result.MaxDeflectionMm.ToString("0.###", CultureInfo.InvariantCulture) +
                            " мм; Max |Mx| = " + (result.MaxMx * 0.001).ToString("0.##", CultureInfo.InvariantCulture) +
                            " кН·м/м; Max |My| = " + (result.MaxMy * 0.001).ToString("0.##", CultureInfo.InvariantCulture) + " кН·м/м");
            _report.Show(result, ShowField);
            if (!string.IsNullOrEmpty(result.Message)) text.AppendLine("Примечание: " + result.Message);
            _statusText.Text = text.ToString();
            EnableResults(true);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_result != null && _result.Success) ShowField("Sx");
            }));
        }

        private void EnableResults(bool enabled)
        {
            foreach (Button button in _reinforcementButtons) button.IsEnabled = enabled;
            _stressCombo.IsEnabled = enabled;
            _showStressButton.IsEnabled = enabled;
            _clearButton.IsEnabled = !_busy;
            _exportButton.IsEnabled = enabled;
        }

        private void ShowSelectedStress()
        {
            string key = Convert.ToString(_stressCombo.SelectedItem);
            if (string.IsNullOrEmpty(key)) key = "Mx";
            ShowField(key);
        }

        private void ShowField(string key)
        {
            if (_busy || _result == null || !_result.Success) return;
            if (key == "Требуемая площадь армирования") key = "As200";
            _currentFieldKey = key;
            SlabField field;
            if (_useInstalledCheck.IsChecked == true && IsReinforcementKey(key))
            {
                try
                {
                    List<PlateRebarOption> options = PlateRebarLayout.Parse(_rebarLayoutBox.Text);
                    field = PlateRebarLayout.CreateDiscreteField(_result, key, options);
                    if (field != null)
                    {
                        string title = key == "As200" ? "Требуемая площадь (шаг 200)" :
                            (key == "AsXBottom" ? "X низ" :
                            (key == "AsXTop" ? "X верх" :
                            (key == "AsYBottom" ? "Y низ" : "Y верх")));
                        field.Title = "Мозаика: " + title;
                    }
                }
                catch (Exception error)
                {
                    _statusText.Text = "Ошибка строки армирования: " + error.Message;
                    return;
                }
            }
            else
            {
                field = SlabFieldFactory.Create(_result, key);
            }
            if (field == null) return;
            UpdateLegend(field);
            _session.Run(uiDoc =>
            {
                if (_fillCheck.IsChecked == true)
                    _display.Show(_result.Mesh, field.Values, field.ScaleMin, field.ScaleMax,
                        field.Diverging, _result.TopZmm, field.Discrete ? field.DiscreteColors : null);
                else
                    _display.Clear();

                if (_numbersCheck.IsChecked == true)
                    return _numberDisplay.Show(_result.Mesh, field, _result.TopZmm, BuildLapSettings());
                _numberDisplay.Clear();
                return 0;
            }, placed =>
            {
                if (_numbersCheck.IsChecked == true && placed == 0)
                    _statusText.Text = "Числа по КЭ не размещены: в сетке не нашлось ячеек для шахматного вывода.";
            }, SetBusy, ShowError);
        }

        private void RefreshCurrentField()
        {
            if (_result == null || !_result.Success || string.IsNullOrEmpty(_currentFieldKey)) return;
            if (_busy)
            {
                // Переключение «Заливка»/«Числа» во время предыдущего запроса в Revit
                // нельзя терять: иначе числа не появятся до следующего переключения.
                _refreshPending = true;
                return;
            }
            ShowField(_currentFieldKey);
        }

        private static bool IsReinforcementKey(string key)
        {
            return key == "AsXBottom" || key == "AsXTop" || key == "AsYBottom" || key == "AsYTop" || key == "As200";
        }

        private SlabLapSettings BuildLapSettings()
        {
            return _lapCheck.IsChecked == true ? _report.LapSettings() : null;
        }

        private void ClearDisplay()
        {
            if (_busy) return;
            _session.Run(uiDoc =>
            {
                _display.Clear();
                _numberDisplay.Clear();
                return true;
            }, _ =>
            {
                _legend.Clear("Изополя очищены.");
            }, SetBusy, ShowError);
        }

        private void ExportToLira()
        {
            if (_busy || _result == null || !_result.Success) return;
            string baseName = "Плита";
            if (!string.IsNullOrWhiteSpace(_result.SlabName)) baseName += "_" + _result.SlabName;
            if (!string.IsNullOrWhiteSpace(_result.LevelName)) baseName += "_" + _result.LevelName;
            try
            {
                string path = LiraExportDialog.ChooseFile(this,
                    "Экспорт плиты в ЛИРА-САПР 2024", SafeFileName(baseName));
                if (string.IsNullOrEmpty(path)) return;
                PlateLiraExport.ExportSlab(_result, _options, path);
                _statusText.Text = "Экспортировано в ЛИРА-САПР 2024: " + path +
                    "\nПластины КЭ 44; нагрузка q = " + _result.QTotalKnPerM2.ToString("0.###", CultureInfo.InvariantCulture) +
                    " кН/м² (с собственным весом).";
            }
            catch (Exception error)
            {
                try { AppErrors.LogError(error); } catch { }
                _statusText.Text = "Ошибка экспорта в ЛИРА: " + error.Message;
            }
        }

        private static string SafeFileName(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "Плита";
            var builder = new StringBuilder();
            foreach (char c in text.Trim())
            {
                if (Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0) builder.Append('_');
                else builder.Append(c);
            }
            return builder.Length == 0 ? "Плита" : builder.ToString();
        }

        private void UpdateLegend(SlabField field)
        {
            string hint;
            if (field.Discrete && field.DiscreteLabels != null)
                hint = "Мозаика: подписи над шкалой — шаг и диаметр арматуры; тёмный цвет — требуется больше максимального типа.";
            else
                hint = field.Reinforcement
                    ? (_lapCheck.IsChecked == true
                        ? "В подписях: диаметр, мм / длина нахлёстки, мм; минимум принят 0,1% сечения."
                        : "Требуемая арматура по Вуду-Армеру; минимум принят 0,1% сечения.")
                    : "Упругие моменты/напряжения; синий — меньше, красный — больше.";
            if (field.Key.StartsWith("Delta", StringComparison.Ordinal)) hint = "Превышение над заданным фоном. Подписи в см²/м.";
            if (field.Key == "Limit") hint = "100% — граница расчёта сечения без сжатой арматуры. Это не проверка установленной сетки.";
            if (field.Key == "W") hint = "Упругие перемещения в центрах КЭ без учёта трещин.";
            _legend.Show(field, hint);
        }

        private bool TryReadOptions(out SlabArmOptions options, out string error)
        {
            options = new SlabArmOptions();
            error = null;
            double thickness, cover, barDiameter, load, mesh;
            if (!TryParse(_thicknessBox.Text, out thickness) || thickness <= 20.0)
            {
                error = "Некорректная толщина плиты.";
                return false;
            }
            if (!TryParse(_coverBox.Text, out cover) || cover < 0.0)
            {
                error = "Некорректный защитный слой.";
                return false;
            }
            if (!TryParse(_barDiameterBox.Text, out barDiameter) || barDiameter <= 0.0)
            {
                error = "Некорректный диаметр арматуры.";
                return false;
            }
            if (!TryParse(_loadBox.Text, out load) || load < 0.0)
            {
                error = "Некорректная нагрузка q.";
                return false;
            }
            if (!TryParse(_meshBox.Text, out mesh) || mesh < 0.0)
            {
                error = "Некорректный шаг сетки.";
                return false;
            }
            if (cover + barDiameter * 0.5 >= thickness - 10.0)
            {
                error = "Защитный слой и диаметр не оставляют рабочей высоты сечения.";
                return false;
            }

            options.ThicknessMm = thickness;
            options.CoverMm = cover;
            options.BarDiameterMm = barDiameter;
            options.LoadKnPerM2 = load;
            options.MeshSizeMm = mesh;
            options.IncludeSelfWeight = _selfWeightCheck.IsChecked == true;
            options.ConcreteClass = Convert.ToString(_concreteCombo.SelectedItem);
            options.RebarClass = Convert.ToString(_rebarCombo.SelectedItem);
            options.SupportMode = _supportCombo.SelectedIndex == 1 ? SlabSupportMode.HingedContour :
                (_supportCombo.SelectedIndex == 2 ? SlabSupportMode.FixedContour : SlabSupportMode.Walls);
            string loadName = Convert.ToString(_loadCombo.SelectedItem);
            options.LoadCaseName = string.IsNullOrEmpty(loadName) || loadName == "Равномерная нагрузка" ? "" : loadName;
            return true;
        }

        private static bool TryParse(string text, out double value)
        {
            string normalized = (text ?? "").Trim().Replace(',', '.');
            return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && PlateSection.Finite(value);
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _form.IsEnabled = !busy;
            _adjacentCheck.IsEnabled = !busy;
            _architecturalCheck.IsEnabled = !busy;
            _report.IsEnabled = !busy;
            _report.Results.IsEnabled = !busy;
            _calculateButton.IsEnabled = !busy;
            _refreshButton.IsEnabled = !busy;
            _selectionButton.IsEnabled = !busy;
            if (busy)
            {
                foreach (Button button in _reinforcementButtons) button.IsEnabled = false;
                _showStressButton.IsEnabled = false;
                _clearButton.IsEnabled = false;
                _exportButton.IsEnabled = false;
            }
            else if (_result != null && _result.Success)
            {
                foreach (Button button in _reinforcementButtons) button.IsEnabled = true;
                _showStressButton.IsEnabled = true;
                _clearButton.IsEnabled = true;
                _exportButton.IsEnabled = true;
            }
            _clearButton.IsEnabled = !busy;
            if (!busy && _refreshPending)
            {
                _refreshPending = false;
                RefreshCurrentField();
            }
        }

        private void ShowError(string message)
        {
            _statusText.Text = "Ошибка: " + message;
        }

        private sealed class SlabChoice
        {
            public ElementId Id;
            public string Name;
            public string LevelName;
            public double ThicknessMm;
            public string ConcreteClass;

            public override string ToString()
            {
                string level = string.IsNullOrEmpty(LevelName) ? "" : " · " + LevelName;
                return Name + level + " · h=" + ThicknessMm.ToString("0.#", CultureInfo.InvariantCulture) + " мм";
            }
        }
    }
}
