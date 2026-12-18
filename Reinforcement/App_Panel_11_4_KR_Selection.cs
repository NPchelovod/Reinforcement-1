using Autodesk.Revit.UI;

namespace Reinforcement
{
    public class App_Panel_11_4_KR_Selection
    {
        public static void KR_Selection(RibbonPanel panelSelection, string tabName)
        {
            var selection = App_Helper_Button.CreateSplitButton(
                panelSelection, "ES_Selection", "Найти элемент", Properties.Resources.ЕС_Выбор);

            if (selection != null)
            {
                var findButton = App_Helper_Button.CreateButtonForSplit(
                    "Найти элемент", "Найти\nэлемент", "Reinforcement.SelectParentElement",
                    Properties.Resources.ЕС_Выбор,
                    "Ищет элементы в текущем документе по семейству, типу и параметрам.",
                    "Введите условия в окне поиска или сначала выделите образец в Revit." +
                    "Результаты можно просмотреть по видам и листам, выделить в модели или выгрузить в Excel.");
                selection.AddPushButton(findButton);

                var marksButton = App_Helper_Button.CreateButtonForSplit(
                    "Марки элементов", "Марки\nэлементов", "Reinforcement.ArmMarksRename",
                    Properties.Resources.ES_Specification,
                    "Открывает окно просмотра и переименования марок элементов арматуры.",
                    "Фильтр по «Раздел» и «Марка конструкции». Таблица показывает марки элементов " +
                    "с длинами, диаметром и количеством; марки можно переименовать и применить в проекте.");
                selection.AddPushButton(marksButton);

                var zeroColumnsButton = App_Helper_Button.CreateButtonForSplit(
                    "Скрыть нулевые столбцы", "Скрыть нулевые\nстолбцы", "Reinforcement.HideZeroScheduleColumnsCommand",
                    Properties.Resources.ES_Specification,
                    "Скрывает столбцы открытой спецификации с нулями, пустыми ячейками и <варианты>.",
                    "Столбец скрывается, если во всех строках данных только нули, пустые ячейки или обозначения <варианты>. Заголовки не участвуют в проверке.");
                selection.AddPushButton(zeroColumnsButton);
            }

            //App_Helper_Button.CreateButton("Выбор с фильтром", "Выбор\nс фильтром", "Reinforcement.CommandPickWithFilter", Properties.Resources.ES_SelectWithFilter,
            //    "Выделяет рамкой элементы с выбранным значением параметра «• Тип элемента».",
            //    "Выберите тип в диалоге, затем обведите нужную область активного вида рамкой.", panelSelection);
        }
    }
}
