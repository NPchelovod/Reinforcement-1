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
        private readonly SlabWallLoadPanel _wallLoads;
        private readonly SlabWindPanel _wind;
        private readonly SlabSpacePanel _building;
        private readonly WpfGrid _extraRow = new WpfGrid();
        private readonly PlatePressureInput _extra = new PlatePressureInput();
        private readonly TextBlock _gravity = new TextBlock { FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,
            Foreground=Brushes.MidnightBlue,Margin=new Thickness(0,2,0,4) };
        private readonly PlatePressureInput _pressure = new PlatePressureInput();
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
        private readonly TextBlock _loadHint = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkSlateGray,
            Margin = new Thickness(0, 2, 0, 6),
            ToolTip = "Пример суммы двух расчётных нагрузок из таблиц 4.1 и 4.2. Для стен и перегородок в ЛИРЕ заданы линейные нагрузки.\n" +
                "При включённом собственном весе расчёт дополнительно учитывает 25 кН/м³ × толщину плиты в метрах. Коэффициенты РСУ автоматически не применяются."
        };
        private readonly SlabLegend _legend = new SlabLegend();
        private readonly Button _showLoads = new Button { Content = "Показать нагрузки", Height = 34,
            Width = 165, Margin = new Thickness(10,0,6,0),
            ToolTip = "Показать расчётные погонные нагрузки на активном плане. До расчёта доступен предварительный просмотр." };
        private readonly Button _clearLoads = new Button { Content = "Убрать нагрузки", Height = 34, Width = 145,
            ToolTip = "Удалить только схему нагрузок на активном плане, сохранив изополя и другие аннотации." };
        private readonly TextBlock _loadStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkSlateGray };
        private readonly WrapPanel _loadScale = new WrapPanel { Visibility = System.Windows.Visibility.Collapsed, Margin = new Thickness(0,6,0,4) };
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

        private readonly DjSpaceInput _space;
        private readonly DjVariant _variant;
        private readonly DjOptions _variantOptions;
        private readonly Guid _variantSlabVersion;

        internal SlabArmCalculationWindow(RevitModelessWindow session, ElementId preselectedFloorId,
            DjVariant variant=null, DjOptions variantOptions=null, DjSpaceInput space=null)
        {
            _space=space;
            _variant=variant;
            _variantOptions=variantOptions;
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
            _wallLoads = new SlabWallLoadPanel(_document, session, InvalidateResult, SetBusy, ShowError);
            _wind = new SlabWindPanel(InvalidateResult);
            _building=new SlabSpacePanel(_document.Title,space,variantOptions,()=>
            {
                if(_building==null)return;
                _wind.Visibility=_building.Active?System.Windows.Visibility.Collapsed:System.Windows.Visibility.Visible;
                _exportButton.Visibility=_building.Active?System.Windows.Visibility.Collapsed:System.Windows.Visibility.Visible;
                InvalidateResult();
            });
            BuildUi();
            LoadDefaults();
            EnableResults(false);
            PopulateLoadCases();
            RefreshSlabs(preselectedFloorId);
            if (_variant!=null)
            {
                var choice=_slabCombo.SelectedItem as SlabChoice;
                if (choice==null || choice.Id.Value!=preselectedFloorId.Value)
                    throw new InvalidOperationException("Не найдена выбранная плита Вариатора.");
                _variantSlabVersion=_document.GetElement(choice.Id).VersionGuid;
                Title="Уточнение плиты · Вариатор · "+variant.Caption;
                _thicknessBox.Text=variant.Thickness.ToString(CultureInfo.InvariantCulture);
                _meshBox.Text=Math.Min(300,variantOptions.Step).ToString(CultureInfo.InvariantCulture);
                _slabCombo.IsEnabled=_refreshButton.IsEnabled=_selectionButton.IsEnabled=false;
                _architecturalCheck.IsChecked=_adjacentCheck.IsChecked=false;
                _architecturalCheck.IsEnabled=_adjacentCheck.IsEnabled=_supportCombo.IsEnabled=false;
                _supportCombo.ItemsSource=new[]{_space!=null?"Вариатор · дом 3D":variantOptions.Elastic?"Вариатор · упругие":"Вариатор · шарниры"};
                _supportCombo.SelectedIndex=0;
                _wind.LockHinged();
                if(_space!=null)
                {
                    Title="Дом 3D · уточнение плиты Вариатора";
                    _wind.Visibility=System.Windows.Visibility.Collapsed;
                    _exportButton.Visibility=System.Windows.Visibility.Collapsed;
                }
            }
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
                Text = "По модели продолжающиеся стены закрепляют поворот. При опирании по контуру внутренние опоры не учитываются.",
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

            AddLabel(form, 1, 0, "Имя загружения:");
            WpfGrid.SetRow(_loadCombo, 1); WpfGrid.SetColumn(_loadCombo, 1); form.Children.Add(_loadCombo);
            _loadCombo.ToolTip = "Имя при экспорте. Нагрузки из загружений Revit автоматически не импортируются.";
            _pressure.Attach(form, "Нагрузка q", _variantOptions?.Load ?? 10.0, GravityEdited, RefreshPressureUnits);

            AddLabel(form, 2, 0, "Толщина, мм:");
            WpfGrid.SetRow(_thicknessBox, 2); WpfGrid.SetColumn(_thicknessBox, 1); _thicknessBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_thicknessBox);
            AddLabel(form, 2, 2, "Класс бетона:");
            WpfGrid.SetRow(_concreteCombo, 2); WpfGrid.SetColumn(_concreteCombo, 3); _concreteCombo.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_concreteCombo);

            AddLabel(form, 3, 0, "Защитный слой, мм:");
            WpfGrid.SetRow(_coverBox, 3); WpfGrid.SetColumn(_coverBox, 1); _coverBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_coverBox);
            var backgroundLabel = AddLabel(form, 3, 2, "Ø фона / для h₀, мм");
            backgroundLabel.FontWeight = _barDiameterBox.FontWeight = FontWeights.Bold;
            _report.ShowBackgroundArea(backgroundLabel, _barDiameterBox);
            WpfGrid.SetRow(_barDiameterBox, 3); WpfGrid.SetColumn(_barDiameterBox, 3); _barDiameterBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_barDiameterBox);

            AddLabel(form, 4, 0, "Класс арматуры:");
            WpfGrid.SetRow(_rebarCombo, 4); WpfGrid.SetColumn(_rebarCombo, 1); _rebarCombo.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_rebarCombo);
            AddLabel(form, 4, 2, "Опоры:");
            WpfGrid.SetRow(_supportCombo, 4); WpfGrid.SetColumn(_supportCombo, 3); _supportCombo.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_supportCombo);

            AddLabel(form, 5, 0, "Шаг сетки МКЭ, мм\n(0 — авто):");
            WpfGrid.SetRow(_meshBox, 5); WpfGrid.SetColumn(_meshBox, 1); _meshBox.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_meshBox);
            AddLabel(form, 5, 2, "Собственный вес:");
            WpfGrid.SetRow(_selfWeightCheck, 5); WpfGrid.SetColumn(_selfWeightCheck, 3); _selfWeightCheck.Margin = new Thickness(0, 4, 0, 4); form.Children.Add(_selfWeightCheck);

            AddLabel(form, 6, 0, "Сортамент (s, d):");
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

            backgroundLabel.ToolTip = _barDiameterBox.ToolTip =
                "As показывает всю требуемую арматуру. На изополях ΔAs вычитается площадь фоновой сетки.\n" +
                "Например, Ø8 с шагом 200 мм даёт 2,51 см²/м. При As = 4,00 остаётся ΔAs = 1,49 см²/м.\n" +
                "Чтобы отключить вычитание, укажите 0 в поле «Шаг фона». Диаметр нужен для расчёта рабочей высоты h₀.";
            _rebarLayoutBox.ToolTip = "s200d8 — Ø8 с шагом 200 мм. Ступени мозаики подбираются по полной требуемой As. С фоном не суммируются.";
            _loadHint.Text = _pressure.TypicalFloorHint();
            root.Children.Add(_loadHint);
            var add = _extraRow;
            for(int i=0;i<4;i++) add.ColumnDefinitions.Add(new ColumnDefinition { Width =
                i<2 ? new GridLength(0) : i==2 ? new GridLength(205) : new GridLength(1,GridUnitType.Star) });
            add.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
            add.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
            _extra.Attach(add,"Доп. q этажа",0,GravityEdited,RefreshPressureUnits);
            add.ToolTip="Например, снег на покрытии или оборудование. Задайте приведённое значение для этого сочетания. Не повторяйте нагрузки, уже включённые в q.";
            root.Children.Add(add);
            root.Children.Add(_gravity);
            _thicknessBox.TextChanged += (s,e)=>GravityPreview();
            _selfWeightCheck.Checked += (s,e)=>GravityPreview();
            _selfWeightCheck.Unchecked += (s,e)=>GravityPreview();
            var assembly = new WrapPanel { Margin = new Thickness(0, 5, 0, 3) };
            assembly.Children.Add(_adjacentCheck);
            assembly.Children.Add(_architecturalCheck);
            root.Children.Add(assembly);
            root.Children.Add(_wallLoads);
            root.Children.Add(_building);
            root.Children.Add(_wind);
            if(_variant!=null)
                root.Children.Add(new TextBlock {TextWrapping=TextWrapping.Wrap, Foreground=Brushes.DarkSlateBlue,
                    Text="Вариатор · "+_variant.Caption+"\nОпоры и толщина взяты из варианта. Если добавляете стены АР, исключите их долю из q. Параметры дома задаются выше." });

            root.Children.Add(new TextBlock
            {
                Text = "Сетка Q4 с привязкой к краям и опорам, до " + MaxElements + " КЭ. При потере нагрузки стен сетка уточняется до " + (4*MaxElements) + " КЭ. Для всей пластины действуют введённые толщина, бетон и нагрузка. Стыки считаются монолитными, перепады отметок приводятся к одной плоскости. Проверьте состав плит и опор.",
                FontSize = 11,
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 10)
            });

            _report.BindLap(() => _rebarSurfaceCombo.SelectedIndex == 2 ? RebarSurfaceType.Smooth :
                _rebarSurfaceCombo.SelectedIndex == 1 ? RebarSurfaceType.ColdDeformed : RebarSurfaceType.HotRolled,
                RefreshCurrentField, () => _lapCheck.IsChecked == true,
                () => _useInstalledCheck.IsChecked == true ? _rebarLayoutBox.Text : null);
            root.Children.Add(_report);
            _report.Watch(InvalidateResult, _slabCombo, _loadCombo, _supportCombo,
                _thicknessBox, _coverBox, _barDiameterBox, _concreteCombo, _rebarCombo, _meshBox, _selfWeightCheck,
                _adjacentCheck, _architecturalCheck);
            var actions = new WrapPanel();
            actions.Children.Add(_calculateButton);
            actions.Children.Add(_showLoads);
            actions.Children.Add(_clearLoads);
            root.Children.Add(actions);
            _loadScale.Children.Add(new TextBlock { Text = "Нагрузки, т/м", FontWeight = FontWeights.SemiBold });
            foreach (var band in SlabWallLoadDisplay.Bands)
            {
                var brush = new SolidColorBrush(WpfColor.FromRgb(band.color.R, band.color.G, band.color.B));
                _loadScale.Children.Add(new Border { Width = 25, Height = 5, Background = brush, Margin = new Thickness(14,0,4,0) });
                _loadScale.Children.Add(new TextBlock { Text = band.label });
            }
            root.Children.Add(_loadScale);
            root.Children.Add(_loadStatus);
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
                Text = "Одна подпись на цветовую область. Для сортамента — марка сетки и, при включении, длина нахлёстки. Для числовых полей — экстремум по модулю со знаком.",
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
            _showLoads.Click += (s, e) => ShowWallLoads();
            _clearLoads.Click += (s, e) => _session.Run(
                ui => SlabWallLoadDisplay.Clear(ui.Document.ActiveView),
                message => { _loadScale.Visibility = System.Windows.Visibility.Collapsed; _loadStatus.Text = message; },
                SetBusy, ShowError);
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
                else RefreshCurrentField();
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

        private static TextBlock AddLabel(WpfGrid grid, int row, int column, string text)
        {
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 6, 4) };
            WpfGrid.SetRow(label, row); WpfGrid.SetColumn(label, column);
            grid.Children.Add(label);
            return label;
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
            _wind.SetPlate(choice.Top);
            if(_variant==null) _building.FloorChanged(choice.Top,_choices.Select(x=>x.Top).ToArray());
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
                        Top = (document.GetElement(floor.LevelId) as Level)?.ProjectElevation * .3048 +
                            (floor.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)?.AsDouble() ?? 0)*.3048 ?? double.NaN,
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

        private List<DjAxis> SpatialLayout(Document doc,IReadOnlyList<SlabSlabInfo> parts,bool architectural,SlabWallLoads loads)
        {
            if(_variant!=null)return _variant.Layout;
            var axes=new List<DjAxis>();
            foreach(var part in parts)
            {
                var input=DjRevit.Read(doc,part.Floor,new DjOptions{ExistingBuilding=true},null,
                    Array.Empty<ElementId>(),false,architectural,loads);
                foreach(var a in input.Supports.Concat(input.Existing))
                {
                    if(axes.Any(p=>p.Id==a.Id && Math.Abs(p.Center.X-a.Center.X)<.01 &&
                        Math.Abs(p.Center.Y-a.Center.Y)<.01 && Math.Abs(p.Length-a.Length)<.01))continue;
                    axes.Add(a);
                }
            }
            if(axes.Count==0)throw new InvalidOperationException("Нет несущих стен и колонн под плитой для расчёта дома.");
            return axes;
        }

        private SlabFeMesh BuildSlabMesh(Document document, IReadOnlyList<SlabSlabInfo> parts, double step,
            bool useSupports, bool architectural, SlabWallLoads wallLoads,
            out List<SlabSupportWall> walls, out List<SlabColumn> columns, out SlabGridLoads gridLoads,DjSpaceInput space=null,List<DjAxis> layout=null)
        {
            walls = new List<SlabSupportWall>();
            columns = new List<SlabColumn>();
            if (_variant!=null)
            {
                if (parts.Count!=1 || parts[0].Floor.VersionGuid!=_variantSlabVersion)
                    throw new InvalidOperationException("Плита изменилась. Повторите подбор в Вариаторе.");
                walls=DjSupportModel.Walls(_variant.Layout);
            }
            else if(space!=null)walls=DjSupportModel.Walls(layout);
            else if (useSupports)
            {
                foreach (var part in parts)
                {
                    walls.AddRange(SlabRevitGeometry.ReadSupportWalls(document, part, SupportVerticalToleranceMm, wallLoads: wallLoads));
                    columns.AddRange(SlabRevitGeometry.ReadColumns(document, part, architectural));
                }
            }
            var mesh = SlabAssembly.BuildBalanced(parts, step, MaxElements, walls, columns,
                m => wallLoads?.Build(document, parts, m), out gridLoads);
            if (space!=null && space.Refinement!=DjRefinement.None)
            {
                // Сохраняем контуры, заново интегрируем линии на дочерних КЭ.
                var refined=DjSpatialMesh.Refine(mesh,layout,space.Refinement);
                if (!ReferenceEquals(refined,mesh))
                {
                    for(int n=mesh.Nodes.Count;n<refined.Nodes.Count;n++)
                    {
                        var p=refined.Nodes[n];
                        foreach(var part in parts)
                            if(parts.Count==1 || part.Contains(p.X,p.Y))part.NodeIndices.Add(n);
                    }
                    var trial=wallLoads?.Build(document,parts,refined);
                    if(gridLoads!=null && trial!=null && trial.MissingKn>gridLoads.MissingKn+1e-6)
                        throw new InvalidOperationException("После сгущения выросли потери линейных нагрузок. Проверьте опирание и шаг сетки.");
                    mesh=refined;
                    gridLoads=trial;
                }
            }
            if (gridLoads != null && gridLoads.Traces.Count == 0)
                throw new InvalidOperationException(gridLoads.Summary);
            return mesh;
        }

        private void ShowWallLoads()
        {
            if (_busy) return;
            var snapshot = _result?.Success == true ? _result.WallTraces : null;
            if (snapshot != null && snapshot.Count > 0)
            {
                _session.Run(ui => SlabWallLoadDisplay.Show(ui.Document.ActiveView, snapshot),
                    message => LoadMapShown("По расчёту. " + message), SetBusy, ShowError);
                return;
            }

            if (!_wallLoads.TryRead(out var loads, out string error) || loads == null)
            {
                _loadStatus.Text = error ?? "Включите «Линейные нагрузки от перегородок и наружных стен» и выберите источник.";
                return;
            }
            var choice = _slabCombo.SelectedItem as SlabChoice;
            if (choice == null || !TryParse(_meshBox.Text, out double step) || step < 0)
            {
                _loadStatus.Text = "Выберите плиту и проверьте шаг сетки МКЭ.";
                return;
            }
            DjSpaceInput previewSpace;
            try { previewSpace=_building.Read(); }
            catch(ArgumentException ex){_loadStatus.Text=ex.Message;return;}
            bool adjacent = _adjacentCheck.IsChecked == true;
            bool useSupports = _supportCombo.SelectedIndex == 0;
            bool architectural = _architecturalCheck.IsChecked == true;
            _session.Run(ui =>
            {
                var doc = ui.Document;
                var floor = doc.GetElement(choice.Id) as Floor;
                if (floor == null) throw new InvalidOperationException("Плита не найдена.");
                var parts = SlabRevitGeometry.ReadAssembly(floor, doc, adjacent);
                BuildSlabMesh(doc, parts, step, useSupports, architectural, loads, out _, out _, out var preview,previewSpace,
                    previewSpace==null?null:SpatialLayout(doc,parts,architectural,loads));
                return "Предпросмотр. " + SlabWallLoadDisplay.Show(doc.ActiveView, preview.Traces) + "\n" + preview.Summary;
            }, LoadMapShown, SetBusy, ShowError);
        }

        private void LoadMapShown(string message)
        {
            _loadScale.Visibility = System.Windows.Visibility.Visible;
            _loadStatus.Text = message;
        }

        private void InvalidateResult()
        {
            if (_loadScale.Visibility == System.Windows.Visibility.Visible)
                _loadStatus.Text = "Чтобы обновить схему на активном плане, нажмите «Показать нагрузки».";
            if (_result == null) return;
            _result = null;
            _exportButton.Content="Экспорт в ЛИРА";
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
            if (!_wallLoads.TryRead(out SlabWallLoads wallLoads, out error) || !_report.Configure(options, out error))
            {
                _statusText.Text = error;
                return;
            }
            SlabWindInput wind;
            DjSpaceInput space;
            try
            {
                space=_building.Read();
                if(space!=null && options.SupportMode!=SlabSupportMode.Walls)
                    throw new ArgumentException("Для дома 3D выберите опирание на стены и колонны.");
                wind=space==null ? _wind.ReadOptions(options.SupportMode) : null;
            }
            catch (ArgumentException ex) { _statusText.Text = ex.Message; return; }
            int model = space==null?_wind.SupportModel:0;
            _statusText.Text = "Расчёт сетки и армирования…";
            SlabConcreteClass concrete = SlabMaterialTable.Get(Convert.ToString(_concreteCombo.SelectedItem));
            if(space!=null || _variant!=null)concrete=(space?.Rigidity ?? _variantOptions.Rigidity).Plate(concrete);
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
                var layout=space==null?_variant?.Layout:SpatialLayout(document,parts,architectural,wallLoads);
                var mesh = BuildSlabMesh(document, parts, options.MeshSizeMm, options.SupportMode == SlabSupportMode.Walls,
                    architectural, wallLoads, out var walls, out var columns, out var applied,space,layout);
                if(model==1) foreach(var wall in walls)wall.IsRigid=false;
                int[] owners=null;
                var supportOptions=_variantOptions??new DjOptions();
                var supports = layout==null
                    ? SlabSupportBuilder.Build(mesh, options.SupportMode, walls, 0.5 * mesh.CharacteristicSizeMm, columns)
                    : space?.FlexibleJoint==true
                    ? DjSpatialMesh.Contact(mesh,layout,supportOptions,out owners)
                    : DjSupportModel.Build(mesh,layout,supportOptions,space==null && supportOptions.Elastic,out owners);
                if (supports==null) throw new InvalidOperationException("Сетка пропустила пилон или колонну. Уменьшите шаг.");
                if (_variant!=null && space==null) summary+=" · "+_variantOptions.Rigidity.Describe(_variantOptions.Elastic);
                if (_variant!=null) summary+=" · Вариатор · Дж "+_variant.Layout.Count(p=>p.Pylon)+
                    " · колонн "+_variant.Layout.Count(p=>p.Column);
                if (space!=null)summary+=$" · Дж {layout.Count(p=>p.Pylon)}, колонн {layout.Count(p=>p.Column)}, стеновых участков {layout.Count(p=>!p.Column&&!p.Pylon)}";
                if (layout==null && options.SupportMode == SlabSupportMode.Walls)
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
                var wallForces = applied?.Forces;
                var traces = applied?.Traces ?? new List<SlabWallTrace>();
                if (applied != null) summary += "\n" + applied.Summary;
                mesh.OpeningInfo = summary + "\n" + mesh.OpeningInfo;
                DjSpace house=null;
                Func<double[][],double[],double[]> solveSpace=null;
                if(space!=null)
                {
                    house=new DjSpace(mesh,layout,owners,space,System.Threading.CancellationToken.None);
                    solveSpace=house.Solve;
                }
                SlabArmResult result = space?.Sweep!=null
                    ? house.Envelope(supports,options,concrete,rebar,wallForces)
                    : SlabPlateSolver.Solve(mesh, supports, options, concrete, rebar,
                        wallNodeLoadsKn: wallForces,spatialSolve:solveSpace);
                if(house?.Levels!=null)
                {
                    mesh.OpeningInfo+="\n"+house.Summary();
                    result.SupportDescription=$"Дом 3D · плита {space.Level}/{space.Floors} · "+(space.Sweep==null?space.Case:"огибающая As по пяти случаям");
                }
                if (result.Success)
                {
                    if (supports.SpringNmm!=null)
                    {
                        var moves=DjSupportModel.Movements(result,owners,_variant.Layout.Count).Where(PlateSection.Finite).ToArray();
                        if(moves.Length<_variant.Layout.Count || moves.Min()<0)
                            mesh.OpeningInfo+="\nПроверьте опоры. Есть участки без отдельных узлов или с перемещением вверх.";
                        result.SupportDescription="Вариатор · вертикальные пружины";
                        mesh.OpeningInfo+=$"\nПлита {_variantOptions.Level}/{_variantOptions.Floors}. Средние перемещения опор {moves.Min():0.###}…{moves.Max():0.###} мм, разность {moves.Max()-moves.Min():0.###} мм. Карта w включает укорочение. {_variantOptions.Rigidity.Describe(true)}.";
                    }
                    SlabDiaphragm.Apply(result,wind);
                    if(model==1 && _variant==null) result.SupportDescription+=" · все стены шарнирные";
                    if(model==2)
                    {
                        if(supports.RigidNodeCount==0)
                            mesh.OpeningInfo+="\nЖёстких опор нет. Обе модели совпадают.";
                        else
                        {
                            foreach(var wall in walls)wall.IsRigid=false;
                            var hinged=SlabSupportBuilder.Build(mesh,options.SupportMode,walls,0.5*mesh.CharacteristicSizeMm,columns);
                            var other=SlabPlateSolver.Solve(mesh,hinged,options,concrete,rebar,wallNodeLoadsKn:wallForces);
                            if(other.Success)
                            {
                                SlabDiaphragm.Apply(other,wind);
                                mesh.OpeningInfo+="\nСравнение поворотов · по модели → шарниры. Карты показаны по модели." +
                                    $"\n|w| {result.MaxDeflectionMm:0.##} → {other.MaxDeflectionMm:0.##} мм. Пики As, см²/м · " +
                                    string.Join("   ",Enumerable.Range(0,4).Select(j=>
                                        $"{PlateSection.LayerName(j,false)} {result.Areas(j).Max()/100:0.##} → {other.Areas(j).Max()/100:0.##}"));
                            }
                            else mesh.OpeningInfo+="\nПроверьте шарнирную схему. " + other.Message;
                        }
                    }
                }
                if (!result.Success) result.Message += "\n" + summary;
                result.WallTraces = traces;
                result.SlabName = parts[0].Name;
                result.LevelName = parts[0].LevelName;
                return result;
            }, OnCalculated, SetBusy, ShowError);
        }

        private void GravityEdited() { GravityPreview(); InvalidateResult(); }
        private void GravityPreview()
        {
            if (!_pressure.TryGetKpa(out double q) || !_extra.TryGetKpa(out double extra) ||
                !TryParse(_thicknessBox.Text,out double h) || h<=0) { _gravity.Text=""; return; }
            double own = _selfWeightCheck.IsChecked==true ? h*.025 : 0;
            _gravity.Text="Итого без линейных нагрузок "+_pressure.Format(q+extra+own)+
                "   ·   q "+_pressure.Format(q)+" + доп. "+_pressure.Format(extra)+" + вес "+_pressure.Format(own);
        }

        private void RefreshPressureUnits()
        {
            GravityPreview();
            _loadHint.Text = _pressure.TypicalFloorHint();
            var result = _result;
            if (result == null || !result.Success) return;
            var text = new StringBuilder();
            text.AppendLine("Плита: " + result.SlabName + (string.IsNullOrEmpty(result.LevelName) ? "" : ", " + result.LevelName));
            if(result.IsSpatial) text.AppendLine(result.SupportDescription+" · узлов сопряжения "+result.HingedNodes);
            else text.AppendLine("Опоры: " + result.SupportDescription + "; узлов: жёстко " + result.RigidNodes + ", шарнирно " + result.HingedNodes);
            if(result.IsSpatial) text.AppendLine($"Суперэлемент · {result.ElementCount} КЭ, {result.NodeCount} узлов. Решение {result.SolveMs:0} мс.");
            else text.AppendLine("Сетка: " + result.ElementCount + " КЭ, " + result.NodeCount + " узлов; итераций " + result.Iterations + ", время " + result.SolveMs.ToString("0") + " мс");
            text.AppendLine("Равномерная q = " + _pressure.Format(result.QTotalKnPerM2) +
                            " (сверху " + _pressure.Format(result.QTotalKnPerM2 - result.SelfWeightKnPerM2) +
                            " + собственный вес " + _pressure.Format(result.SelfWeightKnPerM2) +
                            "). h = " + result.ThicknessMm.ToString("0", CultureInfo.InvariantCulture) +
                            " мм, " + result.ConcreteClass + "/" + result.RebarClass);
            if(result.IsSpatial && result.Wind!=null)text.AppendLine("Перемещения и компоненты моментов ниже приведены без ветра.");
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
            _exportButton.Content=result.Wind==null?"Экспорт в ЛИРА":"ЛИРА без ветра";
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
                    _statusText.Text = "Области для подписей не найдены.";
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

        private void ExportToLira()
        {
            if (_busy || _result == null || !_result.Success) return;
            if (_result.Supports?.SpringNmm != null)
            {
                _statusText.Text="Экспорт упругих опор не поддерживается. Для схемы без укорочения повторите подбор с отключённым режимом.";
                return;
            }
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
                    "\nПластины КЭ 44. Равномерная q = " + _pressure.Format(_result.QTotalKnPerM2) + "." +
                    (_result.Wind==null ? "" : "\nЭкспортирована вертикальная схема без ветра. Усилия диска — в CSV по КЭ.") +
                    (_result.WallNodeLoadsKn == null ? "" :
                        " От стен дополнительно " + _result.WallNodeLoadsKn.Sum().ToString("0.##") + " кН по узлам.");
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
            string hint = field.Reinforcement
                ? "Требуемая арматура по изгибу. Минимум 0,1% сечения."
                : "Упругие моменты и напряжения. Синий — меньше, красный — больше.";
            if (field.Key.StartsWith("Delta", StringComparison.Ordinal)) hint = "Превышение над заданным фоном. Подписи в см²/м.";
            if (_result?.Wind!=null && field.Reinforcement) hint="Огибающая изгиба и оценки растяжения диска. Проверка N–M отдельно.";
            if(field.Key.StartsWith("WindAs",StringComparison.Ordinal))hint="Прирост As относительно расчёта без ветра, см²/м. Без округления по сортаменту.";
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
            if (!TryParse(_barDiameterBox.Text, out barDiameter) || !PlateSection.Finite(barDiameter) || barDiameter < 6 || barDiameter > 40)
            {
                error = "Укажите Ø фона от 6 до 40 мм для расчёта h₀. Чтобы убрать вычитание фона, задайте «Шаг фона» равным 0. Полное армирование видно по кнопке As.";
                return false;
            }
            if (!_pressure.TryGetKpa(out load) || !_extra.TryGetKpa(out double extra) || !PlateSection.Finite(load+extra))
            {
                error = "Некорректная нагрузка q.";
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

            options.ThicknessMm = thickness;
            options.CoverMm = cover;
            options.BarDiameterMm = barDiameter;
            options.LoadKnPerM2 = load + extra;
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
            _legend.PlaceButton.IsEnabled = !busy && _result?.Success == true && _display.HasContours && _fillCheck.IsChecked == true;
            _form.IsEnabled = !busy;
            _adjacentCheck.IsEnabled = _variant==null && !busy;
            _architecturalCheck.IsEnabled = _variant==null && !busy;
            _building.IsEnabled = _wallLoads.IsEnabled = _wind.IsEnabled = _extraRow.IsEnabled = !busy;
            _report.IsEnabled = !busy;
            _report.Results.IsEnabled = !busy;
            _calculateButton.IsEnabled = !busy;
            _showLoads.IsEnabled = _clearLoads.IsEnabled = !busy;
            _refreshButton.IsEnabled = _variant==null && !busy;
            _selectionButton.IsEnabled = _variant==null && !busy;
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
            public double Top = double.NaN;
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
