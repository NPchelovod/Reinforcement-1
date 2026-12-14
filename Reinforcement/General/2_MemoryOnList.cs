using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    // ---------------------------------------------------------------------
    //  ПАКЕТНОЕ ВОССТАНОВЛЕНИЕ ВСЕХ ВИДОВ НА АКТИВНОМ ЛИСТЕ
    //  Берётся самый свежий снимок каждого вида из памяти, вопросы
    //  пользователю не задаются, в конце — короткий отчёт.
    // ---------------------------------------------------------------------
    [Transaction(TransactionMode.Manual)]
    public class MemoryViewCorrectSheet : IExternalCommand
    {
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            RevitAPI.Initialize(commandData);
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null) return Result.Cancelled;

            Document doc = uidoc.Document;

            // 1) Команда только для активного листа
            ViewSheet sheet = doc.ActiveView as ViewSheet;
            if (sheet == null)
            {
                TaskDialog.Show("Восстановление видов на листе",
                    "Команда должна запускаться из активного листа.\n" +
                    "Откройте лист и повторите.");
                return Result.Succeeded;
            }

            // 2) Все виды, размещённые на листе
            var placedViewIds = sheet.GetAllPlacedViews();
            if (placedViewIds == null || placedViewIds.Count == 0)
            {
                TaskDialog.Show("Восстановление видов на листе",
                    $"На листе «{sheet.Name}» нет размещённых видов.");
                return Result.Succeeded;
            }

            int restored = 0;
            int skippedNoChange = 0;
            int skippedNoMemory = 0;
            int skippedUnsupported = 0;
            int totalHidden = 0;
            int totalUnhidden = 0;
            var failed = new List<string>();

            // 3) Одна общая транзакция — скрываем/показываем пакетно
            using (Transaction t = new Transaction(doc, "Восстановление видов на листе"))
            {
                t.Start();

                foreach (ElementId viewId in placedViewIds)
                {
                    View view = doc.GetElement(viewId) as View;
                    if (view == null) continue;

                    // Спецификации/листы — не поддерживают hide/unhide
                    if (view is ViewSchedule || view is ViewSheet)
                    {
                        skippedUnsupported++;
                        continue;
                    }

                    int vid = (int)view.Id.Value;
                    ElementMemory em = MemoryViewSave.GetElementMemory(doc, vid);
                    if (em.Snapshots == null || em.Snapshots.Count == 0)
                    {
                        skippedNoMemory++;
                        continue;
                    }

                    // Самый свежий снимок (на случай ручной правки Date)
                    MemorySnapshot snapshot = em.Snapshots
                        .OrderByDescending(s => s.Date)
                        .First();

                    if (snapshot.ElementIds == null)
                        snapshot.ElementIds = new HashSet<int>();
                    HashSet<int> keepIds = snapshot.ElementIds;

                    try
                    {
                        var allElements = new FilteredElementCollector(doc, view.Id)
                            .WhereElementIsNotElementType()
                            .ToElements();

                        // Скрыть «лишние» 3D-элементы. 2D (аннотации, размеры,
                        // теги, линии детализации) не трогаем: они принадлежат
                        // только этому виду и не должны исчезать при восстановлении.
                        int hiddenHere = 0;
                        foreach (var el in allElements)
                        {
                            if (MemoryViewRestore.IsTwoD(el)) continue;
                            int idCur = (int)el.Id.Value;
                            if (keepIds.Contains(idCur)) continue;
                            if (el.IsHidden(view)) continue;

                            try
                            {
                                view.HideElements(new List<ElementId> { el.Id });
                                hiddenHere++;
                            }
                            catch { /* элемент не скрывается на этом виде */ }
                        }

                        // Вернуть видимость тем 3D-элементам, кто был в снимке.
                        // 2D-элементы не трогаем.
                        int unhiddenHere = 0;
                        foreach (int idInt in keepIds)
                        {
                            ElementId eid = new ElementId(idInt);
                            Element el = doc.GetElement(eid);
                            if (el == null) continue; // был удалён
                            if (MemoryViewRestore.IsTwoD(el)) continue;

                            try
                            {
                                if (el.IsHidden(view))
                                {
                                    view.UnhideElements(new List<ElementId> { eid });
                                    unhiddenHere++;
                                }
                            }
                            catch { /* скрыт категорией/фильтром/РГ */ }
                        }

                        if (hiddenHere == 0 && unhiddenHere == 0)
                            skippedNoChange++;
                        else
                            restored++;

                        totalHidden += hiddenHere;
                        totalUnhidden += unhiddenHere;
                    }
                    catch (Exception ex)
                    {
                        failed.Add($"{view.Name}: {ex.Message}");
                    }
                }

                t.Commit();
            }

            // 4) Короткий отчёт
            string report = $"Лист: {sheet.Name}\n";
            report += $"Видов на листе: {placedViewIds.Count}\n";
            report += $"Восстановлено видов: {restored}";
            if (skippedNoChange > 0)
                report += $", без изменений: {skippedNoChange}";
            if (skippedNoMemory > 0)
                report += $", без памяти: {skippedNoMemory}";
            if (skippedUnsupported > 0)
                report += $", неподходящий тип: {skippedUnsupported}";
            report += ".\n";

            if (totalHidden > 0 || totalUnhidden > 0)
                report += $"Скрыто элементов: {totalHidden}, показано: {totalUnhidden}.\n";

            if (failed.Count > 0)
                report += $"Ошибки ({failed.Count}):\n" + string.Join("\n", failed);

            TaskDialog.Show("Восстановление видов на листе", report);

            return Result.Succeeded;
        }
    }

    // ---------------------------------------------------------------------
    //  ОБЩИЕ ПРАВИЛА ВОССТАНОВЛЕНИЯ ВИДА
    // ---------------------------------------------------------------------
    internal static class MemoryViewRestore
    {
        /// <summary>
        /// 2D-элемент вида: аннотация/тег/размер/линия детализации и т.п.
        /// Такие элементы существуют только на своём виде, их не скрываем.
        /// </summary>
        public static bool IsTwoD(Element el)
        {
            if (el == null) return false;
            if (el.ViewSpecific) return true;

            Category category = el.Category;
            return category != null && category.CategoryType == CategoryType.Annotation;
        }

        /// <summary>Есть ли для вида хотя бы один сохранённый снимок.</summary>
        public static bool HasSnapshot(Document doc, View view)
        {
            if (view == null) return false;

            ElementMemory em = MemoryViewSave.GetElementMemory(doc, (int)view.Id.Value);
            return em.Snapshots != null && em.Snapshots.Count > 0;
        }

        /// <summary>
        /// Восстанавливает вид по самому свежему снимку: скрывает лишние 3D
        /// и возвращает видимость тем 3D, что были в снимке. 2D не трогает.
        /// </summary>
        public static void RestoreLatest(Document doc, View view,
            out int hidden, out int unhidden, out string error)
        {
            hidden = 0;
            unhidden = 0;
            error = null;

            try
            {
                ElementMemory em = MemoryViewSave.GetElementMemory(doc, (int)view.Id.Value);
                if (em.Snapshots == null || em.Snapshots.Count == 0) return;

                MemorySnapshot snapshot = em.Snapshots
                    .OrderByDescending(s => s.Date)
                    .First();

                HashSet<int> keepIds = snapshot.ElementIds ?? new HashSet<int>();

                var allElements = new FilteredElementCollector(doc, view.Id)
                    .WhereElementIsNotElementType()
                    .ToElements();

                foreach (Element el in allElements)
                {
                    if (IsTwoD(el)) continue;

                    int idCur = (int)el.Id.Value;
                    if (keepIds.Contains(idCur)) continue;
                    if (el.IsHidden(view)) continue;

                    try
                    {
                        view.HideElements(new List<ElementId> { el.Id });
                        hidden++;
                    }
                    catch { }
                }

                foreach (int idInt in keepIds)
                {
                    Element el = doc.GetElement(new ElementId(idInt));
                    if (el == null || IsTwoD(el)) continue;

                    try
                    {
                        if (el.IsHidden(view))
                        {
                            view.UnhideElements(new List<ElementId> { el.Id });
                            unhidden++;
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
        }
    }

    // ---------------------------------------------------------------------
    //  ВОССТАНОВЛЕНИЕ ВИДОВ НА ВЫБРАННЫХ ЛИСТАХ ПРОЕКТА
    //  Пользователь выбирает раздел, отмечает листы галочками и запускает
    //  восстановление по самым свежим снимкам всех видов на этих листах.
    // ---------------------------------------------------------------------
    [Transaction(TransactionMode.Manual)]
    public class MemoryViewCorrectProject : IExternalCommand
    {
        private const string AllSections = "(все разделы)";
        private const string NoSection = "Без раздела";

        private sealed class SheetItem
        {
            public ViewSheet Sheet;
            public string Section;
            public string Display;
            public bool Selected;
        }

        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            RevitAPI.Initialize(commandData);

            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null) return Result.Cancelled;

            Document doc = uidoc.Document;

            var sheets = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewSheet))
                .Cast<ViewSheet>()
                .OrderBy(s => s.SheetNumber, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (sheets.Count == 0)
            {
                TaskDialog.Show("Восстановление видов в проекте",
                    "В проекте нет листов.");
                return Result.Succeeded;
            }

            var items = sheets.Select(sheet =>
            {
                string section = GetSheetSection(sheet);
                return new SheetItem
                {
                    Sheet = sheet,
                    Section = section,
                    Display = $"{sheet.SheetNumber} — {sheet.Name}   [{section}]"
                };
            }).ToList();

            if (!ShowSheetsDialog(items))
                return Result.Cancelled;

            var selected = items.Where(i => i.Selected).ToList();
            if (selected.Count == 0)
            {
                TaskDialog.Show("Восстановление видов в проекте",
                    "Не отмечено ни одного листа.");
                return Result.Cancelled;
            }

            int restored = 0;
            int noChange = 0;
            int noMemory = 0;
            int unsupported = 0;
            int noViews = 0;
            int totalHidden = 0;
            int totalUnhidden = 0;
            var failed = new List<string>();

            using (Transaction t = new Transaction(doc, "Восстановление видов в проекте"))
            {
                t.Start();

                foreach (SheetItem item in selected)
                {
                    ViewSheet sheet = item.Sheet;
                    var placedViewIds = sheet.GetAllPlacedViews();
                    if (placedViewIds == null || placedViewIds.Count == 0)
                    {
                        noViews++;
                        continue;
                    }

                    foreach (ElementId viewId in placedViewIds)
                    {
                        View view = doc.GetElement(viewId) as View;
                        if (view == null) continue;

                        if (view is ViewSchedule || view is ViewSheet)
                        {
                            unsupported++;
                            continue;
                        }

                        if (!MemoryViewRestore.HasSnapshot(doc, view))
                        {
                            noMemory++;
                            continue;
                        }

                        MemoryViewRestore.RestoreLatest(doc, view,
                            out int hiddenHere, out int unhiddenHere, out string error);

                        if (!string.IsNullOrEmpty(error))
                        {
                            failed.Add($"{sheet.SheetNumber} / {view.Name}: {error}");
                            continue;
                        }

                        if (hiddenHere == 0 && unhiddenHere == 0)
                            noChange++;
                        else
                            restored++;

                        totalHidden += hiddenHere;
                        totalUnhidden += unhiddenHere;
                    }
                }

                t.Commit();
            }

            var report = new StringBuilder();
            report.AppendLine($"Выбрано листов: {selected.Count}");
            report.AppendLine($"Восстановлено видов: {restored}");

            if (noChange > 0) report.AppendLine($"Без изменений: {noChange}");
            if (noMemory > 0) report.AppendLine($"Без сохранённой памяти: {noMemory}");
            if (unsupported > 0) report.AppendLine($"Неподходящий тип вида: {unsupported}");
            if (noViews > 0) report.AppendLine($"Листов без размещённых видов: {noViews}");

            if (totalHidden > 0 || totalUnhidden > 0)
                report.AppendLine($"Скрыто элементов: {totalHidden}, показано: {totalUnhidden}");

            if (failed.Count > 0)
            {
                report.AppendLine($"Ошибки ({failed.Count}):");
                foreach (string line in failed)
                    report.AppendLine(line);
            }

            TaskDialog.Show("Восстановление видов в проекте", report.ToString());
            return Result.Succeeded;
        }

        /// <summary>
        /// Раздел листа: сначала параметр «Раздел» (в разных вариантах имени),
        /// затем префикс номера листа до «-», «.» или пробела.
        /// </summary>
        private static string GetSheetSection(ViewSheet sheet)
        {
            string[] names = { "Раздел", "◦ Раздел", "• Раздел", "ADSK_Раздел" };

            foreach (string name in names)
            {
                Parameter p = sheet.LookupParameter(name);
                if (p == null) continue;

                string value = null;
                try
                {
                    value = p.StorageType == StorageType.String
                        ? p.AsString()
                        : p.AsValueString();
                }
                catch { }

                if (!string.IsNullOrWhiteSpace(value))
                    return value.Trim();
            }

            string number = sheet.SheetNumber ?? string.Empty;
            int cut = number.IndexOfAny(new[] { '-', '.', ' ' });
            return cut > 0 ? number.Substring(0, cut).Trim() : NoSection;
        }

        /// <summary>Окно выбора листов: фильтр по разделу, поиск, галочки.</summary>
        private static bool ShowSheetsDialog(List<SheetItem> items)
        {
            var window = new Window
            {
                Title = "Восстановление видов в проекте",
                Width = 760,
                Height = 620,
                MinWidth = 640,
                MinHeight = 460,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.CanResize
            };

            var root = new DockPanel { LastChildFill = true, Margin = new Thickness(12) };

            // ---- верхняя панель: раздел + поиск ----
            var top = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 8)
            };

            top.Children.Add(new TextBlock
            {
                Text = "Раздел:",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });

            var cmbSection = new System.Windows.Controls.ComboBox
            {
                Width = 220,
                Margin = new Thickness(0, 0, 12, 0),
                MaxDropDownHeight = 360
            };
            cmbSection.Items.Add(AllSections);
            foreach (string section in items.Select(i => i.Section)
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
            {
                cmbSection.Items.Add(section);
            }
            cmbSection.SelectedIndex = 0;
            top.Children.Add(cmbSection);

            top.Children.Add(new TextBlock
            {
                Text = "Поиск:",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });

            var txtSearch = new System.Windows.Controls.TextBox
            {
                Width = 220,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            top.Children.Add(txtSearch);

            var countLabel = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = System.Windows.Media.Brushes.DimGray
            };
            top.Children.Add(countLabel);

            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // ---- низ: кнопки ----
            var bottom = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 8, 0, 0)
            };

            var btnAll = new Button
            {
                Content = "Выбрать все",
                Width = 120,
                Height = 28,
                Margin = new Thickness(0, 0, 8, 0)
            };
            var btnNone = new Button
            {
                Content = "Снять все",
                Width = 100,
                Height = 28,
                Margin = new Thickness(0, 0, 8, 0)
            };
            var btnRestore = new Button
            {
                Content = "Восстановить выбранные",
                Width = 190,
                Height = 28,
                IsDefault = true,
                Margin = new Thickness(0, 0, 8, 0)
            };
            var btnCancel = new Button
            {
                Content = "Отмена",
                Width = 100,
                Height = 28,
                IsCancel = true
            };

            bottom.Children.Add(btnAll);
            bottom.Children.Add(btnNone);
            bottom.Children.Add(btnRestore);
            bottom.Children.Add(btnCancel);

            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);

            // ---- список листов ----
            var listPanel = new StackPanel();
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = listPanel
            };
            root.Children.Add(scroll);

            window.Content = root;

            var visible = new List<SheetItem>();

            Action updateCount = () =>
            {
                int selectedCount = items.Count(i => i.Selected);
                countLabel.Text = $"Выбрано: {selectedCount} из {items.Count}";
            };

            Action rebuild = null;
            rebuild = () =>
            {
                listPanel.Children.Clear();
                visible.Clear();

                string selectedSection = cmbSection.SelectedItem as string ?? AllSections;
                string query = (txtSearch.Text ?? string.Empty).Trim();

                foreach (SheetItem item in items)
                {
                    if (!string.Equals(selectedSection, AllSections, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(item.Section, selectedSection, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (query.Length > 0
                        && item.Display.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    var check = new CheckBox
                    {
                        Content = item.Display,
                        IsChecked = item.Selected,
                        Margin = new Thickness(4, 4, 4, 4)
                    };

                    SheetItem captured = item;
                    check.Checked += (s, e) => { captured.Selected = true; updateCount(); };
                    check.Unchecked += (s, e) => { captured.Selected = false; updateCount(); };

                    listPanel.Children.Add(check);
                    visible.Add(item);
                }

                if (visible.Count == 0)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = "Нет листов по выбранному фильтру.",
                        Margin = new Thickness(4, 8, 4, 4),
                        Foreground = System.Windows.Media.Brushes.DimGray,
                        FontStyle = FontStyles.Italic
                    });
                }

                updateCount();
            };

            cmbSection.SelectionChanged += (s, e) => rebuild();
            txtSearch.TextChanged += (s, e) => rebuild();

            btnAll.Click += (s, e) =>
            {
                foreach (SheetItem item in visible) item.Selected = true;
                rebuild();
            };

            btnNone.Click += (s, e) =>
            {
                foreach (SheetItem item in visible) item.Selected = false;
                rebuild();
            };

            btnRestore.Click += (s, e) =>
            {
                if (!items.Any(i => i.Selected))
                {
                    MessageBox.Show(window,
                        "Отметьте хотя бы один лист.",
                        "Восстановление видов в проекте",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                window.DialogResult = true;
            };

            btnCancel.Click += (s, e) => window.DialogResult = false;

            rebuild();
            return window.ShowDialog() == true;
        }
    }
}
