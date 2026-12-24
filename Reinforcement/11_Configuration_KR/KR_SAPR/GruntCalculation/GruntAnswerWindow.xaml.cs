using System;
using System.Collections.Generic;
using System.Windows;
using Microsoft.Win32;
using System.IO;
using System.Collections.ObjectModel;
using System.Linq;


namespace Reinforcement
{
    public partial class GruntAnswerWindow : Window
    {
        // Свойство для привязки данных
        // ObservableCollection автоматически уведомляет интерфейс об изменениях
        public ObservableCollection<DataLayer> LayersDataOC { get; } = new ObservableCollection<DataLayer>();
        GruntCalculationWindow MainWindow = null;
        public GruntAnswerWindow(GruntCalculationWindow mainWindow, List<DataLayer> dataLayers)
        {
            try
            {
                InitializeComponent();
                MainWindow = mainWindow;
                Owner = mainWindow;

                // Устанавливаем DataContext и привязываем коллекцию
                DataContext = this;

                // Очищаем и заполняем коллекцию
                LayersDataOC.Clear();
                foreach (var d in dataLayers)
                {
                    LayersDataOC.Add(d);
                }

                // Проверяем результат
                int rowCount = LayersDataOC.Count;
                if (rowCount == 0)
                {
                    MessageBox.Show($"В dataLayers получено {dataLayers.Count} записей, но коллекция пуста.\nПроверьте класс DataLayer.",
                        "Предупреждение", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else
                {
                    // Проверяем, что данные правильно привязались
                    //MessageBox.Show($"Добавлено {rowCount} строк в коллекцию. Проверка: {LayersDataOC[0].NumLayer}, {LayersDataOC[0].ZRelative}",
                    //    "Отладка", MessageBoxButton.OK, MessageBoxImage.Information);
                    UpdateSummaryInfo();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка: {ex.Message}\n{ex.StackTrace}", "Ошибка",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                this.Close();
            }
        }
        

        
        private void UpdateSummaryInfo()
        {
            // Исправляем на LayersDataOC
            if (LayersDataOC != null && LayersDataOC.Any())
            {
                var lastLayer = LayersDataOC.Last();
                txtTotalSettlement.Text = $"Итоговая осадка: {lastLayer.Osadka:F1} мм. ИЛИ с учётом грунта котлована {lastLayer.Osadka2:F1} мм. ";

                txtCompressibleThickness.Text = $"Сжимаемая толща: {lastLayer.ZRelative:F2} м";
                txtSummary.Text = $"Всего слоев: {LayersDataOC.Count}";
                //if
                //{
                //    txtConditionCheck.Text = "⚠ Расчет остановлен по предельной глубине";
                //}
            }
        }


        private void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                SaveFileDialog saveFileDialog = new SaveFileDialog();
                saveFileDialog.Filter = "CSV файлы (*.csv)|*.csv|Все файлы (*.*)|*.*";
                saveFileDialog.FileName = $"Результаты_расчета_осадки_{DateTime.Now:yyyyMMdd_HHmm}.csv";
                saveFileDialog.DefaultExt = ".csv";

                if (saveFileDialog.ShowDialog() == true)
                {
                    using (StreamWriter writer = new StreamWriter(saveFileDialog.FileName, false, System.Text.Encoding.UTF8))
                    {
                        // Заголовок с пояснениями
                        writer.WriteLine("Результаты расчета осадки свайного фундамента методом послойного суммирования");
                        writer.WriteLine($"Дата расчета: {DateTime.Now:dd.MM.yyyy HH:mm}");
                        writer.WriteLine("Согласно СП 22.13330.2016 и СП 24.13330.2021 \"Свайные фундаменты\"");
                        writer.WriteLine();

                        // Основные заголовки столбцов
                        writer.WriteLine("№ слоя;Относ. глубина Z, м;Абс. отметка, м;Коэф. 2Z/B;Коэф. α;Плотность ρ, т/м³;Модуль E, МПа;γ·h, т/м²;σ_zg, т/м²;P₀, т/м²;σ_zp, т/м²;P₀-σ_zp, т/м²;σ_zy0, т/м²;σ_zy, т/м²;ΔS, мм;ΣS, мм");
                        writer.WriteLine(";Z [м];Абс. отм. [м];2Z/B;α;ρ [т/м³];E [МПа];γ·h [т/м²];σ_zg [т/м²];P₀ [т/м²];σ_zp [т/м²];P₀-σ_zp [т/м²];σ_zy0 [т/м²];σ_zy [т/м²];ΔS [мм];ΣS [мм]");

                        // Единицы измерения отдельной строкой
                        writer.WriteLine(";-;-;-;-;-;-;-;-;-;-;-;-;-;-;-");

                        // Данные
                        foreach (var layer in LayersDataOC)
                        {
                            writer.WriteLine(
                                $"{layer.NumLayer};" +
                                $"{layer.ZRelative:F2};" +
                                $"{layer.ZAbs:F2};" +
                                $"{layer.KZB:F2};" +
                                $"{layer.A:F4};" +
                                $"{layer.Density:F3};" +
                                $"{layer.Mpa:F2};" +
                                $"{layer.YiHi:F2};" +
                                $"{layer.SYiHi:F2};" +
                                $"{layer.P0:F2};" +
                                $"{layer.Pz:F2};" +
                                $"{layer.P0minesPz:F2};" +
                                $"{(layer.GetType().GetProperty("SzY0") != null ? Convert.ToDouble(layer.GetType().GetProperty("SzY0")?.GetValue(layer, null) ?? 0).ToString("F2") : "0.00")};" +
                                $"{(layer.GetType().GetProperty("SzY") != null ? Convert.ToDouble(layer.GetType().GetProperty("SzY")?.GetValue(layer, null) ?? 0).ToString("F2") : "0.00")};" +
                                $"{layer.AddOsadka:F1};" +
                                $"{layer.Osadka:F1}");
                        }

                        // Итоговая информация
                        writer.WriteLine();
                        writer.WriteLine("ИТОГИ РАСЧЕТА");
                        writer.WriteLine("=============");

                        if (LayersDataOC.Any())
                        {
                            var lastLayer = LayersDataOC.Last();

                            // Основные результаты
                            writer.WriteLine($"Итоговая осадка фундамента S;{lastLayer.Osadka:F1} мм");
                            writer.WriteLine($"Глубина сжимаемой толщи Hсж;{lastLayer.ZRelative:F2} м");
                            writer.WriteLine($"Абс. отметка низа сжимаемой толщи;{lastLayer.ZAbs:F2} м");
                            writer.WriteLine($"Количество расчетных слоев;{LayersDataOC.Count}");
                            writer.WriteLine($"Толщина расчетного слоя;{CalculateDepth.step} м");

                            // Проверка условия прекращения расчета
                            bool conditionMet = lastLayer.Pz <= GruntCalculationWindow.kOstanove * lastLayer.SYiHi;
                            writer.WriteLine($"Условие прекращения σ_zp ≤ {GruntCalculationWindow.kOstanove}σ_zg;{(conditionMet ? "Выполнено" : "Не выполнено (расчет по min глубине)")}");

                            if (conditionMet)
                            {
                                writer.WriteLine($"Соотношение σ_zp/σ_zg на глубине Hсж;{(lastLayer.Pz / lastLayer.SYiHi):F3}");
                            }

                            // Дополнительная информация
                            writer.WriteLine();
                            writer.WriteLine("ДОПОЛНИТЕЛЬНАЯ ИНФОРМАЦИЯ");
                            writer.WriteLine("=========================");
                            writer.WriteLine($"Дата экспорта;{DateTime.Now:dd.MM.yyyy HH:mm}");
                            writer.WriteLine($"Версия программы;Reinforcement — обработка грунта");
                            writer.WriteLine($"Примечание;Экспорт данных для отчета");

                            // Формулы для справки
                            writer.WriteLine();
                            writer.WriteLine("ФОРМУЛЫ РАСЧЕТА");
                            writer.WriteLine("===============");
                            writer.WriteLine("σ_zg = Σ(γi·hi) - напряжение от собственного веса грунта");
                            writer.WriteLine("σ_zp = P₀·α - дополнительное напряжение от сооружения");
                            writer.WriteLine("ΔS = β·(σ_zp·h)/E - осадка отдельного слоя");
                            writer.WriteLine("где β = 0.8, E - модуль деформации [МПа]");
                            writer.WriteLine($"Условие прекращения: σ_zp ≤ {GruntCalculationWindow.kOstanove}σ_zg");
                        }
                    }

                    // Показать сообщение об успехе с дополнительной информацией
                    var message = $"Данные успешно экспортированы в файл:\n{saveFileDialog.FileName}\n\n" +
                                 $"Итоговая осадка: {LayersDataOC.Last().Osadka:F1} мм\n" +
                                 $"Глубина сжимаемой толщи: {LayersDataOC.Last().ZRelative:F2} м\n" +
                                 $"Количество слоев: {LayersDataOC.Count}";

                    MessageBox.Show(message, "Экспорт завершен",
                        MessageBoxButton.OK, MessageBoxImage.Information);

                    // Опционально: открыть папку с файлом
                    var result = MessageBox.Show("Открыть папку с сохраненным файлом?",
                        "Открыть папку", MessageBoxButton.YesNo, MessageBoxImage.Question);

                    if (result == MessageBoxResult.Yes)
                    {
                        string folderPath = System.IO.Path.GetDirectoryName(saveFileDialog.FileName);
                        System.Diagnostics.Process.Start("explorer.exe", folderPath);
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                MessageBox.Show("Нет доступа для записи в выбранную папку.\n" +
                               "Попробуйте выбрать другую папку или запустите программу от имени администратора.",
                               "Ошибка доступа", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (IOException ioEx)
            {
                MessageBox.Show($"Ошибка ввода-вывода: {ioEx.Message}\n" +
                               "Возможно, файл используется другой программой.",
                               "Ошибка записи", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка при экспорте: {ex.Message}\n" +
                               $"Стек вызовов: {ex.StackTrace}",
                               "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);

                // Логирование ошибки
                try
                {
                    string logPath = System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "SpecGRUNT", "error_log.txt");

                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(logPath));

                    System.IO.File.AppendAllText(logPath,
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} - Ошибка экспорта: {ex.Message}\n" +
                        $"{ex.StackTrace}\n\n");
                }
                catch { }
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }
    }
}