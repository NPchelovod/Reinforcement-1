using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Reinforcement
{
    internal sealed class RebarAnchorageWindow : Window
    {
        private readonly List<RebarAnchorageClass> _concrete = RebarAnchorageTables.CreateConcrete();
        private readonly List<RebarAnchorageClass> _rebar = RebarAnchorageTables.CreateRebar();
        private readonly Dictionary<string, TextBox> _rbtBoxes = new Dictionary<string, TextBox>();
        private readonly Dictionary<string, TextBox> _rsBoxes = new Dictionary<string, TextBox>();

        private readonly ComboBox _rebarCombo = new ComboBox { Width = 150, Height = 26 };
        private readonly ComboBox _concreteCombo = new ComboBox { Width = 150, Height = 26 };
        private readonly ComboBox _diameterCombo = new ComboBox { Width = 150, Height = 26 };
        private readonly RadioButton _anchorageRadio = new RadioButton { Content = "Анкеровка арматуры", Margin = new Thickness(0, 0, 0, 6) };
        private readonly RadioButton _lapRadio = new RadioButton { Content = "Нахлёстка арматуры", IsChecked = true, Margin = new Thickness(0, 0, 0, 6) };
        private readonly RadioButton _tensionRadio = new RadioButton { Content = "Растянутая арматура", IsChecked = true, Margin = new Thickness(0, 0, 0, 6) };
        private readonly RadioButton _compressionRadio = new RadioButton { Content = "Сжатая арматура", Margin = new Thickness(0, 0, 0, 6) };
        private readonly RadioButton _smoothRadio = new RadioButton { Content = "Гладкая", Margin = new Thickness(0, 0, 0, 6) };
        private readonly RadioButton _coldRadio = new RadioButton { Content = "Холоднодеформированная периодического профиля", Margin = new Thickness(0, 0, 0, 6) };
        private readonly RadioButton _hotRadio = new RadioButton { Content = "Горячекатаная и термомеханически обработанная", IsChecked = true, Margin = new Thickness(0, 0, 0, 6) };

        private readonly TextBox _eta2Box = new TextBox { Width = 70, Height = 24, Text = "1" };
        private readonly TextBox _kispBox = new TextBox { Width = 70, Height = 24, Text = "1" };
        private readonly TextBox _etaSmoothBox = new TextBox { Width = 60, Height = 22, Text = "1.5" };
        private readonly TextBox _etaColdBox = new TextBox { Width = 60, Height = 22, Text = "2" };
        private readonly TextBox _etaHotBox = new TextBox { Width = 60, Height = 22, Text = "2.5" };
        private readonly TextBox _alphaTensionAnchorBox = new TextBox { Width = 50, Height = 22, Text = "1" };
        private readonly TextBox _alphaTensionLapBox = new TextBox { Width = 50, Height = 22, Text = "1.2" };
        private readonly TextBox _alphaCompressionAnchorBox = new TextBox { Width = 50, Height = 22, Text = "0.75" };
        private readonly TextBox _alphaCompressionLapBox = new TextBox { Width = 50, Height = 22, Text = "0.9" };

        private readonly TextBlock _resultText = new TextBlock
        {
            Text = "—",
            FontSize = 28,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 2, 8, 2)
        };
        private readonly TextBlock _formulaText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
            Margin = new Thickness(8, 6, 8, 6)
        };
        private readonly TextBlock _formulaNote = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = Brushes.DimGray,
            Margin = new Thickness(8, 0, 8, 6)
        };
        private readonly TextBlock _statusText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.Firebrick,
            Margin = new Thickness(0, 6, 0, 0)
        };

        private readonly TextBox _percent = new TextBox { Text = "50", Height = 25, Width = 65 };
        private readonly TextBlock _caption = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,12,0,4) };
        private readonly ListBox _lengths = new ListBox { BorderThickness = new Thickness(0) };
        private readonly Button _copy = new Button { Content = "Копировать расчёт", Width = 160, Height = 30 };
        private bool _initializing;

        internal RebarAnchorageWindow(string steel = "A500C", string concrete = "B25", double diameter = 16,
            double percent = 50, RebarSurfaceType surface = RebarSurfaceType.HotRolled)
        {
            Title = "Анкеровка и нахлёстка";
            Width = 1120;
            Height = 810;
            MinWidth = 900;
            MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            BuildContent();
            LoadDefaults();
            _rebarCombo.SelectedItem = steel;
            _concreteCombo.SelectedItem = concrete;
            string selectedDiameter = diameter.ToString("0.##",CultureInfo.InvariantCulture);
            if (!_diameterCombo.Items.Contains(selectedDiameter))
                _diameterCombo.ItemsSource = RebarAnchorageTables.Diameters.Concat(new[] { selectedDiameter }).ToArray();
            _diameterCombo.SelectedItem = selectedDiameter;
            _percent.Text = percent.ToString("0.##",CultureInfo.InvariantCulture);
            SelectSurface(surface);
            Recalculate();
        }

        private void SelectSurface(RebarSurfaceType surface)
        {
            _smoothRadio.IsChecked = surface == RebarSurfaceType.Smooth;
            _coldRadio.IsChecked = surface == RebarSurfaceType.ColdDeformed;
            _hotRadio.IsChecked = surface == RebarSurfaceType.HotRolled;
        }

        private void BuildContent()
        {
            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(410) });

            var left = new StackPanel { Margin = new Thickness(16) };
            left.Children.Add(new TextBlock
            {
                Text = "Анкеровка и нахлёстка",
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2)
            });
            left.Children.Add(new TextBlock
            {
                Text = "Расчёт длины анкеровки и нахлёстки по СП 63.13330.2018",
                Foreground = Brushes.DimGray,
                Margin = new Thickness(0, 0, 0, 12)
            });

            var form = new Grid();
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 3; i++) form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddLabel(form, 0, 0, "Класс арматуры:");
            WpfSet(form, _rebarCombo, 0, 1);
            AddLabel(form, 1, 0, "Класс бетона:");
            WpfSet(form, _concreteCombo, 1, 1);
            AddLabel(form, 2, 0, "Диаметр арматуры, мм:");
            WpfSet(form, _diameterCombo, 2, 1);
            left.Children.Add(form);

            var optionGrid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            optionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            optionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            optionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var calcGroup = MakeRadioGroup("Вид расчёта", _anchorageRadio, _lapRadio);
            var stressGroup = MakeRadioGroup("Напряжённое состояние", _tensionRadio, _compressionRadio);
            optionGrid.Children.Add(calcGroup);
            Grid.SetColumn(stressGroup, 2);
            optionGrid.Children.Add(stressGroup);
            left.Children.Add(optionGrid);

            var surfaceGroup = MakeRadioGroup("Вид поверхности арматуры", _smoothRadio, _coldRadio, _hotRadio);
            surfaceGroup.Margin = new Thickness(0, 8, 0, 0);
            left.Children.Add(surfaceGroup);

            var coeffGrid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            coeffGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            coeffGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            coeffGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            coeffGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            AddLabel(coeffGrid, 0, 0, "k_исп (≤ 1):");
            WpfSet(coeffGrid, _kispBox, 0, 1);
            AddLabel(coeffGrid, 0, 2, "η2 (влияние диаметра):");
            WpfSet(coeffGrid, _eta2Box, 0, 3);
            _eta2Box.IsReadOnly = true;
            _eta2Box.ToolTip = "Автоматически по диаметру. Для Ø36 и Ø40 принято 0,9.";
            _eta2Box.Background = Brushes.WhiteSmoke;
            left.Children.Add(coeffGrid);
            var splice = new WrapPanel { Margin = new Thickness(0,6,0,0) };
            splice.Children.Add(new TextBlock { Text = "Стыкуется в одном расчётном сечении, %    ", VerticalAlignment = VerticalAlignment.Center });
            splice.Children.Add(_percent);
            left.Children.Add(splice);
            left.Children.Add(_caption);

            left.Children.Add(new Border
            {
                BorderBrush = Brushes.SteelBlue,
                BorderThickness = new Thickness(1),
                Background = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Left,
                MinWidth = 170,
                Padding = new Thickness(6,3,6,3),
                Child = _resultText
            });

            var formulaBorder = new Border
            {
                BorderBrush = Brushes.Gainsboro,
                BorderThickness = new Thickness(1),
                Background = Brushes.White,
                Margin = new Thickness(0, 14, 0, 0),
                Child = new StackPanel { Children = { _formulaText, _formulaNote } }
            };
            left.Children.Add(formulaBorder);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
            var reset = new Button { Content = "Сбросить значения", Width = 150, Height = 30, Margin = new Thickness(0, 0, 8, 0) };
            reset.Click += (s, e) => ResetValues();
            buttons.Children.Add(reset);
            _copy.Click += (s,e) =>
            {
                try
                {
                    Clipboard.SetText(_caption.Text + "  " + _resultText.Text + Environment.NewLine +
                        _formulaText.Text + Environment.NewLine + _formulaNote.Text);
                }
                catch (Exception error) { _statusText.Text = error.Message; }
            };
            buttons.Children.Add(_copy);
            left.Children.Add(buttons);
            left.Children.Add(_statusText);

            var leftScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = left
            };
            root.Children.Add(leftScroll);

            var right = new Border
            {
                BorderBrush = Brushes.LightGray,
                BorderThickness = new Thickness(1, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromRgb(248, 248, 248)),
                Child = new TabControl
                {
                    Items =
                    {
                        new TabItem { Header = "Длины по Ø", Content = _lengths },
                        new TabItem { Header = "Сопротивления и коэффициенты", Content = BuildDataPanel() }
                    }
                }
            };
            Grid.SetColumn(right, 1);
            root.Children.Add(right);

            Content = root;
            _lengths.SelectionChanged += (s,e) =>
            {
                if (!(_lengths.SelectedItem is ListBoxItem row) || row.Tag == null) return;
                object selected = row.Tag;
                Dispatcher.BeginInvoke(new Action(() => _diameterCombo.SelectedItem = selected));
            };
        }

        private GroupBox MakeRadioGroup(string header, params RadioButton[] buttons)
        {
            var panel = new StackPanel();
            foreach (RadioButton button in buttons)
            {
                button.Checked += (s, e) => { if (!_initializing) Recalculate(); };
                panel.Children.Add(button);
            }
            return new GroupBox
            {
                Header = header,
                Content = panel,
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 4)
            };
        }

        private UIElement BuildDataPanel()
        {
            var panel = new StackPanel { Margin = new Thickness(12) };
            panel.Children.Add(new TextBlock
            {
                Text = "Исходные данные",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 4)
            });
            panel.Children.Add(new TextBlock
            {
                Text = "Проверьте и при необходимости исправьте данные, по которым будет производиться расчёт.",
                Foreground = Brushes.Firebrick,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var table = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < 11; i++) table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddCell(table, 0, 0, "Класс", true);
            AddCell(table, 0, 1, "Rbt, МПа", true);
            AddCell(table, 0, 2, "Класс", true);
            AddCell(table, 0, 3, "Rs, МПа", true);

            for (int i = 0; i < _concrete.Count; i++)
            {
                RebarAnchorageClass concrete = _concrete[i];
                AddCell(table, i + 1, 0, concrete.Name, false);
                var rbt = new TextBox
                {
                    Width = 52,
                    Height = 22,
                    Text = concrete.Value.ToString("0.###", CultureInfo.InvariantCulture),
                    Margin = new Thickness(2)
                };
                AttachRecalculate(rbt);
                _rbtBoxes[concrete.Name] = rbt;
                Grid.SetRow(rbt, i + 1); Grid.SetColumn(rbt, 1); table.Children.Add(rbt);

                if (i < _rebar.Count)
                {
                    RebarAnchorageClass rebar = _rebar[i];
                    AddCell(table, i + 1, 2, rebar.Name, false);
                    var rs = new TextBox
                    {
                        Width = 52,
                        Height = 22,
                        Text = rebar.Value.ToString("0.###", CultureInfo.InvariantCulture),
                        Margin = new Thickness(2)
                    };
                    AttachRecalculate(rs);
                    _rsBoxes[rebar.Name] = rs;
                    Grid.SetRow(rs, i + 1); Grid.SetColumn(rs, 3); table.Children.Add(rs);
                }
            }
            panel.Children.Add(table);

            panel.Children.Add(new TextBlock
            {
                Text = "Коэффициент η1 вида поверхности арматуры",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 4, 0, 2)
            });
            var etaGrid = new Grid();
            etaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(225) });
            etaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            for (int i = 0; i < 3; i++) etaGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddLabel(etaGrid, 0, 0, "гладкая:");
            WpfSet(etaGrid, _etaSmoothBox, 0, 1);
            AddLabel(etaGrid, 1, 0, "холоднодеформированная периодического профиля:");
            WpfSet(etaGrid, _etaColdBox, 1, 1);
            AddLabel(etaGrid, 2, 0, "горячекатаная и термомеханически обработанная:");
            WpfSet(etaGrid, _etaHotBox, 2, 1);
            panel.Children.Add(etaGrid);

            panel.Children.Add(new TextBlock
            {
                Text = "Коэффициент α для арматуры",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 10, 0, 2)
            });
            var alphaGrid = new Grid();
            alphaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            alphaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(65) });
            alphaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(65) });
            for (int i = 0; i < 3; i++) alphaGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddCell(alphaGrid, 0, 0, "", true);
            AddCell(alphaGrid, 0, 1, "анкеровка", true);
            AddCell(alphaGrid, 0, 2, "нахлёстка", true);
            AddCell(alphaGrid, 1, 0, "растянутая", false);
            AddCell(alphaGrid, 2, 0, "сжатая", false);
            WpfSet(alphaGrid, _alphaTensionAnchorBox, 1, 1);
            WpfSet(alphaGrid, _alphaTensionLapBox, 1, 2);
            WpfSet(alphaGrid, _alphaCompressionAnchorBox, 2, 1);
            WpfSet(alphaGrid, _alphaCompressionLapBox, 2, 2);
            panel.Children.Add(alphaGrid);

            var reset = new Button
            {
                Content = "Вернуть значения по СП",
                Width = 190,
                Height = 28,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 14, 0, 0)
            };
            reset.Click += (s, e) => ResetValues();
            panel.Children.Add(reset);

            panel.Children.Add(new TextBlock
            {
                Text = "Если поля Rbt, Rs или коэффициентов будут пустыми, расчёт не выполняется. " +
                       "Значения можно править под конкретный проект.",
                FontSize = 11,
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0)
            });

            return new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = panel
            };
        }

        private static void AddLabel(Grid grid, int row, int column, string text)
        {
            var label = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 3, 6, 3)
            };
            Grid.SetRow(label, row); Grid.SetColumn(label, column);
            grid.Children.Add(label);
        }

        private static void AddCell(Grid grid, int row, int column, string text, bool bold)
        {
            var label = new TextBlock
            {
                Text = text,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(2)
            };
            Grid.SetRow(label, row); Grid.SetColumn(label, column);
            grid.Children.Add(label);
        }

        private static void WpfSet(Grid grid, FrameworkElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }

        private void AttachRecalculate(TextBox box)
        {
            box.TextChanged += (s, e) => { if (!_initializing) Recalculate(); };
            box.KeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter && !_initializing) Recalculate();
            };
        }

        private void LoadDefaults()
        {
            _initializing = true;
            try
            {
                _rebarCombo.ItemsSource = _rebar.Select(item => item.Name).ToList();
                _concreteCombo.ItemsSource = _concrete.Select(item => item.Name).ToList();
                _diameterCombo.ItemsSource = RebarAnchorageTables.Diameters;
                _rebarCombo.SelectedItem = "A500C";
                _concreteCombo.SelectedItem = "B25";
                _diameterCombo.SelectedItem = "16";
                _rebarCombo.SelectionChanged += (s,e) =>
                {
                    if (_initializing) return;
                    string name = Convert.ToString(_rebarCombo.SelectedItem);
                    SelectSurface(name == "A240" ? RebarSurfaceType.Smooth :
                        name == "B500" ? RebarSurfaceType.ColdDeformed : RebarSurfaceType.HotRolled);
                    Recalculate();
                };
                _concreteCombo.SelectionChanged += (s, e) => { if (!_initializing) Recalculate(); };
                _diameterCombo.SelectionChanged += (s, e) => { if (!_initializing) Recalculate(); };

                AttachRecalculate(_kispBox);
                AttachRecalculate(_percent);
                AttachRecalculate(_etaSmoothBox);
                AttachRecalculate(_etaColdBox);
                AttachRecalculate(_etaHotBox);
                AttachRecalculate(_alphaTensionAnchorBox);
                AttachRecalculate(_alphaTensionLapBox);
                AttachRecalculate(_alphaCompressionAnchorBox);
                AttachRecalculate(_alphaCompressionLapBox);
            }
            finally
            {
                _initializing = false;
            }
        }

        private void ResetValues()
        {
            _initializing = true;
            try
            {
                _rebarCombo.SelectedItem = "A500C";
                _concreteCombo.SelectedItem = "B25";
                _diameterCombo.SelectedItem = "16";
                _anchorageRadio.IsChecked = false;
                _lapRadio.IsChecked = true;
                _tensionRadio.IsChecked = true;
                _compressionRadio.IsChecked = false;
                _coldRadio.IsChecked = false;
                _smoothRadio.IsChecked = false;
                _hotRadio.IsChecked = true;

                List<RebarAnchorageClass> concrete = RebarAnchorageTables.CreateConcrete();
                foreach (RebarAnchorageClass item in concrete)
                    if (_rbtBoxes.TryGetValue(item.Name, out TextBox box))
                        box.Text = item.Value.ToString("0.###", CultureInfo.InvariantCulture);
                List<RebarAnchorageClass> rebar = RebarAnchorageTables.CreateRebar();
                foreach (RebarAnchorageClass item in rebar)
                    if (_rsBoxes.TryGetValue(item.Name, out TextBox box))
                        box.Text = item.Value.ToString("0.###", CultureInfo.InvariantCulture);

                _etaSmoothBox.Text = "1.5";
                _etaColdBox.Text = "2";
                _etaHotBox.Text = "2.5";
                _alphaTensionAnchorBox.Text = "1";
                _alphaTensionLapBox.Text = "1.2";
                _alphaCompressionAnchorBox.Text = "0.75";
                _alphaCompressionLapBox.Text = "0.9";
                _kispBox.Text = "1";
                _eta2Box.Text = "1";
                _percent.Text = "50";
            }
            finally
            {
                _initializing = false;
            }
            Recalculate();
        }

        private void Recalculate()
        {
            if (_initializing) return;
            try
            {
                _copy.IsEnabled = false;
                _lengths.Items.Clear();
                _resultText.Text = "—";
                _formulaText.Text = _formulaNote.Text = _caption.Text = "";
                bool lap = _lapRadio.IsChecked == true;
                _percent.IsEnabled = lap;
                double percent = 50;
                if (lap && (!TryParse(_percent.Text,out percent) || percent <= 0 || percent > 100))
                {
                    _statusText.Text = "Укажите долю стыков от 0 до 100% без нуля.";
                    return;
                }
                string rebarName = Convert.ToString(_rebarCombo.SelectedItem);
                string concreteName = Convert.ToString(_concreteCombo.SelectedItem);
                if (string.IsNullOrEmpty(rebarName) || string.IsNullOrEmpty(concreteName))
                {
                    _statusText.Text = "Выберите класс арматуры и класс бетона.";
                    return;
                }
                if (!_rbtBoxes.TryGetValue(concreteName, out TextBox rbtBox) ||
                    !_rsBoxes.TryGetValue(rebarName, out TextBox rsBox))
                {
                    _statusText.Text = "Не найдены значения для выбранного класса.";
                    return;
                }
                if (!TryParse(rbtBox.Text, out double rbt) || rbt <= 0.0 ||
                    !TryParse(rsBox.Text, out double rs) || rs <= 0.0 ||
                    !TryParse(Convert.ToString(_diameterCombo.SelectedItem), out double diameter) || diameter <= 0.0 ||
                    !TryParse(_kispBox.Text, out double kisp) || kisp <= 0.0 || kisp > 1.0 + 1e-9)
                {
                    _statusText.Text = "Проверьте числовые значения исходных данных и коэффициент k_исп (0…1).";
                    _resultText.Text = "—";
                    return;
                }

                bool tension = _tensionRadio.IsChecked == true;
                double eta2 = RebarAnchorageCalculator.Eta2(diameter);
                _eta2Box.Text = eta2.ToString("0.0");
                RebarSurfaceType surface = _smoothRadio.IsChecked == true
                    ? RebarSurfaceType.Smooth
                    : (_coldRadio.IsChecked == true ? RebarSurfaceType.ColdDeformed : RebarSurfaceType.HotRolled);
                TextBox etaBox = surface == RebarSurfaceType.Smooth
                    ? _etaSmoothBox : (surface == RebarSurfaceType.ColdDeformed ? _etaColdBox : _etaHotBox);
                if (!TryParse(etaBox.Text, out double eta1) || eta1 <= 0.0)
                {
                    _statusText.Text = "Проверьте коэффициент η1.";
                    _resultText.Text = "—";
                    return;
                }

                TextBox alphaBox = tension
                    ? (lap ? _alphaTensionLapBox : _alphaTensionAnchorBox)
                    : (lap ? _alphaCompressionLapBox : _alphaCompressionAnchorBox);
                if (!TryParse(alphaBox.Text, out double alpha) || alpha <= 0.0)
                {
                    _statusText.Text = "Проверьте коэффициент α.";
                    _resultText.Text = "—";
                    return;
                }

                var state = tension ? RebarStressState.Tension : RebarStressState.Compression;
                if (lap) alpha = RebarAnchorageCalculator.LapAlpha(surface,state,percent,alpha);
                var input = new RebarAnchorageInput
                {
                    Mode = lap ? RebarAnchorageMode.Lap : RebarAnchorageMode.Anchorage,
                    RsMpa = rs,
                    RbtMpa = rbt,
                    DiameterMm = diameter,
                    Eta1 = eta1,
                    Eta2 = eta2,
                    Alpha = alpha,
                    Kisp = kisp,
                    StressState = tension ? RebarStressState.Tension : RebarStressState.Compression
                };
                RebarAnchorageResult result = RebarAnchorageCalculator.Calculate(input);
                _caption.Text = (lap ? "Нахлёстка" : "Анкеровка") + "   •   " + rebarName + "  Ø" + diameter +
                    "   •   " + concreteName + (tension ? "   •   растяжение" : "   •   сжатие") + (lap ? "   •   " + percent + "%" : "");
                _resultText.Foreground = Brushes.MidnightBlue;
                _resultText.Text = Math.Ceiling(result.LengthMm) + " мм";
                _copy.IsEnabled = true;
                _formulaText.Text =
                    "l = α · (Rs · ds) / (η1 · η2 · Rbt · 4) · k_исп\n" +
                    "= " + alpha.ToString("0.###", CultureInfo.InvariantCulture) +
                    " · (" + rs.ToString("0.###", CultureInfo.InvariantCulture) + " · " +
                    diameter.ToString("0.###", CultureInfo.InvariantCulture) + ") / (" +
                    eta1.ToString("0.###", CultureInfo.InvariantCulture) + " · " +
                    eta2.ToString("0.###", CultureInfo.InvariantCulture) + " · " +
                    rbt.ToString("0.###", CultureInfo.InvariantCulture) + " · 4) · " +
                    kisp.ToString("0.###", CultureInfo.InvariantCulture) + " = " +
                    Math.Round(result.CalculatedLengthMm, 2).ToString("0.##", CultureInfo.InvariantCulture) + " мм";
                _formulaNote.Text = string.Format("Базовая длина {0:F1} мм. Минимум {1:F1} мм {2}. " +
                    "Принято по {3} с округлением вверх до миллиметра.",
                    result.BaseLengthMm,result.ConstructiveMinimumMm,
                    lap ? "по п. 10.3.30 (0,4α₂l₀, 20d, 250 мм)" : "по п. 10.3.25 (0,3l₀, 15d, 200 мм)",
                    result.ConstructiveMinimumApplied ? "минимуму" : "расчёту");
                _statusText.Text = (surface == RebarSurfaceType.Smooth ? "Для гладкой арматуры проверьте загибы по п. 10.3.22. " : "") +
                    (lap ? "Проверьте поперечное армирование и расстояния между стыками по п. 10.3.30. " : "") +
                    (rebarName == "A300" ? "А300 — справочное значение, уточните Rs по проекту." : "");
                _lengths.Items.Add(new ListBoxItem { Content = "Ø, мм         l₀, мм         Мин., мм     Принято, мм",
                    FontWeight = FontWeights.Bold, IsEnabled = false, Padding = new Thickness(12) });
                foreach (string d in RebarAnchorageTables.Diameters)
                {
                    input.DiameterMm = double.Parse(d,CultureInfo.InvariantCulture);
                    input.Eta2 = RebarAnchorageCalculator.Eta2(input.DiameterMm);
                    var row = RebarAnchorageCalculator.Calculate(input);
                    bool current = input.DiameterMm == diameter;
                    _lengths.Items.Add(new ListBoxItem
                    {
                        Tag = d, Padding = new Thickness(12,7,12,7),
                        FontFamily = new FontFamily("Consolas"), FontSize = 14,
                        Background = current ? Brushes.LightCyan : Brushes.White,
                        FontWeight = current ? FontWeights.Bold : FontWeights.Normal,
                        Content = string.Format("{0,3}  {1,9:F1}   {2,9:F1}   {3,8:0}", d,
                            row.BaseLengthMm,row.ConstructiveMinimumMm,Math.Ceiling(row.LengthMm))
                    });
                }
            }
            catch (Exception error)
            {
                _statusText.Text = error.Message;
                _resultText.Text = "—";
            }
        }

        private static bool TryParse(string text, out double value)
        {
            string normalized = (text ?? "").Trim().Replace(',', '.');
            return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsInfinity(value) && !double.IsNaN(value);
        }
    }
}
