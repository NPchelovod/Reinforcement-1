using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TextBox = System.Windows.Controls.TextBox;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class App_Dimensions_MultipleOfX : IExternalCommand
    {
        private static double lastStepMm = 100;

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication application = commandData.Application;
            if (application.ActiveUIDocument == null)
                return Result.Cancelled;

            var input = new TextBox
            {
                Text = lastStepMm.ToString("G", CultureInfo.CurrentCulture),
                Margin = new Thickness(0, 8, 0, 12),
                MinHeight = 26
            };
            var apply = new Button { Content = "Применить", IsDefault = true, MinWidth = 100 };
            var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 85, Margin = new Thickness(8, 0, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(apply);
            buttons.Children.Add(cancel);
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = "Шаг кратности, мм" });
            panel.Children.Add(input);
            panel.Children.Add(buttons);
            var dialog = new Window
            {
                Title = "Префикс кратных размеров",
                Content = panel,
                Width = 330,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            new WindowInteropHelper(dialog) { Owner = application.MainWindowHandle };
            dialog.Loaded += (sender, args) =>
            {
                input.Focus();
                input.SelectAll();
            };
            double step = lastStepMm;
            apply.Click += (sender, args) =>
            {
                if (!double.TryParse(input.Text.Trim().Replace(',', '.'), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out step) || !(step > 0) || double.IsInfinity(step))
                {
                    MessageBox.Show(dialog, "Укажите положительный шаг в миллиметрах, например 125 или 62,5.",
                        dialog.Title, MessageBoxButton.OK, MessageBoxImage.Information);
                    input.Focus();
                    input.SelectAll();
                    return;
                }
                dialog.DialogResult = true;
            };
            if (dialog.ShowDialog() != true)
                return Result.Cancelled;

            lastStepMm = step;
            return App_Dimensions_MultipleOf200.Exec(commandData, ref message, elements, step, 0, customStep: true);
        }
    }
}
