using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;

namespace Reinforcement
{
    public partial class RoundOpeningsSettingsWindow : Window
    {
        /// <summary>Признак того, что пользователь нажал «Продолжить» (а не «Отмена»/крестик).</summary>
        public bool ContinueExecution { get; private set; } = false;

        /// <summary>
        /// Срабатывает после сохранения настроек по кнопке «Продолжить».
        /// Окно немодальное, поэтому обработку запускает подписчик (ExternalEvent).
        /// </summary>
        public event Action ContinueRequested;

        /// <summary>Защита от рекурсии при взаимном снятии галочек области поиска.</summary>
        private bool _scopeSync;

        public RoundOpeningsSettingsWindow()
        {
            InitializeComponent();
            LoadFromSettings();
        }

        private void LoadFromSettings()
        {
            RoundCoordinatesCheckBox.IsChecked = RoundOpeningsSettings.RoundCoordinates;
            CoordStepTextBox.Text = RoundOpeningsSettings.CoordinateStepMm.ToString(CultureInfo.InvariantCulture);
            RotateCubesCheckBox.IsChecked = RoundOpeningsSettings.RotateCubes;
            RoundCubeSizesCheckBox.IsChecked = RoundOpeningsSettings.RoundCubeSizes;
            CubeSizeStepTextBox.Text = RoundOpeningsSettings.CubeSizeStepMm.ToString(CultureInfo.InvariantCulture);
            MinWidthTextBox.Text = RoundOpeningsSettings.MinWidthMm.ToString(CultureInfo.InvariantCulture);
            MinLengthTextBox.Text = RoundOpeningsSettings.MinLengthMm.ToString(CultureInfo.InvariantCulture);
            SkipSmallSizesCheckBox.IsChecked = RoundOpeningsSettings.SkipIfSmallerThanMin;

            UseAllowedWidthsCheckBox.IsChecked = RoundOpeningsSettings.UseAllowedWidths;
            AllowedWidthsTextBox.Text = string.Join(", ", RoundOpeningsSettings.AllowedWidthsMm);
            UseAllowedLengthsCheckBox.IsChecked = RoundOpeningsSettings.UseAllowedLengths;
            AllowedLengthsTextBox.Text = string.Join(", ", RoundOpeningsSettings.AllowedLengthsMm);

            FamilyNameTextBox.Text = RoundOpeningsSettings.FamilyNamePart;
            LengthParamTextBox.Text = RoundOpeningsSettings.LengthParamName;
            WidthParamTextBox.Text = RoundOpeningsSettings.WidthParamName;

            TakeFamilyFromSelectionCheckBox.IsChecked = RoundOpeningsSettings.TakeFamilyFromSelection;

            // три взаимоисключающие галочки области поиска ставим без срабатывания обработчиков
            _scopeSync = true;
            try
            {
                ScopeSelectionCheckBox.IsChecked = RoundOpeningsSettings.Scope == RoundOpeningsScope.Selection;
                ScopeViewCheckBox.IsChecked = RoundOpeningsSettings.Scope == RoundOpeningsScope.CurrentView;
                ScopeProjectCheckBox.IsChecked = RoundOpeningsSettings.Scope == RoundOpeningsScope.WholeProject;
            }
            finally
            {
                _scopeSync = false;
            }

            // страховка: если в настройках неожиданное значение — работаем «из выделенного»
            if (ScopeSelectionCheckBox.IsChecked != true
                && ScopeViewCheckBox.IsChecked != true
                && ScopeProjectCheckBox.IsChecked != true)
            {
                ScopeSelectionCheckBox.IsChecked = true;
            }

            UpdateFamilyEnabledState();
            UpdateEnabledState();
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {

                string fam = (FamilyNameTextBox.Text ?? "").Trim();
                bool takeFamilyFromSelection = TakeFamilyFromSelectionCheckBox.IsChecked == true;
                if (!takeFamilyFromSelection && string.IsNullOrEmpty(fam))
                    throw new FormatException("Поле «Имя семейства» не должно быть пустым. " +
                                              "Либо включите «Семейство взять из выделенного».");

                string lenParam = (LengthParamTextBox.Text ?? "").Trim();
                if (string.IsNullOrEmpty(lenParam))
                    throw new FormatException("Поле «Параметр Длина» не должно быть пустым.");

                string wParam = (WidthParamTextBox.Text ?? "").Trim();
                if (string.IsNullOrEmpty(wParam))
                    throw new FormatException("Поле «Параметр Ширина» не должно быть пустым.");

                // Пустое поле оставляем как было: при «взять из выделенного» оно не используется,
                // а прежнее значение пригодится, когда галочку снимут.
                if (!string.IsNullOrEmpty(fam))
                    RoundOpeningsSettings.FamilyNamePart = fam;
                RoundOpeningsSettings.LengthParamName = lenParam;
                RoundOpeningsSettings.WidthParamName = wParam;

                RoundOpeningsSettings.TakeFamilyFromSelection = takeFamilyFromSelection;
                RoundOpeningsSettings.Scope =
                    ScopeViewCheckBox.IsChecked == true ? RoundOpeningsScope.CurrentView :
                    ScopeProjectCheckBox.IsChecked == true ? RoundOpeningsScope.WholeProject :
                    RoundOpeningsScope.Selection;

                RoundOpeningsSettings.RoundCoordinates = RoundCoordinatesCheckBox.IsChecked == true;
                if (RoundOpeningsSettings.RoundCoordinates)
                    RoundOpeningsSettings.CoordinateStepMm = ParsePositive(CoordStepTextBox.Text, "Шаг округления координат");

                RoundOpeningsSettings.RotateCubes = RotateCubesCheckBox.IsChecked == true;
                RoundOpeningsSettings.RoundCubeSizes = RoundCubeSizesCheckBox.IsChecked == true;
                RoundOpeningsSettings.CubeSizeStepMm = ParsePositive(CubeSizeStepTextBox.Text, "Шаг округления размеров");
                RoundOpeningsSettings.MinWidthMm = ParsePositive(MinWidthTextBox.Text, "Мин. ширина");
                RoundOpeningsSettings.MinLengthMm = ParsePositive(MinLengthTextBox.Text, "Мин. длина");
                RoundOpeningsSettings.SkipIfSmallerThanMin = SkipSmallSizesCheckBox.IsChecked == true;

                RoundOpeningsSettings.UseAllowedWidths = UseAllowedWidthsCheckBox.IsChecked == true;
                RoundOpeningsSettings.AllowedWidthsMm = ParseList(AllowedWidthsTextBox.Text);
                RoundOpeningsSettings.UseAllowedLengths = UseAllowedLengthsCheckBox.IsChecked == true;
                RoundOpeningsSettings.AllowedLengthsMm = ParseList(AllowedLengthsTextBox.Text);

                ContinueExecution = true;

                // Окно немодальное: DialogResult не выставляем, а сообщаем подписчику.
                var handler = ContinueRequested;
                ContinueRequested = null;
                Close();
                if (handler != null) handler();
            }
            catch (FormatException ex)
            {
                MessageBox.Show(ex.Message, "Ошибка ввода", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            ContinueExecution = false;
            Close();
        }

        // ===== Семейство из выделенного =====
        private void TakeFamilyFromSelection_Changed(object sender, RoutedEventArgs e)
            => UpdateFamilyEnabledState();

        private void UpdateFamilyEnabledState()
        {
            if (FamilyNameTextBox == null) return;

            bool fromSelection = TakeFamilyFromSelectionCheckBox.IsChecked == true;
            FamilyNameTextBox.IsEnabled = !fromSelection;
            FamilyNameTextBox.Opacity = fromSelection ? 0.5 : 1.0;
        }

        // ===== Область поиска: три взаимоисключающие галочки =====
        private void Scope_Checked(object sender, RoutedEventArgs e)
        {
            if (_scopeSync) return;

            var box = sender as System.Windows.Controls.CheckBox;
            if (box == null) return;

            _scopeSync = true;
            try
            {
                if (box != ScopeSelectionCheckBox) ScopeSelectionCheckBox.IsChecked = false;
                if (box != ScopeViewCheckBox) ScopeViewCheckBox.IsChecked = false;
                if (box != ScopeProjectCheckBox) ScopeProjectCheckBox.IsChecked = false;
            }
            finally
            {
                _scopeSync = false;
            }
        }

        private void Scope_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_scopeSync) return;

            // хотя бы одна галочка должна остаться: последнюю не даём снять
            if (ScopeSelectionCheckBox.IsChecked != true
                && ScopeViewCheckBox.IsChecked != true
                && ScopeProjectCheckBox.IsChecked != true)
            {
                var box = sender as System.Windows.Controls.CheckBox;
                if (box == null) return;

                _scopeSync = true;
                try { box.IsChecked = true; }
                finally { _scopeSync = false; }
            }
        }

        // ===== Обработчики для актуализации видимости полей =====
        private void RoundCubeSizes_Checked(object sender, RoutedEventArgs e) => UpdateEnabledState();
        private void RoundCubeSizes_Unchecked(object sender, RoutedEventArgs e) => UpdateEnabledState();
        private void UseAllowedWidths_Checked(object sender, RoutedEventArgs e) => UpdateEnabledState();
        private void UseAllowedWidths_Unchecked(object sender, RoutedEventArgs e) => UpdateEnabledState();
        private void UseAllowedLengths_Checked(object sender, RoutedEventArgs e) => UpdateEnabledState();
        private void UseAllowedLengths_Unchecked(object sender, RoutedEventArgs e) => UpdateEnabledState();

        private void UpdateEnabledState()
        {
            // Основные поля уже привязаны через Binding IsEnabled — здесь только
            // дополнительная логика: если разрешённые ширины/длины заданы,
            // шаг для этого измерения игнорируется. Визуально это уже отражено
            // в подсказке под полями. Оставлено для будущих проверок.
            bool useAW = UseAllowedWidthsCheckBox.IsChecked == true;
            bool useAL = UseAllowedLengthsCheckBox.IsChecked == true;
            // Пример: можно подсветить CubeSizeStepTextBox серым, если обе галки взведены —
            // но шаг всё равно сохраняем, чтобы при снятии галки вернуться к нему.
            CubeSizeStepTextBox.Opacity = (useAW && useAL) ? 0.5 : 1.0;
        }

        // ===== Хелперы парсинга =====
        private static double ParsePositive(string text, string fieldName)
        {
            if (double.TryParse((text ?? "").Trim().Replace(',', '.'),
                NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                && v > 0)
                return v;
            throw new FormatException($"Поле «{fieldName}» должно быть положительным числом.");
        }

        private static List<double> ParseList(string text)
        {
            var result = new List<double>();
            if (string.IsNullOrWhiteSpace(text)) return result;
            foreach (var part in text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (double.TryParse(part.Replace(',', '.'),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0)
                    result.Add(v);
            }
            return result.Distinct().OrderBy(x => x).ToList();
        }
    }
}