using Autodesk.Revit.UI;
using System.Drawing;

namespace Reinforcement
{
    public class App_Panel_6_2_General_panel
    {
        public static void AddSplitButton(RibbonPanel ribbonPanel, string name)
        {
            Image noteIcon = Properties.Resources.ES_NoteLine;
            Image elevationIcon = Properties.Resources.Elevation;
            Image arrowIcon = Properties.Resources.Arrow_of_view;
            Image copyIcon = Properties.Resources.SaprDuplicateGeometry;
            Image applyIcon = Properties.Resources.ES_SelectWithFilter;

            Image memorySaveIcon = Properties.Resources.MemorySave;
            Image memoryRestoreIcon = Properties.Resources.MemoryRestoreView;
            Image memorySheetIcon = Properties.Resources.MemoryRestoreSheet;
            Image memoryProjectIcon = Properties.Resources.MemoryRestoreProject;

            Image sectionSaveIcon = Properties.Resources.SectionBoxSave;
            Image sectionRestoreIcon = Properties.Resources.SectionBoxRestore;

            var tools = App_Helper_Button.CreateSplitButton(
                ribbonPanel, "ES_Instruments", "Инструменты", noteIcon);
            if (tools != null)
            {
                App_Helper_Button.AddMenuButton(tools, "Высотные отм труб", "Reinforcement.HighOtm",
                    "Размещает отметки оси выбранных труб на активном виде.", noteIcon, text: "Отметки оси труб");
            }

            var viewMemory = App_Helper_Button.CreateSplitButton(
                ribbonPanel, "ES_MemoryViewPulldown", "Память вида", memorySaveIcon);
            if (viewMemory != null)
            {
                App_Helper_Button.AddMenuButton(viewMemory, "СохрВид", "Reinforcement.MemoryViewSave",
                    "Сохраняет снимок видимых элементов активного вида.", memorySaveIcon, text: "Сохранить\nсостояние вида");

                App_Helper_Button.AddMenuButton(viewMemory, "ВосстанВид", "Reinforcement.MemoryViewCorrect",
                    "Восстанавливает видимость элементов по выбранному снимку активного вида.", memoryRestoreIcon, text: "Восстановить состояние вида");
                App_Helper_Button.AddMenuButton(viewMemory, "ВосстанВидыЛиста", "Reinforcement.MemoryViewCorrectSheet",
                    "Восстанавливает видимость элементов по снимкам для видов на активном листе.", memorySheetIcon, text: "Восстановить виды на листе");
                App_Helper_Button.AddMenuButton(viewMemory, "ВосстанВидыПроект", "Reinforcement.MemoryViewCorrectProject",
                    "Восстанавливает видимость элементов по снимкам для выбранных листов проекта.", memoryProjectIcon, text: "Восстановить виды в проекте");
            }

            var sectionBox = App_Helper_Button.CreateSplitButton(ribbonPanel,
                    "ES_SectionBoxPulldown", "Память границ 3D-вида", sectionSaveIcon);
            if (sectionBox != null)
            {
                App_Helper_Button.AddMenuButton(sectionBox, "Сохр3DГран", "Reinforcement.SectionBoxSave",
                    "Запоминает секущую рамку активного 3D-вида.", sectionSaveIcon, text: "Сохранить\nграницы 3D-вида");

                App_Helper_Button.AddMenuButton(sectionBox, "Вост3DГран", "Reinforcement.SectionBoxCorrect",
                    "Восстанавливает сохранённую секущую рамку активного 3D-вида.", sectionRestoreIcon, text: "Восстановить границы 3D-вида");
            }

            var fit = App_Helper_Button.CreateSplitButton(ribbonPanel,
                    "ES_SectionBoxFitPulldown", "Расширить границы 3D-вида", arrowIcon);
            if (fit != null)
            {
                App_Helper_Button.AddMenuButton(fit, "3Dгор", "Reinforcement.SectionBoxFitHorizontal",
                    "Расширяет секущую рамку активного 3D-вида по горизонтали.", arrowIcon, text: "Расширить 3D-границы\nв плане");

                App_Helper_Button.AddMenuButton(fit, "3Dверт", "Reinforcement.SectionBoxFitVertical",
                    "Расширяет секущую рамку активного 3D-вида по вертикали.", elevationIcon, text: "Расширить 3D-границы\nпо высоте");
            }

            var position = App_Helper_Button.CreateSplitButton(ribbonPanel,
                    "ES_SectionBoxPosition", "Перенос положения 3D-вида", copyIcon);
            if (position != null)
            {
                App_Helper_Button.AddMenuButton(position, "БуферВида", "Reinforcement.ViewPositionCopy",
                    "Копирует ориентацию и секущую рамку активного 3D-вида.", copyIcon, text: "Копировать\nположение 3D-вида");

                App_Helper_Button.AddMenuButton(position, "Позиционировать", "Reinforcement.ViewPositionPaste",
                    "Применяет скопированную ориентацию и секущую рамку к активному 3D-виду.", applyIcon, text: "Применить положение 3D-вида");
            }
        }
    }
}
