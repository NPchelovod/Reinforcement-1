using Autodesk.Revit.UI;

using System.Linq;

namespace Reinforcement
{
    internal class App_Panel_11_0_KR_SPDS 
    {
       
        public static void KR_SPDS(RibbonPanel panelSpds, string tabName)
        {
                App_Helper_Button.CreateButton("Линия обрыва", "Линия обрыва", "Reinforcement.DrBreakLineCommand", Properties.Resources.ES_BreakLine,
                "Размещение линии обрыва", $"Имя семейства должно быть {DrBreakLineCommand.list_Name.FirstOrDefault()}",
                panelSpds);

            RibbonItemData noteLine25mm = App_Helper_Button.CreateButtonData("Выноска25", "Выноска 2,5 мм", "Reinforcement.NoteLineCommand25mm", Properties.Resources.NoteLine_2_5,
                "Размещение позиционной выноски 2,5 мм", $"Имя семейства должно быть {NoteLineCommand25mm.list_Name.FirstOrDefault()}");
            RibbonItemData noteLine35mm = App_Helper_Button.CreateButtonData("Выноска35", "Выноска 3,5 мм", "Reinforcement.NoteLineCommand35mm", Properties.Resources.NoteLine_3_5,
                 "Размещение позиционной выноски 3,5 мм", $"Имя семейства должно быть {NoteLineCommand35mm.list_Name.FirstOrDefault()}");
            App_Helper_Button.CreateStackedItems(panelSpds, noteLine25mm, noteLine35mm, "Выноска25", "Выноска35", tabName);

            RibbonItemData concreteJoint = App_Helper_Button.CreateButtonData("Шов бетонирования", "Шов бетонирования", "Reinforcement.ConcreteJointCommand", Properties.Resources.ConcreteJoint,
                 "Размещение шва бетонирования в масштабе М50", $"Имя семейства должно быть {ConcreteJointCommand.list_Name.FirstOrDefault()}");
            RibbonItemData axisDirection = App_Helper_Button.CreateButtonData("Строительная ось", "Строительная ось", "Reinforcement.AxisDirectionCommand", Properties.Resources.Axes_orient,
                 "Размещение строительной оси с возможностью преобразования в указатель ориентации оси", $"Имя семейства должно быть {AxisDirectionCommand.list_Name.FirstOrDefault()}");
            App_Helper_Button.CreateStackedItems(panelSpds, concreteJoint, axisDirection, "Шов бетонирования", "Строительная ось", tabName);

            RibbonItemData soilBorder = App_Helper_Button.CreateButtonData("Граница грунта", "Граница грунта", "Reinforcement.SoilBorderCommand", Properties.Resources.SoilBorder,
                 "Размещение границы грунта в масштабе М50", $"Имя семейства должно быть {SoilBorderCommand.list_Name.FirstOrDefault()}");
            RibbonItemData waterProof = App_Helper_Button.CreateButtonData("Гидроизоляция", "Гидроизоляция", "Reinforcement.WaterProofCommand", Properties.Resources.WaterProof,
                "Размещение гидроизоляции в масштабе М50", $"Имя семейства должно быть {WaterProofCommand.list_Name.FirstOrDefault()}");
            App_Helper_Button.CreateStackedItems(panelSpds, soilBorder, waterProof, "Граница грунта", "Гидроизоляция", tabName);

            RibbonItemData section = App_Helper_Button.CreateButtonData("Разрез", "Условный разрез", "Reinforcement.SectionCommand", Properties.Resources.Section,
                 "Размещение условного разреза", $"Имя семейства должно быть {SectionCommand.list_Name.FirstOrDefault()}");
            RibbonItemData elevation = App_Helper_Button.CreateButtonData("Высотная отметка", "Высотная отметка", "Reinforcement.ElevationCommand", Properties.Resources.Elevation,
                 "Размещение высотной отметки", $"Имя семейства должно быть {ElevationCommand.list_Name.FirstOrDefault()}");
            App_Helper_Button.CreateStackedItems(panelSpds, section, elevation, "Разрез", "Высотная отметка", tabName);

            RibbonItemData serif = App_Helper_Button.CreateButtonData("Засечка", "Засечка", "Reinforcement.SerifCommand", Properties.Resources.Serif,
                 "Размещение засечки", $"Имя семейства должно быть {SerifCommand.list_Name.FirstOrDefault()}");
            RibbonItemData arrowView = App_Helper_Button.CreateButtonData("Стрелка вида", "Стрелка вида", "Reinforcement.ArrowViewCommand", Properties.Resources.Arrow_of_view,
                "Размещение стрелки вида", $"Имя семейства должно быть {ArrowViewCommand.list_Name.FirstOrDefault()}");
            App_Helper_Button.CreateStackedItems(panelSpds, serif, arrowView, "Засечка", "Стрелка вида", tabName);

            var wallPerforation = App_Helper_Button.CreateButtonData("Перфорация стены", "Перфорация стены",
                "Reinforcement.Perforation_walls_Command", Properties.Resources.SpdsWallPerforation,
                "Создаёт перфорацию в стене.", null);
            var slabPerforation = App_Helper_Button.CreateButtonData("Перфорация перекрытия", "Перфорация перекрытия",
                "Reinforcement.Perforation_floor_Command", Properties.Resources.SpdsSlabPerforation,
                "Создаёт перфорацию в перекрытии.", null);
            App_Helper_Button.CreateStackedItems(panelSpds, wallPerforation, slabPerforation,
                wallPerforation.Name, slabPerforation.Name, tabName);

        }
    }
}
