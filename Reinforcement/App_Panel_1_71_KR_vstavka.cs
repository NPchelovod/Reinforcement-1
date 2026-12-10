using Autodesk.Revit.UI;
using System.Drawing;
using System.Windows.Media;

namespace Reinforcement
{
    public class App_Panel_1_71_KR_vstavka
    {

        public static void AddSplitButton(RibbonPanel ribbonPanel, string name)
        {
            var data = new SplitButtonData(name, name);
            FillPullDown(ribbonPanel, data);
        }

        //private static RibbonPanel targetPanel;
        private static void FillPullDown(RibbonPanel ribbonPanel, PulldownButtonData data)
        {
            var item = ribbonPanel.AddItem(data) as PulldownButton;
            Image OV1 = Properties.Resources.hole_in_walls;

            Image OV2 = Properties.Resources.LestnicaMK;
            App_Helper_Button.AddMenuButton(item, "Перфорация\n стены", "Reinforcement.Perforation_walls_Command",
                "Создаёт перфорацию в стене.", OV1, text: "Перфорация стены");
            App_Helper_Button.AddMenuButton(item, "Перфорация\n перекрытия", "Reinforcement.Perforation_floor_Command",
                "Создаёт перфорацию в перекрытии.", OV1, text: "Перфорация перекрытия");

            App_Helper_Button.AddMenuButton(item, "Лестница\nМеталл", "Reinforcement.GeneratorLestnicaMK",
                "Создаёт модель металлической лестницы.", OV2, text: "Металлическая лестница");

            // Устанавливаем иконку для самой PulldownButton
            ImageSource imageSource = App_Helper_Button.Convert(OV1);
            item.LargeImage = imageSource;
        }
     
    }
}
