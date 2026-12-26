using Autodesk.Revit.UI;
using System.Windows;
using System.Windows.Media;


namespace Reinforcement
{
    public class App_Panel_99_1_Opcii
    {

        public static void AddSplitButton(RibbonPanel ribbonPanel, string name)
        {
            var data = new SplitButtonData(name, name);
            FillPullDown(ribbonPanel, data);
        }

        //private static RibbonPanel targetPanel;
        private static void FillPullDown(RibbonPanel ribbonPanel, PulldownButtonData data)
        {
            var item = ribbonPanel.AddItem(data) as PulldownButton;
            if (item == null) return;

            var settings = App_Helper_Button.CreateButtonDataWithIcons(
                "Настройки", "Настройки", "Reinforcement.SettingsAllEx", CreateSettingsIcon(16), CreateSettingsIcon(32),
                $"Настройки плагина\n {SettingsWindow.GetDatePluginText}", null);
            item.AddPushButton(settings);

            App_Helper_Button.AddMenuButton(item, "Сброс", "Reinforcement.PropertiesSbros",
                "Очищает запомненные имена и результаты поиска семейств для команд плагина.", Properties.Resources.OptionsRibbonResetFamily, text: "Сбросить подбор семейств");

            App_Helper_Button.AddMenuButton(item, "Переоп", "Reinforcement.PropertiesPereop",
                "После этой кнопки запустите команду СПДС и укажите своё семейство или типоразмер.", Properties.Resources.OptionsRibbonRedefineFamily, text: "Переопределить семейство");

            App_Helper_Button.AddMenuButton(item, "ФОП_Users", "Reinforcement.FopAddUsers",
                "Открывает выбор пользовательских общих параметров для добавления в проект.", Properties.Resources.OptionsRibbonSharedParameters, text: "Добавить параметры проекта");

            App_Helper_Button.AddMenuButton(item, "ErrorOut", "Reinforcement.FlushOut",
                "Выгружает диагностический журнал плагина.", Properties.Resources.OptionsRibbonExportLog, text: "Выгрузить журнал");
            
            App_Helper_Button.AddMenuButton(item, "!Sync", "Reinforcement.SyncError",
                "Запускает синхронизацию модели для диагностики ошибок.", Properties.Resources.OptionsRibbonSyncDiagnostics, text: "Диагностика синхронизации");

            App_Helper_Button.AddMenuButton(item, "Раб.Наборы", "Reinforcement.Worksets.CmdWorksetManager",
                "Открывает инструменты распределения элементов по рабочим наборам.", Properties.Resources.OptionsRibbonWorksets, text: "Рабочие наборы");
            item.Image = settings.Image;
            item.LargeImage = settings.LargeImage;
        }

        private static ImageSource CreateSettingsIcon(int size) =>
            RibbonImageHelper.RenderTile(size, drawing =>
            {
                var center = new Point(16, 16);
                drawing.DrawEllipse(Brushes.Black, null, center, 9.3, 9.3);

                var tooth = new Rect(13.6, 4, 4.8, 5.5);
                for (int angle = 0; angle < 360; angle += 45)
                {
                    drawing.PushTransform(new RotateTransform(angle, center.X, center.Y));
                    drawing.DrawRoundedRectangle(Brushes.Black, null, tooth, 0.7, 0.7);
                    drawing.Pop();
                }

                drawing.DrawEllipse(Brushes.White, null, center, 4.3, 4.3);
            });
    }
}
