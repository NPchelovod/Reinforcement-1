using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Reinforcement
{
    public partial class GruntCalculationWindow : Window
    {
        private readonly RevitModelessWindow _session;
        private bool initializ=false;
        internal GruntCalculationWindow(RevitModelessWindow session)
        {
            _session = session;
            InitializeComponent();
            LoadCurrentSettings();
            //InitializePastValues();
            initializ=true;
        }

        private void LoadCurrentSettings()
        {
            try
            {
                // Загружаем текущие настройки из статического класса
                DensityGrunt.Text = CalculateDepth.densityGrunt.ToString();
                eMPa.Text = CalculateDepth.eMPa.ToString();
                


                

                DepthPile.Text = 6.4.ToString();
                LoadPile.Text = 65.0.ToString();
                aPile.Text = 0.3.ToString();

            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка загрузки настроек: {ex.Message}",
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool massCalcFromColumn=false;//если да то пересчет
        public void UpdateColumn(double mass, double ar, double br)
        {
            // ar, br — размеры ростверка
            A = ar;
            B = br;
            AR = A;
            BR = B;

            // Сначала размеры: их TextChanged сбрасывает авто-массу, затем задаём массу колонны.
            sizeA.Text = Math.Round(A, 2).ToString(CultureInfo.InvariantCulture);
            sizeB.Text = Math.Round(B, 2).ToString(CultureInfo.InvariantCulture);
            M = mass;
            MassHouse.Text = Math.Round(M, 2).ToString(CultureInfo.InvariantCulture);

            double.TryParse(NumPile.Text.Replace(".", ","), out numPile);
            double.TryParse(LoadPile.Text.Replace(".", ","), out loadPile);
            if (numPile <= 0 && loadPile > 0)
            {
                numPile = Math.Ceiling(M / loadPile);
                NumPile.Text = numPile.ToString(CultureInfo.InvariantCulture);
            }
        }


        private static double A = 0;
        private static double B = 0;
        private static double H = 0;
        private static double V = 0;
        private static double M = 0;

        private static double AR = 0;
        private static double BR = 0;


        public static double kOstanove = 0.5;

        public static double densityGrunt = 0;

        private static double loadPile = 0;
        private static double numPile = 0;
        private static double depthPile = 0;
        private static double sizePile = 0;
        public static double MpaE = 0;
        private static double DNO = 0;
        private static double Earth = 0;

        private void SaveSettingsToStaticClass()
        {
            try
            {
                // Сохраняем значения в статический класс
                
                var _sizeA = sizeA.Text.Replace(".",",");
                var _sizeB = sizeB.Text.Replace(".", ",");
                var _sizeH = sizeH.Text.Replace(".", ",");
                var _MassHouse = MassHouse.Text.Replace(".", ",");
                var _DensityGrunt = DensityGrunt.Text.Replace(".", ",");
                var _LoadPile = LoadPile.Text.Replace(".", ",");
                var _DepthPile = DepthPile.Text.Replace(".", ",");
                var _aPile = aPile.Text.Replace(".", ",");
                var _eMPa= eMPa.Text.Replace(".", ",");
                var _otmDno = OtmDno.Text.Replace(".", ",");
                var _earth = OtmEarth.Text.Replace(".", ",");
                if (!double.TryParse(_sizeA, out A) || A<=0)
                {
                    throw new ArgumentException("Некорректное значение стороны A");
                }

                if (!double.TryParse(_sizeB, out B) || B <= 0)
                {
                    throw new ArgumentException("Некорректное значение стороны B");
                }

                double.TryParse(_sizeH, out H);

                double.TryParse(_MassHouse, out M);

                if (M <= 0)
                {
                    if (H <= 0)
                        throw new ArgumentException("Укажите высоту дома H или массу дома вручную.");
                    V = A * B * H;
                    M = V * 0.7199 - 504.73;
                    if (M < 40) M = 40;
                    MassHouse.Text = Math.Round(M, 2).ToString(CultureInfo.InvariantCulture);
                }

                // A и B — уже габарит ростверка; условный фундамент считаем по нему.
                AR = A;
                BR = B;

                
                if (!double.TryParse(_DensityGrunt, out densityGrunt) || densityGrunt <= 0)
                {
                    throw new ArgumentException("Некорректное значение плотности грунта");
                }

                double.TryParse(_LoadPile, out loadPile);
                double.TryParse(NumPile.Text.Replace(".", ","), out numPile);

                if (numPile <= 0 && loadPile>0)
                {
                    numPile = Math.Ceiling(M / loadPile);
                    NumPile.Text = numPile.ToString(CultureInfo.InvariantCulture);
                }

                double.TryParse(_DepthPile, out depthPile);
                double.TryParse(_aPile, out sizePile);
                double.TryParse(_eMPa, out MpaE);
                double.TryParse(_otmDno, out DNO);
                double.TryParse(_earth, out Earth);


                double.TryParse(KOstanove.Text.Replace(".", ","), out kOstanove);

                txtStatus.Text = "Настройки сохранены";
                txtStatus.Foreground = System.Windows.Media.Brushes.Green;
            }
            catch (Exception ex)
            {
                txtStatus.Text = $"Ошибка: {ex.Message}";
                txtStatus.Foreground = System.Windows.Media.Brushes.Red;
                throw;
            }
        }

        private void ExecuteProgram()
        {
            try
            {
                txtStatus.Text = "Выполнение программы...";
                txtStatus.Foreground = System.Windows.Media.Brushes.Blue;

                // Здесь вызываем основную логику вашего приложения
                ProcessSpecification();

                txtStatus.Text = "Программа выполнена успешно!";
                txtStatus.Foreground = System.Windows.Media.Brushes.Green;

                MessageBox.Show("Обработка завершена успешно!",
                    "Готово", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                txtStatus.Text = $"Ошибка выполнения: {ex.Message}";
                txtStatus.Foreground = System.Windows.Media.Brushes.Red;

                MessageBox.Show($"Ошибка при выполнении программы:\n{ex.Message}",
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        public static InitialDataFundament initialDataFundament = null;

        bool firstCalc = false;
        private void ProcessSpecification()
        {
            // Здесь размещаем основную логику обработки
            // В зависимости от ваших реальных потребностей
            firstCalc = true;
            bool existSoil = GruntSoilWindow.SoilLayers.Count > 1; // один грунт не считаем

            initialDataFundament = new InitialDataFundament(kOstanove,M, AR, BR, densityGrunt, numPile, depthPile, sizePile, MpaE,  Earth, DNO, existSoil ? GruntSoilWindow.SoilLayers.ToList():null);



            var an = initialDataFundament;
            CalculateDepth.Depth(an);


            if(GruntSoilWindow.SoilLayers.Count>0)
            {
                DensityGrunt.Text = Math.Round(an.DensityGrunt,3).ToString();
            }
            Compress.Text=Math.Round(an.AnswerDepthConpress,2).ToString();
            CompressMin.Text=Math.Round(an.MinDepthCompressive, 2).ToString();

            Osadka.Text = Math.Round(an.AnswerOsadka*1000, 0).ToString();

            if (an.DataLayers.Count>0)
            {
                // Меняем цвет на "активный"
                btnAnswerSoil.Background = new SolidColorBrush(Color.FromRgb(16, 124, 16)); // Темный зеленый
                btnAnswerSoil.Foreground = Brushes.White;
            }

            if(numPile>0 && sizePile>0)
            {
                AreaPerimeter.Text= Math.Round((an.A+an.B)*2/(numPile* sizePile*4),1).ToString();
            }



            // Выводим информацию о параметрах в консоль (для отладки)
            //Console.WriteLine("=== ПАРАМЕТРЫ ОБРАБОТКИ ===");
            //Console.WriteLine($"Файл: {Parameters.NAME_FILE}");
            //Console.WriteLine($"НДС: {Parameters.NDS}");
            //Console.WriteLine($"Сортировка по цене: {Parameters.SORT_COST}");
            //Console.WriteLine($"Сортировка по названию: {Parameters.SORT_SIMILAR_NAME}");
            //Console.WriteLine($"Колонка обоснования: {Parameters.NAME_MAIN_COLON}");
            //Console.WriteLine("==========================");

            // TODO: Добавьте здесь вашу реальную логику обработки Excel файла
            // Например:
            // 1. Чтение Excel файла
            // 2. Обработка данных согласно параметрам
            // 3. Сортировка (если включено)
            // 4. Расчет с учетом НДС
            // 5. Сохранение результатов

            // Имитация работы
            //System.Threading.Thread.Sleep(1000);

            // Вы можете вызвать ваш существующий код обработки:
            // SpecProcessor.Process();
        }

        private void ApplyAndExecute_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Сохраняем настройки
                SaveSettingsToStaticClass();

                // Выполняем программу
                ExecuteProgram();
            }
            catch
            {
                // Ошибка уже обработана в методах выше
            }
        }

        private void BrowseFile_Click(object sender, RoutedEventArgs e)
        {
            var openFileDialog = new OpenFileDialog
            {
                Filter = "Excel files (*.xlsx;*.xls)|*.xlsx;*.xls|All files (*.*)|*.*",
                Title = "Выберите файл спецификации",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };

            
        }

        private void BtnTakeFromProject_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null)
            {
                MessageBox.Show(this, "Окно открыто без связи с проектом Revit.", "Взять с проекта",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            txtStatus.Text = "Чтение размеров из Revit…";
            txtStatus.Foreground = Brushes.Blue;
            _session.Run(
                uiDocument => GruntDimensions.Read(uiDocument),
                dimensions =>
                {
                    sizeA.Text = Math.Round(dimensions.A, 2).ToString(CultureInfo.InvariantCulture);
                    sizeB.Text = Math.Round(dimensions.B, 2).ToString(CultureInfo.InvariantCulture);
                    sizeH.Text = Math.Round(dimensions.H, 2).ToString(CultureInfo.InvariantCulture);
                    MassHouse.Text = "0";
                    NumPile.Text = "0";
                    txtStatus.Text = "Взято с проекта: A = " + sizeA.Text + " м, B = " + sizeB.Text +
                                     " м, H = " + sizeH.Text + " м";
                    txtStatus.Foreground = Brushes.Green;
                },
                busy =>
                {
                    btnTakeFromProject.IsEnabled = !busy;
                },
                error =>
                {
                    txtStatus.Text = "Не удалось взять размеры: " + error;
                    txtStatus.Foreground = Brushes.Red;
                    MessageBox.Show(this, error, "Взять с проекта",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                });
        }

        private static bool TryParsePositive(string text, out double value)
        {
            value = 0.0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string normalized = text.Trim().Replace(',', '.');
            return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                   value > 0.0;
        }

        private void CalculateBuildingWeight()
        {
            double a, b, h;
            if (!TryParsePositive(WeightA.Text, out a) || !TryParsePositive(WeightB.Text, out b) ||
                !TryParsePositive(WeightH.Text, out h))
            {
                WeightVolume.Text = "0";
                WeightTotal.Text = "0";
                WeightSelf.Text = "0";
                WeightPartitions.Text = "0";
                WeightOther.Text = "0";
                txtWeightStatus.Text = "Укажите положительные размеры A, B, H.";
                txtWeightStatus.Foreground = Brushes.Red;
                return;
            }

            GruntBuildingWeightResult result = GruntBuildingWeight.Calculate(a, b, h);
            WeightVolume.Text = Math.Round(result.Volume, 2).ToString(CultureInfo.InvariantCulture);
            WeightTotal.Text = Math.Round(result.Total, 2).ToString(CultureInfo.InvariantCulture);
            WeightSelf.Text = Math.Round(result.Self, 2).ToString(CultureInfo.InvariantCulture);
            WeightPartitions.Text = Math.Round(result.Partitions, 2).ToString(CultureInfo.InvariantCulture);
            WeightOther.Text = Math.Round(result.Other, 2).ToString(CultureInfo.InvariantCulture);
            if (result.OutOfCalibrationRange)
            {
                txtWeightStatus.Text = "Объём вне диапазона данных (14 000–62 500 м³): результат ориентировочный.";
                txtWeightStatus.Foreground = Brushes.DarkOrange;
            }
            else
            {
                txtWeightStatus.Text = "Вес рассчитан.";
                txtWeightStatus.Foreground = Brushes.Green;
            }
        }

        private void BtnWeightCalculate_Click(object sender, RoutedEventArgs e)
        {
            CalculateBuildingWeight();
        }

        private void BtnWeightTakeFromProject_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null)
            {
                MessageBox.Show(this, "Окно открыто без связи с проектом Revit.", "Взять с проекта",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            txtWeightStatus.Text = "Чтение габаритов здания из Revit…";
            txtWeightStatus.Foreground = Brushes.Blue;
            _session.Run(
                uiDocument => GruntDimensions.ReadBuilding(uiDocument),
                dimensions =>
                {
                    WeightA.Text = Math.Round(dimensions.A, 2).ToString(CultureInfo.InvariantCulture);
                    WeightB.Text = Math.Round(dimensions.B, 2).ToString(CultureInfo.InvariantCulture);
                    WeightH.Text = Math.Round(dimensions.H, 2).ToString(CultureInfo.InvariantCulture);
                    CalculateBuildingWeight();
                },
                busy =>
                {
                    btnWeightTakeFromProject.IsEnabled = !busy;
                    btnWeightCalculate.IsEnabled = !busy;
                },
                error =>
                {
                    txtWeightStatus.Text = "Не удалось взять габариты: " + error;
                    txtWeightStatus.Foreground = Brushes.Red;
                    MessageBox.Show(this, error, "Взять с проекта",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                });
        }

        private void BtnWeightUseMass_Click(object sender, RoutedEventArgs e)
        {
            double mass;
            if (!TryParsePositive(WeightTotal.Text, out mass))
            {
                CalculateBuildingWeight();
                if (!TryParsePositive(WeightTotal.Text, out mass)) return;
            }

            MassHouse.Text = Math.Round(mass, 2).ToString(CultureInfo.InvariantCulture);
            NumPile.Text = "0";
            txtWeightStatus.Text = "Масса " + MassHouse.Text + " т подставлена в расчёт осадки.";
            txtWeightStatus.Foreground = Brushes.Green;
            if (MainTabs != null) MainTabs.SelectedIndex = 0;
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
        GruntSoilWindow soilWindow = null;
        private void BtnSoilProperties_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                bool newWind = true;
                soilWindow = new GruntSoilWindow(this);
                //if (soilWindow == null)
                //{
                //    newWind = true;
                //    soilWindow = new GruntSoilWindow(this);
                //}

                // Показываем окно как диалоговое
                if (soilWindow.ShowDialog() == true)
                {
                    // Обновляем поля в главном окне средними значениями
                    if (newWind)
                    {
                        DensityGrunt.Text = soilWindow.AverageDensity.ToString("F2");
                        eMPa.Text = soilWindow.AverageElasticity.ToString("F2");
                    }
                    // Здесь можно сохранить все слои для дальнейших расчетов
                    MessageBox.Show($"Загружено {GruntSoilWindow.SoilLayers.Count} слоев грунта\n" +
                                  $"Средняя плотность: {soilWindow.AverageDensity:F2} т/м³\n" +
                                  $"Средний модуль упругости: {soilWindow.AverageElasticity:F2} МПа",
                                  "Характеристики грунта обновлены");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка при открытии окна характеристик грунта: {ex.Message}",
                                "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        public GruntAnswerWindow answerWindow;
        private void BtnAnswerSoil_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (initialDataFundament == null) { return; }

                answerWindow = new GruntAnswerWindow(this, initialDataFundament.DataLayers);
               


                var DataLayers = initialDataFundament.DataLayers;
                // Проверяем, есть ли данные
                if (DataLayers == null || DataLayers.Count == 0)
                {
                    MessageBox.Show("Нет данных для отображения. Сначала выполните расчет.",
                        "Информация", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                // Создаем окно и передаем данные
                //GruntAnswerWindow answerWindow = new GruntAnswerWindow
                //{
                //    Owner = this,
                //    LayersData = DataLayers
                //};

                answerWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка при открытии окна: {ex.Message}", "Ошибка",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }


        private void BtnKolProperties_Click(Object sender, RoutedEventArgs e)
        {
            try
            {

                var colWindow = new GruntColumnWindow(this);

                // Показываем окно как диалоговое
                if (colWindow.ShowDialog() == true)
                {
                    // Обновляем поля в главном окне средними значениями
                   
                    // Здесь можно сохранить все слои для дальнейших расчетов
                    
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка при открытии окна характеристик грунта: {ex.Message}",
                                "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private Dictionary<string, string> pastValues = new Dictionary<string, string>();
        
        private void Size_TextChanged(object sender, TextChangedEventArgs e)
        {
            Check(sender, e);
            if (!initializ || chkAutoResetDependent.IsChecked != true) { return; }
            
            MassHouse.Text = "0";
            NumPile.Text = "0";
            pastValues[MassHouse.Name] = "0";
            pastValues[NumPile.Name] = "0";
            SizeAnswer_TextChanged(sender, e);
            

        }

        private void Size_PileChanged(object sender, TextChangedEventArgs e)
        {
            Check(sender, e);
            if (!initializ || chkAutoResetDependent.IsChecked != true) { return; }
            
            NumPile.Text = "0";
            pastValues[NumPile.Name] = "0";
            SizeAnswer_TextChanged(sender, e);
        }

        private void Check(object sender, TextChangedEventArgs e)
        {
            if (!initializ) {  return; }
            var tb = sender as TextBox;
            if (tb == null) { return; }
            if (!string.IsNullOrEmpty(tb.Text) && !double.TryParse(tb.Text, out var val))
            {
                //txtStatus.Text = $"Ошибка ввода данных!!! {tb.ToolTip?.ToString()}";
                //
                //throw new ArgumentException($"Ошибка ввода данных!!! {tb.Name}");
                txtStatus.Text = $"Ошибка ввода данных!!! {tb.Name}";
                txtStatus.Foreground = System.Windows.Media.Brushes.Red;
            }
        }
        private void SizeAnswer_TextChanged(object sender, TextChangedEventArgs e)
        {
            Check(sender, e);
            if (!firstCalc || chkAutoResetDependent.IsChecked != true)
            {
                return;
            }
            firstCalc=false;

            


            //var tb = sender as TextBox;
            //if (tb == null) { return; }
            //if (pastValues.TryGetValue(tb.Name, out var pastVal))
            //{
            //    if (tb.Text == pastVal)
            //    {
            //        return;
            //    }
            //}
            //pastValues[tb.Name] = tb.Text;

            Compress.Text = "0";
            CompressMin.Text = "0";
            Osadka.Text = "0";
            AreaPerimeter.Text = "0";
            // Меняем цвет на "активный"
            btnAnswerSoil.Background = new SolidColorBrush(Color.FromArgb(255, 204, 204, 204));
            //btnAnswerSoil.Background = new SolidColorBrush(Color.FromRgb(16, 124, 16)); // Темный зеленый
            btnAnswerSoil.Foreground = Brushes.White;

        }



    }
}