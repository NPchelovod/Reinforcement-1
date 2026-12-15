using System.Drawing;
using Autodesk.Revit.UI;
using Reinforcement.Aspirant;

namespace Reinforcement
{
    public class App_Panel_20_10_Asp_Utilit
    {
        public static void Asp_utilit(RibbonPanel panel, string tabName)
        {
            AddButton<AspFractalBuildCommand>(panel, "EC_Фрактал", "Фрактал", Properties.Resources.AspRibbonBuild,
                "Построить фрактальную решётку по перекрытию.",
                "Выделите одну плиту без проёмов на активном виде. Если подходящая плита одна, выделение необязательно. " +
                "Опоры берутся из несущих колонн, недостающие точки подбираются по внешнему контуру. " +
                "Для балок загрузите «ЕСБалкаАдапV1» с двумя адаптивными точками. Повторное построение заменяет схему этого сеанса.");

            AddButton<AspFractalSolveCommand>(panel, "EC_ФракталРасчёт", "Расчёт\nсхемы", Properties.Resources.AspRibbonSolve,
                "Рассчитать построенную пространственную раму.",
                "Считает перемещения и усилия исходной схемы, находит силовые пути и сравнивает сценарии одиночного исключения стержней. " +
                "Выделите одну балку схемы для ручного сценария. Без выделения стержни подбираются автоматически. " +
                "В Revit показывается деформация исходной схемы.");

            AddButton<AspFractalStopCommand>(panel, "EC_ФракталСтоп", "Стоп\nрасчёта", Properties.Resources.AspRibbonStop,
                "Остановить расчёт или показ деформации.",
                "Если показ уже начался, балки останутся в последнем применённом положении. " +
                "После завершения остановки их можно вернуть кнопкой «Сброс геометрии».");

            AddButton<AspFractalResetCommand>(panel, "EC_ФракталСброс", "Сброс\nгеометрии", Properties.Resources.AspRibbonReset,
                "Вернуть балки в положение после построения.",
                "Дождитесь завершения расчёта или остановите его. Команда восстанавливает исходное положение балок схемы в активном документе.");

            AddButton<AspFractalSettingsCommand>(panel, "EC_ФракталНастройки", "Управление\nсхемой", Properties.Resources.AspRibbonSettings,
                "Открыть немодальное окно фрактальной схемы.",
                "Построение, расчёт, параметры жёсткости, отчёт и таблица стержней. " +
                "Выделенные строки таблицы можно выбрать в модели Revit.");

            panel.AddSeparator();

            AddButton<GetInitialData>(panel, "EC_СоздБалка", "Балки\nпо опорам", Properties.Resources.AspRibbonSupportBeams,
                "Соединить опорные точки видимых перекрытий попарно.",
                "Создаёт адаптивные балки между всеми парами опор каждой подходящей плиты на активном виде. " +
                "Для расчёта фрактальной схемы используйте кнопку «Фрактал».");

            AddButton<ShowAdaptiveBeamPoints>(panel, "EC_Балка", "Точки\nбалок", Properties.Resources.AspRibbonBeamPoints,
                "Показать точки выбранных адаптивных балок.",
                "Выделите в Revit одну или несколько адаптивных балок. В отчёте будут координаты точек в мм, " +
                "ID и признаки точек размещения и ручек формы.");
        }

        private static void AddButton<TCommand>(RibbonPanel panel, string id, string label, Image icon,
            string tooltip, string description) where TCommand : IExternalCommand
        {
            App_Helper_Button.CreateButton(id, label, typeof(TCommand).FullName, icon, tooltip, description, panel);
        }
    }
}
