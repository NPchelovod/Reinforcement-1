using Autodesk.Revit.UI;
using System.Drawing;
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

        //private static RibbonPanel targetPanel;
        private static void FillPullDown(RibbonPanel ribbonPanel, PulldownButtonData data)
        {
            var item = ribbonPanel.AddItem(data) as PulldownButton;
            Image OV1 = Properties.Resources.file_excel_icon;
            Image OV2 = Properties.Resources.Properties;
            //предполагается тест и так далее
            App_Helper_Button.AddMenuButton(item, "Экспорт\nExcel", "Reinforcement.ExportImport",
                "Экспортирует данные спецификаций в Excel и импортирует их обратно.", OV1, text: "Спецификации и Excel");
            //App_Helper_Button.AddMenuButton(item, "Отверстия\n в плите", "Reinforcement.RoundDistanceForOpeningsInSlabs", "Дорабатывает отверстия в плите для корректного отображения в ведомости отверстий\n\nОкругляет привязки выбранных отверстий до 5 мм. Поворачивает отверстия, чтобы Ширина - был размер по Х. Поворачивает отверстия для корректного отображения знака проема", OV2);
            App_Helper_Button.AddMenuButton(item, "Арм/ВРС", "Reinforcement.CalculateSteelConsumptionCommand",
                "Рассчитывает расход стали по спецификациям арматуры для проверки ВРС.", OV1, text: "Проверить расход стали");

            App_Helper_Button.AddMenuButton(item, "Арм/Спец/ВРС", "Reinforcement.GenerateArmSpecificationCommand",
                "Собирает арматурные элементы из проектов и формирует спецификацию и ведомость расхода стали.", OV1, text: "Спецификация арматуры и ВРС");

            // Устанавливаем иконку для самой PulldownButton
            ImageSource imageSource = App_Helper_Button.Convert(OV1);
            item.LargeImage = imageSource;
        }
    }
}
