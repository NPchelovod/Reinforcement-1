using System;
using System.Diagnostics;
using System.IO;

using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

using System.Drawing;

using System.Windows.Media;

namespace Reinforcement
{
    public class App_Panel_11_20_Toska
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

        //private static RibbonPanel targetPanel;
        private static void FillPullDown(RibbonPanel ribbonPanel, PulldownButtonData data)
        {
            var item = ribbonPanel.AddItem(data) as PulldownButton;
            Image OV1 = Properties.Resources.toska1;
            Image OV2 = Properties.Resources.toska2;
            Image OV3 = Properties.Resources.Properties;

            // Отдельная видимая кнопка: интерактивная инструкция по возможностям плагина.

            App_Helper_Button.AddMenuButton(item, "Инструкция", "Reinforcement.OpenInstructionCommand", "Интерактивная инструкция по возможностям плагина из общей папки Y:\\Revit\\_ЕС BIM_Плагин.", Properties.Resources.Instruction);

            //предполагается тест и так далее
            App_Helper_Button.AddMenuButton(item, "Сюрприз", "Reinforcement.Toska_1", "!", OV1);
            App_Helper_Button.AddMenuButton(item, "Время чудес", "Reinforcement.Toska_2", "?", OV2);

           

            //App_Helper_Button.CreateButton(
            //    "Инструкция",
            //    "Инструкция",
            //    "Reinforcement.OpenInstructionCommand",
            //    Properties.Resources.Instruction,
            //    "Интерактивная инструкция по возможностям плагина",
            //    "Открывает в браузере файл «Возможности ENS BIM.html» из общей папки Y:\\Revit\\_ЕС BIM_Плагин.",
            //    ribbonPanel);

            ///*App_Helper_Button.AddMenuButton(item, "Переопределить", "Reinforcement.PropertiesSbros", "Нажмите на эту кнопку, а затем на любую СПДС кнопку */чтобы переопределить семейство к нему относящееся", OV3);

            // Устанавливаем иконку для самой PulldownButton
            ImageSource imageSource = App_Helper_Button.Convert(OV1);
            item.LargeImage = imageSource;
        }

    }

    /// <summary>
    /// Кнопка «Инструкция»: открывает интерактивный справочник по возможностям
    /// плагина — файл «Возможности ENS BIM.html» в общей папке Y:.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class OpenInstructionCommand : IExternalCommand
    {
        private const string InstructionPath =
            @"Y:\Revit\_ЕС BIM_Плагин\Возможности ENS BIM.html";

        private const string InstructionUrl =
            "file:///Y:/Revit/_ЕС%20BIM_Плагин/Возможности%20ENS%20BIM.html";

        private const string UpdateInstructionPath =
            @"Y:\Revit\_ЕС BIM_Плагин\Прочти меня перед установкой.html";

        private const string UpdateInstructionUrl =
            "file:///Y:/Revit/_ЕС%20BIM_Плагин/Прочти%20меня%20перед%20установкой.html";

        /// <summary>
        /// Открывает инструкцию по возможностям. Возвращает false и текст ошибки,
        /// если файл недоступен или оболочка не смогла его открыть.
        /// Используется кнопкой на ленте и кнопкой в окне настроек.
        /// </summary>
        public static bool TryOpenInstruction(out string error)
            => TryOpenFile(InstructionPath, InstructionUrl, out error);

        /// <summary>Открывает инструкцию по обновлению и установке.</summary>
        public static bool TryOpenUpdateInstruction(out string error)
            => TryOpenFile(UpdateInstructionPath, UpdateInstructionUrl, out error);

        private static bool TryOpenFile(string path, string url, out string error)
        {
            error = null;

            if (!File.Exists(path))
            {
                error = "Файл не найден:\r\n" + path +
                        "\r\n\r\nПроверьте, что диск Y: доступен.";
                return false;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
                return true;
            }
            catch
            {
                // Если оболочка не приняла file:/// — открываем по обычному пути.
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = path,
                        UseShellExecute = true
                    });
                    return true;
                }
                catch (Exception ex)
                {
                    error = "Не удалось открыть файл: " + ex.Message;
                    return false;
                }
            }
        }

        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            RevitAPI.Initialize(commandData);

            try
            {
                if (TryOpenInstruction(out string error))
                    return Result.Succeeded;

                TaskDialog.Show("Инструкция", error);
                return Result.Cancelled;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                message = "Не удалось открыть инструкцию: " + ex.Message;
                return Result.Failed;
            }
        }
    }
}
