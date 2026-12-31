using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using static Reinforcement.OvShaft;

namespace Reinforcement
{
    internal static class OvShaftBatch
    {
        internal static List<OvRow> Execute(UIDocument ui, OvOptions options, List<OvRow> requested)
        {
            var doc = ui.Document;
            if (doc.IsReadOnly) throw new InvalidOperationException("Проект доступен только для чтения.");
            var found = Find(ui, options).ToDictionary(s => s.Row.Id);
            var work = new List<OvShaft>();
            foreach (var row in requested)
            {
                if (!found.TryGetValue(row.Id, out var s) || !s.Row.Ready || row.Signature != s.Row.Signature ||
                    row.Axes != s.Row.Axes || row.Floor != s.Row.Floor)
                    throw new InvalidOperationException("Изменились шахты, оси или выборка. Нажмите «Найти» ещё раз.");
                work.Add(s);
            }
            var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == ViewFamily.FloorPlan);
            if (type == null) throw new InvalidOperationException("Нет типа вида «План этажа».");
            var sheet = new SheetState();
            if (options.Sheets)
            {
                sheet.Block = new ElementId(options.TitleBlock);
                if (!(doc.GetElement(sheet.Block) is FamilySymbol))
                    throw new InvalidOperationException("Загрузите основную надпись и откройте окно заново.");
                sheet.Numbers = new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>().Select(v => v.SheetNumber), StringComparer.OrdinalIgnoreCase);
            }

            using (var group = new TransactionGroup(doc, "ОВ · Фрагменты шахт"))
            {
                group.Start();
                foreach (var s in work)
                {
                    using (var tx = new Transaction(doc, "ОВ · Шахта " + s.Row.Id))
                    {
                        tx.Start();
                        var errors = new RollBackOnError();
                        tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetFailuresPreprocessor(errors)
                            .SetClearAfterRollback(true));
                        try
                        {
                            var candidate = sheet;
                            var view = OvFragment.Create(doc, type.Id, s, options);
                            if (options.Sheets) candidate.Place(doc, view, options.Bottom);
                            if (tx.Commit() != TransactionStatus.Committed)
                                throw new InvalidOperationException(errors.Description ?? "Revit отменил создание фрагмента.");
                            sheet = candidate;
                            s.Row.ViewId = view.Id.Value;
                            s.Row.SheetId = sheet.Current?.Id.Value ?? 0;
                            s.Row.Status = sheet.Current == null ? "Создан вид" : "Лист " + sheet.Current.SheetNumber;
                        }
                        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
                        catch (Exception ex)
                        {
                            if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
                            s.Row.Status = "Пропуск · " + ex.Message;
                        }
                        s.Row.Include = s.Row.Ready = s.Row.ViewId == 0;
                    }
                }
                if (work.Any(s => s.Row.ViewId != 0))
                {
                    if (group.Assimilate() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Не удалось сохранить комплект.");
                }
                else group.RollBack();
            }
            return work.Select(s => s.Row).ToList();
        }

        private sealed class RollBackOnError : IFailuresPreprocessor
        {
            internal string Description;
            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                foreach (var failure in accessor.GetFailureMessages())
                {
                    if (failure.GetSeverity() == FailureSeverity.Warning) continue;
                    Description = failure.GetDescriptionText();
                    return FailureProcessingResult.ProceedWithRollBack;
                }
                return FailureProcessingResult.Continue;
            }
        }

        private struct SheetState
        {
            internal ViewSheet Current;
            internal ElementId Block;
            internal HashSet<string> Numbers;
            private int _number;
            private OvLayout.Cursor _cursor;

            internal void Place(Document doc, ViewPlan view, double bottom)
            {
                if (Current != null && TryPlace(doc, view, bottom)) return;
                Current = ViewSheet.Create(doc, Block);
                string number;
                do { number = "ОВ-ВШ-" + (++_number).ToString("000"); } while (Numbers.Contains(number));
                Current.SheetNumber = number;
                Current.Name = "Вентиляционные шахты · Фрагменты планов";
                _cursor = new OvLayout.Cursor();
                doc.Regenerate();
                if (!TryPlace(doc, view, bottom))
                    throw new InvalidOperationException("Фрагмент не помещается. Увеличьте знаменатель масштаба или формат листа.");
            }

            private bool TryPlace(Document doc, ViewPlan view, double bottom)
            {
                if (!Viewport.CanAddViewToSheet(doc, Current.Id, view.Id))
                    throw new InvalidOperationException("Revit не разрешил размещение вида на листе.");
                var area = Current.Outline;
                double left = area.Min.U + Ft(25), top = area.Max.V - Ft(10);
                double width = Mm(area.Max.U - left) - 10, height = Mm(top - area.Min.V) - bottom;
                using (var placement = new SubTransaction(doc))
                {
                    placement.Start();
                    var port = Viewport.Create(doc, Current.Id, view.Id, new XYZ(
                        (area.Min.U + area.Max.U) / 2, (area.Min.V + area.Max.V) / 2, 0));
                    doc.Regenerate();
                    var bounds = port.GetBoxOutline();
                    var label = port.GetLabelOutline();
                    if (label != null && !label.IsEmpty)
                    {
                        bounds.AddPoint(label.MinimumPoint);
                        bounds.AddPoint(label.MaximumPoint);
                    }
                    var size = bounds.MaximumPoint - bounds.MinimumPoint;
                    if (!_cursor.TryFit(Mm(size.X), Mm(size.Y), width, height, out double x, out double y))
                    {
                        placement.RollBack();
                        return false;
                    }
                    var move = new XYZ(left + Ft(x) - bounds.MinimumPoint.X, top - Ft(y) - bounds.MaximumPoint.Y, 0);
                    port.SetBoxCenter(port.GetBoxCenter() + move);
                    if (placement.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit отменил размещение вида.");
                    return true;
                }
            }
        }
    }
}
