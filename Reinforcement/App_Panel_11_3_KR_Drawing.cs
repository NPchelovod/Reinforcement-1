using Autodesk.Revit.UI;

using System.Collections.Generic;

using AW = Autodesk.Windows;

namespace Reinforcement
{
    public class App_Panel_11_3_KR_Drawing
    {
        public static void KR_Drawing(RibbonPanel panelDrawing, string tabName)
        {
            //4. PanelDrawing
            //Create buttons for changing colors of elements on the active view
            RibbonItemData reinfColors = App_Helper_Button.CreateButtonData("Цвета арматуры", "Цвета арматуры", "Reinforcement.ReinforcementColors", Properties.Resources.ES_RColors,
               "Применение фильтров для цвета арматуры", "Команда не срабатывает при уже назначенных цветовых фильтров на вид");
            RibbonItemData openColors = App_Helper_Button.CreateButtonData("Цвета отверстий", "Цвета отверстий", "Reinforcement.OpeningsColors", Properties.Resources.ES_OpColors,
               "Применение фильтров для цвета отверстий", "Команда не срабатывает при уже назначенных цветовых фильтров на вид");
            IList<RibbonItem> stackedItems = panelDrawing.AddStackedItems(openColors, reinfColors);

            var btnReinfColors = App_Helper_Button.GetButton(tabName, panelDrawing.Name, "Цвета арматуры");
            var btnOpenColors = App_Helper_Button.GetButton(tabName, panelDrawing.Name, "Цвета отверстий");

            btnReinfColors.Size = AW.RibbonItemSize.Large;
            btnReinfColors.ShowText = false;

            btnOpenColors.Size = AW.RibbonItemSize.Large;
            btnOpenColors.ShowText = false;

            AddDrawingMenu(panelDrawing);
            AddSchedulesMenu(panelDrawing);
        }

        private static void AddSchedulesMenu(RibbonPanel panelDrawing)
        {
            var schedules = App_Helper_Button.CreateSplitButton(
                panelDrawing, "ES_DrawingSchedules", "Спецификации", Properties.Resources.ES_Specification);
            if (schedules == null) return;
            schedules.IsSynchronizedWithCurrentItem = true;

            App_Helper_Button.AddMenuButton(schedules, "Копирование\nспецификаций", "Reinforcement.CopySelectedSchedules.CommandCopySelectedSchedules",
                "Копирует выбранные спецификации и меняет назначение вида и фильтры марки конструкции. Можно выбрать ведомости в диспетчере, на листе или открыть нужную ведомость.", Properties.Resources.SaprCopySchedules, text: "Копировать\nспецификации");

            App_Helper_Button.AddMenuButton(schedules, "Групповая правка\nспецификаций", "Reinforcement.GroupSpecification",
                "Задаёт общее назначение выбранным спецификациям. При вводе марки обновляет их существующие фильтры марки конструкции.", Properties.Resources.SaprGroupSchedules, text: "Правка\nспецификаций");

            App_Helper_Button.AddMenuButton(schedules, "Марки элементов", "Reinforcement.ArmMarksRename",
                "Открывает окно просмотра и переименования марок элементов арматуры.", Properties.Resources.ES_Specification,
                text: "Марки\nэлементов",
                longDescription: "Фильтр по «Раздел» и «Марка конструкции». Таблица показывает марки элементов " +
                "с длинами, диаметром и количеством; марки можно переименовать и применить в проекте.");
        }

        private static void AddDrawingMenu(RibbonPanel panelDrawing)
        {
            var drawing = App_Helper_Button.CreateSplitButton(
                panelDrawing, "ES_Drawing", "Оформление", Properties.Resources.SaprDecorPlan);
            if (drawing == null) return;
            drawing.IsSynchronizedWithCurrentItem = true;

            App_Helper_Button.AddMenuButton(drawing, "Оформить\nплан", "Reinforcement.DecorViewPlan",
                "Наносит размеры между осями и образмеривает стены Дж.", Properties.Resources.SaprDecorPlan,
                text: "Оформить план",
                longDescription: "На плане должны быть плита, стены и как минимум по две прямые оси вдоль X и Y проекта.");

            App_Helper_Button.AddMenuButton(drawing, "Оформить\nразрез", "Reinforcement.DecorWallReinfViewSection",
                "Наносит размеры между осями, делит область обрезки между участками стен и добавляет линии обрыва.",
                Properties.Resources.SaprDecorSection, text: "Оформить разрез",
                longDescription: "На разрезе нужны стены Стм или Дж, плита, прямые вертикальные оси и семейство «Линейный обрыв».");

            drawing.AddSeparator();

            App_Helper_Button.AddMenuButton(drawing, "Оси перевести в 2D", "Reinforcement.Grid3To2D",
                "Переводит границы осей на активном виде в режим 2D.", Properties.Resources.SaprGrids2D, text: "Оси в 2D");

            App_Helper_Button.AddMenuButton(drawing, "Осей размеры", "Reinforcement.GridSizes",
                "Проставляет размеры между осями на активном виде.", Properties.Resources.SaprGridDimensions, text: "Размеры между осями");

            App_Helper_Button.AddMenuButton(drawing, "ОкруглитьЭлементы", "Reinforcement.RoundElementPositions",
                "Открывает окно выбора элементов, шага и опорных осей для округления координат.", Properties.Resources.SaprRoundPositions, text: "Округлить координаты");

            App_Helper_Button.AddMenuButton(drawing, "Префикс размера 200xn", "Reinforcement.App_Dimensions_MultipleOf200",
               "Размерам кратным 200 добавляет префикс 200xn\nдля армирования полезно", Properties.Resources.SaprDimension200);

            App_Helper_Button.AddMenuButton(drawing, "Префикс размера 100xn", "Reinforcement.App_Dimensions_MultipleOf100",
               "Размерам кратным 100 добавляет префикс 100xn\nдля армирования полезно", Properties.Resources.SaprDimension100);

            App_Helper_Button.AddMenuButton(drawing, "Префикс по заданному шагу", "Reinforcement.App_Dimensions_MultipleOfX",
               "Добавляет префикс X×N к линейным размерам. Введите шаг в мм. Последнее значение сохраняется до закрытия Revit.", Properties.Resources.SaprDimensionCustom);

            drawing.AddSeparator();

            App_Helper_Button.AddMenuButton(drawing, "Подложки для плит", "Reinforcement.CommandCreateViewPlan",
                "Позволяет создать подложки для плиты и вынести их на новый лист", Properties.Resources.ES_ViewsForSlab,
                text: "Подложки для плит",
                longDescription: "Создается 3 вида, создается лист. В видах формируется имя вида и заголовок на листе\n" +
                "В Марка и отметки вписывается, например, (Пм3 на отм. +3,560) - это нужно только для формирования названий\n " +
                "В префикс вписывается 21, 22 и т.д, для организации видов\n По выбранному в списке уровню создаются подложки");

            App_Helper_Button.AddMenuButton(drawing, "Переименовать виды", "Reinforcement.RenameProjectViewsCommand",
                "Редактирует имена, номера размещений и заголовки видов на листах. Поддерживает замену по фрагменту имени.", Properties.Resources.ES_ViewsForSlab);

            App_Helper_Button.AddMenuButton(drawing, "Арм погон", "Reinforcement.ArmLengthEquels",
                "Записывает длину погонной арматуры в параметр длины стержня старых семейств.", Properties.Resources.SaprRebarLength, text: "Длина погонной арматуры");

            App_Helper_Button.AddMenuButton(drawing, "Скрыть нулевые столбцы", "Reinforcement.HideZeroScheduleColumnsCommand",
                "Скрывает столбцы открытой спецификации с нулями, пустыми ячейками и <варианты>.", Properties.Resources.ES_Specification,
                longDescription: "Столбец скрывается, если во всех строках данных только нули, пустые ячейки или обозначения <варианты>. Заголовки не участвуют в проверке.");
        }
    }
}
