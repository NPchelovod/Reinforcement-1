using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml;
using System.Xml.Serialization;
using Microsoft.Win32;

namespace Reinforcement.Heat
{
    public partial class HeatWindow : Window
    {
        private HeatProject _p = HeatProject.Example();
        private int _tab;
        private bool _building;
        private readonly Dictionary<TextBox, string> _errors = new Dictionary<TextBox, string>();
        private readonly List<TextBlock> _values = new List<TextBlock>();
        private readonly string[] _notes = new string[2];
        private static readonly Brush Teal = new SolidColorBrush(Color.FromRgb(0, 114, 107));
        private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(20, 53, 75));
        private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(72, 99, 118));
        private static readonly Brush Warn = new SolidColorBrush(Color.FromRgb(174, 57, 28));
        private const string Hint = "Предварительная оценка • СП 50.13330.2024, СП 275.1325800.2016 • Проверьте свойства материалов и условия эксплуатации.";
        private bool IsSlab => _tab == 1;
        private List<Layer> Layers => IsSlab ? _p.Slab : _p.Wall;
        private List<Layer> SoundLayers => _p.SoundSlab ? _p.Slab : _p.Wall;
        private Action<bool, bool> _import;
        internal Action<bool, bool> Import
        {
            set { _import = value; RevitButtons.Visibility = Visibility.Visible; }
        }

        public HeatWindow()
        {
            InitializeComponent();
            Closed += (s, e) => _flowCancel?.Cancel();
            MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 12);
            Height = Math.Min(Height, MaxHeight);
            Width = Math.Min(Width, Math.Max(MinWidth, SystemParameters.WorkArea.Width - 12));
            Chart.Describe = text => CursorInfo.Text = text;
            Catalog.ItemsSource = Materials.All.Select(l => l.Name).ToArray();
            Catalog.SelectedIndex = 2;
            foreach (RadioButton tab in Tabs.Children)
                tab.Checked += (s, e) =>
                {
                    if (_building) return;
                    if (!Valid())
                    {
                        _building = true;
                        ((RadioButton)Tabs.Children[_tab]).IsChecked = true;
                        _building = false;
                        return;
                    }
                    _tab = Tabs.Children.IndexOf(tab);
                    Build();
                    Scroll.ScrollToTop();
                };
            Build();
        }

        private static TextBlock Text(string text, double size = 13, Brush color = null, bool bold = false)
        {
            return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = color ?? Ink,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 3, 3, 3) };
        }

        private static void SectionTitle(Panel panel, string text)
        {
            panel.Children.Add(Text(text, 16, Ink, true));
        }

        private static WrapPanel Group(Panel parent)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 3, 0, 4) };
            parent.Children.Add(row);
            return row;
        }

        private static void Field(Panel parent, string title, Control input, double width)
        {
            var box = new StackPanel { Width = width, Margin = new Thickness(0, 0, 7, 2) };
            box.Children.Add(Text(title, 12, Muted));
            box.Children.Add(input);
            parent.Children.Add(box);
        }

        private TextBox Number(string label, double value, Action<double> set, double min, double max, bool integer = false)
        {
            var edit = new TextBox { Text = value.ToString("0.##########"), ToolTip = $"{label} · {min} … {max}" };
            Action read = () =>
            {
                double v;
                if (double.TryParse(edit.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint |
                    NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v) &&
                    v >= min && v <= max && (!integer || v == Math.Truncate(v)))
                {
                    set(v);
                    _errors.Remove(edit);
                    edit.Background = Brushes.White;
                }
                else
                {
                    edit.Background = Brushes.MistyRose;
                    _errors[edit] = label + $" — введите {(integer ? "целое " : "")}число от {min} до {max}.";
                }
                Refresh();
            };
            edit.TextChanged += (s, e) => read();
            read();
            return edit;
        }

        private void Num(Panel row, string title, double value, Action<double> set, double min, double max,
            double width = 156, bool integer = false)
        {
            Field(row, title, Number(title, value, set, min, max, integer), width);
        }

        private void Select(Panel row, string title, string[] items, int index, Action<int> set, double width = 195)
        {
            var combo = new ComboBox { ItemsSource = items, SelectedIndex = index };
            combo.SelectionChanged += (s, e) =>
            {
                if (_building) return;
                if (!Valid())
                {
                    _building = true;
                    combo.SelectedIndex = index;
                    _building = false;
                    return;
                }
                set(combo.SelectedIndex);
                Build();
            };
            Field(row, title, combo, width);
        }

        private void Build()
        {
            _building = true;
            _errors.Clear();
            _values.Clear();
            _lossLabels.Clear();
            _averageHeight = null;
            Climate.Children.Clear();
            Inputs.Children.Clear();
            BoundaryInputs.Children.Clear();
            Rows.Children.Clear();
            var p = _p;
            Climate.Visibility = _tab == 5 ? Visibility.Collapsed : Visibility.Visible;
            Num(Climate, "Внутри, °C", p.Inside, v => p.Inside = v, -40, 60, 106);
            Num(Climate, "Влажность, %", p.Humidity, v => p.Humidity = v, 1, 100, 113);
            Num(Climate, "Снаружи, °C", p.Outside, v => p.Outside = v, -80, 65, 110);
            Num(Climate, "Снаружи, %", p.OutdoorHumidity, v => p.OutdoorHumidity = v, 1, 100, 105);
            Num(Climate, "ГСОП, °С·сут/год", p.DegreeDays, v => p.DegreeDays = v, 0, 20000, 132);
            Select(Climate, "Влажность по СП 50, п. 5.7", new[] { "Выбрать…", "Комната · 55 %", "Кухня · 60 %", "Ванная · 65 %" },
                0, i => { if (i > 0) p.Humidity = 50 + 5 * i; }, 190);
            SectionCard.Visibility = ChartCard.Visibility = _tab < 2 ? Visibility.Visible : Visibility.Collapsed;
            InputCard.Visibility = _tab < 2 ? Visibility.Collapsed : Visibility.Visible;
            if (_tab < 2) SectionInputs();
            else if (_tab == 2) WindowInputs();
            else if (_tab == 3) RoomInputs();
            else if (_tab == 4) AcousticInputs();
            else FlowInputs();
            _building = false;
            Refresh();
        }

        private void SectionInputs()
        {
            var p = _p;
            Pick.Content = IsSlab ? "Перекрытие из Revit" : "Стена из Revit";
            Heading.Text = !IsSlab ? "Слои  /  из помещения на улицу" :
                p.Upward ? "Слои  /  от потолка вверх ↑" : "Слои  /  от пола вниз ↓";
            Origin.Text = _notes[_tab] ?? "Исходные свойства можно менять. Значения из СП приведены для условий Б, остальные справочные.";
            if (IsSlab)
            {
                Select(BoundaryInputs, "За перекрытием", new[] { "Подвал без вентиляции", "Подвал с наружным воздухом",
                    "Холодный чердак", "Проезд", "Покрытие", "Помещение снизу", "Помещение сверху" },
                    (int)p.Boundary, i =>
                    {
                        bool wasUp = p.Upward;
                        p.Boundary = (Boundary)i;
                        if (wasUp != p.Upward)
                        {
                            p.Slab.Reverse();
                            if (p.SoundSlab) p.SoundIndex = p.Slab.Count - 1 - p.SoundIndex;
                        }
                    }, 225);
                if (!p.SlabOutside)
                {
                    Num(BoundaryInputs, "За плитой, °C", p.Adjacent, v => p.Adjacent = v, -80, 65, 123);
                    Num(BoundaryInputs, "За плитой, %", p.AdjacentHumidity, v => p.AdjacentHumidity = v, 1, 100, 123);
                }
            }
            Num(BoundaryInputs, "λ доп. утеплителя", p.AddedLambda, v => p.AddedLambda = v, .001, 5, 134);
            var header = LayerGrid();
            string[] names = { "№", "Материал", "мм", "λ", "μ", "ρ", "c", "R  /  t на выходе", "Источник", "Порядок" };
            for (int i = 0; i < names.Length; i++) Cell(header, Text(names[i], 12, Muted, true), i);
            for (int i = 0; i < Layers.Count; i++) EditLayer(i);
        }

        private Grid LayerGrid()
        {
            var row = new Grid();
            foreach (int width in new[] { 28, -6, 68, 68, 79, 65, 65, 120, -5, 104 })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = width > 0 ? new GridLength(width) :
                    new GridLength(-width, GridUnitType.Star) });
            Rows.Children.Add(row);
            return row;
        }

        private static void Cell(Grid row, UIElement element, int column)
        {
            Grid.SetColumn(element, column);
            row.Children.Add(element);
        }

        private void EditLayer(int index)
        {
            var row = LayerGrid();
            var l = Layers[index];
            Cell(row, Text((index + 1).ToString(), 13, Teal, true), 0);
            var name = new TextBox { Text = l.Name, ToolTip = l.Name, MaxLength = 200 };
            var source = Text(l.Source, 11, Muted);
            source.ToolTip = l.Source;
            source.TextWrapping = TextWrapping.NoWrap;
            source.TextTrimming = TextTrimming.CharacterEllipsis;
            Action changed = () =>
            {
                if (!l.Source.StartsWith("Изм. ")) l.Source = "Изм. " + l.Source;
                source.Text = l.Source;
                source.ToolTip = l.Source;
            };
            name.TextChanged += (s, e) => { l.Name = name.Text; name.ToolTip = l.Name; changed(); Refresh(); };
            Cell(row, name, 1);
            Action<int, TextBox> numeric = (col, box) =>
            {
                box.TextChanged += (s, e) => changed();
                Cell(row, box, col);
            };
            numeric(2, Number("Толщина, мм", l.Mm, v => l.Mm = v, .001, 10000));
            numeric(3, Number("Теплопроводность λ", l.Lambda, v => l.Lambda = v, .0001, 1000));
            numeric(4, Number("Паропроницаемость μ", l.Permeability, v => l.Permeability = v, .00000001, 10));
            numeric(5, Number("Плотность ρ", l.Density, v => l.Density = v, .01, 30000));
            numeric(6, Number("Теплоёмкость c, Дж/(кг·К)", l.SpecificHeat, v => l.SpecificHeat = v, 1, 20000));
            var result = Text("", 12);
            _values.Add(result);
            Cell(row, result, 7);
            Cell(row, source, 8);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            Action<string, string, int, bool> move = (title, hint, offset, enabled) =>
            {
                var button = new Button { Content = title, ToolTip = hint, Padding = new Thickness(0, 3, 0, 3),
                    Width = 29, IsEnabled = enabled };
                button.Click += (sender, args) =>
                {
                    if (!Valid() && (offset != 0 || _errors.Keys.Any(k => !row.Children.Contains(k)))) return;
                    Layers.RemoveAt(index);
                    if (offset != 0) Layers.Insert(index + offset, l);
                    ResetSoundLayer();
                    Build();
                };
                buttons.Children.Add(button);
            };
            move("↑", "Ближе к комнате", -1, index > 0);
            move("↓", "Дальше от комнаты", 1, index + 1 < Layers.Count);
            move("×", "Удалить слой", 0, Layers.Count > 1);
            Cell(row, buttons, 9);
        }

        private void ResetSoundLayer()
        {
            if (_p.SoundSlab != IsSlab) return;
            _p.SoundIndex = Layers.IndexOf(Layers.OrderByDescending(l => l.Mass).First());
            _p.SoundK = 1;
            _p.TestedRw = _p.TestedLn = _p.ImpactReduction = 0;
        }

        private void PickOne(object sender, RoutedEventArgs e) { if (Valid()) _import?.Invoke(IsSlab, false); }
        private void PickMany(object sender, RoutedEventArgs e) { if (Valid()) _import?.Invoke(IsSlab, true); }

        internal void LoadLayers(bool slab, List<Layer> layers, string note)
        {
            if (slab && _p.Upward) layers.Reverse();
            if (slab) _p.Slab = layers; else _p.Wall = layers;
            _notes[slab ? 1 : 0] = note;
            ResetSoundLayer();
            Build();
        }

        private void AddLayer(object sender, RoutedEventArgs e)
        {
            if (!Valid()) return;
            if (Layers.Count >= 100) { Status.Text = "Допускается до 100 слоёв."; return; }
            Layers.Add(Materials.All[Catalog.SelectedIndex].Copy());
            ResetSoundLayer();
            Build();
        }

        private void Reverse(object sender, RoutedEventArgs e)
        {
            if (!Valid()) return;
            Layers.Reverse();
            if (_p.SoundSlab == IsSlab) _p.SoundIndex = Layers.Count - 1 - _p.SoundIndex;
            Build();
        }

        private void Example(object sender, RoutedEventArgs e)
        {
            if (Valid() && MessageBox.Show(this, "Заменить слои примером?", "Тепло", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                LoadLayers(IsSlab, Materials.Example(IsSlab), null);
        }

        private void WindowInputs()
        {
            var p = _p;
            SectionTitle(Inputs, "Вертикальное остекление");
            var row = Group(Inputs);
            Select(row, "Состав", new[] { "Одинарное стекло", "1 камера · 2 стекла", "2 камеры · 3 стекла", "3 камеры · 4 стекла" },
                p.Chambers, i => p.Chambers = i);
            Num(row, "Каждое стекло, мм", p.GlassMm, v => p.GlassMm = v, 1, 40);
            if (p.Chambers > 0)
            {
                Num(row, "Каждая камера, мм", p.GapMm, v => p.GapMm = v, 2, 50);
                Select(row, "Газ", new[] { "Воздух", "Аргон" }, p.Gas, i => p.Gas = i, 115);
                Select(row, "Покрытие в каждой камере", new[] { "Без покрытия", "Одно low-E · ε = 0,04" },
                    p.LowE ? 1 : 0, i => p.LowE = i == 1, 199);
            }
            row = Group(Inputs);
            Num(row, "Рама, % площади", p.FramePercent, v => p.FramePercent = v, 0, 99);
            Num(row, "U рамы, Вт/(м²·К)", p.FrameU, v => p.FrameU = v, .05, 20);
            Num(row, "Паспортный Uw (0 = авто)", p.WindowOverride, v => p.WindowOverride = v, 0, 20, 200);
            Inputs.Children.Add(Text("Для окон в ручном режиме и строк с U = 0 применяется Uw всего окна. Температура центра стекла всегда считается по выбранному пакету.", 13, Muted));
        }

        private void RoomInputs()
        {
            var p = _p;
            RoomMode();
            if (p.UseImportedRoom) RoomSnapshot();
            else
            {
                var dimensions = Group(Inputs);
                Num(dimensions, "Длина, м", p.Length, v => p.Length = v, .1, 1000, 118);
                Num(dimensions, "Ширина, м", p.Width, v => p.Width = v, .1, 1000, 118);
                Num(dimensions, "Высота, м", p.Height, v => p.Height = v, .1, 100, 118);
                Num(dimensions, "Стен по длине, шт.", p.LongWalls, v => p.LongWalls = (int)v, 0, 2, 145, true);
                Num(dimensions, "По ширине, шт.", p.ShortWalls, v => p.ShortWalls = (int)v, 0, 2, 133, true);
                Num(dimensions, "Все окна, м²", p.WindowArea, v => p.WindowArea = v, 0, 100000, 120);
            }
            var row = Group(Inputs);
            if (!p.UseImportedRoom)
                Select(row, "Перекрытие на всю площадь", new[] { "Без потерь", p.Upward ? "Потолок ↑" : "Пол ↓" },
                    p.UseSlab ? 1 : 0, i => p.UseSlab = i == 1, 209);
            Num(row, "Воздухообмен, 1/ч", p.AirChanges, v => p.AirChanges = v, 0, 100);
            Num(row, "Рекуперация, %", p.Recovery, v => p.Recovery = v, 0, 100);
            Num(row, "Мостики ΣψL + Σχ, Вт/К", p.Bridges, v => p.Bridges = v, 0, 10000, 186);
            SectionTitle(Inputs, "Отопление и запас мощности");
            HeatingInputs();
            row = Group(Inputs);
            Num(row, "Запас, %", p.Reserve, v => p.Reserve = v, 0, 200, 126);
            Num(row, "Тариф, ₽/кВт·ч", p.Tariff, v => p.Tariff = v, 0, 10000);
        }

        private void HeatingInputs()
        {
            var p = _p;
            var row = Group(Inputs);
            Select(row, "Радиаторы", new[] { "Слева", "По центру", "Справа", "С обеих сторон", "Выключены" },
                p.HeaterPosition, v => p.HeaterPosition = v, 150);
            bool both = p.Radiators == HeaterLayout.Both;
            if (p.Radiators != HeaterLayout.None)
            {
                Num(row, both ? "Слева, шт." : "Приборов, шт.", p.HeaterCount, v => p.HeaterCount = (int)v, 0, 1000, 106, true);
                Num(row, both ? "Слева, Вт/шт." : "На прибор, Вт", p.HeaterWatts, v => p.HeaterWatts = v, 0, 100000, 116);
            }
            if (both)
            {
                Num(row, "Справа, шт.", p.RightHeaterCount, v => p.RightHeaterCount = (int)v, 0, 1000, 100, true);
                Num(row, "Справа, Вт/шт.", p.RightHeaterWatts, v => p.RightHeaterWatts = v, 0, 100000, 118);
            }
            Num(row, "Другие приборы, Вт", p.ExtraWatts, v => p.ExtraWatts = v, 0, 1000000, 149);
            Select(row, "Тёплый пол", new[] { "Выкл.", "Вкл." }, p.FloorHeating ? 1 : 0, v => p.FloorHeating = v == 1, 99);
            if (p.FloorHeating)
                Num(row, "Пол, Вт/м²", p.FloorWattsPerM2, v => p.FloorWattsPerM2 = v, 0, 1000, 100);
        }

        private void AcousticInputs()
        {
            var p = _p;
            SectionTitle(Inputs, "Сплошная основа между квартирами");
            var row = Group(Inputs);
            Select(row, "Конструкция", new[] { "Стена", "Перекрытие" }, p.SoundSlab ? 1 : 0, i =>
            {
                p.SoundSlab = i == 1;
                p.SoundIndex = SoundLayers.IndexOf(SoundLayers.OrderByDescending(l => l.Mass).First());
                p.SoundK = 1;
                p.TestedLn = p.TestedRw = p.ImpactReduction = 0;
            }, 163);
            Select(row, "Расчётный слой", SoundLayers.Select((l, i) => $"{i + 1} · {l.Name} · {l.Mm:0.###} мм").ToArray(),
                p.SoundIndex, i => { p.SoundIndex = i; p.SoundK = 1; p.TestedRw = p.TestedLn = 0; }, 312);
            if (SoundLayers[p.SoundIndex].Density < 1800)
                Num(row, "K по табл. 9", p.SoundK, v => p.SoundK = v, .1, 5, 112);
            if (p.SoundSlab) Num(row, "ΔLnw покрытия, дБ", p.ImpactReduction, v => p.ImpactReduction = v, 0, 60);
            Inputs.Children.Add(Text("Для плотной сплошной основы от 1800 кг/м³ K = 1. Для лёгкого бетона или кладки уточните K по СП 275. Для каркасных, многослойных и пустотных систем используйте результаты испытаний.", 13, Muted));
            row = Group(Inputs);
            Num(row, "Протокол · Rw, дБ (0 = оценка)", p.TestedRw, v => p.TestedRw = v, 0, 120, 230);
            if (p.SoundSlab) Num(row, "Протокол · Lnw, дБ (0 = оценка)", p.TestedLn, v => p.TestedLn = v, 0, 120, 240);
        }

        private bool Valid()
        {
            if (_errors.Count == 0) return true;
            Status.Text = _errors.Values.First();
            Status.Foreground = Warn;
            return false;
        }

        private void Metric(string title, string value, bool warning = false)
        {
            var content = new StackPanel();
            content.Children.Add(Text(title, 12, Muted));
            content.Children.Add(Text(value, 21, warning ? Warn : Teal, true));
            Summary.Children.Add(new Border { Child = content, Background = Brushes.White,
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 6), Margin = new Thickness(4, 0, 4, 0) });
        }

        private void Line(string text, bool warning = false)
        {
            Results.Children.Add(Text(text, 14, warning ? Warn : Ink, warning));
        }

        private void Note(string text) => Results.Children.Add(Text(text, 13, Muted));

        private void Refresh()
        {
            if (_building) return;
            _flowCancel?.Cancel();
            _flowText = null;
            Status.Text = Hint;
            Status.Foreground = Muted;
            Summary.Children.Clear();
            Results.Children.Clear();
            Chart.Display(null, null);
            CursorInfo.Text = Alert.Text = "";
            foreach (var v in _values) v.Text = "—";
            if (_averageHeight != null) _averageHeight.Text = "";
            foreach (var label in _lossLabels.Values) { label.Text = "—"; label.ToolTip = null; }
            if (!Valid()) { Line(Status.Text, true); return; }
            if (_tab < 2) ShowSection(Physics.Calculate(_p, IsSlab));
            else if (_tab == 2) ShowWindow(Physics.Window(_p));
            else if (_tab == 3)
            {
                try { ShowRoom(Physics.Room(_p, Physics.Calculate(_p, false), Physics.Calculate(_p, true), Physics.Window(_p))); }
                catch (ArgumentException ex) { Line(ex.Message, true); }
            }
            else if (_tab == 4) ShowSound();
            else CalculateFlow();
        }

        private void ShowSection(Section s)
        {
            for (int i = 0; i < _values.Count; i++)
            {
                var end = s.Ends[i];
                _values[i].Text = $"{Layers[i].R:0.000} / {end.Temperature:0.0} °C";
                _values[i].Foreground = s.RiskLayers.Contains(i + 1) ? Warn : Ink;
                _values[i].ToolTip = $"Точка росы {end.Dew:0.0} °C, φ расч. {end.RH:0.#} %";
            }
            Chart.Display(s, Layers);
            Alert.Foreground = s.SurfaceRH >= 80 || s.RiskLayers.Count > 0 ? Warn : Teal;
            Alert.Text = s.SurfaceRH >= 100 ? "Риск конденсата на поверхности" :
                s.RiskLayers.Count > 0 ? "Риск конденсации · слои " + string.Join(", ", s.RiskLayers) :
                s.SurfaceRH >= 80 ? "Высокая влажность поверхности" : "Конденсация в сечении не ожидается";
            Metric("R₀  ·  м²·К/Вт", $"{s.R:0.000}");
            Metric("U  ·  Вт/(м²·К)", $"{s.U:0.000}");
            Metric("Поток наружу  ·  Вт/м²", $"{s.Flux:0.0}");
            Metric("Поверхность / роса  ·  °C", $"{s.Surface:0.0} / {s.Dew:0.0}", s.SurfaceRH >= 100);
            bool wet = s.SurfaceRH >= 100;
            string state = wet ? "Риск конденсата" : s.SurfaceRH >= 80 ? "Длительная сырость повышает риск плесени" : "Запас до росы";
            Line($"{state} · {s.Surface - s.Dew:+0.0;-0.0;0} °C. На поверхности φ ≈ {s.SurfaceRH:0.#} %. " +
                (s.LimitRH > 100 ? "Поверхность теплее воздуха." : $"Порог конденсации в комнате ≈ {s.LimitRH:0.#} %."), s.SurfaceRH >= 80);
            bool risk = s.RiskLayers.Count > 0;
            Line(risk ? "Возможно выпадение влаги в слоях " + string.Join(", ", s.RiskLayers) + ". Проверьте пароизоляцию и высыхание." :
                "В сечении расчётное давление пара не превышает насыщения.", risk);
            if (s.Target > 0)
                Line($"Жильё · базовое R по ГСОП {s.Target:0.00} м²·К/Вт. " +
                    (s.ExtraMm > 0 ? $"До ориентира добавить ≈ {s.ExtraMm:0} мм при λ = {_p.AddedLambda:0.###}." :
                    $"Запас однородного участка {s.R - s.Target:0.00} м²·К/Вт."));
            Note($"Толщина {s.Thickness:0.##} мм  •  масса {Layers.Sum(l => l.Mass):0.#} кг/м²  •  αв = 8,7, αн = {s.AlphaOut:0.#} Вт/(м²·К). ГСОП задаётся для района строительства.");
            Note("СП 50, табл. 3, 4, 6. Одномерная оценка без мостиков и поправок. График показывает стационарный риск, без годового баланса влаги, капиллярного переноса и утечек воздуха. При t < 0 °C показана точка инея.");
        }

        private void ShowWindow(Glazing g)
        {
            var p = _p;
            Metric("Ug стекла  ·  Вт/(м²·К)", $"{g.Ug:0.00}");
            Metric("Uw окна  ·  Вт/(м²·К)", $"{g.Uw:0.00}");
            Metric("Центр стекла  ·  °C", $"{g.Surface:0.0}", g.LimitRH <= p.Humidity);
            Metric("Толщина пакета", $"{(p.Chambers + 1) * p.GlassMm + p.Chambers * p.GapMm:0.#} мм");
            SectionTitle(Results, "Запотевание и теплопотери");
            double dew = Physics.Dew(Physics.Saturation(p.Inside) * p.Humidity / 100);
            Line($"Точка росы {dew:0.0} °C. " + (g.LimitRH > 100 ? "Стекло теплее воздуха." :
                $"Порог влажности ≈ {g.LimitRH:0.#} %. " + (g.LimitRH <= p.Humidity ? "Возможен конденсат." : "В центре конденсат не ожидается.")), g.LimitRH <= p.Humidity);
            Line($"R окна {1/g.Uw:0.00} м²·К/Вт  •  поток {g.Uw * (p.Inside - p.Outside):0.0} Вт/м²  •  " +
                (p.WindowOverride > 0 ? "Uw из паспорта" : "Uw по доле рамы"));
            if (p.Chambers > 0) Line($"Сопротивление одной камеры ≈ {g.GapR:0.000} м²·К/Вт. Учтены теплопроводность газа, конвекция и излучение.");
            Note("Упрощённый расчёт по принципам EN 673 для одинаковых камер. Чистый газ, λ стекла = 1 Вт/(м·К). Без дистанционной рамки и откосов. Край может запотеть раньше центра.");
            Line("СП 50, п. 5.7 · ориентир для всей поверхности вертикального остекления жилья ≥ 3 °C. Здесь проверяется только центр.", g.Surface < 3);
        }

        private void ShowRoom(Balance b)
        {
            var p = _p;
            ShowParts(b);
            Metric("Нужно тепла", $"{b.Required:0} Вт");
            Metric("С запасом", $"{b.Design:0} Вт");
            Metric("Установлено", $"{b.Available:0} Вт");
            Metric("Баланс с запасом", $"{b.Available - b.Design:+0;-0;0} Вт", b.Available < b.Design);
            SectionTitle(Results, $"Баланс помещения   ·   {b.Area:0.#} м²   /   {b.Volume:0.#} м³   /   h ср. {b.Volume / b.Area:0.##} м   /   {b.Required/b.Area:0.#} Вт/м²");
            double max = new[] { b.Wall, b.Windows, b.Doors, b.Air, b.Floor, b.Ceiling, p.UseImportedRoom ? 0 : b.Slab, b.Bridges }.Max(x => Math.Abs(x));
            Action<string, double> bar = (label, watts) =>
            {
                var row = new DockPanel();
                var caption = Text(label, 13);
                caption.Width = 210;
                row.Children.Add(caption);
                var value = Text($"{watts:0.#} Вт", 13, Ink, true);
                value.Width = 150;
                value.TextAlignment = TextAlignment.Right;
                DockPanel.SetDock(value, Dock.Right);
                row.Children.Add(value);
                row.Children.Add(new ProgressBar { Minimum = 0, Maximum = Math.Max(1, max), Value = Math.Abs(watts),
                    Height = 10, BorderThickness = new Thickness(0), Foreground = watts < 0 ? Brushes.SteelBlue : Teal,
                    Background = Brushes.AliceBlue });
                Results.Children.Add(row);
            };
            bar($"Стены нетто · {b.NetWall:0.##} м²", b.Wall);
            bar($"Окна · {b.WindowArea:0.##} м²", b.Windows);
            if (p.UseImportedRoom)
            {
                if (b.DoorArea > 0) bar($"Двери · {b.DoorArea:0.##} м²", b.Doors);
                bar("Пол", b.Floor);
                bar("Потолок / покрытие", b.Ceiling);
            }
            else if (p.UseSlab) bar($"Перекрытие · {p.SlabTemperature:0.#} °C за ним", b.Slab);
            bar("Воздухообмен", b.Air);
            bar("Мостики холода", b.Bridges);
            if (p.FloorHeating) Line($"Тёплый пол · {p.FloorWattsPerM2:0.##} Вт/м² × {b.Area:0.##} м² = {b.FloorHeat:0.#} Вт.");
            bool shortfall = b.Required > b.Available;
            Line(shortfall ? $"До заданной температуры не хватает {b.Required - b.Available:0.#} Вт." :
                b.Required == 0 ? "При этих условиях дополнительное отопление не требуется." :
                $"Средняя загрузка приборов {100*b.Required/b.Available:0.#} %.", shortfall);
            Line($"За 30 суток ≈ {b.Energy:0.#} кВт·ч  /  {b.Energy * p.Tariff:0} ₽" + (shortfall ? " при непрерывной работе." : " с термостатом."));
            Note("Постоянные температуры, прямой электрический нагрев, без солнца и бытовых теплопоступлений. Минус означает приток тепла. Остальные ограждения считаются смежными с тёплыми помещениями. Для месячной оценки укажите среднюю температуру улицы.");
        }

        private void ShowSound()
        {
            var p = _p;
            var l = SoundLayers[p.SoundIndex];
            var sound = new Acoustics(p);
            bool dense = sound.Dense, suitable = sound.Suitable;
            double? rw = sound.Rw, bare = sound.Bare, ln = sound.Ln;
            Metric("Масса основы", $"{l.Mass:0.#} кг/м²");
            Metric("Воздушный Rw", rw.HasValue ? $"{rw:0.#} дБ" : "—", rw < 52);
            Metric(p.SoundSlab ? "Ударный Lnw" : "Ориентир Rw", p.SoundSlab ? (ln.HasValue ? $"{ln:0.#} дБ" : "—") : "≥ 52 дБ", ln > 60);
            Metric(p.SoundSlab ? "Нужно ΔLnw от плиты" : "Разница с 52 дБ", p.SoundSlab ?
                (bare.HasValue ? $"{Math.Max(0, bare.Value-60):0.#} дБ" : "—") :
                (rw.HasValue ? $"{rw-52:+0.#;-0.#;0} дБ" : "—"));
            SectionTitle(Results, "Ориентиры между квартирами · СП 51.13330.2011, табл. 2");
            Line("Воздушный шум · выше лучше, ориентир Rw ≥ 52 дБ. " + (p.TestedRw > 0 ? "Данные протокола." :
                !suitable ? "Нужны данные испытаний или подходящие параметры основы." :
                $"Оценка только слоя «{l.Name}», K = {(dense ? 1 : p.SoundK):0.##}."), !rw.HasValue || rw < 52);
            if (p.SoundSlab)
            {
                Line("Ударный шум · ниже лучше, ориентир Lnw ≤ 60 дБ. " + (p.TestedLn > 0 ? "Данные протокола." :
                    bare.HasValue ? $"Плита {bare:0.#} дБ, снижение покрытия {p.ImpactReduction:0.#} дБ." :
                    "Для основы вне диапазона 150–600 кг/м² или лёгкой плиты введите протокол."), !ln.HasValue || ln > 60);
                Note("Таблица 19 применена для сплошной тяжёлой плиты с линейной интерполяцией. ΔLnw вводите для испытанного рулонного покрытия. Для плавающего пола используйте протокол всей системы.");
            }
            Note("СП 275, п. 9.13 · ориентировочная оценка сплошного сечения. Отделка, упругие связи, щели и косвенная передача звука не моделируются. Утеплитель нельзя просто прибавлять к массе основы. Для фасада требуется отдельный расчёт транспортного шума.");
        }

        internal static string GuideHtml(int tab)
        {
            string[] sections = { "wall", "slab", "glass", "room", "sound", "hive", "flow" };
            using (var stream = typeof(HeatWindow).Assembly.GetManifestResourceStream("Reinforcement.HeatGuide.html"))
            {
                if (stream == null) throw new InvalidDataException("Инструкция отсутствует в сборке.");
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd().Replace("data-start=\"\"", $"data-start=\"{sections[tab]}\"");
            }
        }

        private void OpenGuide(object sender, RoutedEventArgs e)
        {
            try
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Reinforcement", "Heat");
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, $"HeatGuide-{_tab}.html");
                File.WriteAllText(path, GuideHtml(_tab), new UTF8Encoding(false));
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "Не удалось открыть инструкцию");
            }
        }

        private const string Filter = "Расчёт «Тепло» (*.heat.xml)|*.heat.xml|XML (*.xml)|*.xml";
        private void Save(object sender, RoutedEventArgs e)
        {
            if (!Valid()) return;
            var dialog = new SaveFileDialog { Filter = Filter, FileName = "Расчёт.heat.xml" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                using (var buffer = new MemoryStream())
                {
                    new XmlSerializer(typeof(HeatProject)).Serialize(buffer, _p);
                    File.WriteAllBytes(dialog.FileName, buffer.ToArray());
                }
                Status.Text = "Сохранено · " + dialog.FileName;
            }
            catch (Exception error) { MessageBox.Show(this, error.Message, "Не удалось сохранить расчёт"); }
        }

        private void Open(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = Filter };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                HeatProject data;
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1000000 };
                using (var file = File.OpenRead(dialog.FileName))
                using (var reader = XmlReader.Create(file, settings))
                    data = (HeatProject)new XmlSerializer(typeof(HeatProject)).Deserialize(reader);
                if (data == null || data.Wall == null || data.Slab == null ||
                    data.Wall.Count < 1 || data.Slab.Count < 1 || data.Wall.Count > 100 || data.Slab.Count > 100 ||
                    data.Wall.Concat(data.Slab).Any(l => l == null || l.Source == null || l.Name == null) ||
                    data.SoundIndex < 0 || data.SoundIndex >= (data.SoundSlab ? data.Slab : data.Wall).Count ||
                    data.Chambers < 0 || data.Chambers > 3 || data.Gas < 0 || data.Gas > 1 ||
                    data.BeeMass < 0 || data.BeeMass > 4 || data.HiveSlice < 0 || data.HiveSlice > 5 ||
                    !Enum.IsDefined(typeof(HeaterLayout), data.Radiators) ||
                    !Enum.IsDefined(typeof(WindowSide), data.FlowWindows) ||
                    !Enum.IsDefined(typeof(Boundary), data.Boundary))
                    throw new InvalidDataException("Неверная структура расчёта.");
                if (data.UseImportedRoom && data.ImportedRoom == null) throw new InvalidDataException("Нет снимка помещения.");
                data.ImportedRoom?.Validate();
                // Reuse all editor ranges before replacing the current scenario.
                var probe = new HeatWindow();
                try
                {
                    probe._p = data;
                    for (int i = 0; i < Tabs.Children.Count; i++)
                    {
                        probe._tab = i;
                        probe.Build();
                        if (!probe.Valid()) throw new InvalidDataException(probe.Status.Text);
                    }
                }
                finally { probe.Close(); }
                _p = data;
                _notes[0] = _notes[1] = "Загружено из файла. Проверьте свойства и порядок слоёв.";
                if (data.UseImportedRoom)
                {
                    _building = true;
                    _tab = 3;
                    ((RadioButton)Tabs.Children[_tab]).IsChecked = true;
                    _building = false;
                }
                Build();
                Scroll.ScrollToTop();
            }
            catch (Exception error) { MessageBox.Show(this, error.Message, "Не удалось открыть расчёт"); }
        }

        private void CopyReport(object sender, RoutedEventArgs e)
        {
            if (!Valid()) return;
            var p = _p;
            if (_tab >= 5)
            {
                if (_flowText == null) { Status.Text = "Дождитесь завершения расчёта среза."; return; }
                try { Clipboard.SetText(_flowText); Status.Text = "Расчёт среза скопирован."; }
                catch (System.Runtime.InteropServices.ExternalException) { Status.Text = "Буфер обмена занят."; }
                return;
            }
            var g = Physics.Window(p);
            var report = new StringBuilder("Тепло · предварительная оценка\r\n");
            report.AppendLine($"Внутри {p.Inside} °C / {p.Humidity} %, снаружи {p.Outside} °C / {p.OutdoorHumidity} %, ГСОП {p.DegreeDays} °С·сут/год");
            var wall = Physics.Calculate(p, false);
            var slab = Physics.Calculate(p, true);
            foreach (bool floor in new[] { false, true })
            {
                var section = floor ? slab : wall;
                var layers = floor ? p.Slab : p.Wall;
                report.AppendLine(floor ? $"Перекрытие · {(p.Upward ? "вверх" : "вниз")}, за ним {p.SlabTemperature} °C / {(p.SlabOutside ? p.OutdoorHumidity : p.AdjacentHumidity)} %, αн = {slab.AlphaOut}" : "Стена");
                report.AppendLine("Из комнаты\tмм\tλ, Вт/(м·К)\tμ, мг/(м·ч·Па)\tρ, кг/м³\tc, Дж/(кг·К)\tR, м²·К/Вт\tt, °C\tРоса, °C\tИсточник");
                for (int i = 0; i < layers.Count; i++)
                {
                    var l = layers[i];
                    var pt = section.Ends[i];
                    report.AppendLine($"{l.Name}\t{l.Mm}\t{l.Lambda}\t{l.Permeability}\t{l.Density}\t{l.SpecificHeat}\t{l.R:0.000}\t{pt.Temperature:0.0}\t{pt.Dew:0.0}\t{l.Source}");
                }
                report.AppendLine($"R₀ {section.R:0.000} м²·К/Вт, U {section.U:0.000} Вт/(м²·К), q {section.Flux:0.0} Вт/м². Поверхность {section.Surface:0.0} °C, роса {section.Dew:0.0} °C.");
                report.AppendLine("Риск конденсации в слоях · " + (section.RiskLayers.Any() ? string.Join(", ", section.RiskLayers) : "не обнаружен"));
            }
            report.AppendLine($"Окно · камер {p.Chambers}, Ug {g.Ug:0.00}, Uw {g.Uw:0.00} Вт/(м²·К), центр {g.Surface:0.0} °C");
            try
            {
                var b = Physics.Room(p, wall, slab, g);
                AppendRoom(report, b);
                report.AppendLine($"Радиаторы {b.LeftHeat + b.CenterHeat + b.RightHeat:0.#} Вт, другие приборы {p.ExtraWatts:0.#} Вт, тёплый пол {b.FloorHeat:0.#} Вт.");
                report.AppendLine($"Нужно {b.Required:0} Вт, с запасом {b.Design:0} Вт, установлено {b.Available:0} Вт. Оценка за 30 суток {b.Energy:0} кВт·ч.");
            }
            catch (ArgumentException error) { report.AppendLine("Комната · " + error.Message); }
            var sound = new Acoustics(p);
            report.AppendLine($"Акустика · {(p.SoundSlab ? "перекрытие" : "стена")}, основа «{SoundLayers[p.SoundIndex].Name}».");
            report.AppendLine("Rw · " + (sound.Rw.HasValue ? $"{sound.Rw:0.#} дБ" : "нет оценки") +
                (p.TestedRw > 0 ? " по протоколу" : " (только основа)"));
            if (p.SoundSlab) report.AppendLine("Lnw · " + (sound.Ln.HasValue ? $"{sound.Ln:0.#} дБ" : "нет оценки") +
                (p.TestedLn > 0 ? " по протоколу" : $" (ΔLnw {p.ImpactReduction} дБ)"));
            report.AppendLine("Активная вкладка · " + ((RadioButton)Tabs.Children[_tab]).Content);
            foreach (var label in Results.Children.OfType<TextBlock>()) report.AppendLine(label.Text);
            report.AppendLine(Hint);
            try { Clipboard.SetText(report.ToString()); Status.Text = "Отчёт и детали активной вкладки скопированы."; }
            catch (System.Runtime.InteropServices.ExternalException) { Status.Text = "Буфер обмена занят. Повторите копирование."; }
        }
    }
}
