using Autodesk.Revit.UI;


namespace Reinforcement
{
    public class App_Panel_11_3_KR_Drawing
    {
        public static void KR_Drawing(RibbonPanel panelDrawing, string tabName)
        {
            var reinfColors = KrMenuIcons.CreateButtonData(
                "Цвета арматуры", "Цвета арматуры", "Reinforcement.ReinforcementColors", KrMenuGlyph.RebarColors,
                "Применение фильтров для цвета арматуры", "Команда не срабатывает при уже назначенных цветовых фильтров на вид");
            var openColors = KrMenuIcons.CreateButtonData(
                "Цвета отверстий", "Цвета отверстий", "Reinforcement.OpeningsColors", KrMenuGlyph.OpeningColors,
                "Применение фильтров для цвета отверстий", "Команда не срабатывает при уже назначенных цветовых фильтров на вид");
            App_Helper_Button.CreateStackedItems(panelDrawing, openColors, reinfColors,
                openColors.Name, reinfColors.Name, tabName);

            AddDrawingMenu(panelDrawing);
            AddSchedulesMenu(panelDrawing);
        }

        private static void AddSchedulesMenu(RibbonPanel panelDrawing)
        {
            var schedules = KrMenuIcons.CreateSplitButton(
                panelDrawing, "ES_DrawingSchedules", "Спецификации", KrMenuGlyph.Schedules);
            if (schedules == null) return;
            schedules.IsSynchronizedWithCurrentItem = true;

            KrMenuIcons.AddMenuButton(schedules, "Копирование\nспецификаций", "Reinforcement.CopySelectedSchedules.CommandCopySelectedSchedules",
                "Копирует выбранные спецификации и меняет назначение вида и фильтры марки конструкции. Можно выбрать ведомости в диспетчере, на листе или открыть нужную ведомость.", KrMenuGlyph.CopySchedules, text: "Копировать\nспецификации");

            KrMenuIcons.AddMenuButton(schedules, "Групповая правка\nспецификаций", "Reinforcement.GroupSpecification",
                "Задаёт общее назначение выбранным спецификациям. При вводе марки обновляет их существующие фильтры марки конструкции.", KrMenuGlyph.EditSchedules, text: "Правка\nспецификаций");

            KrMenuIcons.AddMenuButton(schedules, nameof(ReinforcementDrawingCommand),
                typeof(ReinforcementDrawingCommand).FullName,
                "Раскладывает арматуру на плане, разрезе и фасаде. Создаёт размерные цепочки для точек и прямых.",
                KrMenuGlyph.ReinforcementDrawing, text: "Армирование\nоформление",
                longDescription: "Выделите на плане прямые стены. Точку арматуры выделите вместе с ними или укажите кнопкой «Выбрать образец». На вкладке «Точка» задайте отступы и нажмите «Выполнить». Для плит выделите плиты и линейный образец. На разрезе или фасаде в разделе «Прямая → Стена» выберите вертикальную прямую и выделите стены. Для размерной цепочки выделите точки или прямые и откройте «Размеры».");

            schedules.AddPushButton(KrMenuIcons.CreateButtonData(
                "Марки элементов", "Марки\nэлементов", "Reinforcement.ArmMarksRename", KrMenuGlyph.Marks,
                "Открывает окно просмотра и переименования марок элементов арматуры.",
                "Фильтр по «Раздел» и «Марка конструкции». Таблица показывает марки элементов " +
                "с длинами, диаметром и количеством; марки можно переименовать и применить в проекте."));
        }

        private static void AddDrawingMenu(RibbonPanel panelDrawing)
        {
            var drawing = KrMenuIcons.CreateSplitButton(
                panelDrawing, "ES_Drawing", "Оформление", KrMenuGlyph.Plan);
            if (drawing == null) return;
            drawing.IsSynchronizedWithCurrentItem = true;

            KrMenuIcons.AddMenuButton(drawing, "Оформить\nплан", "Reinforcement.DecorViewPlan",
                "Наносит размеры между осями и образмеривает стены Дж.", KrMenuGlyph.Plan,
                text: "Оформить план",
                longDescription: "На плане должны быть плита, стены и как минимум по две прямые оси вдоль X и Y проекта.");

            KrMenuIcons.AddMenuButton(drawing, "Оформить\nразрез", "Reinforcement.DecorWallReinfViewSection",
                "Наносит размеры между осями, делит область обрезки между участками стен и добавляет линии обрыва.",
                KrMenuGlyph.Section, text: "Оформить разрез",
                longDescription: "На разрезе нужны стены Стм или Дж, плита, прямые вертикальные оси и семейство «Линейный обрыв».");

            KrMenuIcons.AddMenuButton(drawing, nameof(DisallowSelectedWallEndJoinsCommand),
                typeof(DisallowSelectedWallEndJoinsCommand).FullName,
                "Разъединяет оба конца выделенных стен и запрещает их автоматическое соединение.",
                KrMenuGlyph.WallEnds, text: DisallowSelectedWallEndJoinsCommand.Title);

            drawing.AddSeparator();

            KrMenuIcons.AddMenuButton(drawing, "Оси перевести в 2D", "Reinforcement.Grid3To2D",
                "Переводит границы осей на активном виде в режим 2D.", KrMenuGlyph.Grids2D, text: "Оси в 2D");

            KrMenuIcons.AddMenuButton(drawing, "Осей размеры", "Reinforcement.GridSizes",
                "Проставляет размеры между осями на активном виде.", KrMenuGlyph.GridDimensions, text: "Размеры между осями");

            KrMenuIcons.AddMenuButton(drawing, "ОкруглитьЭлементы", "Reinforcement.RoundElementPositions",
                "Открывает окно выбора элементов, шага и опорных осей для округления координат.", KrMenuGlyph.RoundPositions, text: "Округлить координаты");

            KrMenuIcons.AddMenuButton(drawing, "Префикс размера 200xn", "Reinforcement.App_Dimensions_MultipleOf200",
               "Размерам кратным 200 добавляет префикс 200xn\nдля армирования полезно", KrMenuGlyph.Prefix200);

            KrMenuIcons.AddMenuButton(drawing, "Префикс размера 100xn", "Reinforcement.App_Dimensions_MultipleOf100",
               "Размерам кратным 100 добавляет префикс 100xn\nдля армирования полезно", KrMenuGlyph.Prefix100);

            KrMenuIcons.AddMenuButton(drawing, "Префикс по заданному шагу", "Reinforcement.App_Dimensions_MultipleOfX",
               "Добавляет префикс X×N к линейным размерам. Введите шаг в мм. Последнее значение сохраняется до закрытия Revit.", KrMenuGlyph.PrefixCustom);

            drawing.AddSeparator();

            KrMenuIcons.AddMenuButton(drawing, "Подложки для плит", "Reinforcement.CommandCreateViewPlan",
                "Позволяет создать подложки для плиты и вынести их на новый лист", KrMenuGlyph.SlabViews,
                text: "Подложки для плит",
                longDescription: "Создается 3 вида, создается лист. В видах формируется имя вида и заголовок на листе\n" +
                "В Марка и отметки вписывается, например, (Пм3 на отм. +3,560) - это нужно только для формирования названий\n " +
                "В префикс вписывается 21, 22 и т.д, для организации видов\n По выбранному в списке уровню создаются подложки");

            KrMenuIcons.AddMenuButton(drawing, "Переименовать виды", "Reinforcement.RenameProjectViewsCommand",
                "Редактирует имена, номера размещений и заголовки видов на листах. Поддерживает замену по фрагменту имени.", KrMenuGlyph.RenameViews);

            KrMenuIcons.AddMenuButton(drawing, "Арм погон", "Reinforcement.ArmLengthEquels",
                "Записывает длину погонной арматуры в параметр длины стержня старых семейств.", KrMenuGlyph.RebarLength, text: "Длина погонной арматуры");

            KrMenuIcons.AddMenuButton(drawing, "Скрыть нулевые столбцы", "Reinforcement.HideZeroScheduleColumnsCommand",
                "Скрывает столбцы открытой спецификации с нулями, пустыми ячейками и <варианты>.", KrMenuGlyph.HideColumns,
                longDescription: "Столбец скрывается, если во всех строках данных только нули, пустые ячейки или обозначения <варианты>. Заголовки не участвуют в проверке.");
        }
    }
}
