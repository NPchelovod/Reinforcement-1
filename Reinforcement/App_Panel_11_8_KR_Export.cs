using Autodesk.Revit.UI;

namespace Reinforcement

{
    internal class App_Panel_11_8_KR_Export
    {
        public static void AddSplitButton(RibbonPanel ribbonPanel, string name)
        {
            var data = new SplitButtonData(name, name);
            FillPullDown(ribbonPanel, data);
        }

        public static void AddPullDownButton(RibbonPanel ribbonPanel, string name)
        {
            var data = new PulldownButtonData(name, name);
            FillPullDown(ribbonPanel, data);
        }

        private static void FillPullDown(RibbonPanel ribbonPanel, PulldownButtonData data)
        {
            var item = ribbonPanel.AddItem(data) as PulldownButton;
            App_Helper_Button.AddMenuButton(item, "Экспорт\nExcel", "Reinforcement.ExportImport",
                "Экспортирует данные спецификаций в Excel и импортирует их обратно.",
                Properties.Resources.SaprScheduleExcelExchange, text: "Спецификации\nExcel");

            ///Для контроля ошибок с врс
            App_Helper_Button.AddMenuButton(item, "Экспорт базы данных спецификации", "Reinforcement.ExportScheduleDiagnosticsCommand",
               "Сохраняет фильтры, таблицу, элементы и параметры открытой спецификации Revit в JSON.",
               Properties.Resources.SaprScheduleExcelExchange, text: "Экспорт базы данных\nспецификации");

            App_Helper_Button.AddMenuButton(item, "Подложки САПФИР", "LiraSapr.Commands.SaprCreateDwgCommand",
                "Экспериментальный экспорт DWG для САПФИР. Планы КР, стены АР и сваи из выбранных связей, рамки типовых этажей.",
                Properties.Resources.SaprExportReports, text: "Подложки\nСАПФИР");

            item.LargeImage = App_Helper_Button.Convert(Properties.Resources.SaprExportReports);
        }
    }
}
