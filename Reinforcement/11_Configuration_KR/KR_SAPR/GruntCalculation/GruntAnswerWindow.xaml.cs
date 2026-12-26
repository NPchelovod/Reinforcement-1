using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Reinforcement
{
    public partial class GruntAnswerWindow : Window
    {
        private readonly GroundResult _result;
        private static readonly Color[] Palette =
        {
            Color.FromRgb(231,244,251), Color.FromRgb(141,214,216),
            Color.FromRgb(253,228,142), Color.FromRgb(251,164,99), Color.FromRgb(246,111,91)
        };

        public GruntAnswerWindow(GruntCalculationWindow owner, GroundResult result)
        {
            InitializeComponent();
            Owner = owner;
            _result = result;
            TitleText.Text = result.Total.HasValue
                ? $"Осадка {result.Total:F2} мм     /     грунт {result.Soil:F2}   +   продавливание {result.Punching:F2}   +   ствол {result.Shortening:F2} мм"
                : $"Осадка условного фундамента {result.Soil:F2} мм";
            Summary.Text = $"Hс = {result.Depth:F3} м     •     интервалов {result.Rows.Count}\n" + result.Summary;
            Notes.Text = string.Join("  ",result.Notes);
            var ramp = new LinearGradientBrush { StartPoint = new Point(0,0), EndPoint = new Point(1,0) };
            for (int i = 0; i < Palette.Length; i++)
                ramp.GradientStops.Add(new GradientStop(Palette[i],(double)i/(Palette.Length-1)));
            Ramp.Background = ramp;
            var rows = result.Rows;
            double max = rows.Max(x => x.Increment);
            foreach (var row in rows) row.Color = Heat(row.Increment,max).ToString();
            Steps.ItemsSource = rows;
            Totals.ItemsSource = rows.GroupBy(x => x.NumLayer).Select(g => new
            {
                Number = g.Key, Top = g.First().ZAbs + g.First().Thickness, Bottom = g.Last().ZAbs,
                Thickness = g.Sum(x => x.Thickness), E = g.First().Mpa, Sum = g.Sum(x => x.Increment),
                Share = result.Soil > 0 ? 100*g.Sum(x => x.Increment)/result.Soil : 0
            }).ToList();
            Steps.SelectionChanged += (s,e) => Draw();
            Mode.SelectionChanged += (s,e) => Draw();
            Labels.SizeChanged += (s,e) => Draw();
            Steps.SelectedItem = rows.OrderByDescending(x => x.Intensity).First();
            Loaded += (s,e) => { Steps.ScrollIntoView(Steps.SelectedItem); Draw(); };
        }

        private static Color Heat(double value, double max)
        {
            double t = max <= 0 ? 0 : Math.Min(1,Math.Max(0,value/max))*(Palette.Length-1);
            int i = Math.Min(Palette.Length-2,(int)t);
            byte Mix(byte a, byte b) => (byte)Math.Round(a+(b-a)*(t-i));
            var l = Palette[i];
            var r = Palette[i+1];
            return Color.FromRgb(Mix(l.R,r.R),Mix(l.G,r.G),Mix(l.B,r.B));
        }

        private double Metric(DataLayer row)
        {
            return Mode.SelectedIndex == 2 ? row.SettlementMm : Mode.SelectedIndex == 1 ? row.Increment : row.Intensity;
        }

        private const int Pad = 12;
        private void Draw()
        {
            double width = Labels.ActualWidth, height = Labels.ActualHeight;
            if (height < 50 || width < 120) return;
            var rows = _result.Rows;
            double max = rows.Max(Metric);
            Peak.Text = max.ToString("0.#####");
            Labels.Children.Clear();
            double Y(double z) => Pad + z*(height-2*Pad)/_result.Depth;
            void TextAt(string text, double x, double y, Brush brush)
            {
                var label = new TextBlock { Text = text, Foreground = brush, FontSize = 11,
                    Background = new SolidColorBrush(Color.FromArgb(215,255,255,255)) };
                Canvas.SetLeft(label,x);
                Canvas.SetTop(label,y-8);
                Labels.Children.Add(label);
            }
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawRectangle(Brushes.White,null,new Rect(0,0,width,height));
                var rule = new Pen(Brushes.SlateGray,1);
                int divisions = Math.Max(2,Math.Min(8,(int)(height/55)));
                for (int i = 0; i <= divisions; i++)
                {
                    double z = i*_result.Depth/divisions;
                    TextAt(z.ToString("0.##")+" м",0,Y(z),Brushes.SlateGray);
                    dc.DrawLine(rule,new Point(50,Y(z)),new Point(57,Y(z)));
                }
                int last = 0;
                double lastLabel = -20;
                foreach (var row in rows)
                {
                    double y = Y(row.ZRelative-row.Thickness), h = Y(row.ZRelative)-y;
                    dc.DrawRectangle(new SolidColorBrush(Heat(Metric(row),max)),null,new Rect(58,y,110,h+0.2));
                    if (last != row.NumLayer || h > 5)
                        dc.DrawLine(last != row.NumLayer ? rule : new Pen(Brushes.White,0.6),
                            new Point(58,y),new Point(168,y));
                    if (last != row.NumLayer && y-lastLabel > 16)
                    {
                        TextAt("Слой "+row.NumLayer,172,y+8,Brushes.DarkSlateGray);
                        lastLabel = y;
                    }
                    last = row.NumLayer;
                }
                if (_result.WaterDepth >= 0 && _result.WaterDepth <= _result.Depth)
                {
                    double y = Y(_result.WaterDepth.Value);
                    dc.DrawLine(new Pen(Brushes.RoyalBlue,2),new Point(56,y),new Point(170,y));
                    TextAt("УГВ",130,y,Brushes.RoyalBlue);
                }
                if (Steps.SelectedItem is DataLayer item)
                {
                    double y = Y(item.ZRelative-item.Thickness);
                    dc.DrawRectangle(null,new Pen(Brushes.MidnightBlue,1.5),
                        new Rect(57,y,112,Math.Max(2,Y(item.ZRelative)-y)));
                    Probe.Text = $"Слой {item.NumLayer}     •     z = {item.ZRelative:F3} м\nΔs = {item.Increment:F5} мм     Σs = {item.SettlementMm:F2} мм\nΔs/h = {item.Intensity:F3} мм/м     u = {item.Pore:F1} кПа";
                }
            }
            group.Freeze();
            Chart.Source = new DrawingImage(group);
        }

        private void Chart_Click(object sender,MouseButtonEventArgs e)
        {
            if (Chart.ActualHeight <= 2*Pad) return;
            double z = (e.GetPosition(Chart).Y-Pad)*_result.Depth/(Chart.ActualHeight-2*Pad);
            if (z < 0 || z > _result.Depth) return;
            Tables.SelectedIndex = 0;
            Steps.SelectedItem = _result.Rows.FirstOrDefault(x => x.ZRelative >= z) ?? _result.Rows.Last();
            Steps.ScrollIntoView(Steps.SelectedItem);
        }

        internal static void Export(GroundResult result,string path)
        {
            var ru = CultureInfo.GetCultureInfo("ru-RU");
            using (var writer = new StreamWriter(path,false,new UTF8Encoding(true)))
            {
                writer.WriteLine("Предварительная оценка осадки свайного поля");
                writer.WriteLine(result.InputSummary);
                writer.WriteLine(result.Summary);
                foreach (string note in result.Notes) writer.WriteLine(note);
                writer.WriteLine(string.Format(ru,"Hс м;{0:F5};Грунт мм;{1:F5}",result.Depth,result.Soil));
                if (result.Total.HasValue)
                    writer.WriteLine(string.Format(ru,"Продавливание мм;{0:F5};Ствол мм;{1:F5};Сумма мм;{2:F5}",
                        result.Punching,result.Shortening,result.Total));
                writer.WriteLine("Исходный разрез");
                writer.WriteLine("Слой;Кровля м;ρ т/м³;E МПа;ρнас т/м³;Eₑ МПа");
                foreach (var layer in result.Profile)
                    writer.WriteLine(string.Format(ru,"{0};{1};{2};{3};{4};{5}",layer.LayerNumber,layer.OtmTop,
                        layer.Density,layer.Elasticity,layer.Saturated,layer.Reload));
                if (!string.IsNullOrEmpty(result.Measurements))
                {
                    writer.WriteLine("Отметка замера м;u кПа");
                    writer.WriteLine(result.Measurements);
                }
                writer.WriteLine("Расчётные интервалы");
                writer.WriteLine("Слой;z м;Отметка низа м;h м;ρ т/м³;E МПа;Eₑ МПа;α;Σγh кПа;u кПа;σ′zg кПа;σzp кПа;σzy кПа;σ′zu кПа;Δs₁ мм;Δs₂ мм;Δs мм;Σs мм;Δs/h мм/м");
                foreach (var row in result.Rows)
                    writer.WriteLine(string.Join(";",new double[] { row.NumLayer,row.ZRelative,row.ZAbs,row.Thickness,
                        row.Density,row.Mpa,row.Reload,row.A,row.Total,row.Pore,row.Effective,row.Applied,row.Excavated,
                        row.Initial,row.PrimaryMm,row.SecondaryMm,row.Increment,row.SettlementMm,row.Intensity }
                        .Select(v => v.ToString("0.########",ru))));
            }
        }

        private void Export_Click(object sender,RoutedEventArgs e)
        {
            try
            {
                var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "Осадка_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".csv" };
                if (dialog.ShowDialog(this) == true) Export(_result,dialog.FileName);
            }
            catch (Exception error) { MessageBox.Show(this,error.Message,"Ошибка сохранения CSV"); }
        }

        private void Close_Click(object sender,RoutedEventArgs e) => Close();
    }
}
