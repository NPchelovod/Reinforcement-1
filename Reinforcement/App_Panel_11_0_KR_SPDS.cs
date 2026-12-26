using Autodesk.Revit.UI;

using System.Linq;

namespace Reinforcement
{
    internal class App_Panel_11_0_KR_SPDS 
    {
       
        public static void KR_SPDS(RibbonPanel panelSpds, string tabName)
        {
            KrDrawingIcons.CreateButton("Линия обрыва", "Линия обрыва", "Reinforcement.DrBreakLineCommand", KrGlyph.BreakLine,
                "Размещение линии обрыва", $"Имя семейства должно быть {DrBreakLineCommand.list_Name.FirstOrDefault()}",
                panelSpds);

            RibbonItemData noteLine25mm = KrDrawingIcons.CreateButtonData("Выноска25", "Выноска 2,5 мм", "Reinforcement.NoteLineCommand25mm", KrGlyph.Leader25,
                "Размещение позиционной выноски 2,5 мм", $"Имя семейства должно быть {NoteLineCommand25mm.list_Name.FirstOrDefault()}");
            RibbonItemData noteLine35mm = KrDrawingIcons.CreateButtonData("Выноска35", "Выноска 3,5 мм", "Reinforcement.NoteLineCommand35mm", KrGlyph.Leader35,
                 "Размещение позиционной выноски 3,5 мм", $"Имя семейства должно быть {NoteLineCommand35mm.list_Name.FirstOrDefault()}");
            App_Helper_Button.CreateStackedItems(panelSpds, noteLine25mm, noteLine35mm, "Выноска25", "Выноска35", tabName);

            RibbonItemData concreteJoint = KrDrawingIcons.CreateButtonData("Шов бетонирования", "Шов бетонирования", "Reinforcement.ConcreteJointCommand", KrGlyph.ConcreteJoint,
                 "Размещение шва бетонирования в масштабе М50", $"Имя семейства должно быть {ConcreteJointCommand.list_Name.FirstOrDefault()}");
            RibbonItemData axisDirection = KrDrawingIcons.CreateButtonData("Строительная ось", "Строительная ось", "Reinforcement.AxisDirectionCommand", KrGlyph.Axis,
                 "Размещение строительной оси с возможностью преобразования в указатель ориентации оси", $"Имя семейства должно быть {AxisDirectionCommand.list_Name.FirstOrDefault()}");
            App_Helper_Button.CreateStackedItems(panelSpds, concreteJoint, axisDirection, "Шов бетонирования", "Строительная ось", tabName);

            RibbonItemData soilBorder = KrDrawingIcons.CreateButtonData("Граница грунта", "Граница грунта", "Reinforcement.SoilBorderCommand", KrGlyph.SoilBorder,
                 "Размещение границы грунта в масштабе М50", $"Имя семейства должно быть {SoilBorderCommand.list_Name.FirstOrDefault()}");
            RibbonItemData waterProof = KrDrawingIcons.CreateButtonData("Гидроизоляция", "Гидроизоляция", "Reinforcement.WaterProofCommand", KrGlyph.Waterproofing,
                "Размещение гидроизоляции в масштабе М50", $"Имя семейства должно быть {WaterProofCommand.list_Name.FirstOrDefault()}");
            App_Helper_Button.CreateStackedItems(panelSpds, soilBorder, waterProof, "Граница грунта", "Гидроизоляция", tabName);

            RibbonItemData section = KrDrawingIcons.CreateButtonData("Разрез", "Условный разрез", "Reinforcement.SectionCommand", KrGlyph.Section,
                 "Размещение условного разреза", $"Имя семейства должно быть {SectionCommand.list_Name.FirstOrDefault()}");
            RibbonItemData elevation = KrDrawingIcons.CreateButtonData("Высотная отметка", "Высотная отметка", "Reinforcement.ElevationCommand", KrGlyph.Elevation,
                 "Размещение высотной отметки", $"Имя семейства должно быть {ElevationCommand.list_Name.FirstOrDefault()}");
            App_Helper_Button.CreateStackedItems(panelSpds, section, elevation, "Разрез", "Высотная отметка", tabName);

            RibbonItemData serif = KrDrawingIcons.CreateButtonData("Засечка", "Засечка", "Reinforcement.SerifCommand", KrGlyph.Tick,
                 "Размещение засечки", $"Имя семейства должно быть {SerifCommand.list_Name.FirstOrDefault()}");
            RibbonItemData arrowView = KrDrawingIcons.CreateButtonData("Стрелка вида", "Стрелка вида", "Reinforcement.ArrowViewCommand", KrGlyph.ViewArrow,
                "Размещение стрелки вида", $"Имя семейства должно быть {ArrowViewCommand.list_Name.FirstOrDefault()}");
            App_Helper_Button.CreateStackedItems(panelSpds, serif, arrowView, "Засечка", "Стрелка вида", tabName);

            var wallPerforation = KrDrawingIcons.CreateButtonData("Перфорация стены", "Перфорация стены",
                "Reinforcement.Perforation_walls_Command", KrGlyph.WallPerforation,
                "Создаёт перфорацию в стене.", null);
            var slabPerforation = KrDrawingIcons.CreateButtonData("Перфорация перекрытия", "Перфорация перекрытия",
                "Reinforcement.Perforation_floor_Command", KrGlyph.SlabPerforation,
                "Создаёт перфорацию в перекрытии.", null);
            App_Helper_Button.CreateStackedItems(panelSpds, wallPerforation, slabPerforation,
                wallPerforation.Name, slabPerforation.Name, tabName);

        }
    }
}
