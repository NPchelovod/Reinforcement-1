using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Reinforcement
{
    internal sealed class LoadReferencePanel : ScrollViewer
    {
        private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
        private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(22, 64, 88));
        private static readonly Brush Tint = new SolidColorBrush(Color.FromRgb(233, 244, 248));
        private readonly StackPanel _page = new StackPanel { Margin = new Thickness(16) };
        private readonly CheckBox _tonnes = new CheckBox { Content = "Итоги в т/м²", VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _normalHeader = Caption("");
        private readonly TextBlock _designHeader = Caption("");
        private readonly TextBlock _normal = Caption("", 17);
        private readonly TextBlock _design = Caption("", 17);
        private readonly TextBlock _extra = Caption("", 14);
        private readonly TextBlock _transfer = Note("");
        private readonly TextBlock _partitionInfo = Note("");
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly Entry _slab;
        private readonly Entry _partition;
        private bool _restoring;

        private sealed class Entry
        {
            public CheckBox Include;
            public StackPanel Inputs;
            public TextBox[] Fields;
            public TextBox Factor;
            public TextBlock Normal, Design;
            public Func<double[], double> Pressure;
            public Action Reset;
        }

        public LoadReferencePanel()
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            Content = _page;
            var top = new DockPanel();
            var reset = new Button { Content = "Восстановить всё", Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(18, 0, 0, 0), ToolTip = "Вернуть все строки к исходному примеру" };
            reset.Click += (s, e) => Restore(_entries);
            _tonnes.Click += (s, e) => Calculate();
            DockPanel.SetDock(reset, Dock.Right);
            DockPanel.SetDock(_tonnes, Dock.Right);
            top.Children.Add(reset);
            top.Children.Add(_tonnes);
            top.Children.Add(Caption("Нагрузки на перекрытие", 19));
            _page.Children.Add(top);
            _page.Children.Add(Note("Отметьте нужные строки и измените значения. Расчётная нагрузка равна нормативной, умноженной на γf. " +
                "Изменения действуют до закрытия окна и не меняют расчёты на других вкладках."));

            var head = Line(Tint);
            Put(head, 0, Caption("Состав нагрузки"));
            Put(head, 1, Caption("Исходные данные"));
            Put(head, 2, Caption("γf"));
            Put(head, 3, _normalHeader);
            Put(head, 4, _designHeader);
            _slab = Add("Плита ЖБ", true, 1.1, a => a[0] / 1000 * a[1],
                ("Толщина, мм", 200), ("Вес, кН/м³", 25));
            Add("Стяжка пола", true, 1.3, a => LoadReference.Layer(a[0], a[1]),
                ("Толщина, мм", 50), ("Плотность, кг/м³", 1800));
            Add("Покрытие пола", false, 1.3, a => LoadReference.Layer(a[0], a[1]),
                ("Толщина, мм", 10), ("Плотность, кг/м³", 2000));
            _partition = Add("Перегородки", false, 1.2,
                a => LoadReference.Spread(LoadReference.PartitionLine(a[0], a[1], a[2]), a[3], a[4]),
                ("Толщ., мм", 120), ("кг/м³", 1800), ("Выс., м", 2.8), ("Длина, м", 10), ("Пл., м²", 100));
            _partition.Inputs.ToolTip = "Общая длина перегородок и площадь участка перекрытия, на который распределяется их вес. " +
                "Проёмы и отделка автоматически не учитываются.";
            Add("Полезная нагрузка", true, 1.3, a => LoadReference.Surface(a[0]), ("Нагрузка, кгс/м²", 150));
            Add("Прочая нагрузка", false, 1, a => LoadReference.Surface(a[0]), ("Нагрузка, кгс/м²", 0));
            var total = Line(Tint);
            Put(total, 0, Caption("Всего", 16));
            Put(total, 3, _normal);
            Put(total, 4, _design);
            _extra.Margin = new Thickness(8, 12, 0, 0);
            _page.Children.Add(_extra);
            _page.Children.Add(_transfer);
            _page.Children.Add(_partitionInfo);
            _page.Children.Add(Caption("Как читать результат", 14));
            _page.Children.Add(Note("В примере использованы данные квартир «Солнечного» из таблиц 4.1 и 4.2. " +
                "Для коридоров в этой записке принято 300 кгс/м² с γf = 1,2. Для другой зоны замените значение и коэффициент полезной нагрузки. " +
                "Покрытие пола и размеры перегородок приведены для примера."));
            _page.Children.Add(Note("Для перегородок погонный вес умножается на длину и делится на площадь. " +
                "Это средняя нагрузка по участку. Она не воспроизводит местные усилия от стен. " +
                "Сумма показана при полном действии выбранных нагрузок без коэффициентов сочетаний и построения РСУ."));
            Calculate();
        }

        private static TextBlock Caption(string text, double size = 12) => new TextBlock
        {
            Text = text, Foreground = Ink, FontWeight = FontWeights.SemiBold, FontSize = size,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        };

        private static TextBlock Note(string text) => new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 6, 0, 10)
        };

        private Grid Line(Brush color)
        {
            var grid = new Grid { Background = color, MinHeight = 44 };
            foreach (var width in new[] { 166, 0, 64, 108, 108, 76 })
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width)
                });
            _page.Children.Add(grid);
            return grid;
        }

        private static void Put(Grid grid, int col, FrameworkElement item)
        {
            Grid.SetColumn(item, col);
            item.Margin = new Thickness(6, 4, 6, 4);
            item.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(item);
        }

        private TextBox Number(double value)
        {
            var box = new TextBox { Text = value.ToString(Ru), MinWidth = 48, Height = 25,
                VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(4, 0, 2, 0) };
            box.TextChanged += (s, e) => Calculate();
            return box;
        }

        private Entry Add(string name, bool include, double factor, Func<double[], double> pressure,
            params (string title, double value)[] data)
        {
            var row = new Entry
            {
                Include = new CheckBox { Content = name, IsChecked = include },
                Factor = Number(factor), Normal = Caption(""), Design = Caption(""),
                Fields = data.Select(x => Number(x.value)).ToArray(),
                Inputs = new StackPanel(), Pressure = pressure
            };
            row.Include.Click += (s, e) => Calculate();
            var flow = new WrapPanel();
            for (int i = 0; i < data.Length; i++)
            {
                var group = new StackPanel { Margin = new Thickness(0, 1, 8, 2) };
                group.Children.Add(new TextBlock { Text = data[i].title, FontSize = 11, Foreground = Brushes.DimGray });
                group.Children.Add(row.Fields[i]);
                flow.Children.Add(group);
            }
            row.Inputs.Children.Add(flow);
            row.Reset = () =>
            {
                row.Include.IsChecked = include;
                row.Factor.Text = factor.ToString(Ru);
                for (int i = 0; i < data.Length; i++) row.Fields[i].Text = data[i].value.ToString(Ru);
            };
            var reset = new Button { Content = "Сброс", ToolTip = "Восстановить строку «" + name + "»", Height = 25 };
            reset.Click += (s, e) => Restore(new[] { row });
            var grid = Line(_entries.Count % 2 == 0 ? Brushes.White : Brushes.WhiteSmoke);
            Put(grid, 0, row.Include);
            Put(grid, 1, row.Inputs);
            Put(grid, 2, row.Factor);
            Put(grid, 3, row.Normal);
            Put(grid, 4, row.Design);
            Put(grid, 5, reset);
            _entries.Add(row);
            return row;
        }

        private void Restore(IEnumerable<Entry> entries)
        {
            _restoring = true;
            try { foreach (var row in entries) row.Reset(); }
            finally { _restoring = false; }
            Calculate();
        }

        private static bool Read(TextBox box, bool positive, out double value)
        {
            bool ok = double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out value) && PlateSection.Finite(value) && (positive ? value > 0 : value >= 0);
            box.Background = ok ? Brushes.White : Brushes.MistyRose;
            box.ToolTip = ok ? null : (positive ? "Введите число больше нуля" : "Введите неотрицательное число");
            return ok;
        }

        private string Format(double kpa) =>
            PlatePressure.FromKpa(kpa, _tonnes.IsChecked == true).ToString(_tonnes.IsChecked == true ? "0.####" : "0.###", Ru);

        private void Calculate()
        {
            if (_restoring) return;
            string unit = _tonnes.IsChecked == true ? "т/м²" : "кПа";
            _normalHeader.Text = "Нормативная\n" + unit;
            _designHeader.Text = "Расчётная\n" + unit;
            double normal = 0, design = 0, slab = 0, solver = 0;
            bool valid = true;
            _partitionInfo.Visibility = Visibility.Collapsed;
            foreach (var row in _entries)
            {
                bool active = row.Include.IsChecked == true;
                row.Inputs.IsEnabled = row.Factor.IsEnabled = active;
                row.Normal.Text = row.Design.Text = "—";
                if (!active) continue;
                var a = new double[row.Fields.Length];
                double factor;
                bool ok = Read(row.Factor, true, out factor);
                for (int i = 0; i < a.Length; i++)
                    ok &= Read(row.Fields[i], row == _slab || (row == _partition && i == 4), out a[i]);
                double q = ok ? row.Pressure(a) : double.NaN;
                if (!PlateSection.Finite(q) || !PlateSection.Finite(q * factor))
                {
                    valid = false;
                    continue;
                }
                if (row == _slab)
                {
                    slab = q * factor;
                    solver = LoadReference.SolverWeight(a[0]);
                }
                if (row == _partition)
                {
                    double line = LoadReference.PartitionLine(a[0], a[1], a[2]);
                    _partitionInfo.Text = "Перегородки, нормативная нагрузка   " + line.ToString("0.###", Ru) +
                        " кН/м × " + a[3].ToString(Ru) + " м / " + a[4].ToString(Ru) + " м² = " + Format(q) + " " + unit;
                    _partitionInfo.Visibility = Visibility.Visible;
                }
                row.Normal.Text = Format(q);
                row.Design.Text = Format(q * factor);
                normal += q;
                design += q * factor;
            }
            if (!valid || !PlateSection.Finite(normal) || !PlateSection.Finite(design))
            {
                _normal.Text = _design.Text = "—";
                _extra.Text = "Проверьте исходные данные выделенных строк.";
                _transfer.Text = "";
                return;
            }
            _normal.Text = Format(normal);
            _design.Text = Format(design);
            _extra.Text = "Расчётная нагрузка без плиты    " + Format(design - slab) + " " + unit;
            _transfer.Text = "Для вкладки «Перекрытие» при выключенном собственном весе q = " + Format(design) + " " + unit + ".";
            if (_slab.Include.IsChecked == true && design >= solver)
                _transfer.Text += " При включённом весе и той же толщине q = " + Format(design - solver) +
                    " " + unit + ". Решатель сам добавит " + Format(solver) + " " + unit + " (25 кН/м³ × толщину в метрах).";
        }
    }
}
