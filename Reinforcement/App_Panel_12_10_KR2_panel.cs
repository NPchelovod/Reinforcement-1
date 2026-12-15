using Autodesk.Revit.UI;
using System.Drawing;
using System.Windows.Media;

namespace Reinforcement

{
    internal class App_Panel_12_10_KR2_panel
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

            App_Helper_Button.AddMenuButton(item, "КубикАр", "Reinforcement.CreateCubesAtIntersections",
                "Создаёт кубики заданий в местах пересечения вентшахт с перекрытиями.", OV1, text: "Кубики\nпо вентшахтам");

            // Устанавливаем иконку для самой PulldownButton
            ImageSource imageSource = App_Helper_Button.Convert(OV1);
            item.LargeImage = imageSource;
        }
    }
}
