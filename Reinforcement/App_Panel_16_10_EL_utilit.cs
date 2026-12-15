using System.Linq;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    public class App_Panel_16_10_EL_utilit
    {
        // 7. panelOV временная ничто так не временно как вечность
        public static void EL_utilit(RibbonPanel panel, string tabName)
        {
            App_Helper_Button.CreateButton("Свет", "Расстановка\n светильников", "Reinforcement.EL_panel_Light_without_boxes", Properties.Resources.ElRibbonFixture,
                 "Позволяет заменить кубики КУ1301 на светильники и патроны",
                 "Для работы плагина нужно иметь в проекте кубики",
                panel);

            App_Helper_Button.CreateButton("Гусак", "Гусак", "Reinforcement.EL_GusakRoof", Properties.Resources.ElRibbonRoofGooseneck,
                "Размещение Гусака", $"Имя семейства должно быть {EL_GusakRoof.list_Name.FirstOrDefault()}", panel);
            App_Helper_Button.CreateButton("Закладная\nплиты", "Закладная\nплиты", "Reinforcement.ZacladInSlab", Properties.Resources.ElRibbonSlabEmbed,
                "Размещение Закладная\nплиты", $"Имя семейства должно быть {ZacladInSlab.list_Name.FirstOrDefault()}", panel);
            App_Helper_Button.CreateButton("Закладная\nввода", "Закладная\nввода", "Reinforcement.EL_Vvod", Properties.Resources.ElRibbonEntryEmbed,
                "Размещение Закладная ввода", $"Имя семейства должно быть {EL_Vvod.list_Name.FirstOrDefault()}", panel);
            App_Helper_Button.CreateButton("Кубик\nплита круг", "Круглый кубик\nдля плиты", "Reinforcement.CubicCircle", Properties.Resources.ElRibbonSlabCircle,
                "Размещение Кубик_Перекрытие_Круг", $"Имя семейства должно быть {CubicCircle.list_Name.FirstOrDefault()}", panel);
            App_Helper_Button.CreateButton("Кубик\nплита прям", "Прямоугольный\nкубик для плиты", "Reinforcement.CubicSlabRectangle", Properties.Resources.ElRibbonSlabRectangle,
                "Размещение Кубик_Перекрытие_Прямоугольный", $"Имя семейства должно быть {CubicSlabRectangle.list_Name.FirstOrDefault()}", panel);
            App_Helper_Button.CreateButton("Кубик\nстена круг", "Круглый кубик\nдля стены", "Reinforcement.CubicWallCircle", Properties.Resources.ElRibbonWallCircle,
                "Размещение Кубик_Стена_Круг", $"Имя семейства должно быть {CubicWallCircle.list_Name.FirstOrDefault()}", panel);
            App_Helper_Button.CreateButton("Кубик\nстена прям", "Прямоугольный\nкубик для стены", "Reinforcement.CubicWallRectangle", Properties.Resources.ElRibbonWallRectangle,
                "Размещение Кубик_Стена_Прямоугольный", $"Имя семейства должно быть {CubicWallRectangle.list_Name.FirstOrDefault()}", panel);

        }
    }
}
