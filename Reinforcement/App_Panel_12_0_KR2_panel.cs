using Autodesk.Revit.UI;
using System.Drawing;
using System.Windows.Media;

namespace Reinforcement

{
    internal class App_Panel_12_0_KR2_panel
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
            Image OV1 = Properties.Resources.ES_OV_for_KR;

            App_Helper_Button.AddMenuButton(item, "КубикАр", "Reinforcement.CreateCubesAtIntersections",
                "Создаёт кубики заданий в местах пересечения вентшахт с перекрытиями.", OV1, text: "Кубики\nпо вентшахтам");

            App_Helper_Button.AddMenuButton(item, "ExcelModel", typeof(CreateExcelModelCommand).FullName,
                "Строит объёмное тело по контуру X, Y, Z из книги Excel.", Properties.Resources.file_excel_icon,
                text: "Тело\nиз Excel",
                longDescription: "Укажите точки по периметру на одной отметке Z в миллиметрах. Выберите категорию Revit и высоту выдавливания.");

            // Устанавливаем иконку для самой PulldownButton
            ImageSource imageSource = App_Helper_Button.Convert(OV1);
            item.LargeImage = imageSource;
        }
    }
}
