using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Autodesk.Revit.DB;
using UIDocument = Autodesk.Revit.UI.UIDocument;
using Autodesk.Revit.UI.Selection;
using WpfColor = System.Windows.Media.Color;
using WpfGrid = System.Windows.Controls.Grid;
using WpfPanel = System.Windows.Controls.Panel;

namespace Reinforcement
{
    internal sealed class PileRaftArmCalculationWindow : Window
    {
        private const int MaxElements = 3000;
        private const double SupportVerticalToleranceMm = 150.0;
        private const double PileVerticalToleranceMm = 50.0;
        private const string DefaultPileNames = "ADSK_Свая_, ЕС_Буронабивная, ЕС_Свая, Свая";

        private readonly RevitModelessWindow _session;
        private readonly Document _document;
        private readonly SlabContourDisplay _display;
        private readonly SlabNumberDisplay _numberDisplay;

        private readonly ComboBox _slabCombo = new ComboBox { Height = 26, MinWidth = 390 };
        private readonly ComboBox _concreteCombo = new ComboBox { Height = 26, Width = 120 };
        private readonly ComboBox _rebarCombo = new ComboBox { Height = 26, Width = 120 };
        private readonly ComboBox _stressCombo = new ComboBox { Height = 26, Width = 260 };
        private readonly TextBox _thicknessBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _coverBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _barDiameterBox = new TextBox { Height = 26, Width = 120 };
        private readonly PlatePressureInput _pressure = new PlatePressureInput();
        private readonly TextBox _pileLoadBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _meshBox = new TextBox { Height = 26, Width = 120 };
        private readonly TextBox _pileNamesBox = new TextBox { Height = 26, MinWidth = 280 };
        private string _pileLinkUniqueId;
        private readonly TextBlock _pileSourceText = new TextBlock
        {
            Text = "Текущий проект", VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };
        private readonly Button _clearPileLink = new Button { Content = "Сбросить", Height = 26, Width = 90, IsEnabled = false };
        private readonly CheckBox _selfWeightCheck = new CheckBox { Content = "учитывать", VerticalAlignment = VerticalAlignment.Center };
        private readonly CheckBox _fillCheck = new CheckBox { Content = "Заливка", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        private readonly CheckBox _lapCheck = new CheckBox { Content = "Учитывать нахлёстку", Margin = new Thickness(16,0,0,0) };
        private readonly CheckBox _numbersCheck = new CheckBox { Content = "Числа", IsChecked = false, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _statusText = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 6) };
        private readonly SlabLegend _legend = new SlabLegend();
        private readonly Button _calculateButton = new Button { Content = "Рассчитать", Height = 34, Width = 150, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Button _showStressButton = new Button { Content = "Показать", Height = 26, Width = 90 };
        private readonly Button _clearButton = new Button { Content = "Очистить изополя", Height = 26, Width = 150 };
        private readonly Button _refreshButton = new Button { Content = "Обновить", Height = 26, Width = 90 };
        private readonly Button _selectionButton = new Button { Content = "Из выделения", Height = 26, Width = 110 };
        private readonly List<Button> _reinforcementButtons = new List<Button>();
        private readonly List<RaftChoice> _choices = new List<RaftChoice>();
        private readonly PlateReport _report = new PlateReport(false);
        private readonly WpfGrid _form = new WpfGrid();
        private SlabArmResult _result;
        private bool _updating;
        private bool _busy;
        private bool _refreshPending;
        private string _currentFieldKey = "Sx";

        internal PileRaftArmCalculationWindow(RevitModelessWindow session, ElementId preselectedFloorId)
        {
            _session = session;
            _document = session.Document;
            _display = new SlabContourDisplay(_document);
            _numberDisplay = new SlabNumberDisplay(_document);
            Title = "Расчёт ростверка свайного — МКЭ";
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
            RefreshSlabs(preselectedFloorId);
        }

        private void BuildUi()
        {
            var root = new StackPanel { Margin = new Thickness(14) };
            root.Children.Add(new TextBlock
            {
                Text = "Расчёт ростверка свайного",
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2)
            });
            root.Children.Add(new TextBlock
            {
                Text = "Фундаментная плита: стены выше плиты — жёсткие опоры; сваи — точечные нагрузки снизу вверх; нагрузка сверху — распределённая. Q4-Mindlin.",
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            var form = _form;
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 7; i++) form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.Children.Add(form);

            AddLabel(form, 0, 0, "Ростверк:");
            var slabRow = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            _slabCombo.HorizontalAlignment = HorizontalAlignment.Stretch;
            DockPanel.SetDock(_refreshButton, Dock.Right);
            DockPanel.SetDock(_selectionButton, Dock.Right);
            slabRow.Children.Add(_selectionButton);
            slabRow.Children.Add(_refreshButton);
            slabRow.Children.Add(_slabCombo);
            WpfGrid.SetRow(slabRow, 0); WpfGrid.SetColumn(slabRow, 1); WpfGrid.SetColumnSpan(slabRow, 3);
            form.Children.Add(slabRow);

            AddLabel(form, 1, 0, "Нагрузка на сваю, т:");
            WpfGrid.SetRow(_pileLoadBox, 1); WpfGrid.SetColumn(_pileLoadBox, 1); _pileLoadBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_pileLoadBox);
            _pressure.Attach(form, "Нагрузка сверху", 1.5, InvalidateResult, RefreshPressureUnits);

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
            AddLabel(form, 4, 2, "Шаг сетки МКЭ, мм:");
            WpfGrid.SetRow(_meshBox, 4); WpfGrid.SetColumn(_meshBox, 3); _meshBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_meshBox);

            AddLabel(form, 5, 0, "Собственный вес:");
            WpfGrid.SetRow(_selfWeightCheck, 5); WpfGrid.SetColumn(_selfWeightCheck, 1); _selfWeightCheck.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_selfWeightCheck);
            AddLabel(form, 5, 2, "Имена свай:");
            WpfGrid.SetRow(_pileNamesBox, 5); WpfGrid.SetColumn(_pileNamesBox, 3); _pileNamesBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_pileNamesBox);

            AddLabel(form, 6, 0, "Источник свай:");
            var sourceRow = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var pickLink = new Button { Content = "Выбрать связь со сваями…", Height = 26, Padding = new Thickness(10, 0, 10, 0) };
            pickLink.Click += (s, e) => SelectPileLink();
            _clearPileLink.Click += (s, e) => SetPileSource(null, "Текущий проект");
            DockPanel.SetDock(_clearPileLink, Dock.Right);
            sourceRow.Children.Add(_clearPileLink);
            sourceRow.Children.Add(pickLink);
            _pileSourceText.Margin = new Thickness(8, 0, 8, 0);
            sourceRow.Children.Add(_pileSourceText);
            WpfGrid.SetRow(sourceRow, 6);
            WpfGrid.SetColumn(sourceRow, 1);
            WpfGrid.SetColumnSpan(sourceRow, 3);
            form.Children.Add(sourceRow);

            root.Children.Add(new TextBlock
            {
                Text = "Сваи ищутся только в выбранном источнике по имени семейства или типа и пересечению с плитой. Плита и стены берутся из текущего проекта. Сетка ограничена " + MaxElements + " КЭ.",
                FontSize = 11,
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 10)
            });

            _report.BindLap(() => Convert.ToString(_rebarCombo.SelectedItem) == "A240" ? RebarSurfaceType.Smooth : RebarSurfaceType.HotRolled,
                RefreshCurrentField, () => _lapCheck.IsChecked == true);
            root.Children.Add(_report);
            _report.Watch(InvalidateResult, _slabCombo, _pileLoadBox, _pileNamesBox,
                _thicknessBox, _coverBox, _barDiameterBox, _concreteCombo, _rebarCombo, _meshBox, _selfWeightCheck);
            root.Children.Add(_calculateButton);
            root.Children.Add(_statusText);
            root.Children.Add(_report.Results);

            var displayPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            displayPanel.Children.Add(new TextBlock { Text = "Отображение:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            displayPanel.Children.Add(_fillCheck);
            displayPanel.Children.Add(_numbersCheck);
            displayPanel.Children.Add(_lapCheck);
            _lapCheck.Checked += (s,e) =>
            {
                if (_numbersCheck.IsChecked != true) _numbersCheck.IsChecked = true;
                else RefreshCurrentField();
            };
            _lapCheck.Unchecked += (s,e) => RefreshCurrentField();
            root.Children.Add(displayPanel);
            root.Children.Add(new TextBlock
            {
                Text = "Числа — в центрах КЭ в шахматном порядке (через один КЭ). Для армирования выводится диаметр стержня при шаге 200 мм.",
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
            root.Children.Add(stressPanel);

            _legend.PlaceButton.Visibility = System.Windows.Visibility.Visible;
            _legend.PlaceButton.Click += (s, e) => _session.Run(
                uiDoc => _display.PlaceLegend(), () => _legend.PlaceButton.Content = "Обновить шкалу на виде",
                SetBusy, ShowError);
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
            _fillCheck.Checked += (s, e) => RefreshCurrentField();
            _fillCheck.Unchecked += (s, e) => RefreshCurrentField();
            _numbersCheck.Checked += (s, e) => RefreshCurrentField();
            _numbersCheck.Unchecked += (s, e) => RefreshCurrentField();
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
            _stressCombo.ItemsSource = new[] { "Mx", "My", "Mxy", "Sx", "Sy", "Требуемая площадь армирования" };
            _stressCombo.SelectedItem = "Sx";
            _selfWeightCheck.IsChecked = true;
            _thicknessBox.Text = "200";
            _coverBox.Text = "40";
            _barDiameterBox.Text = "12";
            _pileLoadBox.Text = "67";
            _meshBox.Text = "400";
            _pileNamesBox.Text = DefaultPileNames;
            _legend.Clear("После расчёта здесь появится шкала изополя.");
            _statusText.Text = "Выберите ростверк и нажмите «Рассчитать».";
        }

        private void SlabCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updating) return;
            ApplySlabDefaults();
        }

        private void ApplySlabDefaults()
        {
            RaftChoice choice = _slabCombo.SelectedItem as RaftChoice;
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

        private void SelectPileLink()
        {
            if (_busy) return;
            _session.Run(PickPileLink, picked =>
            {
                if (picked.HasValue)
                    SetPileSource(picked.Value.UniqueId, picked.Value.Name);
            }, SetBusy, ShowError);
        }

        private (string UniqueId, string Name)? PickPileLink(UIDocument uiDoc)
        {
            // В общем окне расчёта содержимое формы перенесено на вкладку «Фундамент».
            Window owner = Window.GetWindow(_form);
            try
            {
                owner.Hide();
                Reference reference = uiDoc.Selection.PickObject(ObjectType.Element, new LinkedModelSelectionFilter(),
                    "Выберите связанную модель со сваями");
                var link = uiDoc.Document.GetElement(reference.ElementId) as RevitLinkInstance;
                if (link?.GetLinkDocument() == null)
                    throw new InvalidOperationException("Выберите загруженную связь со сваями.");
                return (link.UniqueId, link.Name);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return null;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            finally
            {
                owner.Show();
                owner.Activate();
            }
        }

        private void SetPileSource(string uniqueId, string name)
        {
            _pileLinkUniqueId = uniqueId;
            _pileSourceText.Text = name;
            _pileSourceText.ToolTip = name;
            _clearPileLink.IsEnabled = uniqueId != null;
            InvalidateResult();
        }

        private void RefreshSlabs(ElementId selectedId)
        {
            _updating = true;
            try
            {
                List<RaftChoice> choices = BuildChoices(_document);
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

        private void ApplyChoices(List<RaftChoice> choices, ElementId selectedId)
        {
            _updating = true;
            try
            {
                _choices.Clear();
                _choices.AddRange(choices ?? new List<RaftChoice>());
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

        private List<RaftChoice> BuildChoices(Document document)
        {
            var choices = new List<RaftChoice>();
            if (document == null) return choices;
            foreach (Floor floor in SlabRevitGeometry.GetFloors(document))
            {
                try
                {
                    SlabSlabInfo info = SlabRevitGeometry.ReadSlabSummary(floor, document);
                    choices.Add(new RaftChoice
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
                    choices.Add(new RaftChoice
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
            RaftChoice choice = _slabCombo.SelectedItem as RaftChoice;
            if (choice == null)
            {
                _statusText.Text = "Выберите ростверк.";
                return;
            }
            string error;
            SlabArmOptions options;
            double pileLoadKn;
            string[] pileNames;
            if (!TryReadOptions(out options, out pileLoadKn, out pileNames, out error))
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

            _session.Run(uiDoc =>
            {
                Document document = uiDoc.Document;
                Floor floor = document.GetElement(choice.Id) as Floor;
                if (floor == null) throw new InvalidOperationException("Ростверк не найден в документе.");

                SlabSlabInfo slab = SlabRevitGeometry.ReadSlab(floor, document);
                List<SlabSupportWall> walls = PileRaftGeometry.ReadSupportWallsAbove(
                    document, slab, SupportVerticalToleranceMm);
                if (walls.Count == 0)
                    throw new InvalidOperationException("Не найдены стены выше плиты, которые можно считать жёсткими опорами.");

                List<PileRaftPile> piles = PileRaftGeometry.FindPiles(
                    document, slab, pileNames, PileVerticalToleranceMm, _pileLinkUniqueId);
                if (piles.Count == 0)
                    throw new InvalidOperationException(
                        "В выбранном источнике не найдены сваи, пересекающие плиту. Проверьте имена семейств и типов, положение и отметки свай.");

                SlabFeMesh mesh = SlabRevitGeometry.BuildMesh(slab, options.MeshSizeMm, MaxElements);
                SlabSupportSet supports = SlabSupportBuilder.Build(
                    mesh, options.SupportMode, walls, 0.5 * mesh.CharacteristicSizeMm);

                // Сваи передают нагрузку снизу вверх: отрицательная узловая сила.
                var pointLoads = piles
                    .Select(pile => new SlabPointLoad
                    {
                        XMm = pile.XMm,
                        YMm = pile.YMm,
                        LoadKn = -pileLoadKn
                    })
                    .ToList();

                SlabArmResult result = SlabPlateSolver.Solve(
                    mesh, supports, options, concrete, rebar, pointLoads: pointLoads);
                result.SlabName = slab.Name;
                result.LevelName = slab.LevelName;
                return result;
            }, OnCalculated, SetBusy, ShowError);
        }

        private void RefreshPressureUnits()
        {
            var result = _result;
            if (result == null || !result.Success) return;
            var text = new StringBuilder();
            text.AppendLine("Ростверк: " + result.SlabName + (string.IsNullOrEmpty(result.LevelName) ? "" : ", " + result.LevelName));
            text.AppendLine("Опоры: стены выше плиты (жёсткие); жёстких узлов " + result.RigidNodes +
                            ", шарнирных " + result.HingedNodes);
            text.AppendLine("Сетка: " + result.ElementCount + " КЭ, " + result.NodeCount + " узлов; итераций " +
                            result.Iterations + ", время " + result.SolveMs.ToString("0") + " мс");
            if (result.PointLoadCount > 0)
            {
                double totalUp = Math.Abs(result.PointLoadTotalKn);
                double perPile = totalUp / result.PointLoadCount;
                text.AppendLine("Источник свай: " + _pileSourceText.Text);
                text.AppendLine("Сваи: " + result.PointLoadCount + "; суммарно " +
                                totalUp.ToString("0.##", CultureInfo.InvariantCulture) +
                                " кН вверх (" + perPile.ToString("0.#", CultureInfo.InvariantCulture) + " кН/свая)");
            }
            text.AppendLine("q = " + _pressure.Format(result.QTotalKnPerM2) +
                            " (сверху " + _pressure.Format(result.QTotalKnPerM2 - result.SelfWeightKnPerM2) +
                            " + собственный вес " + _pressure.Format(result.SelfWeightKnPerM2) +
                            "). h = " + result.ThicknessMm.ToString("0", CultureInfo.InvariantCulture) +
                            " мм, " + result.ConcreteClass + "/" + result.RebarClass);
            text.AppendLine("Max |w| = " + result.MaxDeflectionMm.ToString("0.###", CultureInfo.InvariantCulture) +
                            " мм; Max |Mx| = " + (result.MaxMx * 0.001).ToString("0.##", CultureInfo.InvariantCulture) +
                            " кН·м/м; Max |My| = " + (result.MaxMy * 0.001).ToString("0.##", CultureInfo.InvariantCulture) + " кН·м/м");
            if (!string.IsNullOrEmpty(result.Message)) text.AppendLine("Примечание: " + result.Message);
            _statusText.Text = text.ToString();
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
            _report.Show(result, ShowField);
            _report.AddViewCreation(_session, SetBusy, ShowError);
            RefreshPressureUnits();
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
            SlabField field = _report.DisplayField(key);
            if (field == null) return;
            UpdateLegend(field);
            _legend.PlaceButton.Content = "Шкалу разместить на вид";
            _session.Run(uiDoc =>
            {
                if (_fillCheck.IsChecked == true)
                    _display.Show(_result.Mesh, field, _result.TopZmm);
                else
                    _display.Clear();

                if (_numbersCheck.IsChecked == true)
                    return _numberDisplay.Show(_result.Mesh, field, _result.TopZmm, field.WithLap ? _report.LapSettings() : null);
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
            _report.RefreshMap();
            ShowField(_currentFieldKey);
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

        private void UpdateLegend(SlabField field)
        {
            string hint = field.Reinforcement
                ? "Требуемая арматура по изгибу. Минимум 0,1% сечения."
                : "Упругие моменты и напряжения. Синий — меньше, красный — больше.";
            if (field.Key.StartsWith("Delta", StringComparison.Ordinal)) hint = "Превышение над заданным фоном. Подписи в см²/м.";
            if (field.Key == "Limit") hint = "100% — граница расчёта сечения без сжатой арматуры. Это не проверка установленной сетки.";
            if (field.Key == "W") hint = "Упругие перемещения в центрах КЭ без учёта трещин.";
            _legend.Show(field, hint);
        }

        private bool TryReadOptions(out SlabArmOptions options, out double pileLoadKn,
            out string[] pileNames, out string error)
        {
            options = new SlabArmOptions();
            pileLoadKn = 0.0;
            pileNames = new string[0];
            error = null;
            double thickness, cover, barDiameter, load, mesh, pileLoad;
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
            if (!_pressure.TryGetKpa(out load))
            {
                error = "Некорректная нагрузка сверху.";
                return false;
            }
            if (!TryParse(_pileLoadBox.Text, out pileLoad) || pileLoad <= 0.0)
            {
                error = "Некорректная нагрузка на сваю.";
                return false;
            }
            if (!TryParse(_meshBox.Text, out mesh) || mesh < 0.0)
            {
                error = "Некорректный шаг сетки МКЭ.";
                return false;
            }
            if (cover + barDiameter * 0.5 >= thickness - 10.0)
            {
                error = "Защитный слой и диаметр не оставляют рабочей высоты сечения.";
                return false;
            }

            pileNames = (_pileNamesBox.Text ?? "")
                .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(term => term.Trim())
                .Where(term => term.Length > 0)
                .ToArray();
            if (pileNames.Length == 0)
            {
                error = "Укажите имена семейств/типов свай.";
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
            options.SupportMode = SlabSupportMode.Walls;
            pileLoadKn = pileLoad * PlatePressure.KnPerTonneForce;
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
            _legend.PlaceButton.IsEnabled = !busy && _result?.Success == true && _display.HasContours && _fillCheck.IsChecked == true;
            _form.IsEnabled = !busy;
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
            }
            else if (_result != null && _result.Success)
            {
                foreach (Button button in _reinforcementButtons) button.IsEnabled = true;
                _showStressButton.IsEnabled = true;
                _clearButton.IsEnabled = true;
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

        private sealed class RaftChoice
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
