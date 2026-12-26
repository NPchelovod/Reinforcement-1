using Autodesk.Revit.UI;

using System.Linq;

namespace Reinforcement
{
    public class App_Panel_11_1_KR_SketchReinf
    {
        public static void KR_SketchReinf(RibbonPanel panelSketchReinf, string tabName)
        {
            KrDrawingIcons.CreateButton("Доборные стержни", "Доборные\nстержни", "Reinforcement.RcAddCommand",
                      KrGlyph.AdditionalBars,
                      "Размещение доборных арматурных стержней", $"Имя семейства должно быть {RcAddCommand.list_Name.FirstOrDefault()}",
                      panelSketchReinf);

            KrDrawingIcons.CreateButton("Фоновое армирование", "Фоновое\nармирование", "Reinforcement.RcFonCommand", KrGlyph.BackgroundMesh,
                    "Размещение фонового армирования", $"Имя семейства должно быть {RcFonCommand.list_Name.FirstOrDefault()}",
                   panelSketchReinf);

            RibbonItemData distrPRebar = KrDrawingIcons.CreateButtonData("Распределение П и Г-стержней", "Распределение П и Г-стержней", "Reinforcement.PRebarDistribCommand", KrGlyph.BarDistribution,
                     "Размещение распределения П и Г-стержней", $"Имя семейства должно быть {PRebarDistribCommand.list_Name.FirstOrDefault()}");
            RibbonItemData distrHomut = KrDrawingIcons.CreateButtonData("Распределение хомутов", "Распределение хомутов", "Reinforcement.HomutDistribCommand", KrGlyph.StirrupDistribution,
               "Размещение распределения хомутов", $"Имя семейства должно быть {HomutDistribCommand.list_Name.FirstOrDefault()}");

            App_Helper_Button.CreateStackedItems(panelSketchReinf, distrPRebar, distrHomut, "Распределение П и Г-стержней", "Распределение хомутов", tabName);

        }
    }
}
