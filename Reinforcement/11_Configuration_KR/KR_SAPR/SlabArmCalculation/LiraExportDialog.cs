using System;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace Reinforcement
{
    /// <summary>
    /// Выбор файла для экспорта в ЛИРА-САПР. В объединённом окне окна-вкладки
    /// (SlabArmCalculationWindow и WallArmCalculationWindow) не показываются как отдельные
    /// окна, поэтому у них нет HWND. SaveFileDialog.ShowDialog(Window) с таким владельцем
    /// бросает InvalidOperationException и роняет Revit. Здесь владельцем берётся реально
    /// видимое окно (обычно ReinforcementCalculationWindow), а при его отсутствии диалог
    /// открывается без явного владельца.
    /// </summary>
    internal static class LiraExportDialog
    {
        internal static string ChooseFile(Window requester, string title, string suggestedFileName)
        {
            var dialog = new SaveFileDialog
            {
                Title = title,
                Filter = "Текстовая задача ЛИРА (*.txt)|*.txt|Все файлы (*.*)|*.*",
                FileName = suggestedFileName + ".txt",
                AddExtension = true,
                DefaultExt = ".txt",
                OverwritePrompt = true
            };

            Window owner = FindOwner(requester);
            bool? result = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
            return result == true ? dialog.FileName : null;
        }

        private static Window FindOwner(Window requester)
        {
            if (IsUsable(requester)) return requester;

            Window fallback = null;
            Application application = Application.Current;
            if (application == null) return null;
            foreach (Window window in application.Windows)
            {
                if (!IsUsable(window)) continue;
                if (window.IsActive) return window;
                if (fallback == null) fallback = window;
            }
            return fallback;
        }

        private static bool IsUsable(Window window)
        {
            return window != null && window.IsVisible && new WindowInteropHelper(window).Handle != IntPtr.Zero;
        }
    }
}
