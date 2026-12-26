using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Reinforcement
{
    internal sealed class PlatePressureInput
    {
        private readonly TextBox _box = new TextBox { Height = 26, Width = 120 };
        private readonly CheckBox _toggle = new CheckBox
        {
            Content = "т/м²", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
            ToolTip = "Пересчитать нагрузку в тоннах-силы на квадратный метр. 1 тс/м² = 9,80665 кПа."
        };
        private readonly TextBlock _label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
        private bool _tonnes;
        private bool _formatting;
        private double? _kpa;

        public void Attach(Grid grid, string title, double initialKpa, Action edited, Action unitsChanged)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
            row.Children.Add(_box);
            row.Children.Add(_toggle);
            Grid.SetRow(_label, 1);
            Grid.SetColumn(_label, 2);
            Grid.SetRow(row, 1);
            Grid.SetColumn(row, 3);
            grid.Children.Add(_label);
            grid.Children.Add(row);
            _label.Text = title + ", кПа:";
            _kpa = initialKpa;
            _box.Text = initialKpa.ToString(Ru);
            _box.TextChanged += (s, e) =>
            {
                if (_formatting) return;
                double value;
                _kpa = null;
                if (double.TryParse(_box.Text.Trim().Replace(',', '.'), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out value))
                {
                    double kpa = PlatePressure.ToKpa(value, _tonnes);
                    if (PlateSection.Finite(kpa) && kpa >= 0) _kpa = kpa;
                }
                _toggle.IsEnabled = _kpa.HasValue || string.IsNullOrWhiteSpace(_box.Text);
                edited();
            };
            _toggle.Click += (s, e) =>
            {
                _tonnes = _toggle.IsChecked == true;
                _label.Text = title + ", " + Unit + ":";
                // Не подменяем нагрузку округлённым значением при смене единиц.
                _formatting = true;
                try
                {
                    if (_kpa.HasValue) _box.Text = PlatePressure.FromKpa(_kpa.Value, _tonnes).ToString("G10", Ru);
                }
                finally { _formatting = false; }
                unitsChanged();
            };
        }

        public bool TryGetKpa(out double value)
        {
            value = _kpa.GetValueOrDefault();
            return _kpa.HasValue;
        }

        private string Unit => _tonnes ? "т/м²" : "кПа";

        public string Format(double kpa)
        {
            double value = PlatePressure.FromKpa(kpa, _tonnes);
            return value.ToString(_tonnes ? "0.####" : "0.###", Ru) + " " + Unit;
        }

        public string TypicalFloorHint()
        {
            // Таблицы 4.1 и 4.2 записки 2023-15-КР.Р, расчётные значения для квартир.
            const double floor = 0.117, residential = 0.195;
            double q = PlatePressure.ToKpa(floor + residential, true);
            string example = PlatePressure.FromKpa(q, _tonnes).ToString(_tonnes ? "0.000" : "0.00", Ru);
            return "Пример для квартир типового этажа («Солнечный»): полы + полезная нагрузка ≈ " +
                example + " " + Unit + ". Без веса плиты, стен и перегородок.";
        }
    }

    internal sealed class PlateReport : StackPanel
    {
        private readonly TextBox _spacing = new TextBox { Text = "200", Width = 72, Height = 25 };
        private readonly CheckBox _outerY = new CheckBox { Content = "Y ближе к обеим граням (по умолчанию X)",
            Margin = new Thickness(18, 3, 6, 0) };
        private readonly StackPanel _results = new StackPanel();
        private readonly bool _wall;
        private readonly ComboBox _share = new ComboBox { ItemsSource = new[] { 25, 50, 75, 100 }, SelectedIndex = 1,
            Width = 58, Height = 25, Margin = new Thickness(0,2,12,2) };
        private readonly TextBlock _lap = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        private Func<RebarSurfaceType> _surface;
        private SlabArmResult _active;

        private Func<bool> _useLap;
        private Func<string> _layout;
        private Action _refreshMap;

        public void BindLap(Func<RebarSurfaceType> surface, Action refresh, Func<bool> useLap, Func<string> layout = null)
        {
            _surface = surface;
            _useLap = useLap;
            _layout = layout;
            _share.SelectionChanged += (s,e) => { RefreshLap(); refresh(); };
        }

        public void RefreshMap() => _refreshMap?.Invoke();

        public SlabField DisplayField(string key)
        {
            try
            {
                return PlateRebarLayout.DisplayField(_active, key, _useLap() ? LapSettings() : null, _layout?.Invoke());
            }
            catch (Exception error) when (error is FormatException || error is ArgumentException || error is InvalidOperationException)
            {
                MessageBox.Show(Window.GetWindow(this), error.Message, "Армирование");
                return null;
            }
        }

        public SlabLapSettings LapSettings()
        {
            if (_active == null) return null;
            return new SlabLapSettings
            {
                UseLap = true, Surface = _surface(), Percent = (int)_share.SelectedItem,
                RsMpa = SlabRebarTable.Get(_active.RebarClass).Rs,
                RbtMpa = SlabMaterialTable.Get(_active.ConcreteClass).Rbt
            };
        }

        public void RefreshLap()
        {
            SlabLapSettings settings = LapSettings();
            if (settings == null) return;
            try
            {
                double length = RebarAnchorageCalculator.TensionLap(_active.Diameter,settings.RsMpa,
                    settings.RbtMpa,settings.Surface,settings.Percent);
                _lap.Text = string.Format("Нахлёстка Ø{0} при растяжении, k = 1     {1} мм",_active.Diameter,Math.Ceiling(length));
            }
            catch (ArgumentException) { _lap.Text = "Уточните диаметр для нахлёстки."; }
        }

        public PlateReport(bool wall)
        {
            _wall = wall;
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            row.Children.Add(new TextBlock { Text = "Шаг фона, мм (0 без фона)   ", VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(_spacing);
            row.Children.Add(_outerY);
            Children.Add(row);
            Children.Add(new TextBlock
            {
                Text = "Предварительный изгиб по четырём слоям. Фон задан введённым Ø и шагом. " +
                    "Трещины, продавливание, анкеровка и сочетания не проверяются." +
                    (wall ? " Сжатие оценивается отдельно, без взаимодействия N–M." : ""),
                TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SaddleBrown, Margin = new Thickness(0,0,0,8)
            });

        }

        public UIElement Results => _results;

        public void Watch(Action invalidate, params Control[] controls)
        {
            foreach (var control in controls.Concat(new Control[] { _spacing, _outerY }))
            {
                if (control is TextBox text) text.TextChanged += (s,e) => invalidate();
                if (control is ComboBox combo) combo.SelectionChanged += (s,e) => invalidate();
                if (control is CheckBox check)
                {
                    check.Checked += (s,e) => invalidate();
                    check.Unchecked += (s,e) => invalidate();
                }
            }
        }

        public bool Configure(SlabArmOptions options, out string error)
        {
            error = null;
            if (!double.TryParse(_spacing.Text.Trim().Replace(',', '.'), NumberStyles.Float,
                CultureInfo.InvariantCulture, out double spacing) || !PlateSection.Finite(spacing) || spacing < 0)
            {
                error = "Укажите шаг фоновой сетки в мм или 0.";
                return false;
            }
            options.BackgroundSpacingMm = spacing;
            options.OuterY = _outerY.IsChecked == true;
            return true;
        }

        public void Clear()
        {
            _active = null;
            _refreshMap = null;
            if (_share.Parent is Panel row) row.Children.Clear();
            _results.Children.Clear();
        }

        private static Button ActionButton(string caption, Action action)
        {
            var button = new Button { Content = caption, Padding = new Thickness(10,4,10,4),
                Margin = new Thickness(0,2,8,2), MinWidth = 80 };
            button.Click += (s,e) => action();
            return button;
        }

        public void Show(SlabArmResult result, Action<string> showField)
        {
            Clear();
            var mesh = result.Mesh;
            _results.Children.Add(new TextBlock
            {
                Text = mesh.OpeningInfo, TextWrapping = TextWrapping.Wrap,
                Foreground = mesh.SmallOpenings > 0 || mesh.OpeningInfo.Contains("Проверьте") ? Brushes.Firebrick : Brushes.SlateGray
            });
            var header = new WrapPanel { Margin = new Thickness(0,6,0,4) };
            header.Children.Add(new TextBlock
            {
                Text = string.Format("Арматура, см²/м     Фон {0:F2}     h₀ X / Y   {1:0.#} / {2:0.#} мм      ",
                    result.BackgroundArea/100, result.H0X, result.H0Y),
                VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold
            });
            header.Children.Add(ActionButton("w, мм", () => showField("W")));
            header.Children.Add(ActionButton("M / Mlim, %", () => showField("Limit")));
            header.Children.Add(ActionButton("CSV по КЭ", () => Export(result)));
            _results.Children.Add(header);

            var table = new Grid { Margin = new Thickness(0,0,0,6) };
            string[] headings = { "Слой", "Пик As", "КЭ №", "Пик ΔAs", "Усилить, м²", "Поле As", "Сверх фона" };
            for (int i = 0; i < headings.Length; i++) table.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i <= 4; i++) table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int j = 0; j < headings.Length; j++) Cell(0,j,headings[j]);
            for (int k = 0; k < 4; k++)
            {
                string key = PlateSection.Keys[k];
                double[] values = result.Areas(k);
                int peak = PlateSection.Peak(values);
                double deficient = 0;
                for (int e = 0; e < values.Length; e++)
                    if (values[e] > result.BackgroundArea+1e-6) deficient += mesh.Area(e);
                double extra = Math.Max(0, values[peak] - result.BackgroundArea);
                int row = k+1;
                Cell(row,0,PlateSection.LayerName(k,_wall));
                Cell(row,1,(values[peak]/100).ToString("F2"));
                Cell(row,2,(peak+1).ToString());
                Cell(row,3,(extra/100).ToString("F2"),deficient > 0);
                Cell(row,4,(deficient/1e6).ToString("F2"));
                Put(row,5,ActionButton("As", () => showField(key)));
                Put(row,6,ActionButton("ΔAs", () => showField("Delta"+key)));
            }
            _results.Children.Add(table);
            _active = result;
            // При повторном расчёте создаём строку заново, сохраняя долю стыков.
            var splice = new WrapPanel { Margin = new Thickness(0,0,0,5) };
            splice.Children.Add(new TextBlock { Text = "Стыкуется, %   ", VerticalAlignment = VerticalAlignment.Center });
            splice.Children.Add(_share);
            splice.Children.Add(ActionButton("Анкеровка и нахлёстка…", () =>
            {
                new RebarAnchorageWindow(result.RebarClass,result.ConcreteClass,result.Diameter,
                    (int)_share.SelectedItem,_surface()) { Owner = Window.GetWindow(this) }.ShowDialog();
            }));
            splice.Children.Add(_lap);
            _results.Children.Add(splice);
            RefreshLap();
            _results.Children.Add(new TextBlock { Text = "ΔAs и площадь усиления рассчитаны по ячейкам без запаса на заведение стержней. " +
                "Мозаика сравнивает площади при заданном h₀. При смене Ø пересчитайте сечение.",
                TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0,0,0,6) });
            AddMap(result);

            void Cell(int row, int col, string label, bool warning = false)
            {
                Put(row,col,new TextBlock { Text = label, Padding = new Thickness(8,5,4,5),
                    Background = row == 0 ? Brushes.SlateGray : (row%2 == 0 ? Brushes.AliceBlue : Brushes.White),
                    Foreground = row == 0 ? Brushes.White : (warning ? Brushes.Firebrick : Brushes.MidnightBlue),
                    FontWeight = col == 0 || warning ? FontWeights.SemiBold : FontWeights.Normal });
            }

            void Put(int row, int col, UIElement item)
            {
                Grid.SetRow(item,row);
                Grid.SetColumn(item,col);
                table.Children.Add(item);
            }
        }

        public void AddViewCreation(RevitModelessWindow session, Action<bool> setBusy, Action<string> showError)
        {
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var button = ActionButton("Создать виды армирования", () =>
            {
                var result = _active;
                if (result?.Success != true) return;
                SlabLapSettings lap = _useLap() ? LapSettings() : null;
                string layout = _layout?.Invoke();
                session.Run(uiDoc => SlabReinforcementViews.Create(uiDoc.Document, result, lap, layout),
                    names => status.Text = "Созданы виды\n" + string.Join("\n", names),
                    busy =>
                    {
                        if (busy) status.Text = "Создание четырёх видов…";
                        setBusy(busy);
                    },
                    message =>
                    {
                        status.Text = "Комплект видов не создан.";
                        showError(message);
                    });
            });
            button.ToolTip = "Четыре независимые копии активного плана с изополями, числами и шкалой для X и Y сверху и снизу.";
            row.Children.Add(button);
            row.Children.Add(status);
            _results.Children.Add(row);
        }

        private void AddMap(SlabArmResult r)
        {
            var details = new StackPanel();
            var selector = new ComboBox { Width = 290, Height = 26, HorizontalAlignment = HorizontalAlignment.Left };
            for (int k = 0; k < 8; k++)
                selector.Items.Add((k < 4 ? "As   " : "ΔAs   ") + PlateSection.LayerName(k%4,_wall) + ", см²/м");
            selector.Items.Add("M / Mlim по четырём слоям, %");
            selector.Items.Add("w в центре КЭ, мм");
            details.Children.Add(selector);
            var image = new Image { Height = 300, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0,6,0,0) };
            var info = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            var legend = new SlabLegend();
            var map = new WrapPanel { Margin = new Thickness(0,6,0,6) };
            var plot = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
            image.Margin = new Thickness(0);
            plot.Children.Add(image);
            var cross = new Canvas { IsHitTestVisible = false };
            var marker = new System.Windows.Shapes.Ellipse { Height = 10, Width = 10,
                Stroke = Brushes.White, StrokeThickness = 2, Fill = Brushes.Black };
            cross.Children.Add(marker);
            plot.Children.Add(cross);
            map.Children.Add(plot);
            var probe = new StackPanel { Width = 273, Margin = new Thickness(16,0,0,0) };
            var name = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Brushes.MidnightBlue };
            var local = new TextBlock { Margin = new Thickness(0,6,0,9), LineHeight = 19 };
            var data = new TextBlock { FontFamily = new FontFamily("Consolas"), LineHeight = 21,
                Padding = new Thickness(8), Background = Brushes.AliceBlue };
            probe.Children.Add(name);
            probe.Children.Add(local);
            probe.Children.Add(data);
            probe.Children.Add(new TextBlock { Text = "Наведите курсор на ячейку. Щелчок фиксирует точку, повторный щелчок снимает фиксацию.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,0), Foreground = Brushes.DimGray });
            map.Children.Add(probe);
            details.Children.Add(map);
            details.Children.Add(info);
            details.Children.Add(legend);
            var expander = new Expander { Header = "Карта и проверка КЭ в окне", Content = details,
                Margin = new Thickness(0,3,0,8) };
            _results.Children.Add(expander);
            var m = r.Mesh;
            double width = m.MaxX-m.MinX, height = m.MaxY-m.MinY;
            double scale = Math.Min(528/width,314/height);
            image.Width = width*scale;
            image.Height = height*scale;
            SlabField field = null;
            bool pinned = false;
            int selected = -1;
            selector.SelectionChanged += (s,e) => DrawMap();
            _refreshMap = () => { if (expander.IsExpanded) DrawMap(); };

            void DrawMap()
            {
                int k = selector.SelectedIndex;
                if (k < 0) return;
                string key = k == 8 ? "Limit" : k == 9 ? "W" : (k < 4 ? "" : "Delta") + PlateSection.Keys[k%4];
                var next = DisplayField(key);
                if (next == null) return;
                field = next;
                field.Title = selector.SelectedItem.ToString();
                var colors = field.Colors().Select(c => new SolidColorBrush(Color.FromRgb(c.R,c.G,c.B))).ToArray();
                var drawing = new DrawingGroup();
                using (var dc = drawing.Open())
                {
                    dc.DrawRectangle(Brushes.White,null,new Rect(0,0,width,height));
                    for (int i = 0; i < r.ElementCount; i++)
                    {
                        foreach (var part in PlatePatch.ForCell(m, field, i, field.Band(i)))
                        {
                            Point Project(int j) => new Point(part.Corners[j].X-m.MinX, m.MaxY-part.Corners[j].Y);
                            var shape = new StreamGeometry();
                            using (var context = shape.Open())
                            {
                                context.BeginFigure(Project(0),true,true);
                                for (int j = 1; j < 4; j++) context.LineTo(Project(j),true,false);
                            }
                            var outline = new Pen(Brushes.SlateGray,Math.Min(width,height)/1300);
                            dc.DrawGeometry(colors[part.Band],outline,shape);
                        }
                    }
                }
                drawing.Freeze();
                image.Source = new DrawingImage(drawing);
                legend.Show(field,"Вне сетки нет КЭ. Ось X направлена вправо, Y вверх.");
                int peak = 0;
                for (int i = 1; i < field.Values.Length; i++)
                    if (Math.Abs(field.Values[i]) > Math.Abs(field.Values[peak])) peak = i;
                Inspect(pinned ? selected : peak);
            }
            image.MouseLeftButtonDown += (s,e) =>
            {
                if (selected < 0) return;
                pinned = !pinned;
                Inspect(selected);
            };
            image.MouseMove += (s,e) =>
            {
                if (pinned || field == null) return;
                Point p = e.GetPosition(image);
                double x = m.MinX + width*p.X/image.ActualWidth, y = m.MaxY-height*p.Y/image.ActualHeight;
                for (int i = 0; i < r.ElementCount; i++)
                {
                    bool inside = true;
                    int[] ids = m.Elements[i].Nodes;
                    for (int j = 0; j < 4; j++)
                    {
                        var a = m.Nodes[ids[j]];
                        var b = m.Nodes[ids[(j+1)%4]];
                        if ((b.X-a.X)*(y-a.Y) < (b.Y-a.Y)*(x-a.X)) { inside = false; break; }
                    }
                    if (inside)
                    {
                        Inspect(i);
                        return;
                    }
                }
                selected = -1;
                name.Text = "Нет КЭ";
                local.Text = data.Text = info.Text = "";
                marker.Visibility = Visibility.Hidden;
            };
            expander.Expanded += (s,e) =>
            {
                if (selector.SelectedIndex < 0) selector.SelectedIndex = 0;
                else DrawMap();
            };

            void Inspect(int i)
            {
                selected = i;
                var p = PlateSection.Center(m,i);
                marker.Visibility = Visibility.Visible;
                Canvas.SetLeft(marker,(p.X-m.MinX)*scale-5);
                Canvas.SetTop(marker,(m.MaxY-p.Y)*scale-5);
                name.Text = "КЭ №" + (i+1) + (pinned ? "   •   зафиксирован" : "") +
                    (field.Discrete ? "     " + SlabNumberDisplay.FormatFieldValue(field, i, field.WithLap ? LapSettings() : null)
                                    : string.Format("     {0:F2} {1}",field.Values[i],field.Unit));
                local.Text = string.Format("X {0:0.#}   Y {1:0.#} мм     •     {2:0.###} м²\nw {3:F3} мм      M / Mlim {4:F1}%",
                    p.X,p.Y,m.Area(i)/1e6,r.ElementW[i],r.LimitRatio[i]);
                data.Text = "Слой          As      ΔAs   см²/м";
                for (int j = 0; j < 4; j++)
                {
                    double area = r.Areas(j)[i];
                    data.Text += string.Format("\n{0,-10}{1,6:F2}   {2,6:F2}",PlateSection.LayerName(j,_wall),
                        area/100,Math.Max(0,area-r.BackgroundArea)/100);
                }
                info.Text = string.Format("Mx {0:F2}     My {1:F2}     Mxy {2:F2} кН·м/м",
                    r.Mx[i]/1000,r.My[i]/1000,r.Mxy[i]/1000);
            }
        }

        private void Export(SlabArmResult result)
        {
            try
            {
                var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "Армирование_КЭ.csv" };
                if (dialog.ShowDialog(Window.GetWindow(this)) == true)
                    PlateSection.Export(result,_wall,dialog.FileName);
            }
            catch (Exception error)
            {
                MessageBox.Show(Window.GetWindow(this),error.Message,"Ошибка записи CSV");
            }
        }
    }
}
