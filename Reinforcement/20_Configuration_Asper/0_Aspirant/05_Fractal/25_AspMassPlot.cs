using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Reinforcement.Aspirant
{
    public sealed class AspMassPlot : FrameworkElement
    {
        private static readonly Brush[] Colors =
        {
            Brushes.SteelBlue, Brushes.IndianRed, Brushes.SeaGreen, Brushes.DarkViolet, Brushes.DarkOrange, Brushes.Teal
        };
        private AspCalculation[] _runs = Array.Empty<AspCalculation>();
        private readonly List<(Point Location, string Text)> _hits = new List<(Point, string)>();
        private bool _logarithmic;

        internal bool HasData => _runs.Length != 0;

        internal void SetRuns(AspCalculation[] runs, bool logarithmic)
        {
            _runs = runs;
            _logarithmic = logarithmic;
            ToolTip = null;
            InvalidateVisual();
        }

        internal static string RunLabel(AspCalculation run)
        {
            var settings = AspFractalSettings.FromText(run.Settings);
            return $"{run.Title} · {AspTrussMethods.Get(settings.Solver).Name}";
        }

        protected override void OnRender(DrawingContext draw)
        {
            base.OnRender(draw);
            _hits.Clear();
            draw.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
            if (!HasData || ActualWidth < 270 || ActualHeight < 180)
            {
                Text(draw, !HasData ? "Нет сохранённых точек. Запустите оптимизацию схемы." : "Увеличьте окно для показа графика.",
                    13, Brushes.DimGray, 16, 15);
                return;
            }

            int legendItems = Math.Min(6, _runs.Length);
            int legendColumns = Math.Min(3, Math.Max(1, (int)(ActualWidth / 285)));
            int legendRows = (legendItems + legendColumns - 1) / legendColumns;
            var area = new Rect(80, 32, ActualWidth - 106, ActualHeight - 110 - legendRows * 22);
            if (area.Height < 50) return;

            var points = _runs.SelectMany(run => run.MassHistory).ToArray();
            double endTime = Math.Max(0.001, _runs.Max(run => run.OptimizationSeconds ?? run.MassHistory.Last().Seconds));
            double minMass = points.Min(p => p.MassKg);
            double maxMass = points.Max(p => p.MassKg);
            double padding = Math.Max((maxMass - minMass) * 0.08, Math.Max(0.001, maxMass * 0.012));
            double bottom = Math.Max(0, minMass - padding);
            double top = maxMass + padding;
            var grid = new Pen(Brushes.Gainsboro, 1);
            var axis = new Pen(Brushes.DimGray, 1);
            double extent = TimeCoordinate(endTime);
            Point At(double time, double mass) => new Point(area.Left + area.Width * TimeCoordinate(time) / extent,
                area.Bottom - area.Height * (mass - bottom) / (top - bottom));

            Text(draw, "Масса, кг", 13, Brushes.Black, area.Left, 8);
            foreach (double level in Ticks(bottom, top, 5))
            {
                double y = At(0, level).Y;
                draw.DrawLine(grid, new Point(area.Left, y), new Point(area.Right, y));
                var label = Format(level.ToString("G5", CultureInfo.CurrentCulture), 11, Brushes.DimGray);
                draw.DrawText(label, new Point(area.Left - 8 - label.Width, y - label.Height / 2));
            }

            var times = _logarithmic
                ? new[] { 0d, 0.001, 0.01, 0.1, 1, 10, 60, 300, 1800, 7200, 86400 }.Where(t => t <= endTime)
                : Ticks(0, endTime, 7);
            double lastLabelRight = -1;
            foreach (double seconds in times)
            {
                double x = At(seconds, bottom).X;
                draw.DrawLine(grid, new Point(x, area.Top), new Point(x, area.Bottom));
                var label = Format(seconds.ToString("G5", CultureInfo.CurrentCulture), 11, Brushes.DimGray);
                if (x - label.Width / 2 <= lastLabelRight + 5) continue;
                draw.DrawText(label, new Point(x - label.Width / 2, area.Bottom + 5));
                lastLabelRight = x + label.Width / 2;
            }
            draw.DrawLine(axis, area.TopLeft, area.BottomLeft);
            draw.DrawLine(axis, area.BottomLeft, area.BottomRight);
            Text(draw, "Время, с", 13, Brushes.Black, area.Right - 55, area.Bottom + 23);

            for (int i = 0; i < _runs.Length; i++)
            {
                var run = _runs[i];
                var color = Colors[i % Colors.Length];
                string runLabel = RunLabel(run);
                var pen = new Pen(color, 1.8) { DashStyle = i % 2 == 0 ? DashStyles.Solid : DashStyles.Dash };
                var history = run.MassHistory;
                Point previous = At(history[0].Seconds, history[0].MassKg);
                foreach (var value in history)
                {
                    Point next = At(value.Seconds, value.MassKg);
                    var corner = new Point(next.X, previous.Y);
                    draw.DrawLine(pen, previous, corner);
                    draw.DrawLine(pen, corner, next);
                    draw.DrawEllipse(color, null, next, 2.7, 2.7);
                    previous = next;
                    _hits.Add((next, $"{runLabel}\n{value.Seconds:F4} с · {value.MassKg:F3} кг"));
                }
                var last = history[history.Length - 1];
                if (run.OptimizationSeconds is double duration)
                {
                    Point end = At(duration, last.MassKg);
                    draw.DrawLine(pen, previous, end);
                    if (end.X - previous.X > 4)
                        draw.DrawEllipse(Brushes.White, new Pen(color, 1.4), end, 3, 3);
                    _hits.Add((end, $"{runLabel}\nЗавершение: {duration:F4} с · {last.MassKg:F3} кг"));
                }
                if (i < legendItems)
                {
                    double x = 20 + (ActualWidth - 30) * (i % legendColumns) / legendColumns;
                    double y = area.Bottom + 48 + (i / legendColumns) * 22;
                    draw.DrawLine(pen, new Point(x, y + 8), new Point(x + 17, y + 8));
                    var label = Format(runLabel, 11, Brushes.Black);
                    label.MaxTextWidth = (ActualWidth - 30) / legendColumns - 22;
                    label.Trimming = TextTrimming.CharacterEllipsis;
                    label.MaxLineCount = 1;
                    draw.DrawText(label, new Point(x + 22, y));
                }
            }

            if (_runs.Length > legendItems)
                Text(draw, $"Других серий: {_runs.Length - legendItems}. Отдельный расчёт можно выбрать в списке.",
                    11, Brushes.DimGray, 20, area.Bottom + 48 + legendRows * 22);
        }

        protected override void OnMouseMove(MouseEventArgs args)
        {
            base.OnMouseMove(args);
            Point point = args.GetPosition(this);
            string tip = null;
            double nearest = 64;
            foreach (var hit in _hits)
            {
                double distance = (point - hit.Location).LengthSquared;
                if (distance > nearest) continue;
                nearest = distance;
                tip = hit.Text;
            }
            if (!Equals(ToolTip, tip)) ToolTip = tip;
        }

        private double TimeCoordinate(double seconds) => _logarithmic ? Math.Log10(1 + 1000 * seconds) : seconds;

        private static IEnumerable<double> Ticks(double minimum, double maximum, int target)
        {
            double raw = (maximum - minimum) / target;
            double magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double factor = raw / magnitude;
            double step = magnitude * (factor <= 1 ? 1 : factor <= 2 ? 2 : factor <= 5 ? 5 : 10);
            double first = Math.Ceiling(minimum / step) * step;
            for (int i = 0; i <= 12 && first + i * step <= maximum; i++)
                yield return first + i * step;
        }

        private FormattedText Format(string text, double size, Brush color) =>
            new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"),
                size, color, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        private void Text(DrawingContext draw, string text, double size, Brush color, double x, double y) =>
            draw.DrawText(Format(text, size, color), new Point(x, y));
    }

    public sealed partial class AspFractalWindow
    {
        private void RefreshGraphRuns()
        {
            if (GraphRuns == null) return;
            int previous = GraphRuns.SelectedValue is int number ? number : 0;
            var runs = ChartableRuns();
            GraphRuns.ItemsSource = new[] { new { Number = 0, Label = "Все расчёты" } }
                .Concat(runs.Select(run => new { run.Number, Label = AspMassPlot.RunLabel(run) })).ToArray();
            GraphRuns.SelectedValue = runs.Any(run => run.Number == previous) ? previous : 0;
            RefreshMassPlot();
        }

        private AspCalculation[] ChartableRuns() => _scheme?.Archive.Calculations
            .Where(run => run.MassHistory?.Length > 0).OrderBy(run => run.Number).ToArray() ?? Array.Empty<AspCalculation>();

        private AspCalculation[] VisibleGraphRuns()
        {
            int selected = GraphRuns.SelectedValue is int number ? number : 0;
            return ChartableRuns().Where(run => selected == 0 || run.Number == selected).ToArray();
        }

        private void Graph_Changed(object sender, RoutedEventArgs args) => RefreshMassPlot();

        private void RefreshMassPlot()
        {
            if (MassPlot == null || GraphRuns == null || GraphLog == null || MassPng == null || MassCsv == null) return;
            MassPlot.SetRuns(VisibleGraphRuns(), GraphLog.IsChecked == true);
            UpdateGraphActions();
        }

        private void UpdateGraphActions()
        {
            if (MassPng != null && MassCsv != null)
                MassPng.IsEnabled = MassCsv.IsEnabled = MassPlot?.HasData == true && !_fileBusy;
        }

        private async void ExportMassPng_Click(object sender, RoutedEventArgs args)
        {
            if (!MassPlot.HasData || _fileBusy) return;
            int width = (int)Math.Ceiling(MassPlot.ActualWidth);
            int height = (int)Math.Ceiling(MassPlot.ActualHeight);
            if (width <= 0 || height <= 0) return;
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(MassPlot);
            bitmap.Freeze();
            await ExportFileAsync("График PNG (*.png)|*.png", ".png", "Масса по времени", path =>
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(path)) encoder.Save(stream);
            });
        }

        private async void ExportMassCsv_Click(object sender, RoutedEventArgs args)
        {
            if (_fileBusy) return;
            var runs = VisibleGraphRuns();
            if (runs.Length == 0) return;
            await ExportFileAsync("Таблица CSV (*.csv)|*.csv", ".csv", "Масса по времени", path =>
            {
                using (var writer = new StreamWriter(path, false, new UTF8Encoding(true)))
                {
                    writer.WriteLine("Run;Method;Seconds;MassKg;OptimizationSeconds");
                    foreach (var run in runs)
                    {
                        var method = AspTrussMethods.Get(AspFractalSettings.FromText(run.Settings).Solver);
                        foreach (var point in run.MassHistory)
                            writer.WriteLine(FormattableString.Invariant(
                                $"{run.Number};{method.Name};{point.Seconds:G17};{point.MassKg:G17};{run.OptimizationSeconds:G17}"));
                    }
                }
            });
        }
    }
}

