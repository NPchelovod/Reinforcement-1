using System;
using System.Windows;

namespace Reinforcement.CopySelectedSchedules
{
    public partial class ViewCopySelectedSchedules : Window
    {
        public ViewCopySelectedSchedules(ViewModelCopySelectedSchedules viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }

        private void Apply(object sender, RoutedEventArgs e)
        {
            var viewModel = (ViewModelCopySelectedSchedules)DataContext;
            string result;
            try
            {
                result = viewModel.Apply();
            }
            catch (Exception ex)
            {
                if (!(ex is ArgumentException))
                    AppErrors.LogError(ex);
                ErrorText.Text = ex.Message;
                ErrorText.Visibility = Visibility.Visible;
                return;
            }

            MessageBox.Show(this, result, Title, MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
        }
    }
}
