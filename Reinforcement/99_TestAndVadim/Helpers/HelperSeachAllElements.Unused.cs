using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    public partial class HelperSeachAllElements
    {
        // Альтернативная версия с WPF (если предпочитаете)
        private static string ShowInputDialogWpf(string prompt)
        {
            var dialog = new System.Windows.Window()
            {
                Title = "Ввод имени",
                Width = 300,
                Height = 150,
                WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen
            };

            var stackPanel = new System.Windows.Controls.StackPanel();

            var textBlock = new System.Windows.Controls.TextBlock
            {
                Text = prompt,
                Margin = new System.Windows.Thickness(10),
                TextWrapping = System.Windows.TextWrapping.Wrap
            };

            var textBox = new System.Windows.Controls.TextBox
            {
                Margin = new System.Windows.Thickness(10),
                Height = 25
            };

            var buttonPanel = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right
            };

            var okButton = new System.Windows.Controls.Button
            {
                Content = "OK",
                Width = 80,
                Margin = new System.Windows.Thickness(5)
            };

            var cancelButton = new System.Windows.Controls.Button
            {
                Content = "Cancel",
                Width = 80,
                Margin = new System.Windows.Thickness(5)
            };

            string result = null;

            okButton.Click += (s, e) =>
            {
                result = textBox.Text;
                dialog.DialogResult = true;
            };

            cancelButton.Click += (s, e) =>
            {
                dialog.DialogResult = false;
            };

            buttonPanel.Children.Add(okButton);
            buttonPanel.Children.Add(cancelButton);

            stackPanel.Children.Add(textBlock);
            stackPanel.Children.Add(textBox);
            stackPanel.Children.Add(buttonPanel);

            dialog.Content = stackPanel;

            if (dialog.ShowDialog() == true)
            {
                return result;
            }

            return null;
        }
    }
}
