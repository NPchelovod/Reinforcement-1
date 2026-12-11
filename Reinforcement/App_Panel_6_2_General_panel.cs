using Autodesk.Revit.UI;
using System.Drawing;

namespace Reinforcement
{
    public class App_Panel_6_2_General_panel
    {
        public static void AddSplitButton(RibbonPanel ribbonPanel, string name)
        {
            Image elevationIcon = Properties.Resources.Elevation;
            Image viewIcon = Properties.Resources.ES_SelectWithFilter;

            var tools = App_Helper_Button.CreateSplitButton(
                ribbonPanel, "ES_Instruments", "Инструменты", elevationIcon);
            if (tools != null)
            {
                App_Helper_Button.AddMenuButton(tools, "Высотные отм труб", "Reinforcement.HighOtm",
                    "Размещает отметки оси выбранных труб на активном виде.", elevationIcon, text: "Отметки оси труб");
            }

            var viewMemory = App_Helper_Button.CreateSplitButton(
                ribbonPanel, "ES_MemoryViewPulldown", "Память вида", viewIcon);
            if (viewMemory != null)
            {
                App_Helper_Button.AddMenuButton(viewMemory, "СохрВид", "Reinforcement.MemoryViewSave",
                    "Сохраняет снимок видимых элементов активного вида.", viewIcon, text: "Сохранить\nсостояние вида");

                App_Helper_Button.AddMenuButton(viewMemory, "ВосстанВид", "Reinforcement.MemoryViewCorrect",
                    "Восстанавливает видимость элементов по выбранному снимку активного вида.", viewIcon, text: "Восстановить состояние вида");
                App_Helper_Button.AddMenuButton(viewMemory, "ВосстанВидыЛиста", "Reinforcement.MemoryViewCorrectSheet",
                    "Восстанавливает видимость элементов по снимкам для видов на активном листе.", viewIcon, text: "Восстановить виды на листе");
            }

            var sectionBox = App_Helper_Button.CreateSplitButton(ribbonPanel,
                    "ES_SectionBoxPulldown", "Память границ 3D-вида", viewIcon);
            if (sectionBox != null)
            {
                App_Helper_Button.AddMenuButton(sectionBox, "Сохр3DГран", "Reinforcement.SectionBoxSave",
                    "Запоминает секущую рамку активного 3D-вида.", viewIcon, text: "Сохранить\nграницы 3D-вида");

                App_Helper_Button.AddMenuButton(sectionBox, "Вост3DГран", "Reinforcement.SectionBoxCorrect",
                    "Восстанавливает сохранённую секущую рамку активного 3D-вида.", viewIcon, text: "Восстановить границы 3D-вида");
            }

            var fit = App_Helper_Button.CreateSplitButton(ribbonPanel,
                    "ES_SectionBoxFitPulldown", "Расширить границы 3D-вида", viewIcon);
            if (fit != null)
            {
                App_Helper_Button.AddMenuButton(fit, "3Dгор", "Reinforcement.SectionBoxFitHorizontal",
                    "Расширяет секущую рамку активного 3D-вида по горизонтали.", viewIcon, text: "Расширить 3D-границы\nв плане");

                App_Helper_Button.AddMenuButton(fit, "3Dверт", "Reinforcement.SectionBoxFitVertical",
                    "Расширяет секущую рамку активного 3D-вида по вертикали.", viewIcon, text: "Расширить 3D-границы\nпо высоте");
            }

            var position = App_Helper_Button.CreateSplitButton(ribbonPanel,
                    "ES_SectionBoxPosition", "Перенос положения 3D-вида", viewIcon);
            if (position != null)
            {
                App_Helper_Button.AddMenuButton(position, "БуферВида", "Reinforcement.ViewPositionCopy",
                    "Копирует ориентацию и секущую рамку активного 3D-вида.", viewIcon, text: "Копировать\nположение 3D-вида");

                App_Helper_Button.AddMenuButton(position, "Позиционировать", "Reinforcement.ViewPositionPaste",
                    "Применяет скопированную ориентацию и секущую рамку к активному 3D-виду.", viewIcon, text: "Применить положение 3D-вида");
            }
        }
    }
}
