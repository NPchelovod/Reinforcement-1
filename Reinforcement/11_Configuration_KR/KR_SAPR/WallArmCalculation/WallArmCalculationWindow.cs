using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using WpfColor = System.Windows.Media.Color;
using WpfGrid = System.Windows.Controls.Grid;
using WpfPoint = System.Windows.Point;
using WpfPolygon = System.Windows.Shapes.Polygon;
using WpfEllipse = System.Windows.Shapes.Ellipse;

namespace Reinforcement
{
    internal sealed class WallArmCalculationWindow : Window
    {
        private const int MaxElements = 3000;
        private const double PreviewWidth = 640.0;
        private const double PreviewHeight = 300.0;

        private readonly RevitModelessWindow _session;
        private readonly Document _document;
        private readonly ComboBox _wallCombo = new ComboBox { Height = 26, MinWidth = 390 };
        private readonly ComboBox _loadCombo = new ComboBox { Height = 26, MinWidth = 180 };
        private readonly ComboBox _concreteCombo = new ComboBox { Height = 26, Width = 120 };
        private readonly ComboBox _rebarCombo = new ComboBox { Height = 26, Width = 120 };
        private readonly ComboBox _fieldCombo = new ComboBox { Height = 26, Width = 260 };
        private readonly ComboBox _rebarSurfaceCombo = new ComboBox { Height = 26, Width = 280 };
        private readonly TextBox _thicknessBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _coverBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _barDiameterBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _verticalLoadBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _topLoadBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _bottomLoadBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _meshBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _rebarLayoutBox = new TextBox { Height = 26, MinWidth = 260 };
        private readonly CheckBox _selfWeightCheck = new CheckBox { Content = "собственный вес", VerticalAlignment = VerticalAlignment.Center };
        private readonly CheckBox _useInstalledCheck = new CheckBox { Content = "использовать установленную арматуру", VerticalAlignment = VerticalAlignment.Center };
        private readonly CheckBox _fillCheck = new CheckBox { Content = "Заливка", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        private readonly CheckBox _numbersCheck = new CheckBox { Content = "Числа", IsChecked = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        private readonly CheckBox _lapCheck = new CheckBox { Content = "Учитывать нахлёстку", IsChecked = false, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _statusText = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 6) };
        private readonly TextBlock _legendTitle = new TextBlock { FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 2) };
        private readonly TextBlock _legendRange = new TextBlock { Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _legendHint = new TextBlock { FontSize = 11, Foreground = Brushes.DimGray, Margin = new Thickness(0, 2, 0, 0) };
        private readonly Border[] _legendBorders = new Border[11];
        private readonly Canvas _previewCanvas = new Canvas { Width = PreviewWidth, Height = PreviewHeight, Background = Brushes.White, ClipToBounds = true };
        private readonly Button _calculateButton = new Button { Content = "Рассчитать", Height = 34, Width = 150, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Button _exportButton = new Button { Content = "Экспорт в ЛИРА", Height = 34, Width = 140, IsEnabled = false };
        private readonly Button _refreshButton = new Button { Content = "Обновить", Height = 26, Width = 90 };
        private readonly Button _selectionButton = new Button { Content = "Из выделения", Height = 26, Width = 110 };
        private readonly List<WallChoice> _choices = new List<WallChoice>();
        private SlabArmResult _result;
        private SlabSupportSet _supports;
        private WallPanelInfo _panel;
        private SlabArmOptions _options;
        private bool _updating;
        private bool _busy;
        private string _currentFieldKey = "Sx";

        internal WallArmCalculationWindow(RevitModelessWindow session, ElementId preselectedWallId)
        {
            _session = session;
            _document = session.Document;
            Title = "Расчёт армирования стены — МКЭ";
            Width = 980;
            Height = 900;
            MinWidth = 820;
            MinHeight = 600;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            BuildUi();
            LoadDefaults();
            PopulateLoadCases();
            RefreshWalls(preselectedWallId);
        }

        private void BuildUi()
        {
            var root = new StackPanel { Margin = new Thickness(14) };
            root.Children.Add(new TextBlock
            {
                Text = "Расчёт армирования стены",
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2)
            });
            root.Children.Add(new TextBlock
            {
                Text = "Стена как вертикальная плита Q4-Mindlin: опоры — низ стены, перекрытия и несоосные примыкающие стены в пределах 15 мм; соосные стены объединяются в одну пластину. Боковая нагрузка — трапецеидальная по высоте.",
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            var form = new WpfGrid();
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 9; i++) form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.Children.Add(form);

            AddLabel(form, 0, 0, "Стена:");
            var wallRow = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            _wallCombo.HorizontalAlignment = HorizontalAlignment.Stretch;
            DockPanel.SetDock(_refreshButton, Dock.Right);
            DockPanel.SetDock(_selectionButton, Dock.Right);
            wallRow.Children.Add(_selectionButton);
            wallRow.Children.Add(_refreshButton);
            wallRow.Children.Add(_wallCombo);
            WpfGrid.SetRow(wallRow, 0); WpfGrid.SetColumn(wallRow, 1); WpfGrid.SetColumnSpan(wallRow, 3);
            form.Children.Add(wallRow);

            AddLabel(form, 1, 0, "Случай нагружения:");
            WpfGrid.SetRow(_loadCombo, 1); WpfGrid.SetColumn(_loadCombo, 1); form.Children.Add(_loadCombo);
            AddLabel(form, 1, 2, "Толщина, мм:");
            WpfGrid.SetRow(_thicknessBox, 1); WpfGrid.SetColumn(_thicknessBox, 3); _thicknessBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_thicknessBox);

            AddLabel(form, 2, 0, "Класс бетона:");
            WpfGrid.SetRow(_concreteCombo, 2); WpfGrid.SetColumn(_concreteCombo, 1); _concreteCombo.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_concreteCombo);
            AddLabel(form, 2, 2, "Класс арматуры:");
            WpfGrid.SetRow(_rebarCombo, 2); WpfGrid.SetColumn(_rebarCombo, 3); _rebarCombo.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_rebarCombo);

            AddLabel(form, 3, 0, "Защитный слой, мм:");
            WpfGrid.SetRow(_coverBox, 3); WpfGrid.SetColumn(_coverBox, 1); _coverBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_coverBox);
            AddLabel(form, 3, 2, "Ø арматуры, мм:");
            WpfGrid.SetRow(_barDiameterBox, 3); WpfGrid.SetColumn(_barDiameterBox, 3); _barDiameterBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_barDiameterBox);

            AddLabel(form, 4, 0, "Вертикальная qv, кН/м²:");
            WpfGrid.SetRow(_verticalLoadBox, 4); WpfGrid.SetColumn(_verticalLoadBox, 1); _verticalLoadBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_verticalLoadBox);
            AddLabel(form, 4, 2, "Собственный вес:");
            WpfGrid.SetRow(_selfWeightCheck, 4); WpfGrid.SetColumn(_selfWeightCheck, 3); _selfWeightCheck.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_selfWeightCheck);

            AddLabel(form, 5, 0, "Боковая: q верх, кН/м²:");
            WpfGrid.SetRow(_topLoadBox, 5); WpfGrid.SetColumn(_topLoadBox, 1); _topLoadBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_topLoadBox);
            AddLabel(form, 5, 2, "q низ у низа стены, кН/м²:");
            WpfGrid.SetRow(_bottomLoadBox, 5); WpfGrid.SetColumn(_bottomLoadBox, 3); _bottomLoadBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_bottomLoadBox);

            AddLabel(form, 6, 0, "Шаг сетки, мм (0 — авто):");
            WpfGrid.SetRow(_meshBox, 6); WpfGrid.SetColumn(_meshBox, 1); _meshBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_meshBox);

            AddLabel(form, 7, 0, "Арматура (s, d):");
            WpfGrid.SetRow(_rebarLayoutBox, 7); WpfGrid.SetColumn(_rebarLayoutBox, 1);
            WpfGrid.SetColumnSpan(_rebarLayoutBox, 2);
            _rebarLayoutBox.Margin = new Thickness(0, 4, 6, 4);
            form.Children.Add(_rebarLayoutBox);
            WpfGrid.SetRow(_useInstalledCheck, 7); WpfGrid.SetColumn(_useInstalledCheck, 3);
            _useInstalledCheck.Margin = new Thickness(0, 4, 0, 4);
            form.Children.Add(_useInstalledCheck);

            AddLabel(form, 8, 0, "Тип арматуры:");
            WpfGrid.SetRow(_rebarSurfaceCombo, 8); WpfGrid.SetColumn(_rebarSurfaceCombo, 1);
            WpfGrid.SetColumnSpan(_rebarSurfaceCombo, 3);
            _rebarSurfaceCombo.Margin = new Thickness(0, 4, 0, 4);
            form.Children.Add(_rebarSurfaceCombo);

            root.Children.Add(new TextBlock
            {
                Text = "Вертикальная нагрузка — равномерно распределённая по площади стены, в её плоскости. Боковая нагрузка — из плоскости стены, линейно меняется от q верх до q низ. Сетка ограничена " + MaxElements + " КЭ; результат предварительный, требует проверки по СП 63.13330.",
                FontSize = 11,
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 10)
            });

            var calculatePanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            calculatePanel.Children.Add(_calculateButton);
            _exportButton.Margin = new Thickness(8, 0, 0, 0);
            calculatePanel.Children.Add(_exportButton);
            root.Children.Add(calculatePanel);
            root.Children.Add(_statusText);

            var fieldPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            fieldPanel.Children.Add(new TextBlock { Text = "Поле:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            fieldPanel.Children.Add(_fieldCombo);
            fieldPanel.Children.Add(new TextBlock
            {
                Text = "  X — горизонталь, Y — вертикаль; лицо 1/2 — две грани стены.",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brushes.DimGray,
                FontSize = 11
            });
            root.Children.Add(fieldPanel);

            var displayPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            displayPanel.Children.Add(new TextBlock { Text = "Отображение:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            displayPanel.Children.Add(_fillCheck);
            displayPanel.Children.Add(_numbersCheck);
            displayPanel.Children.Add(_lapCheck);
            root.Children.Add(displayPanel);
            root.Children.Add(new TextBlock
            {
                Text = "Числа — в центрах КЭ предпросмотра в шахматном порядке (через один КЭ). Для армирования выводится диаметр стержня при шаге 200 мм; при включённой нахлёстке — диаметр / длина нахлёстки, мм.",
                FontSize = 11,
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var previewBorder = new Border
            {
                BorderBrush = Brushes.LightGray,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = _previewCanvas
            };
            root.Children.Add(previewBorder);
            root.Children.Add(_legendTitle);
            var legendGrid = new UniformGrid { Columns = 11, Height = 24, Width = 462, HorizontalAlignment = HorizontalAlignment.Left };
            for (int i = 0; i < 11; i++)
            {
                var border = new Border
                {
                    Background = Brushes.LightGray,
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0.5)
                };
                _legendBorders[i] = border;
                legendGrid.Children.Add(border);
            }
            root.Children.Add(legendGrid);
            root.Children.Add(_legendRange);
            root.Children.Add(_legendHint);

            root.Children.Add(new TextBlock
            {
                Text = "Расчёт упругий, без перераспределения. ν=0,2; жёсткие опоры — w=θx=θy=0. Армирование по изгибу: As=M·1000/(0,9·Rs·h0), минимум 0,1% сечения. Вертикальная нагрузка учитывается как осевое сжатие и проверяется по Rb; её благоприятное влияние на армирование не учитывается.",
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

            _wallCombo.SelectionChanged += WallCombo_SelectionChanged;
            _refreshButton.Click += (s, e) => RefreshFromRevit();
            _selectionButton.Click += (s, e) => SelectFromSelection();
            _calculateButton.Click += (s, e) => Calculate();
            _exportButton.Click += (s, e) => ExportToLira();
            _fieldCombo.SelectionChanged += (s, e) =>
            {
                if (_updating) return;
                string key = Convert.ToString(_fieldCombo.SelectedItem);
                if (!string.IsNullOrEmpty(key)) ShowField(key);
            };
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
            _rebarSurfaceCombo.SelectionChanged += (s, e) => RefreshCurrentField();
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
            _fieldCombo.ItemsSource = new[] { "Sx", "Sy", "Mx", "My", "Mxy", "AsXBottom", "AsYBottom", "AsXTop", "AsYTop", "Требуемая площадь армирования" };
            _fieldCombo.SelectedItem = "Sx";
            _selfWeightCheck.IsChecked = true;
            _thicknessBox.Text = "200";
            _coverBox.Text = "30";
            _barDiameterBox.Text = "12";
            _verticalLoadBox.Text = "0";
            _topLoadBox.Text = "0";
            _bottomLoadBox.Text = "10";
            _meshBox.Text = "400";
            _rebarLayoutBox.Text = "s100d20, s200d12, s200d20";
            _useInstalledCheck.IsChecked = false;
            _legendHint.Text = "После расчёта здесь появится шкала изополя.";
            _statusText.Text = "Выберите стену и нажмите «Рассчитать».";
        }

        private void PopulateLoadCases()
        {
            var names = new List<string> { "Нагрузка на стену" };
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

        private void WallCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updating) return;
            ApplyWallDefaults();
        }

        private void ApplyWallDefaults()
        {
            WallChoice choice = _wallCombo.SelectedItem as WallChoice;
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
                    if (uiDoc.Document.GetElement(id) is Wall) return id;
                }
                return null;
            }, id =>
            {
                if (id == null)
                {
                    _statusText.Text = "В выделении нет стены (Wall).";
                    return;
                }
                RefreshWalls(id);
            }, SetBusy, ShowError);
        }

        private void RefreshWalls(ElementId selectedId)
        {
            _updating = true;
            try
            {
                List<WallChoice> choices = BuildChoices(_document);
                _choices.Clear();
                _choices.AddRange(choices);
                _wallCombo.ItemsSource = null;
                _wallCombo.ItemsSource = _choices;
                int index = 0;
                if (selectedId != null)
                {
                    for (int i = 0; i < _choices.Count; i++)
                    {
                        if (_choices[i].Id.Equals(selectedId)) { index = i; break; }
                    }
                }
                if (_choices.Count > 0) _wallCombo.SelectedIndex = index;
            }
            finally
            {
                _updating = false;
            }
            ApplyWallDefaults();
        }

        private void ApplyChoices(List<WallChoice> choices, ElementId selectedId)
        {
            _updating = true;
            try
            {
                _choices.Clear();
                _choices.AddRange(choices ?? new List<WallChoice>());
                _wallCombo.ItemsSource = null;
                _wallCombo.ItemsSource = _choices;
                int index = 0;
                if (selectedId != null)
                {
                    for (int i = 0; i < _choices.Count; i++)
                    {
                        if (_choices[i].Id.Equals(selectedId)) { index = i; break; }
                    }
                }
                if (_choices.Count > 0) _wallCombo.SelectedIndex = index;
            }
            finally
            {
                _updating = false;
            }
            ApplyWallDefaults();
        }

        private List<WallChoice> BuildChoices(Document document)
        {
            var choices = new List<WallChoice>();
            if (document == null) return choices;
            foreach (Wall wall in WallRevitGeometry.GetWalls(document))
            {
                try
                {
                    WallPanelInfo info = WallRevitGeometry.ReadWallSummary(wall, document);
                    choices.Add(new WallChoice
                    {
                        Id = wall.Id,
                        Name = info.Name,
                        LevelName = info.LevelName,
                        ThicknessMm = info.ThicknessMm,
                        ConcreteClass = info.ConcreteClass
                    });
                }
                catch
                {
                    choices.Add(new WallChoice
                    {
                        Id = wall.Id,
                        Name = SlabRevitGeometry.GetTypeName(wall),
                        LevelName = "",
                        ThicknessMm = 200.0,
                        ConcreteClass = "B25"
                    });
                }
            }
            return choices;
        }

        private void Calculate()
        {
            if (_busy) return;
            WallChoice choice = _wallCombo.SelectedItem as WallChoice;
            if (choice == null)
            {
                _statusText.Text = "Выберите стену.";
                return;
            }
            string error;
            SlabArmOptions options;
            if (!TryReadOptions(out options, out error))
            {
                _statusText.Text = error;
                return;
            }
            SlabConcreteClass concrete = SlabMaterialTable.Get(Convert.ToString(_concreteCombo.SelectedItem));
            SlabRebarClass rebar = SlabRebarTable.Get(Convert.ToString(_rebarCombo.SelectedItem));
            double selfWeight = _selfWeightCheck.IsChecked == true ? 25.0 * options.ThicknessMm / 1000.0 : 0.0;
            options.VerticalLoadKnPerM2 += selfWeight;
            options.IncludeSelfWeight = false;
            _options = options;

            _session.Run(uiDoc =>
            {
                Document document = uiDoc.Document;
                Wall wall = document.GetElement(choice.Id) as Wall;
                if (wall == null) throw new InvalidOperationException("Стена не найдена в документе.");
                WallPanelInfo panel = WallRevitGeometry.ReadWall(wall, document);
                SlabFeMesh mesh = SlabRevitGeometry.BuildMeshFromTriangles(panel.FaceTriangles,
                    panel.MinX, panel.MaxX, panel.MinY, panel.MaxY, panel.AreaMm2,
                    options.MeshSizeMm, MaxElements, panel.BaseZmm, "стены");
                SlabSupportSet supports = WallRevitGeometry.BuildSupports(mesh, panel, WallRevitGeometry.SupportToleranceMm);
                double[] loads = WallRevitGeometry.BuildLateralLoads(mesh,
                    options.LateralLoadTopKnPerM2, options.LateralLoadBottomKnPerM2);
                SlabArmResult result = SlabPlateSolver.Solve(mesh, supports, options, concrete, rebar, loads);
                result.WallName = panel.Name;
                result.LevelName = panel.LevelName;
                result.CoaxialWallCount = panel.CoaxialWalls.Count;
                result.RigidNodes = supports.RigidNodeCount;
                result.HingedNodes = supports.HingedNodeCount;
                result.RigidWalls = panel.SupportZones.Count;
                result.SupportDescription = "низ стены; контакты перекрытий и несоосных стен (допуск 15 мм)";
                result.SelfWeightKnPerM2 = selfWeight;
                return new WallCalcOutput { Result = result, Supports = supports, Panel = panel };
            }, OnCalculated, SetBusy, ShowError);
        }

        private void OnCalculated(WallCalcOutput output)
        {
            SlabArmResult result = output != null ? output.Result : null;
            _result = result;
            _supports = output != null ? output.Supports : null;
            _panel = output != null ? output.Panel : null;
            if (result == null || !result.Success)
            {
                _statusText.Text = "Ошибка расчёта: " + (result == null ? "нет результата" : result.Message);
                _fieldCombo.IsEnabled = false;
                _previewCanvas.Children.Clear();
                return;
            }

            var text = new StringBuilder();
            text.AppendLine("Стена: " + result.WallName + (string.IsNullOrEmpty(result.LevelName) ? "" : ", " + result.LevelName) +
                            "; соосных стен в расчёте: " + result.CoaxialWallCount);
            text.AppendLine("Опоры: " + result.SupportDescription + "; жёстких узлов " + result.RigidNodes + "; зон " + result.RigidWalls);
            text.AppendLine("Сетка: " + result.ElementCount + " КЭ, " + result.NodeCount + " узлов; итераций " + result.Iterations +
                            ", время " + result.SolveMs.ToString("0") + " мс");
            text.AppendLine("Вертикальная нагрузка: qv = " + result.VerticalLoadKnPerM2.ToString("0.##", CultureInfo.InvariantCulture) +
                            " кН/м² (в т.ч. собственный вес " + result.SelfWeightKnPerM2.ToString("0.##", CultureInfo.InvariantCulture) +
                            "); N = " + result.MaxVerticalForceKnPerM.ToString("0.##", CultureInfo.InvariantCulture) +
                            " кН/м; σ = " + result.MaxVerticalStressMpa.ToString("0.###", CultureInfo.InvariantCulture) +
                            " МПа при Rb = " + SlabMaterialTable.Get(result.ConcreteClass).Rb.ToString("0.##", CultureInfo.InvariantCulture) + " МПа");
            text.AppendLine("Боковая нагрузка: q верх = " + _options.LateralLoadTopKnPerM2.ToString("0.##", CultureInfo.InvariantCulture) +
                            ", q низ = " + _options.LateralLoadBottomKnPerM2.ToString("0.##", CultureInfo.InvariantCulture) +
                            " кН/м²; q_max = " + result.QTotalKnPerM2.ToString("0.##", CultureInfo.InvariantCulture) + " кН/м²");
            text.AppendLine("Max |w| = " + result.MaxDeflectionMm.ToString("0.###", CultureInfo.InvariantCulture) +
                            " мм; Max |Mx| = " + (result.MaxMx * 0.001).ToString("0.##", CultureInfo.InvariantCulture) +
                            " кН·м/м; Max |My| = " + (result.MaxMy * 0.001).ToString("0.##", CultureInfo.InvariantCulture) + " кН·м/м");
            text.AppendLine("As: X лицо 1 " + (result.MaxAsXBottom / 100.0).ToString("0.##", CultureInfo.InvariantCulture) +
                            "; X лицо 2 " + (result.MaxAsXTop / 100.0).ToString("0.##", CultureInfo.InvariantCulture) +
                            "; Y лицо 1 " + (result.MaxAsYBottom / 100.0).ToString("0.##", CultureInfo.InvariantCulture) +
                            "; Y лицо 2 " + (result.MaxAsYTop / 100.0).ToString("0.##", CultureInfo.InvariantCulture) + " см²/м");
            if (result.MaxVerticalStressMpa > SlabMaterialTable.Get(result.ConcreteClass).Rb)
                text.AppendLine("Внимание: вертикальное сжатие превышает Rb — требуется увеличить толщину, класс бетона или армирование по расчёту.");
            if (!string.IsNullOrEmpty(result.Message)) text.AppendLine("Примечание: " + result.Message);
            _statusText.Text = text.ToString();
            _fieldCombo.IsEnabled = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_result != null && _result.Success)
                {
                    _fieldCombo.SelectedItem = "Sx";
                    ShowField("Sx");
                }
            }));
        }

        private static SlabField CreateWallField(SlabArmResult result, string key)
        {
            SlabField field = SlabFieldFactory.Create(result, key);
            if (field == null) return null;
            field.Title = WallFieldTitle(key);
            return field;
        }

        private static string WallFieldTitle(string key)
        {
            switch (key)
            {
                case "Mx": return "Mx (гориз.), кН·м/м";
                case "My": return "My (верт.), кН·м/м";
                case "Sx": return "σx (гориз.), МПа";
                case "Sy": return "σy (верт.), МПа";
                case "AsXBottom": return "X (гориз.) лицо 1, см²/м";
                case "AsXTop": return "X (гориз.) лицо 2, см²/м";
                case "AsYBottom": return "Y (верт.) лицо 1, см²/м";
                case "AsYTop": return "Y (верт.) лицо 2, см²/м";
                case "As200": return "Требуемая площадь армирования (шаг 200 мм), см²/200 мм";
                default: return key;
            }
        }

        private void ShowField(string key)
        {
            if (_result == null || !_result.Success) return;
            if (key == "Требуемая площадь армирования") key = "As200";
            _currentFieldKey = key;
            SlabField field;
            if (_useInstalledCheck.IsChecked == true && IsReinforcementKey(key))
            {
                try
                {
                    List<PlateRebarOption> options = PlateRebarLayout.Parse(_rebarLayoutBox.Text);
                    field = PlateRebarLayout.CreateDiscreteField(_result, key, options);
                    if (field != null) field.Title = "Мозаика: " + WallFieldTitle(key);
                }
                catch (Exception error)
                {
                    _statusText.Text = "Ошибка строки армирования: " + error.Message;
                    return;
                }
            }
            else
            {
                field = CreateWallField(_result, key);
            }
            if (field == null) return;
            UpdateLegend(field);
            DrawPreview(field);
        }

        private void RefreshCurrentField()
        {
            if (_result == null || !_result.Success || string.IsNullOrEmpty(_currentFieldKey)) return;
            ShowField(_currentFieldKey);
        }

        private static bool IsReinforcementKey(string key)
        {
            return key == "AsXBottom" || key == "AsXTop" || key == "AsYBottom" || key == "AsYTop" || key == "As200";
        }

        private SlabLapSettings BuildLapSettings()
        {
            if (_lapCheck.IsChecked != true || _options == null) return null;
            SlabRebarClass rebar = SlabRebarTable.Get(_options.RebarClass);
            SlabConcreteClass concrete = SlabMaterialTable.Get(_options.ConcreteClass);
            string surfaceName = Convert.ToString(_rebarSurfaceCombo.SelectedItem) ?? "";
            RebarSurfaceType surface = surfaceName.StartsWith("Холод", StringComparison.OrdinalIgnoreCase)
                ? RebarSurfaceType.ColdDeformed
                : (surfaceName.StartsWith("Глад", StringComparison.OrdinalIgnoreCase)
                    ? RebarSurfaceType.Smooth
                    : RebarSurfaceType.HotRolled);
            return new SlabLapSettings
            {
                UseLap = true,
                RsMpa = rebar.Rs,
                RbtMpa = concrete.Rbt,
                Surface = surface
            };
        }

        private void DrawPreview(SlabField field)
        {
            _previewCanvas.Children.Clear();
            if (field == null || _result == null || !_result.Success || _result.Mesh == null) return;
            SlabFeMesh mesh = _result.Mesh;
            double width = mesh.MaxX - mesh.MinX;
            double height = mesh.MaxY - mesh.MinY;
            if (width <= 1.0 || height <= 1.0) return;
            double margin = 14.0;
            double scale = Math.Min((PreviewWidth - 2.0 * margin) / width,
                                    (PreviewHeight - 2.0 * margin) / height);
            double usedWidth = width * scale;
            double usedHeight = height * scale;
            double offsetX = (PreviewWidth - usedWidth) * 0.5;
            double offsetY = (PreviewHeight - usedHeight) * 0.5;
            Func<double, double> cx = value => offsetX + (value - mesh.MinX) * scale;
            Func<double, double> cy = value => offsetY + (mesh.MaxY - value) * scale;

            bool useDiscrete = field.Discrete && field.DiscreteColors != null && field.DiscreteColors.Count > 0;
            SlabRgb[] colors = useDiscrete
                ? field.DiscreteColors.ToArray()
                : SlabPalette.GetColors(field.Diverging, 10);
            double range = field.ScaleMax - field.ScaleMin;
            if (range <= 1e-9) range = 1.0;
            if (_fillCheck.IsChecked == true)
            {
                for (int e = 0; e < mesh.Elements.Count && e < field.Values.Length; e++)
                {
                    int band;
                    if (useDiscrete)
                    {
                        band = (int)Math.Round(field.Values[e]);
                        if (band < 0) band = 0;
                        if (band >= colors.Length) band = colors.Length - 1;
                    }
                    else
                    {
                        double t = (field.Values[e] - field.ScaleMin) / range;
                        if (t < 0.0) t = 0.0;
                        else if (t > 1.0) t = 1.0;
                        band = (int)Math.Floor(t * 10.0);
                        if (band < 0) band = 0;
                        if (band > 9) band = 9;
                    }
                    SlabRgb color = colors[band];
                    var polygon = new WpfPolygon
                    {
                        Fill = new SolidColorBrush(WpfColor.FromRgb(color.R, color.G, color.B)),
                        Stroke = Brushes.LightGray,
                        StrokeThickness = 0.3
                    };
                    int[] nodes = mesh.Elements[e].Nodes;
                    for (int k = 0; k < nodes.Length; k++)
                    {
                        SlabFeNode node = mesh.Nodes[nodes[k]];
                        polygon.Points.Add(new WpfPoint(cx(node.X), cy(node.Y)));
                    }
                    _previewCanvas.Children.Add(polygon);
                }
            }

            if ((_fillCheck.IsChecked == true || _numbersCheck.IsChecked == true) &&
                _supports != null && _supports.Rigid != null)
            {
                for (int n = 0; n < mesh.Nodes.Count && n < _supports.Rigid.Length; n++)
                {
                    if (!_supports.Rigid[n]) continue;
                    var dot = new WpfEllipse { Width = 6, Height = 6, Fill = Brushes.DodgerBlue, Opacity = 0.85 };
                    Canvas.SetLeft(dot, cx(mesh.Nodes[n].X) - 3.0);
                    Canvas.SetTop(dot, cy(mesh.Nodes[n].Y) - 3.0);
                    _previewCanvas.Children.Add(dot);
                }
            }

            if (_numbersCheck.IsChecked == true)
            {
                SlabLapSettings lap = BuildLapSettings();
                for (int e = 0; e < mesh.Elements.Count && e < field.Values.Length; e++)
                {
                    if (!SlabNumberDisplay.IsCheckerboardCell(mesh, e)) continue;
                    int[] nodes = mesh.Elements[e].Nodes;
                    if (nodes == null || nodes.Length < 4) continue;
                    double centerX = 0.0, centerY = 0.0;
                    for (int k = 0; k < 4; k++)
                    {
                        SlabFeNode node = mesh.Nodes[nodes[k]];
                        centerX += node.X;
                        centerY += node.Y;
                    }
                    centerX *= 0.25;
                    centerY *= 0.25;
                    string text = SlabNumberDisplay.FormatFieldValue(field, e, lap);
                    if (string.IsNullOrEmpty(text)) continue;
                    AddPreviewNumber(text, cx(centerX), cy(centerY));
                }
            }
        }

        private void AddPreviewNumber(string text, double centerX, double centerY)
        {
            var textBlock = new TextBlock
            {
                Text = text,
                FontSize = 9,
                Foreground = Brushes.Black,
                TextAlignment = TextAlignment.Center
            };
            textBlock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var box = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromArgb(220, 255, 255, 255)),
                Padding = new Thickness(1, 0, 1, 0),
                Child = textBlock
            };
            box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(box, centerX - box.DesiredSize.Width * 0.5);
            Canvas.SetTop(box, centerY - box.DesiredSize.Height * 0.5);
            _previewCanvas.Children.Add(box);
        }

        private void UpdateLegend(SlabField field)
        {
            SlabRgb[] colors = field.Discrete && field.DiscreteColors != null
                ? field.DiscreteColors.ToArray()
                : SlabPalette.GetColors(field.Diverging, 10);
            for (int i = 0; i < _legendBorders.Length; i++)
            {
                if (i < colors.Length)
                    _legendBorders[i].Background = new SolidColorBrush(WpfColor.FromRgb(colors[i].R, colors[i].G, colors[i].B));
                else
                    _legendBorders[i].Background = Brushes.LightGray;
            }
            _legendTitle.Text = field.Title;
            if (field.Discrete && field.DiscreteLabels != null)
            {
                _legendRange.Text = string.Join("\n", field.DiscreteLabels);
                _legendHint.Text = "Мозаика: цвета — типы армирования по возрастанию площади; тёмный — требуется больше максимального.";
            }
            else
            {
                _legendRange.Text = field.ScaleMin.ToString("0.##", CultureInfo.InvariantCulture) + " … " +
                                    field.ScaleMax.ToString("0.##", CultureInfo.InvariantCulture) + " " + field.Unit;
                _legendHint.Text = field.Reinforcement
                    ? (_lapCheck.IsChecked == true
                        ? "В подписях: диаметр, мм / длина нахлёстки, мм; минимум 0,1% сечения."
                        : "Требуемая арматура по изгибу; минимум 0,1% сечения.")
                    : "Упругие моменты/напряжения; синий — меньше, красный — больше.";
            }
        }

        private bool TryReadOptions(out SlabArmOptions options, out string error)
        {
            options = new SlabArmOptions();
            error = null;
            double thickness, cover, barDiameter, vertical, top, bottom, mesh;
            if (!TryParse(_thicknessBox.Text, out thickness) || thickness <= 20.0)
            {
                error = "Некорректная толщина стены.";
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
            if (!TryParse(_verticalLoadBox.Text, out vertical) || vertical < 0.0)
            {
                error = "Некорректная вертикальная нагрузка.";
                return false;
            }
            if (!TryParse(_topLoadBox.Text, out top) || top < 0.0)
            {
                error = "Некорректная нагрузка q верх.";
                return false;
            }
            if (!TryParse(_bottomLoadBox.Text, out bottom) || bottom < 0.0)
            {
                error = "Некорректная нагрузка q низ.";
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
            options.MeshSizeMm = mesh;
            options.LoadKnPerM2 = 0.0;
            options.VerticalLoadKnPerM2 = vertical;
            options.LateralLoadTopKnPerM2 = top;
            options.LateralLoadBottomKnPerM2 = bottom;
            options.IncludeSelfWeight = false;
            options.SupportMode = SlabSupportMode.Walls;
            options.ConcreteClass = Convert.ToString(_concreteCombo.SelectedItem);
            options.RebarClass = Convert.ToString(_rebarCombo.SelectedItem);
            string loadName = Convert.ToString(_loadCombo.SelectedItem);
            options.LoadCaseName = string.IsNullOrEmpty(loadName) || loadName == "Нагрузка на стену" ? "" : loadName;
            return true;
        }

        private static bool TryParse(string text, out double value)
        {
            string normalized = (text ?? "").Trim().Replace(',', '.');
            return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private void ExportToLira()
        {
            if (_busy || _result == null || !_result.Success || _panel == null) return;
            string baseName = "Стена";
            if (!string.IsNullOrWhiteSpace(_result.WallName)) baseName += "_" + _result.WallName;
            if (!string.IsNullOrWhiteSpace(_result.LevelName)) baseName += "_" + _result.LevelName;
            var dialog = new SaveFileDialog
            {
                Title = "Экспорт стены в ЛИРА-САПР 2024",
                Filter = "Текстовая задача ЛИРА (*.txt)|*.txt|Все файлы (*.*)|*.*",
                FileName = SafeFileName(baseName) + ".txt",
                AddExtension = true,
                DefaultExt = ".txt",
                OverwritePrompt = true
            };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                PlateLiraExport.ExportWall(_result, _options, dialog.FileName,
                    _panel.PlanOrigin.X * 304.8, _panel.PlanOrigin.Y * 304.8,
                    _panel.Direction.X, _panel.Direction.Y, _panel.BaseZmm);
                _statusText.Text = "Экспортировано в ЛИРА-САПР 2024: " + dialog.FileName +
                    "\nПластины КЭ 44; qv = " + _result.VerticalLoadKnPerM2.ToString("0.###", CultureInfo.InvariantCulture) +
                    " кН/м²; боковая q верх/низ = " +
                    (_options != null ? _options.LateralLoadTopKnPerM2.ToString("0.###", CultureInfo.InvariantCulture) : "0") + " / " +
                    (_options != null ? _options.LateralLoadBottomKnPerM2.ToString("0.###", CultureInfo.InvariantCulture) : "0") + " кН/м².";
            }
            catch (Exception error)
            {
                _statusText.Text = "Ошибка экспорта в ЛИРА: " + error.Message;
            }
        }

        private static string SafeFileName(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "Стена";
            var builder = new StringBuilder();
            foreach (char c in text.Trim())
            {
                if (Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0) builder.Append('_');
                else builder.Append(c);
            }
            return builder.Length == 0 ? "Стена" : builder.ToString();
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _calculateButton.IsEnabled = !busy;
            _refreshButton.IsEnabled = !busy;
            _selectionButton.IsEnabled = !busy;
            _fieldCombo.IsEnabled = !busy && _result != null && _result.Success;
            _exportButton.IsEnabled = !busy && _result != null && _result.Success;
        }

        private void ShowError(string message)
        {
            _statusText.Text = "Ошибка: " + message;
        }

        private sealed class WallChoice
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

        private sealed class WallCalcOutput
        {
            public SlabArmResult Result;
            public SlabSupportSet Supports;
            public WallPanelInfo Panel;
        }
    }
}
