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
            App_Helper_Button.AddMenuButton(item, "Арм/ВРС", "Reinforcement.CalculateSteelConsumptionCommand",
                "Рассчитывает расход стали по спецификациям арматуры для проверки ВРС.",
                Properties.Resources.SaprSteelConsumptionCheck, text: "Проверить расход стали");

            App_Helper_Button.AddMenuButton(item, "Арм/Спец/ВРС", "Reinforcement.GenerateArmSpecificationCommand",
                "Собирает арматурные элементы из проектов и формирует спецификацию и ведомость расхода стали.",
                Properties.Resources.SaprGenerateRebarSchedule, text: "Спецификация арматуры и ВРС");

            ///Для контроля ошибок с врс
            App_Helper_Button.AddMenuButton(item, "Экспорт базы данных спецификации", "Reinforcement.ExportScheduleDiagnosticsCommand",
               "Сохраняет фильтры, таблицу, элементы и параметры открытой спецификации Revit в JSON.",
               Properties.Resources.SaprScheduleExcelExchange, text: "Экспорт базы данных\nспецификации");

            item.LargeImage = App_Helper_Button.Convert(Properties.Resources.SaprExportReports);
        }
    }
}
