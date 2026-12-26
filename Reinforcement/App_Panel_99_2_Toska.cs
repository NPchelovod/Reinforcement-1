using System;
using System.Diagnostics;
using System.IO;

using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Geometry = System.Windows.Media.Geometry;
using Point = System.Windows.Point;

namespace Reinforcement
{
    public class App_Panel_99_2_Toska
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
            if (item == null) return;

            item.AddPushButton(App_Helper_Button.CreateButtonDataWithIcons(
                "Инструкция", "Инструкция", "Reinforcement.OpenInstructionCommand",
                CreateBookIcon(16), CreateBookIcon(32),
                @"Интерактивная инструкция по возможностям плагина из общей папки Y:\Revit\_ЕС BIM_Плагин.", null));

            var surprise = item.AddPushButton(App_Helper_Button.CreateButtonDataWithIcons(
                "Сюрприз", "Сюрприз", "Reinforcement.Toska_1",
                CreateCatIcon(16), CreateCatIcon(32), "!", null));

            item.AddPushButton(App_Helper_Button.CreateButtonDataWithIcons(
                "Время чудес", "Время чудес", "Reinforcement.Toska_2",
                CreateHoneycombIcon(16), CreateHoneycombIcon(32), "?", null));

            item.Image = surprise.Image;
            item.LargeImage = surprise.LargeImage;
        }

        private static ImageSource CreateBookIcon(int size) =>
            RibbonImageHelper.RenderTile(size, drawing =>
            {
                var blue = new SolidColorBrush(Color.FromRgb(0x24, 0x68, 0xD4));
                var ink = new SolidColorBrush(Color.FromRgb(0x18, 0x43, 0x75));
                var gold = new SolidColorBrush(Color.FromRgb(0xFF, 0xB6, 0x19));

                drawing.DrawGeometry(ink, null, Geometry.Parse("M4,9 H28 V25 Q21,24 16,27 Q11,24 4,25 Z"));
                drawing.DrawGeometry(blue, new Pen(Brushes.White, size == 16 ? 2 : 1.4),
                    Geometry.Parse("M6,6 Q12,6 16,9 V24 Q12,21 6,21 Z M26,6 Q20,6 16,9 V24 Q20,21 26,21 Z"));
                drawing.DrawGeometry(gold, null, Geometry.Parse("M20,7 L24,6 V15 L22,13 L20,15 Z"));
                if (size == 32)
                    drawing.DrawGeometry(null, new Pen(Brushes.White, 1.4), Geometry.Parse("M8,11 L13,12.5 M8,15 L13,16.5"));
            });

        private static ImageSource CreateCatIcon(int size) =>
            RibbonImageHelper.RenderTile(size, drawing =>
            {
                var ink = new SolidColorBrush(Color.FromRgb(0x18, 0x43, 0x75));
                var fur = new SolidColorBrush(Color.FromRgb(0xAE, 0xD0, 0xFF));
                var pink = new SolidColorBrush(Color.FromRgb(0xF5, 0x88, 0x88));
                var outline = new Pen(ink, size == 16 ? 2.4 : 1.8)
                {
                    LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
                };

                drawing.DrawGeometry(fur, outline, Geometry.Parse(
                    "M5,17 L6,5 L13,10 Q16,9 19,10 L26,5 L27,17 C29,30 3,30 5,17 Z"));
                drawing.DrawGeometry(pink, null, Geometry.Parse("M7.5,8 L11,11 L7,13 Z M24.5,8 L21,11 L25,13 Z"));
                drawing.DrawEllipse(ink, null, new Point(11, 16), 1.6, 2.1);
                drawing.DrawGeometry(null, outline, Geometry.Parse("M19,17 Q21,14 23,16"));
                drawing.DrawGeometry(ink, null, Geometry.Parse("M13.5,19 Q16,18 18.5,19 L16,21.5 Z"));
                if (size == 32)
                    drawing.DrawGeometry(null, new Pen(ink, 1.4), Geometry.Parse("M12.5,21.5 Q14,24 16,21 Q18,24 19.5,21.5"));
            });

        private static ImageSource CreateHoneycombIcon(int size) =>
            RibbonImageHelper.RenderTile(size, drawing =>
            {
                var amber = new SolidColorBrush(Color.FromRgb(0xAD, 0x55, 0x05));
                var honey = new SolidColorBrush(Color.FromRgb(0xFF, 0xAE, 0x0A));
                var gold = new SolidColorBrush(Color.FromRgb(0xFF, 0xD4, 0x39));
                var outline = new Pen(amber, size == 16 ? 2 : 1.6) { LineJoin = PenLineJoin.Round };
                var cell = Geometry.Parse("M0,-6.3 L5.5,-3.2 V3.2 L0,6.3 L-5.5,3.2 V-3.2 Z");

                void DrawCell(double x, double y, Brush fill)
                {
                    drawing.PushTransform(new TranslateTransform(x, y));
                    drawing.DrawGeometry(fill, outline, cell);
                    if (size == 32)
                        drawing.DrawGeometry(null, new Pen(Brushes.LemonChiffon, 1.6), Geometry.Parse("M-3.3,0 V-1.9 L0,-3.8"));
                    drawing.Pop();
                }

                DrawCell(10.5, 11, gold);
                DrawCell(21.5, 11, honey);
                DrawCell(16, 20.5, honey);
            });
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
