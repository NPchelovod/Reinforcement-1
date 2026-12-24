using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Reinforcement
{
    public partial class GruntSoilWindow : Window
    {
        public static ObservableCollection<SoilLayer> SoilLayers { get; set; } = new ObservableCollection<SoilLayer>();
        public double AverageDensity { get; private set; }
        public double AverageElasticity { get; private set; }
        private bool _isUpdating = false;

        private GruntCalculationWindow MainWindow;
        public GruntSoilWindow(GruntCalculationWindow mainWindow)
        {
            MainWindow = mainWindow;
            InitializeComponent();

            var listPastLayers = SoilLayers.ToList();
            
            SoilLayers = new ObservableCollection<SoilLayer>();
            SoilLayersGrid.ItemsSource = SoilLayers;
            if (listPastLayers.Count == 0)
            { // Добавляем первый слой по умолчанию
                AddDefaultLayers();
            }
            else
            {
                foreach(var l in listPastLayers)
                {
                    SoilLayers.Add(l);
                    l.PropertyChanged += NewLayer_PropertyChanged;
                }
            }
            // Подписываемся на изменения в коллекции
            //SoilLayers.CollectionChanged += (s, e) => UpdateLayerInfo();
        }

        private void AddDefaultLayers()
        {

            var _eMPa = MainWindow.eMPa.Text.Replace(".", ",");
            var _DensityGrunt = MainWindow.DensityGrunt.Text.Replace(".", ",");
            double.TryParse(_eMPa, out double MpaE);
            double.TryParse(_DensityGrunt, out double  densityGrunt);

            int numLayer = 0;
            foreach(var c in SoilLayers)
            {
                numLayer = Math.Max(numLayer, c.LayerNumber);
            }
            numLayer++;
            var newLayer = new SoilLayer(numLayer, densityGrunt, MpaE, 0.0, false);
            SoilLayers.Add(newLayer);
            newLayer.PropertyChanged += NewLayer_PropertyChanged;

        }

        private void NewLayer_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            
            var val = sender?.ToString();

            if(e.PropertyName== "OtmTop" && sender is SoilLayer)
            {
                var layer = (SoilLayer)sender;
                if(layer.OtmTop!=0)
                {

                }
                UpdateLayerInfo();
            }
            
        }

        private void BtnAddLayer_Click(object sender, RoutedEventArgs e)
        {
            // Находим минимальную глубину (самую глубокую отметку)
            double minDepth = SoilLayers.Count > 0 ?
                SoilLayers.Min(l => l.OtmTop) : 0;

            // Новая глубина на 2 метра глубже
            double newDepth = minDepth - 2.0;

            var _eMPa = MainWindow.eMPa.Text.Replace(".", ",");
            var _DensityGrunt = MainWindow.DensityGrunt.Text.Replace(".", ",");
            double.TryParse(_eMPa, out double MpaE);
            double.TryParse(_DensityGrunt, out double densityGrunt);

            int numLayer = 0;
            foreach (var c in SoilLayers)
            {
                numLayer = Math.Max(numLayer, c.LayerNumber);
            }
            numLayer++;
            // Добавляем новый слой с временными значениями
            var newLayer = new SoilLayer(numLayer, densityGrunt, MpaE, newDepth);
            SoilLayers.Add(newLayer);
            newLayer.PropertyChanged += NewLayer_PropertyChanged;
            // Обновляем номера и глубины
            UpdateLayerInfo();
        }
        private void UpdateLayerInfo()
        {
            if (_isUpdating) return;
            _isUpdating = true;

            try
            {
                // Временная коллекция для сортировки
                var sortedLayers = SoilLayers.OrderByDescending(l => l.OtmTop).ToList();

                // Сначала обновляем свойства существующих объектов
                //for (int i = 0; i < sortedLayers.Count; i++)
                //{
                //    var layer = sortedLayers[i];

                //    // Обновляем номер и глубину
                //    if (layer.LayerNumber != i + 1)
                //        layer.LayerNumber = i + 1;

                //    // Рассчитываем правильную глубину
                //    //double correctDepth = -i * 2.0;
                //    //if (Math.Abs(layer.OtmTop - correctDepth) > 0.001)
                //    //    layer.OtmTop = correctDepth;
                //}

                // Теперь пересортируем коллекцию, создав новую
                //var newCollection = new ObservableCollection<SoilLayer>(sortedLayers.OrderByDescending(l => l.OtmTop));

                // Очищаем старую и добавляем отсортированные
                SoilLayers.Clear();
                foreach (var layer in sortedLayers)
                {
                    SoilLayers.Add(layer);
                }
                if (SoilLayers.Count > 0) {
                    double.TryParse(MainWindow.OtmDno.Text, out var otmDno);

                    if (otmDno != SoilLayers[0].OtmTop-4)
                    {
                        otmDno = SoilLayers[0].OtmTop-4;
                        MainWindow.OtmDno.Text = Math.Round(otmDno,3).ToString();
                    }
                    
                }
                
                // Обновляем отображение
                SoilLayersGrid.Items.Refresh();
                SoilLayersGrid.UpdateLayout();
            }
            finally
            {
                _isUpdating = false;
            }
        }
        private void UpdateLayerNumbers()
        {
            for (int i = 0; i < SoilLayers.Count; i++)
            {
                SoilLayers[i].LayerNumber = i + 1;
            }
            SoilLayersGrid.Items.Refresh();
        }

        private void BtnCalculateAverage_Click(object sender, RoutedEventArgs e)
        {
            if (SoilLayers.Count == 0)
            {
                MessageBox.Show("Нет данных для расчета");
                return;
            }

            // Рассчитываем средневзвешенные значения по толщине слоев
            double totalWeightedDensity = 0;
            double totalWeightedElasticity = 0;
            double totalThickness = 0;

            // Для каждого слоя рассчитываем толщину
            for (int i = 0; i < SoilLayers.Count; i++)
            {
                double layerThickness;
                if (i == SoilLayers.Count - 1)
                {
                    // Последний слой - условно берем толщину 0(2 метра
                    if (SoilLayers.Count == 1)
                    {
                        layerThickness = 1;
                    }
                    else
                    {
                        layerThickness = 0.0;
                    }
                }
                else
                {
                    // Толщина слоя - разница между глубинами
                    layerThickness = Math.Abs(SoilLayers[i + 1].OtmTop - SoilLayers[i].OtmTop);
                }

                totalWeightedDensity += SoilLayers[i].Density * layerThickness;
                totalWeightedElasticity += SoilLayers[i].Elasticity * layerThickness;
                totalThickness += layerThickness;
            }

            if (totalThickness > 0)
            {
                AverageDensity = totalWeightedDensity / totalThickness;
                AverageElasticity = totalWeightedElasticity / totalThickness;

                //MessageBox.Show($"Средняя плотность: {AverageDensity:N2} т/м³\n" +
                //              $"Средний модуль упругости: {AverageElasticity:N2} МПа\n" +
                //              $"Общая толщина: {totalThickness:N2} м",
                //              "Результат расчета");
            }
            else
            {
                MessageBox.Show("Невозможно рассчитать средние значения", "Ошибка");
            }
        }

        private void BtnApply_Click(object sender, RoutedEventArgs e)
        {
            // Проверяем корректность данных
            if (!ValidateSoilLayers())
            {
                MessageBox.Show("Проверьте корректность введенных данных", "Ошибка");
                return;
            }

            // Рассчитываем средние значения перед закрытием
            BtnCalculateAverage_Click(sender, e);
            DialogResult = true;
            Close();
        }
        private bool ValidateSoilLayers()
        {
            // Проверяем, что все плотности положительные
            foreach (var layer in SoilLayers)
            {
                if (layer.Density <= 0)
                {
                    MessageBox.Show($"Плотность слоя {layer.LayerNumber} должна быть положительной", "Ошибка");
                    return false;
                }

                if (layer.Elasticity <= 0)
                {
                    MessageBox.Show($"Модуль упругости слоя {layer.LayerNumber} должен быть положительным", "Ошибка");
                    return false;
                }
            }

            return true;
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void SoilLayersGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            // Если редактировали глубину, обновляем информацию
            if (e.Column.DisplayIndex == 3) // Столбец с глубиной (индекс 3)
            {
                UpdateLayerInfo();
            }
        }

    }
}