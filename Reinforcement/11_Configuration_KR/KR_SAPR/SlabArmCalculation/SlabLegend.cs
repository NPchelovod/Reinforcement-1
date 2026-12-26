using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Reinforcement
{
    internal sealed class SlabLegend : StackPanel
    {
        private readonly TextBlock _title = new TextBlock
        {
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 8, 0, 5)
        };
        private readonly UniformGrid _bands = new UniformGrid { Rows = 1 };
        private readonly TextBlock _range = new TextBlock { Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _hint = new TextBlock
        {
            FontSize = 11, Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap
        };

        internal readonly Button PlaceButton = new Button
        {
            Content = "Шкалу разместить на вид", Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(8, 3, 0, 5), Visibility = Visibility.Collapsed, IsEnabled = false,
            ToolTip = "Разместить или обновить шкалу над изополями на активном плане"
        };

        public SlabLegend()
        {
            var header = new DockPanel();
            DockPanel.SetDock(PlaceButton, Dock.Right);
            header.Children.Add(PlaceButton);
            header.Children.Add(_title);
            Children.Add(header);
            Children.Add(_bands);
            Children.Add(_range);
            Children.Add(_hint);
        }

        public void Show(SlabField field, string hint)
        {
            Clear(hint);
            if (field == null) return;
            _title.Text = field.Title;
            var bands = BuildBands(field);
            bool envelope = field.Key == "As200";
            bool customStep = bands.Any(b => b.Layout != null);
            bool area = bands.Any(b => b.Diameter != null);
            double totalArea = field.BandAreasMm2?.Sum() ?? 0;
            _bands.Columns = bands.Length;
            foreach (var band in bands)
            {
                var column = new StackPanel();
                _bands.Children.Add(column);
                column.Children.Add(Label(band.Upper));
                var strip = new Border
                {
                    Background = new SolidColorBrush(band.Color),
                    BorderBrush = Brushes.White, BorderThickness = new Thickness(0.5, 0, 0.5, 0),
                    Height = 21, Margin = new Thickness(0, 3, 0, 3), ToolTip = band.ToolTip
                };
                if (band.Share != null)
                {
                    var share = Label(band.Share, true);
                    share.VerticalAlignment = VerticalAlignment.Center;
                    share.Foreground = band.LightText ? Brushes.White : Brushes.Black;
                    strip.Child = share;
                }
                column.Children.Add(strip);
                if (band.Diameter != null) column.Children.Add(Label(band.Diameter, true));
                if (band.Layout != null) column.Children.Add(Label(band.Layout));
            }

            if (area)
            {
                _range.Text = "Сверху — " + (field.Key.StartsWith("Delta", StringComparison.Ordinal) ? "ΔAs" : "As") +
                    " до указанного значения, " + (envelope ? "см²/200 мм" : "см²/м") +
                    ". Снизу — Ø при шаге 200 мм" + (customStep ? " и выбранный сортамент." : ".");
                if (totalArea > 0)
                    _range.Text += $" Доли площади рассчитаны по {totalArea / 1e6:0.###} м² без проёмов.";
                if (field.WithLap)
                    _hint.Text = "Цвет учитывает продление в обе стороны по оси стержней. Подписи в центре КЭ показывают арматуру и длину нахлёстки в мм.";
                if (field.Discrete && bands.Length > field.RebarOptions.Count)
                    _hint.Text += " Знак ! означает превышение максимального типа.";
            }
            else
                _range.Text = field.ScaleMin.ToString("0.##", CultureInfo.InvariantCulture) + " … " +
                    field.ScaleMax.ToString("0.##", CultureInfo.InvariantCulture) + " " + field.Unit;
        }

        internal sealed class Band
        {
            public Color Color;
            public string Upper;
            public string Share;
            public string Diameter;
            public string Layout;
            public string ToolTip;
            public bool LightText;
        }

        internal static Band[] BuildBands(SlabField field)
        {
            var colors = field.Colors();
            bool envelope = field.Key == "As200";
            bool customStep = field.RebarOptions != null && field.RebarOptions.Any(o => o.SpacingMm != 200);
            bool area = field.Reinforcement || field.Key.StartsWith("Delta", StringComparison.Ordinal);
            double totalArea = field.BandAreasMm2?.Sum() ?? 0;
            var bands = new Band[colors.Length];
            for (int i = 0; i < colors.Length; i++)
            {
                var band = bands[i] = new Band();
                bool overflow = field.Discrete && i >= field.RebarOptions.Count;
                double upper = field.ScaleMin + (field.ScaleMax - field.ScaleMin) * (i + 1) / colors.Length;
                if (field.Discrete && !overflow)
                    upper = field.RebarOptions[i].AreaMm2PerM / (envelope ? 500.0 : 100.0);

                string value = overflow ? ">" + (field.RebarOptions.Last().AreaMm2PerM /
                    (envelope ? 500.0 : 100.0)).ToString("0.##", CultureInfo.InvariantCulture) : upper.ToString("0.##", CultureInfo.InvariantCulture);
                band.Upper = value;
                var color = Color.FromRgb(colors[i].R, colors[i].G, colors[i].B);
                band.Color = color;
                band.ToolTip = field.Discrete ? field.DiscreteLabels[i] : value + " " + field.Unit;
                if (totalArea > 0)
                {
                    double bandArea = field.BandAreasMm2[i];
                    double percent = 100 * bandArea / totalArea;
                    band.Share = FormatShare(percent);
                    double luminance = 0.2126 * color.ScR + 0.7152 * color.ScG + 0.0722 * color.ScB;
                    band.LightText = luminance < 0.18;
                    band.ToolTip += $"\n{bandArea / 1e6:0.###} м² из {totalArea / 1e6:0.###} м² ({percent:0.##}%)";
                    if (!overflow && customStep)
                    {
                        double d = field.RebarOptions[i].DiameterMm;
                        double combined = field.RebarOptions.Select((option, index) =>
                            option.DiameterMm == d ? field.BandAreasMm2[index] : 0).Sum();
                        if (combined > bandArea)
                            band.ToolTip += $"\nВсего Ø{d:0.##} при всех шагах — {100 * combined / totalArea:0.##}%";
                    }
                }

                if (!area) continue;
                string diameter = "!";
                if (!overflow)
                {
                    PlateRebarLayout.TryChooseDiameter(upper * (envelope ? 100 : 20), out double d, out bool aboveMax);
                    diameter = upper <= 0 ? "—" : aboveMax ? ">Ø40" : "Ø" + d.ToString("0");
                }
                band.Diameter = diameter;
                if (customStep) band.Layout = field.DiscreteShortLabels[i];
            }

            return bands;
        }

        private static string FormatShare(double percent)
        {
            if (percent > 0 && percent < 1) return "<1%";
            if (percent > 99.95 && percent < 100 - 1e-9) return ">99%";
            return percent.ToString("0.#", CultureInfo.CurrentCulture) + "%";
        }

        private static TextBlock Label(string text, bool bold = false) => new TextBlock
        {
            Text = text, FontSize = 11, TextAlignment = TextAlignment.Center,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
        };

        public void Clear(string hint)
        {
            PlaceButton.IsEnabled = false;
            _bands.Children.Clear();
            _title.Text = "";
            _range.Text = "";
            _hint.Text = hint ?? "";
        }
    }
}
