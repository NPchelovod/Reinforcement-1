using Autodesk.Revit.UI;
using System.Drawing;
using System.Reflection;
using System.Windows.Media;

namespace Reinforcement

{
    internal class App_Panel_1_81_KR_Export
    {
        public static void AddSplitButton(RibbonPanel ribbonPanel, string name)
        {
            var data = new SplitButtonData(name, name);
            FillPullDown(ribbonPanel, data);
        }

        public static void AddPullDownButton(RibbonPanel ribbonPanel, string name)
        {
            var data = new PulldownButtonData(name, name);
            FillPullDown(ribbonPanel, data);
        }
        private static readonly string assemblyPath = Assembly.GetExecutingAssembly().Location;
        //private static RibbonPanel targetPanel;
        private static void FillPullDown(RibbonPanel ribbonPanel, PulldownButtonData data)
        {
            var item = ribbonPanel.AddItem(data) as PulldownButton;
            Image OV1 = Properties.Resources.file_excel_icon;
            Image OV2 = Properties.Resources.Properties;
            //предполагается тест и так далее
            App_Helper_Button.AddButtonToPullDownButton(item, "Экспорт\nExcel", assemblyPath, "Reinforcement.ExportImport", "Позволяет импортировать или экспортировать\nданные спецификаций из/в Excel", OV1);
            //App_Helper_Button.AddButtonToPullDownButton(item, "Отверстия\n в плите", assemblyPath, "Reinforcement.RoundDistanceForOpeningsInSlabs", "Дорабатывает отверстия в плите для корректного отображения в ведомости отверстий\n\nОкругляет привязки выбранных отверстий до 5 мм. Поворачивает отверстия, чтобы Ширина - был размер по Х. Поворачивает отверстия для корректного отображения знака проема", OV2);
            App_Helper_Button.AddButtonToPullDownButton(item, "Арм/ВРС", assemblyPath, "Reinforcement.CalculateSteelConsumptionCommand", "Позволяет проверить ВРС из спецификаций гнутых и тд", OV1);

            App_Helper_Button.AddButtonToPullDownButton(item, "Арм/Спец/ВРС", assemblyPath, "Reinforcement.GenerateArmSpecificationCommand", "Генерация спецификации и ВРС, сбор арматурных элементов из проектов", OV1);

            // Устанавливаем иконку для самой PulldownButton
            ImageSource imageSource = App_Helper_Button.Convert(OV1);
            item.LargeImage = imageSource;
        }
    }
}
