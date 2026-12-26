using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Reinforcement
{
    /// <summary>
    /// Шкала поля: подписи над цветной полосой, сама полоса и расшифровка под ней.
    /// Для мозаики арматуры над квадратами выводятся шаг и диаметр (s200d12),
    /// для непрерывного изополя — значения на границах цветовых диапазонов и единица измерения.
    /// </summary>
    internal sealed class SlabLegend : StackPanel
    {
        private const int MaxBands = 11;
        private const double LegendWidth = 462.0;

        private readonly TextBlock _title = new TextBlock
        {
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 8, 0, 2)
        };
        private readonly TextBlock _range = new TextBlock
        {
            Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        private readonly TextBlock _hint = new TextBlock
        {
            FontSize = 11,
            Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 2, 0, 0)
        };
        private readonly UniformGrid _labelsGrid = new UniformGrid
        {
            Columns = MaxBands,
            Height = 30,
            Width = LegendWidth,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        private readonly UniformGrid _colorsGrid = new UniformGrid
        {
            Columns = MaxBands,
            Height = 24,
            Width = LegendWidth,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        private readonly TextBlock[] _labels = new TextBlock[MaxBands];
        private readonly Border[] _borders = new Border[MaxBands];

        public SlabLegend()
        {
            Orientation = Orientation.Vertical;

            for (int i = 0; i < MaxBands; i++)
            {
                var label = new TextBlock
                {
                    FontSize = 9,
                    TextAlignment = TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(1, 0, 1, 0)
                };
                _labels[i] = label;
                _labelsGrid.Children.Add(label);

                var border = new Border
                {
                    Background = Brushes.LightGray,
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0.5)
                };
                _borders[i] = border;
                _colorsGrid.Children.Add(border);
            }

            Children.Add(_title);
            Children.Add(_labelsGrid);
            Children.Add(_colorsGrid);
            Children.Add(_range);
            Children.Add(_hint);
        }

        public void Show(SlabField field, string hint)
        {
            if (field == null)
            {
                Clear(hint);
                return;
            }

            _labelsGrid.Visibility = Visibility.Visible;
            var labels = new string[MaxBands];
            SlabRgb[] colors;
            bool discrete = field.Discrete && field.DiscreteColors != null && field.DiscreteColors.Count > 0;
            if (discrete)
            {
                colors = field.DiscreteColors.ToArray();
                for (int i = 0; i < colors.Length && i < MaxBands; i++)
                {
                    if (field.DiscreteShortLabels != null && i < field.DiscreteShortLabels.Count)
                        labels[i] = field.DiscreteShortLabels[i];
                    else if (field.DiscreteLabels != null && i < field.DiscreteLabels.Count)
                        labels[i] = field.DiscreteLabels[i];
                }
            }
            else
            {
                colors = SlabPalette.GetColors(field.Diverging, 10);
                double range = field.ScaleMax - field.ScaleMin;
                if (double.IsNaN(range) || double.IsInfinity(range) || range <= 1e-12) range = 1.0;
                for (int i = 0; i < colors.Length && i < MaxBands - 1; i++)
                {
                    double value = field.ScaleMin + range * (i + 1) / colors.Length;
                    labels[i] = value.ToString("0.##", CultureInfo.InvariantCulture);
                }
                labels[colors.Length < MaxBands - 1 ? colors.Length : MaxBands - 1] = field.Unit ?? "";
            }

            for (int i = 0; i < MaxBands; i++)
            {
                if (i < colors.Length)
                {
                    SlabRgb color = colors[i];
                    _borders[i].Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
                    _borders[i].ToolTip = labels[i];
                }
                else
                {
                    _borders[i].Background = Brushes.LightGray;
                    _borders[i].ToolTip = null;
                }
                _labels[i].Text = labels[i] ?? "";
            }

            _title.Text = field.Title ?? "";
            if (discrete && field.DiscreteLabels != null)
            {
                _range.Text = string.Join("\n", field.DiscreteLabels);
            }
            else
            {
                _range.Text = field.ScaleMin.ToString("0.##", CultureInfo.InvariantCulture) + " … " +
                              field.ScaleMax.ToString("0.##", CultureInfo.InvariantCulture) + " " + field.Unit;
            }
            _hint.Text = hint ?? "";
        }

        public void Clear(string hint)
        {
            _labelsGrid.Visibility = Visibility.Collapsed;
            for (int i = 0; i < MaxBands; i++)
            {
                _borders[i].Background = Brushes.LightGray;
                _borders[i].ToolTip = null;
                _labels[i].Text = "";
            }
            _title.Text = "";
            _range.Text = "";
            _hint.Text = hint ?? "";
        }
    }
}
