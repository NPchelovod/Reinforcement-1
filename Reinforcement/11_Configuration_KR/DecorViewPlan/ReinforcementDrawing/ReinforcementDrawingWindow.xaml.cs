using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Reinforcement
{
    public partial class ReinforcementDrawingWindow : Window
    {
        private readonly RevitModelessWindow _session;
        private readonly Dictionary<TabItem, ReinforcementDrawingCommand.Target> _targets =
            new Dictionary<TabItem, ReinforcementDrawingCommand.Target>();

        internal ReinforcementDrawingCommand.Target CurrentTarget
        {
            get => _targets.TryGetValue((TabItem)PlanModes.SelectedItem, out var target) ? target : null;
            set => _targets[(TabItem)PlanModes.SelectedItem] = value;
        }

        private double _length, _width;
        private List<(double Along, double Across)> _existing;
        private List<(double Start, double End)> _piers, _joins;
        private List<(double Start, double End, string Mark)> _allJoins;
        private List<string> _selectedMarks = new List<string>();
        private string _wallMark;
        private string[] _ignoredMarks;
        internal WallPointLayout PointLayout { get; private set; }

        private List<Point> _outline;
        private List<SlabBarLayout.Bar> _bars;
        private double _minLength;
        private List<Point> _stapleOutline;
        private List<SlabBarLayout.Bar> _distributions;
        private SlabBarLayout.Bar _stapleSample;
        private int _referenceSide;
        private double _stapleMinLength, _stapleStep;
        internal SlabBarLayout StapleLayout { get; private set; }
        internal bool IsStraight => StraightTab.IsSelected;
        internal bool IsStaple => StapleTab.IsSelected;
        internal void SelectStaples() => StapleTab.IsSelected = true;

        internal void SelectStraight() => StraightTab.IsSelected = true;
        internal void SelectPoints() => PointTab.IsSelected = true;
        internal void SelectView(bool section)
        {
            if (section) SectionTab.IsSelected = true;
            else PlanTab.IsSelected = true;
        }

        internal int Copies => IsStaple ? StapleLayout?.Copies ?? 0 :
            IsStraight ? LineLayout?.Copies ?? 0 : PointLayout?.Copies ?? 0;
        internal SlabBarLayout LineLayout { get; private set; }

        internal ReinforcementDrawingWindow(RevitModelessWindow session)
        {
            _session = session;
            InitializeComponent();
            Title = ReinforcementDrawingCommand.Title;
            foreach (var box in new[] { StepBox, SideBox, EndBox, FrameStepBox, FrameOffsetBox, FrameCountBox })
                box.TextChanged += (sender, args) => RefreshLayout();
            JoinBox.Checked += (sender, args) => RefreshLayout();
            JoinBox.Unchecked += (sender, args) => RefreshLayout();
            FrameBox.Checked += (sender, args) => RefreshLayout();
            FrameBox.Unchecked += (sender, args) => RefreshLayout();
            IgnoredMarksBox.TextChanged += (sender, args) => UpdateMarkFilter();
            UpdateMarkFilter();
            EdgeOffset.TextChanged += (sender, args) => RefreshBars();
            StapleOffset.TextChanged += (sender, args) => RefreshStaples();
            StapleTrim.TextChanged += (sender, args) => RefreshStaples();
            foreach (var option in new[] { SkipSide, FlipStaples })
            {
                option.Checked += (sender, args) => RefreshStaples();
                option.Unchecked += (sender, args) => RefreshStaples();
            }
        }

        private void SetBusy(bool busy) => Tabs.IsEnabled = !busy;

        private void Pick_Click(object sender, RoutedEventArgs e) =>
            _session.Run(uiDoc => ReinforcementDrawingCommand.Choose(uiDoc, this), () => { }, SetBusy);

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        internal bool IgnoresWall(string mark) => !string.IsNullOrWhiteSpace(mark) &&
            _ignoredMarks.Any(part => mark.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0);

        internal void SetSelectedMarks(List<string> marks)
        {
            _selectedMarks = marks;
            UpdateMarkFilter();
        }

        private void UpdateMarkFilter()
        {
            _ignoredMarks = IgnoredMarksBox.Text.Split(',', ';')
                .Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            if (_allJoins == null)
            {
                PointInstruction.Text = _selectedMarks.Count > 0 && _selectedMarks.All(IgnoresWall)
                    ? "Выбранные стены исключены по марке. Измените список или выберите другую стену."
                    : "Выберите прямую стену и точечный элемент узла на плане.";
                return;
            }

            _joins = new List<(double Start, double End)>();
            foreach (var j in _allJoins)
            {
                if (IgnoresWall(j.Mark)) continue;
                if (!_joins.Any(p => Math.Abs(p.Start - j.Start) <= 0.1 && Math.Abs(p.End - j.End) <= 0.1))
                    _joins.Add((j.Start, j.End));
            }
            JoinBox.Content = $"Учёт примыкающих стен  ·  найдено {_joins.Count}";
            RefreshLayout();
        }

        internal void SetWall(double length, double width,
            List<(double Along, double Across)> existing, string wall, string sample,
            List<(double Start, double End)> piers, List<(double Start, double End, string Mark)> joins, string mark)
        {
            _length = length;
            _width = width;
            _existing = existing;
            _piers = piers;
            _wallMark = mark;
            _allJoins = joins;
            PointPrompt.Visibility = Visibility.Collapsed;
            PointPanel.Visibility = Visibility.Visible;
            WallText.ToolTip = WallText.Text = string.IsNullOrWhiteSpace(mark) ? wall : $"{mark}  ·  {wall}";
            SampleText.ToolTip = SampleText.Text = sample;
            SizeText.Text = $"Длина участка {length:0.###} мм   ·   Толщина {width:0.###} мм";
            UpdateMarkFilter();
        }

        internal void SetSlab(string floor, string sample, List<Point> outline,
            List<SlabBarLayout.Bar> bars, double minLength)
        {
            _outline = outline;
            _bars = bars;
            _minLength = minLength;
            SlabPrompt.Visibility = Visibility.Collapsed;
            SlabNames.Visibility = SlabPreview.Visibility = Visibility.Visible;
            SlabText.ToolTip = SlabText.Text = floor;
            LineText.ToolTip = LineText.Text = sample;
            RefreshBars();
        }

        private void RefreshBars()
        {
            if (_outline == null) return;
            var error = SlabBarLayout.Calculate(_outline, Read(EdgeOffset), _minLength, _bars, out var layout);
            LineLayout = layout;
            PlaceBars.IsEnabled = layout != null && layout.Copies > 0;
            Perimeter.Children.Clear();
            TotalLength.Text = "";
            LineSummary.Foreground = error == null ? Brushes.DarkSlateGray : Brushes.Firebrick;
            if (error != null)
            {
                LineSummary.Text = error;
                return;
            }

            DrawPerimeter(Perimeter, _outline, layout, false);
            TotalLength.Text = $"Длина всех стержней по контуру — {layout.Bars.Sum(b => b.Length) / 1000:0.###} м";
            LineSummary.Text = $"Сторон {layout.Bars.Count}   ·   Уже на месте {layout.Existing.Count}   ·   Копий {layout.Copies}";
            LineHint.Text = "Бирюзовым показаны новые стержни, серым — уже размещённые. Образец останется на месте.";
        }

        internal void SetStaples(string floor, string sample, List<Point> outline,
            List<SlabBarLayout.Bar> distributions, double minLength, SlabBarLayout.Bar source, double step)
        {
            _stapleOutline = outline;
            _distributions = distributions;
            _stapleMinLength = minLength;
            _stapleSample = source;
            _stapleStep = step;
            _referenceSide = SlabBarLayout.ReferenceSide(outline, source);
            StaplePrompt.Visibility = Visibility.Collapsed;
            StapleNames.Visibility = StaplePreview.Visibility = Visibility.Visible;
            StapleFloor.ToolTip = StapleFloor.Text = floor;
            StapleSample.ToolTip = StapleSample.Text = sample;
            StapleStep.Text = step > 0 ? step.ToString("0.###") : "По образцу";
            SkipSide.IsEnabled = _referenceSide >= 0;
            RefreshStaples();
        }

        private void RefreshStaples()
        {
            if (_stapleOutline == null) return;
            string error = SlabBarLayout.CalculateStaples(_stapleOutline, Read(StapleOffset), Read(StapleTrim),
                _stapleMinLength, _distributions, _stapleSample, _referenceSide,
                SkipSide.IsChecked == true, FlipStaples.IsChecked == true, out var layout);
            StapleLayout = layout;
            PlaceStaples.IsEnabled = layout != null && layout.Copies > 0;
            StapleDiagram.Children.Clear();
            StapleLength.Text = "";
            StapleSummary.Foreground = error == null ? Brushes.DarkSlateGray : Brushes.Firebrick;
            if (error != null)
            {
                StapleSummary.Text = error;
                return;
            }

            DrawPerimeter(StapleDiagram, _stapleOutline, layout, true);
            double added = layout.Bars.Where((bar, i) => !layout.Existing.Contains(i)).Sum(bar => bar.Length);
            StapleLength.Text = $"Длина новых распределений — {added / 1000:0.###} м";
            StapleSummary.Text = $"Сторон {layout.Bars.Count}   ·   Пропущено {layout.Existing.Count}   ·   Новых распределений {layout.Copies}";
            StapleHint.Text = _referenceSide < 0
                ? "Нет параллельной стороны у образца. Линии идут против часовой стрелки, насечки условные."
                : "Ориентация по образцу у ближайшей параллельной стороны. Насечки условные. Серые участки не копируются.";
        }

        private void DrawPerimeter(Canvas canvas, List<Point> outline, SlabBarLayout layout, bool staples)
        {
            var bounds = new Rect(outline[0], outline[0]);
            foreach (Point p in outline) bounds.Union(p);
            double scale = Math.Min((canvas.Width - 16) / bounds.Width, (canvas.Height - 16) / bounds.Height);
            Point Map(Point p) => new Point(
                canvas.Width / 2 + (p.X - bounds.Left - bounds.Width / 2) * scale,
                canvas.Height / 2 - (p.Y - bounds.Top - bounds.Height / 2) * scale);
            canvas.Children.Add(new Polygon
            {
                Points = new PointCollection(outline.Select(Map)), Fill = Brushes.White, Stroke = Brushes.SlateGray
            });
            for (int i = 0; i < layout.Bars.Count; i++)
            {
                var bar = layout.Bars[i];
                Point a = Map(bar.A), b = Map(bar.B);
                bool occupied = layout.Existing.Contains(i);
                Brush ink = occupied ? Brushes.SlateGray : Brushes.Teal;
                canvas.Children.Add(new Line
                {
                    X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, StrokeThickness = 2.4,
                    Stroke = ink
                });
                if (!staples) continue;

                // Насечки условные. Шаг и итоговое количество задаёт семейство Revit.
                Vector axis = Map(outline[(i + 1) % outline.Count]) - Map(outline[i]);
                axis.Normalize();
                Vector tick = new Vector(axis.Y, -axis.X) * (FlipStaples.IsChecked == true && !occupied ? -6 : 6);
                int n = Math.Max(1, (int)((b - a).Length / Math.Max(7, _stapleStep * scale)));
                for (int j = 0; j < n; j++)
                {
                    Point p = a + (b - a) * ((j + 0.5) / n);
                    canvas.Children.Add(new Line
                    {
                        X1 = p.X, Y1 = p.Y, X2 = p.X + tick.X, Y2 = p.Y + tick.Y,
                        Stroke = ink, StrokeThickness = 1.4
                    });
                }
            }
        }

        private static double Read(TextBox box) =>
            double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double value) ? value : double.NaN;

        private void RefreshLayout()
        {
            bool join = JoinBox.IsChecked == true && _joins.Count > 0;
            bool frame = FrameBox.IsChecked == true;
            FrameOptions.Visibility = frame ? Visibility.Visible : Visibility.Collapsed;
            int.TryParse(FrameCountBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int rows);
            double frameStep = Read(FrameStepBox), offset = Read(FrameOffsetBox);
            WallPointLayout layout = null;
            string error = IgnoresWall(_wallMark)
                ? $"Стена с маркой «{_wallMark}» исключена из раскладки."
                : WallPointLayout.Calculate(_length, _width, Read(StepBox), Read(SideBox),
                Read(EndBox), _existing, out layout, frame ? _piers : null, frameStep, offset, rows, join ? _joins : null);
            PointLayout = layout;
            ApplyButton.IsEnabled = layout != null && layout.Copies > 0;
            Diagram.Children.Clear();
            Summary.Foreground = error == null ? Brushes.DarkSlateGray : Brushes.Firebrick;
            if (error != null)
            {
                Summary.Text = error;
                DimensionText.Text = Hint.Text = "";
                return;
            }

            double pitch = frame ? Math.Min(frameStep, layout.Step) : layout.Step;
            if (join)
                foreach (var j in _joins) pitch = Math.Min(pitch, j.End - j.Start - 2 * Read(SideBox));
            DrawRows(layout, pitch);
            if (frame || join)
            {
                string frameInfo = frame ? $"Проёмов {_piers.Count - 1}   ·   " : "";
                string joinInfo = join ? $"Примыканий {_joins.Count}   ·   " : "";
                Summary.Text = $"{frameInfo}{joinInfo}2 ряда по {layout.CountPerRow}   ·   Копий {layout.Copies}";
                DimensionText.Text = frame
                    ? $"Обрамление от {offset:0.###} мм   ·   Шаг {frameStep:0.###} мм   ·   Далее {layout.Step:0.###} мм"
                    : $"Основной шаг {layout.Step:0.###} мм";
                if (join && _joins.Count == 1)
                {
                    double spacing = _joins[0].End - _joins[0].Start - 2 * Read(SideBox);
                    DimensionText.Text += (frame ? "\n" : "   ·   ") + $"В примыкании {spacing:0.###} мм";
                }
                var legend = new List<string> { "Бирюзовый — основной ряд" };
                if (join) legend.Add("синий — примыкание");
                if (frame) legend.Add("оранжевый — обрамление");
                if (layout.Occupied.Count > 0) legend.Add($"серый — уже на месте ({layout.Occupied.Count})");
                Hint.Text = string.Join(", ", legend) + ".";
                return;
            }
            string end = layout.End.ToString("0.###");
            DimensionText.Text = layout.CountPerRow == 1
                ? $"По одной точке в центре ряда  ·  от торцов по {end} мм"
                : $"{end}  +  {layout.CountPerRow - 1} × {layout.Step:0.###}  +  {end} мм";
            Summary.Text = $"2 ряда по {layout.CountPerRow}   ·   От торцов по {end} мм   ·   Копий {layout.Copies}";
            Hint.Text = layout.Occupied.Count == 0
                ? "Отступы отсчитываются до центра точки. Образец останется на месте."
                : $"Занято позиций того же типоразмера — {layout.Occupied.Count}. Они показаны серым.";
        }

        private void DrawRows(WallPointLayout layout, double pitch)
        {
            double w = Diagram.Width - 10, h = Diagram.Height - 10;
            void DrawPier(double start, double end)
            {
                var wall = new Rectangle
                {
                    Width = w * (end - start) / _length, Height = h,
                    Fill = Brushes.White, Stroke = Brushes.SlateGray
                };
                Canvas.SetTop(wall, 5);
                Canvas.SetLeft(wall, 5 + w * start / _length);
                Diagram.Children.Add(wall);
            }
            if (FrameBox.IsChecked == true)
            {
                foreach (var pier in _piers) DrawPier(pier.Start, pier.End);
            }
            else DrawPier(0, _length);

            if (JoinBox.IsChecked == true)
            {
                foreach (var join in _joins)
                {
                    var band = new Rectangle
                    {
                        Width = w * (join.End - join.Start) / _length, Height = h - 2,
                        Fill = Brushes.AliceBlue
                    };
                    Canvas.SetLeft(band, 5 + w * join.Start / _length);
                    Canvas.SetTop(band, 6);
                    Diagram.Children.Add(band);
                }
            }
            double radius = Math.Max(1, Math.Min(4, w * pitch / _length * 0.36));
            // Для плотных рядов на схеме достаточно одной пары точек на пиксель.
            int columns = Math.Min(layout.CountPerRow, (int)w);
            for (int j = 0; j < columns; j++)
            {
                int column = (int)Math.Round(j * (layout.CountPerRow - 1.0) / Math.Max(1, columns - 1));
                for (int row = 0; row < 2; row++)
                {
                    int i = 2 * column + row;
                    var point = layout.Position(i);
                    var dot = new Ellipse
                    {
                        Width = radius * 2, Height = radius * 2,
                        Fill = layout.Occupied.Contains(i) ? Brushes.SlateGray :
                            point.Kind == WallPointLayout.PointKind.Frame ? Brushes.DarkOrange :
                            point.Kind == WallPointLayout.PointKind.Junction ? Brushes.RoyalBlue : Brushes.Teal
                    };
                    Canvas.SetLeft(dot, 5 + w * point.Along / _length - radius);
                    Canvas.SetTop(dot, 5 + h * point.Across / _width - radius);
                    Diagram.Children.Add(dot);
                }
            }
        }

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            if (!PlanTab.IsSelected) return;
            var target = CurrentTarget;
            int copies = Copies;
            if (target == null || copies == 0) return;
            if (copies > 1000 && MessageBox.Show(this,
                $"Создать {copies} копий? Это может занять много времени.", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            _session.Run(uiDoc => target.Apply(uiDoc, this), () => { }, SetBusy);
        }
    }
}
