using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Reinforcement
{
    public partial class GruntCalculationWindow : Window
    {
        private readonly RevitModelessWindow _session;
        private GroundResult _result;
        private List<SoilLayer> _profile = new List<SoilLayer>();

        internal GruntCalculationWindow(RevitModelessWindow session)
        {
            _session = session;
            InitializeComponent();
            Inputs.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler(InputsChanged));
            foreach (var check in new[] { Regular, AddPileMass, AllowEstimate })
            {
                check.Checked += OptionChanged;
                check.Unchecked += OptionChanged;
            }
        }

        private void OptionChanged(object sender, RoutedEventArgs e)
        {
            bool regular = Regular.IsChecked == true;
            NumPile.IsEnabled = LoadPile.IsEnabled = !regular;
            PileDensity.IsEnabled = AddPileMass.IsChecked == true;
            FieldOptions.Visibility = regular ? Visibility.Visible : Visibility.Collapsed;
            InvalidateAnswer();
        }

        private void InputsChanged(object sender, TextChangedEventArgs e)
        {
            InvalidateAnswer();
            if (chkAutoResetDependent.IsChecked != true) return;
            var box = e.OriginalSource as TextBox;
            if (box == sizeA || box == sizeB || box == sizeH) MassHouse.Text = "0";
            if (box == MassHouse || box == LoadPile || box == sizeA || box == sizeB || box == sizeH)
                NumPile.Text = "0";
        }

        private void InvalidateAnswer()
        {
            _result = null;
            btnAnswerSoil.IsEnabled = false;
            Headline.Text = "Нужен расчёт";
            Results.Text = txtStatus.Text = "";
        }

        public void UpdateColumn(double mass, double ar, double br)
        {
            sizeA.Text = Math.Round(ar,2).ToString(CultureInfo.InvariantCulture);
            sizeB.Text = Math.Round(br,2).ToString(CultureInfo.InvariantCulture);
            MassHouse.Text = Math.Round(mass,2).ToString(CultureInfo.InvariantCulture);
            NumPile.Text = "0";
        }

        internal SoilLayer SingleLayer(double earth)
        {
            return new SoilLayer(1,GroundInput.Number(DensityGrunt.Text,"Плотность",true),
                GroundInput.Number(eMPa.Text,"Модуль E",true),earth)
            {
                Saturated = GroundInput.Optional(SatDensity.Text,"ρнас",true),
                Reload = GroundInput.Optional(Ee.Text,"Eₑ",true)
            };
        }

        private InitialDataFundament ReadData()
        {
            var f = new InitialDataFundament
            {
                A = GroundInput.Number(sizeA.Text,"Сторона A",true),
                B = GroundInput.Number(sizeB.Text,"Сторона B",true),
                MassHouse = GroundInput.Optional(MassHouse.Text,"Масса дома") ?? 0,
                Length = GroundInput.Number(DepthPile.Text,"Длина сваи",true),
                Side = GroundInput.Number(aPile.Text,"Сторона сваи",true),
                Earth = GroundInput.Number(OtmEarth.Text,"Отметка земли"),
                Pit = GroundInput.Number(OtmDno.Text,"Дно котлована"),
                AddPileMass = AddPileMass.IsChecked == true,
                Regular = Regular.IsChecked == true,
                AllowEstimate = AllowEstimate.IsChecked == true,
                WaterLevel = GroundInput.Optional(WaterLevel.Text,"УГВ"),
                PressureReadings = PoreReadings.Text,
                BoreholeBottom = GroundInput.Optional(Borehole.Text,"Забой"),
                Step = GroundInput.Number(Step.Text,"Шаг по глубине",true),
                K = GroundInput.Number(KOstanove.Text,"Коэффициент k",true)
            };
            if (f.AddPileMass) f.PileDensity = GroundInput.Number(PileDensity.Text,"Плотность сваи",true);
            f.PitA = GroundInput.Optional(PitA.Text,"Котлован A",true) ?? f.A;
            f.PitB = GroundInput.Optional(PitB.Text,"Котлован B",true) ?? f.B;
            if (f.MassHouse == 0)
            {
                double height = GroundInput.Number(sizeH.Text,"Для оценки массы укажите высоту H",true);
                var weight = GruntBuildingWeight.Calculate(f.A,f.B,height);
                f.MassHouse = weight.Total;
                f.EstimatedMass = true;
                f.OutsideCalibration = weight.OutOfCalibrationRange;
            }
            if (f.MassHouse < 0) throw new ArgumentException("Масса не может быть отрицательной.");
            if (f.Regular)
            {
                f.RowsA = GroundInput.Count(RowsA.Text,"Свай вдоль A");
                f.RowsB = GroundInput.Count(RowsB.Text,"Свай вдоль B");
                f.Piles = checked(f.RowsA*f.RowsB);
                f.Spacing = GroundInput.Number(Spacing.Text,"Шаг свай",true);
                f.PileGPa = GroundInput.Number(PileE.Text,"Модуль сваи",true);
                f.Poisson = GroundInput.Number(Poisson.Text,"Коэффициент Пуассона",true);
                f.ActiveModulus = GroundInput.Optional(ActiveE.Text,"E₂",true);
            }
            else if ((GroundInput.Optional(NumPile.Text,"Количество свай") ?? 0) == 0)
            {
                f.Piles = checked((int)Math.Ceiling(f.MassHouse/GroundInput.Number(LoadPile.Text,"Нагрузка на сваю",true)));
                f.EstimatedCount = true;
            }
            else f.Piles = GroundInput.Count(NumPile.Text,"Количество свай");
            if (_profile.Count == 0) f.Layers.Add(SingleLayer(f.Earth));
            else f.Layers.AddRange(_profile);
            return f;
        }

        private void ApplyAndExecute_Click(object sender, RoutedEventArgs e)
        {
            InvalidateAnswer();
            try
            {
                var input = ReadData();
                var r = CalculateDepth.Depth(input);
                Headline.Text = r.Total.HasValue
                    ? $"Осадка {r.Total:F2} мм     •     Hс {r.Depth:F2} м"
                    : $"Осадка условного фундамента {r.Soil:F2} мм     •     Hс {r.Depth:F2} м";
                Results.Text = (r.Total.HasValue
                    ? $"Грунт {r.Soil:F2} мм     +     продавливание {r.Punching:F2} мм     +     сжатие свай {r.Shortening:F2} мм\n"
                    : "") + r.Summary;
                txtStatus.Foreground = Brushes.SaddleBrown;
                txtStatus.Text = string.Join("  ",r.Notes);
                _result = r;
                btnAnswerSoil.IsEnabled = true;
            }
            catch (Exception error)
            {
                Headline.Text = "Проверьте исходные данные";
                txtStatus.Text = error.Message;
                txtStatus.Foreground = Brushes.Firebrick;
            }
        }

        private void BtnSoilProperties_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                double earth = GroundInput.Number(OtmEarth.Text,"Отметка земли");
                var editor = new GruntSoilWindow(this,earth,_profile);
                if (editor.ShowDialog() != true) return;
                _profile = editor.Accepted;
                Single.Visibility = _profile.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
                ProfileLabel.Text = _profile.Count > 0
                    ? $"Слоёв в разрезе {_profile.Count}   •   верх {_profile[0].OtmTop:0.###} м   •   кровля последнего {_profile.Last().OtmTop:0.###} м"
                    : "Однородный грунт";
                InvalidateAnswer();
            }
            catch (Exception error) { MessageBox.Show(this,error.Message,"Разрез грунта"); }
        }

        private void BtnAnswerSoil_Click(object sender, RoutedEventArgs e)
        {
            if (_result != null) new GruntAnswerWindow(this,_result).ShowDialog();
        }

        private void BtnKolProperties_Click(object sender, RoutedEventArgs e)
        {
            new GruntColumnWindow(this) { Owner = this }.ShowDialog();
        }

        private void Exit_Click(object sender, RoutedEventArgs e) => Close();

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
                   GroundInput.Finite(value) && value > 0.0;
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
            CalculateBuildingWeight();
            if (!TryParsePositive(WeightTotal.Text, out double mass)) return;

            MassHouse.Text = Math.Round(mass, 2).ToString(CultureInfo.InvariantCulture);
            NumPile.Text = "0";
            txtWeightStatus.Text = "Масса " + MassHouse.Text + " т подставлена в расчёт осадки.";
            txtWeightStatus.Foreground = Brushes.Green;
            if (MainTabs != null) MainTabs.SelectedIndex = 0;
        }

    }
}
