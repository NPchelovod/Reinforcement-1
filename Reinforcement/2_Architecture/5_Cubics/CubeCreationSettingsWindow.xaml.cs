using System.Collections.Generic;
using System;
using System.Globalization;
using System.Linq;
using System.Windows;

namespace Reinforcement
{
    public partial class CubeCreationSettingsWindow : Window
    {
       
        public bool ContinueExecution { get; private set; }

        public CubeCreationSettingsWindow()
        {
            InitializeComponent();
            
            LoadSettings();
        }

        private void LoadSettings()
        {
            CubeFamilyTextBox.Text = CubeSettings.CubeFamilyName;
            ShaftPrefixTextBox.Text = CubeSettings.ShaftPrefix;
            MinWidthTextBox.Text = CubeSettings.MinWidthMm.ToString("F1");
            MinLengthTextBox.Text =CubeSettings.MinLengthMm.ToString("F1");
            SkipSmallShaftsCheckBox.IsChecked =CubeSettings.SkipIfSmallerThanMin;
            RoundStepTextBox.Text =CubeSettings.RoundStepMm.ToString("F1");
            SnapToGridCheckBox.IsChecked =CubeSettings.SnapToGrid;
            GridStepTextBox.Text =CubeSettings.GridStepMm.ToString("F1");
            GridStepTextBox.IsEnabled =CubeSettings.SnapToGrid;
            DeleteOldCubesCheckBox.IsChecked =CubeSettings.DeleteOldOverlappingCubes;
            SkipNewCubesCheckBox.IsChecked =CubeSettings.SkipNewOverlappingCubes;
            UseLinkedModelCheckBox.IsChecked =CubeSettings.UseLinkedModel;


            UseAllowedWidthsCheckBox.IsChecked = CubeSettings.UseAllowedWidths;
            UseAllowedLengthsCheckBox.IsChecked = CubeSettings.UseAllowedLengths;
            AllowedWidthsTextBox.Text = string.Join(", ", CubeSettings.AllowedWidthsMm.Select(v => v.ToString("F0")));
            AllowedLengthsTextBox.Text = string.Join(", ", CubeSettings.AllowedLengthsMm.Select(v => v.ToString("F0")));
            AllowedWidthsTextBox.IsEnabled = CubeSettings.UseAllowedWidths;
            AllowedLengthsTextBox.IsEnabled = CubeSettings.UseAllowedLengths;

            DeleteNonIntersectingCubesCheckBox.IsChecked = CubeSettings.DeleteNonIntersectingCubes;
            MinIntersectionFractionTextBox.Text = CubeSettings.MinIntersectionFractionPct.ToString("F1");
            MinIntersectionFractionTextBox.IsEnabled = CubeSettings.DeleteNonIntersectingCubes;
        }

        private void SnapToGrid_Checked(object sender, RoutedEventArgs e)
        {
            if (GridStepTextBox != null) GridStepTextBox.IsEnabled = true;
        }

        private void SnapToGrid_Unchecked(object sender, RoutedEventArgs e)
        {
            if (GridStepTextBox != null) GridStepTextBox.IsEnabled = false;
        }
        private void UseAllowedWidths_Checked(object sender, RoutedEventArgs e)
        {
            if (AllowedWidthsTextBox != null) AllowedWidthsTextBox.IsEnabled = true;
        }

        private void UseAllowedWidths_Unchecked(object sender, RoutedEventArgs e)
        {
            if (AllowedWidthsTextBox != null) AllowedWidthsTextBox.IsEnabled = false;
        }

        private void UseAllowedLengths_Checked(object sender, RoutedEventArgs e)
        {
            if (AllowedLengthsTextBox != null) AllowedLengthsTextBox.IsEnabled = true;
        }

        private void UseAllowedLengths_Unchecked(object sender, RoutedEventArgs e)
        {
            if (AllowedLengthsTextBox != null) AllowedLengthsTextBox.IsEnabled = false;
        }
        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(CubeFamilyTextBox.Text))
            { MessageBox.Show("Укажите имя семейства кубика."); return; }

            if (string.IsNullOrWhiteSpace(ShaftPrefixTextBox.Text))
            { MessageBox.Show("Укажите префикс типа вентшахты."); return; }

            if (!TryParsePositive(MinWidthTextBox.Text, out double minW))
            { MessageBox.Show("Мин. ширина должна быть положительным числом."); return; }

            if (!TryParsePositive(MinLengthTextBox.Text, out double minL))
            { MessageBox.Show("Мин. длина должна быть положительным числом."); return; }

            if (!TryParsePositive(RoundStepTextBox.Text, out double step))
            { MessageBox.Show("Шаг округления должен быть положительным числом."); return; }

            bool snap = SnapToGridCheckBox.IsChecked ?? false;
            double gridStep = 0;
            if (snap && !TryParsePositive(GridStepTextBox.Text, out gridStep))
            { MessageBox.Show("Шаг сетки должен быть положительным числом."); return; }

            bool delOld = DeleteOldCubesCheckBox.IsChecked ?? false;
            bool skipNew = SkipNewCubesCheckBox.IsChecked ?? false;
            if (delOld && skipNew)
            { MessageBox.Show("'Удалять старые' и 'Не создавать новые' взаимоисключающие. Выберите одну."); return; }


            bool useAllowedW = UseAllowedWidthsCheckBox.IsChecked ?? false;
            bool useAllowedL = UseAllowedLengthsCheckBox.IsChecked ?? false;

            List<double> allowedW = new List<double>(), allowedL = new List<double>();
            if (useAllowedW && !TryParseList(AllowedWidthsTextBox.Text, out allowedW))
            { MessageBox.Show("Список разрешённых ширин: введите положительные числа через запятую (например: 140, 200, 270)."); return; }

            if (useAllowedL && !TryParseList(AllowedLengthsTextBox.Text, out allowedL))
            { MessageBox.Show("Список разрешённых длин: введите положительные числа через запятую (например: 140, 200, 270)."); return; }

            bool deleteBadCubes = DeleteNonIntersectingCubesCheckBox.IsChecked ?? false;
            double minFracPct = 10.0;
            if (deleteBadCubes)
            {
                if (!TryParsePositive(MinIntersectionFractionTextBox.Text, out minFracPct) || minFracPct > 100.0)
                {
                    MessageBox.Show("Минимальная доля пересечения должна быть числом от 0 до 100 %.");
                    return;
                }
            }


            CubeSettings.CubeFamilyName = CubeFamilyTextBox.Text.Trim();
           CubeSettings.ShaftPrefix = ShaftPrefixTextBox.Text.Trim();
           CubeSettings.MinWidthMm = minW;
           CubeSettings.MinLengthMm = minL;
           CubeSettings.SkipIfSmallerThanMin = SkipSmallShaftsCheckBox.IsChecked ?? false;
           CubeSettings.RoundStepMm = step;

            CubeSettings.SnapToGrid = snap;
            if (snap)
            {
                CubeSettings.GridStepMm = gridStep;
            }
            CubeSettings.DeleteOldOverlappingCubes = delOld;
            CubeSettings.SkipNewOverlappingCubes = skipNew;
            CubeSettings.UseLinkedModel = UseLinkedModelCheckBox.IsChecked ?? false;
            // ... запись в CubeSettings:
            CubeSettings.UseAllowedWidths = useAllowedW;
            if (useAllowedW)
            {
                CubeSettings.AllowedWidthsMm = allowedW;
            }
            CubeSettings.UseAllowedLengths = useAllowedL;
            if (useAllowedL)
            {
                CubeSettings.AllowedLengthsMm = allowedL;
            }
            CubeSettings.DeleteNonIntersectingCubes = deleteBadCubes;
            if (deleteBadCubes)
            {
                CubeSettings.MinIntersectionFractionPct = minFracPct;
            }

            ContinueExecution = true;
            DialogResult = true;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            ContinueExecution = false;
            DialogResult = false;
            Close();
        }

        private static bool TryParsePositive(string text, out double value)
        {
            return double.TryParse(text?.Replace(',', '.'),
                NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0;
        }
        private static bool TryParseList(string text, out List<double> values)
        {
            values = new List<double>();
            if (string.IsNullOrWhiteSpace(text)) return false;

            var parts = text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in parts)
            {
                if (!double.TryParse(p.Replace(',', '.'),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v <= 0)
                    return false;
                values.Add(v);
            }
            return values.Count > 0;
        }
    }
}