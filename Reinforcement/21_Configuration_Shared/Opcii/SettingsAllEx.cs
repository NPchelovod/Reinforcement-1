using System;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    /// <summary>
    /// Кнопка «Настройки» на ленте. Окно показывается НЕмодально:
    /// Revit остаётся доступен, окно можно держать открытым и подбирать,
    /// например, коэффициент ширины полки, сразу видя результат в модели.
    ///
    /// Окно одно на сессию: повторный клик по кнопке активирует уже открытое.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class SettingsAllEx : IExternalCommand
    {
        private static SettingsWindow _window;

        public Result Execute(
           ExternalCommandData commandData,
           ref string message,
           ElementSet elements)
        {
            RevitAPI.Initialize(commandData);

            try
            {
                // Документ, в котором открыли окно: к нему применяется галочка
                // «№ кубика» = Id (настройка у каждого документа своя).
                Document document = null;
                try
                {
                    document = RevitAPI.UiApplication.ActiveUIDocument?.Document;
                }
                catch
                {
                }

                // уже открыто — переключаем окно на текущий документ и выводим вперёд
                if (_window != null)
                {
                    try
                    {
                        if (!_window.IsLoaded)
                        {
                            _window = null;
                        }
                        else
                        {
                            _window.SetTargetDocument(document);
                            _window.Activate();
                            return Result.Succeeded;
                        }
                    }
                    catch
                    {
                        _window = null;
                    }
                }

                var window = new SettingsWindow(document);

                // владелец — главное окно Revit: окно не теряется за Revit и
                // ведёт себя как дочернее, но не блокирует его
                var helper = new WindowInteropHelper(window);
                helper.Owner = RevitAPI.UiApplication.MainWindowHandle;
                window.EnableRevitActions();

                window.Closed += (s, args) => { _window = null; };

                _window = window;
                window.Show();          // ← немодальный показ (было ShowDialog)
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                _window = null;
                message = "Не удалось открыть окно настроек: " + ex.Message;
                return Result.Failed;
            }
        }
    }
}
