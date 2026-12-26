using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Reinforcement
{
    public partial class GruntSoilWindow : Window
    {
        private readonly double _earth;
        private readonly string _bottom;
        private List<EditRow> _rows;
        internal List<SoilLayer> Accepted { get; private set; }

        // Редактирование строк изолировано от расчётного разреза до нажатия «Применить».
        private sealed class EditRow
        {
            public int Index { get; set; }
            public string Top { get; set; }
            public string Density { get; set; }
            public string Primary { get; set; }
            public string Reload { get; set; }
            public string Sat { get; set; }
            public string Height { get; set; }

            public EditRow(SoilLayer layer)
            {
                Top = layer.OtmTop.ToString();
                Density = layer.Density.ToString();
                Primary = layer.Elasticity.ToString();
                Sat = layer.Saturated.ToString();
                Reload = layer.Reload.ToString();
            }

            public SoilLayer Read(int i)
            {
                string prefix = "Строка " + (i+1) + ", ";
                return new SoilLayer(i+1,GroundInput.Number(Density,prefix+"ρ",true),
                    GroundInput.Number(Primary,prefix+"E",true),GroundInput.Number(Top,prefix+"кровля"))
                {
                    Saturated = GroundInput.Optional(Sat,prefix+"ρнас",true),
                    Reload = GroundInput.Optional(Reload,prefix+"Eₑ",true)
                };
            }
        }

        internal GruntSoilWindow(GruntCalculationWindow owner,double earth,List<SoilLayer> layers)
        {
            Owner = owner;
            InitializeComponent();
            _earth = earth;
            _bottom = owner.Borehole.Text;
            Guide.Text = $"Отметка земли {earth:0.###} м. Первая кровля совпадает с землёй. Добавление задаёт мощность последнего слоя и копирует свойства в следующий. Кнопка «Проверить» сортирует строки и обновляет мощности.";
            ShowRows(layers.Count == 0 ? new List<SoilLayer> { owner.SingleLayer(earth) } : layers);

        }

        private void ShowRows(List<SoilLayer> layers)
        {
            double? bottom = GroundInput.Optional(_bottom,"Забой");
            _rows = layers.Select(x => new EditRow(x)).ToList();
            for (int i = 0; i < layers.Count; i++)
            {
                _rows[i].Index = i+1;
                double? next = i+1 < layers.Count ? layers[i+1].OtmTop : bottom;
                _rows[i].Height = next.HasValue ? (layers[i].OtmTop-next.Value).ToString("0.###") : "до Hс";
            }
            SoilLayersGrid.ItemsSource = _rows;
        }

        private List<SoilLayer> Read()
        {
            SoilLayersGrid.CommitEdit(DataGridEditingUnit.Cell,true);
            SoilLayersGrid.CommitEdit(DataGridEditingUnit.Row,true);
            return GroundInput.Profile(_rows.Select((row,i) => row.Read(i)),_earth);
        }

        private void TryAction(Action action)
        {
            try { Info.Text = ""; action(); }
            catch (Exception error) { Info.Text = error.Message; }
        }

        private void Insert(bool split)
        {
            var selected = SoilLayersGrid.SelectedItem as EditRow;
            if (split && selected == null) throw new ArgumentException("Выберите слой для разделения.");
            double h = GroundInput.Number(ThicknessBox.Text,"Мощность",true);
            var layers = Read();
            var source = split ? layers.Single(l => l.OtmTop == GroundInput.Number(selected.Top,"Кровля")) : layers.Last();
            var add = source.Copy();
            add.OtmTop -= h;
            double? lower = source.LayerNumber == layers.Count ? GroundInput.Optional(_bottom,"Забой") :
                layers[source.LayerNumber].OtmTop;
            if (add.OtmTop <= lower) throw new ArgumentException("Новая кровля должна быть выше подошвы выбранного слоя.");
            layers.Add(add);
            ShowRows(GroundInput.Profile(layers,_earth));
            var inserted = _rows[source.LayerNumber];
            SoilLayersGrid.SelectedItem = inserted;
            SoilLayersGrid.ScrollIntoView(inserted);
        }

        private void Check_Click(object sender,RoutedEventArgs e) => TryAction(() => ShowRows(Read()));

        private void Add_Click(object sender,RoutedEventArgs e) => TryAction(() => Insert(false));
        private void Split_Click(object sender,RoutedEventArgs e) => TryAction(() => Insert(true));

        private void Delete_Click(object sender,RoutedEventArgs e) => TryAction(() =>
        {
            int i = SoilLayersGrid.SelectedIndex;
            if (i < 0 || _rows.Count == 1) throw new ArgumentException("Выберите строку. Для удаления всего разреза верните однородный грунт.");
            var remaining = _rows.Where((row,index) => index != i).Select((row,index) => row.Read(index)).ToList();
            if (i == 0) remaining[0].OtmTop = _earth;
            ShowRows(GroundInput.Profile(remaining,_earth));
        });

        private void Paste_Click(object sender,RoutedEventArgs e) => TryAction(() =>
        {
            var layers = new List<SoilLayer>();
            foreach (string line in Clipboard.GetText().Split(new[] { '\r','\n' },StringSplitOptions.RemoveEmptyEntries))
            {
                string[] v = line.Split('\t',';');
                if (v.Length < 3 || v.Length > 5) throw new ArgumentException("Ожидается от 3 до 5 столбцов.");
                var row = new EditRow(new SoilLayer(0,0,0,0))
                    { Top=v[0], Density=v[1], Primary=v[2], Sat=v.ElementAtOrDefault(3), Reload=v.ElementAtOrDefault(4) };
                layers.Add(row.Read(layers.Count));
            }
            ShowRows(GroundInput.Profile(layers,_earth));
        });

        private void Apply_Click(object sender,RoutedEventArgs e) => TryAction(() =>
        {
            Accepted = Read();
            if (Accepted.Last().OtmTop <= GroundInput.Optional(_bottom,"Забой"))
                throw new ArgumentException("Проверьте отметку забоя.");
            DialogResult = true;
        });

        private void Reset_Click(object sender,RoutedEventArgs e)
        {
            Accepted = new List<SoilLayer>();
            DialogResult = true;
        }
    }
}
