using Autodesk.Revit.UI;

using System.Linq;

namespace Reinforcement
{
    internal class App_Panel_11_2_KR_DetailReinf
    {
        public static void KR_DetailReinf(RibbonPanel panelDetailReinf, string tabName)
        {
            //3. PanelDetailReinf
            KrDrawingIcons.CreateButton("Точка", "Точка", "Reinforcement.RcEndCommand", KrGlyph.BarEnd,
                "Размещение арматурного стержня с торца", $"Имя семейства должно быть {RcEndCommand.list_Name.FirstOrDefault()}", panelDetailReinf);

            KrDrawingIcons.CreateButton("Сбоку", "Сбоку", "Reinforcement.RcLineCommand", KrGlyph.BarSide,
                "Размещение арматурного стержня сбоку", $"Имя семейства должно быть {RcLineCommand.list_Name.FirstOrDefault()}",
                panelDetailReinf);

            KrDrawingIcons.CreateButton("Хомут", "Хомут", "Reinforcement.RcHomutCommand", KrGlyph.Stirrup,
               "Размещение хомута", $"Имя семейства должно быть {RcHomutCommand.list_Name.FirstOrDefault()}",
               panelDetailReinf);

            RibbonItemData pRebarEqual = KrDrawingIcons.CreateButtonData("П-стержень равнополочный", "П-стержень равнополочный", "Reinforcement.PRebarEqualCommand", KrGlyph.EqualUBar,
                "Размещение равнополочного п-стержня", $"Имя семейства должно быть {PRebarEqualCommand.list_Name.FirstOrDefault()}");
            RibbonItemData pRebarNotEqual = KrDrawingIcons.CreateButtonData("П-стержень неравнополочный", "П-стержень неравнополочный", "Reinforcement.PRebarNotEqualCommand", KrGlyph.UnequalUBar,
                  "Размещение неравнополочного п-стержня", $"Имя семейства должно быть {PRebarNotEqualCommand.list_Name.FirstOrDefault()}");

            App_Helper_Button.CreateStackedItems(panelDetailReinf, pRebarEqual, pRebarNotEqual, "П-стержень равнополочный", "П-стержень неравнополочный", tabName);

            RibbonItemData gRebar = KrDrawingIcons.CreateButtonData("Г-стержень", "Г-стержень", "Reinforcement.RcGRebarCommand", KrGlyph.LBar,
                 "Размещение Г-стержня", $"Имя семейства должно быть {RcGRebarCommand.list_Name.FirstOrDefault()}");
            RibbonItemData shpilka = KrDrawingIcons.CreateButtonData("Шпилька", "Шпилька", "Reinforcement.RcShpilkaCommand", KrGlyph.Tie,
                "Размещение шпильки",
               $"Для размещения нужно выделить два арматурных стержня в сечении по которым построится шпилька\n" +
                 $"Имя семейства должно быть {RcShpilkaCommand.FamName}");

            App_Helper_Button.CreateStackedItems(panelDetailReinf, gRebar, shpilka, "Г-стержень", "Шпилька", tabName);
        }

    }
}
