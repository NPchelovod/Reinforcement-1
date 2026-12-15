using Autodesk.Revit.DB;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;

namespace Reinforcement
{
    public partial class ExcelModelWindow : Window
    {
        internal ExcelModelWindow(IReadOnlyList<Category> categories)
        {
            InitializeComponent();
            CategoryList.ItemsSource = categories;
            CategoryList.SelectedIndex = 0;
        }

        internal IReadOnlyList<ExcelContourPoint> Points { get; private set; }
        internal ElementId CategoryId { get; private set; }
        internal double HeightMm { get; private set; }
        internal string ModelName { get; private set; }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Выберите книгу с координатами",
                Filter = "Книга Excel (*.xlsx;*.xls;*.xlsm)|*.xlsx;*.xls;*.xlsm",
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) != true) return;

            InputError.Text = string.Empty;
            try
            {
                string path = dialog.FileName;
                var names = ExcelContourReader.GetSheetNames(path);
                WorkbookPath.Text = path;
                WorkbookPath.ToolTip = path;
                SheetList.ItemsSource = names;
                SheetList.SelectedIndex = 0;
                SheetList.IsEnabled = names.Count > 1;
                BuildButton.IsEnabled = names.Count > 0;
            }
            catch (Exception error) when (IsWorkbookError(error))
            {
                InputError.Text = "Не удалось открыть книгу Excel. " + error.Message;
            }
        }

        private void Build_Click(object sender, RoutedEventArgs e)
        {
            InputError.Text = string.Empty;
            if (!(CategoryList.SelectedItem is Category category) || !(SheetList.SelectedItem is string sheet))
                return;

            // Минус из Excel или из текста подсказки также допустим.
            var heightText = HeightInput.Text.Replace('−', '-');
            if (!ExcelContourReader.TryReadNumber(heightText, out double height) || height == 0)
            {
                InputError.Text = "Укажите ненулевую высоту в миллиметрах.";
                HeightInput.Focus();
                return;
            }

            try
            {
                Points = ExcelContourReader.Read(WorkbookPath.Text, sheet);
            }
            catch (Exception error) when (IsWorkbookError(error))
            {
                InputError.Text = error.Message;
                return;
            }

            HeightMm = height;
            CategoryId = category.Id;
            ModelName = Path.GetFileNameWithoutExtension(WorkbookPath.Text) + " — " + sheet;
            DialogResult = true;
        }

        private static bool IsWorkbookError(Exception error) =>
            error is IOException || error is UnauthorizedAccessException ||
            error is ExcelDataReader.Exceptions.ExcelReaderException || error is InvalidDataException ||
            error is System.Xml.XmlException;
    }
}
