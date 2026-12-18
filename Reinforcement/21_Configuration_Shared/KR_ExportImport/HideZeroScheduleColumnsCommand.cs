using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class HideZeroScheduleColumnsCommand : IExternalCommand
    {
        private const string Title = "Скрыть нулевые столбцы";

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (!(commandData.Application.ActiveUIDocument?.ActiveView is ViewSchedule schedule) || schedule.IsTemplate)
            {
                TaskDialog.Show(Title, "Откройте спецификацию в отдельном виде и запустите команду.");
                return Result.Cancelled;
            }

            try
            {
                if (schedule.Definition.HasEmbeddedSchedule)
                {
                    TaskDialog.Show(Title, "В этой спецификации есть вложенная таблица. Её столбцы проверяются отдельно в Revit.");
                    return Result.Cancelled;
                }

                List<string> hidden = HideColumns(schedule);
                if (hidden.Count == 0)
                {
                    TaskDialog.Show(Title, "Нет видимых столбцов, содержащих только нули, пустые ячейки или <варианты>.");
                    return Result.Succeeded;
                }

                var dialog = new TaskDialog(Title)
                {
                    MainInstruction = $"Скрыто столбцов: {hidden.Count}.",
                    MainContent = schedule.Name,
                    ExpandedContent = string.Join("\n", hidden)
                };
                dialog.Show();
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                AppErrors.LogError(error);
                message = error.Message;
                return Result.Failed;
            }
        }

        private static List<string> HideColumns(ViewSchedule schedule)
        {
            Document doc = schedule.Document;
            using (var transaction = new Transaction(doc, Title))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit не начал изменение спецификации.");

                try
                {
                    var columns = FindColumnsWithoutHeaders(schedule);
                    if (columns.Count == 0)
                    {
                        transaction.RollBack();
                        return new List<string>();
                    }

                    foreach (var column in columns)
                        schedule.Definition.GetField(column.Id).IsHidden = true;

                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit не сохранил изменения спецификации.");

                    return columns.Select(column => column.Name).ToList();
                }
                catch
                {
                    if (transaction.GetStatus() == TransactionStatus.Started)
                        transaction.RollBack();
                    throw;
                }
            }
        }

        private static List<(ScheduleFieldId Id, string Name)> FindColumnsWithoutHeaders(ViewSchedule schedule)
        {
            if (!schedule.Definition.ShowHeaders)
                return FindColumnsInBody(schedule);

            // Многоуровневые заголовки входят в Body. Временно скрываем их
            // и откатываем настройку до записи изменений полей.
            Document doc = schedule.Document;
            using (var headers = new SubTransaction(doc))
            {
                if (headers.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit не начал чтение спецификации без заголовков.");

                try
                {
                    schedule.Definition.ShowHeaders = false;
                    doc.Regenerate();
                    return FindColumnsInBody(schedule);
                }
                finally
                {
                    if (headers.GetStatus() == TransactionStatus.Started &&
                        headers.RollBack() != TransactionStatus.RolledBack)
                    {
                        throw new InvalidOperationException("Revit не восстановил оформление заголовков.");
                    }
                }
            }
        }

        private static List<(ScheduleFieldId Id, string Name)> FindColumnsInBody(ViewSchedule schedule)
        {
            if (schedule.IsDataOutOfDate() && !schedule.RefreshData())
                throw new InvalidOperationException("Revit не смог обновить данные спецификации.");

            var definition = schedule.Definition;
            var fields = definition.GetFieldOrder().Select(definition.GetField)
                .Where(field => !field.IsHidden).ToArray();
            using (var table = schedule.GetTableData())
            using (var body = table.GetSectionData(SectionType.Body))
            using (var units = schedule.Document.GetUnits())
            {
                if (body.NumberOfRows == 0 || fields.Length == 0)
                    return new List<(ScheduleFieldId Id, string Name)>();

                if (fields.Length != body.NumberOfColumns)
                    throw new InvalidOperationException("Не удалось сопоставить видимые столбцы с полями спецификации.");

                int firstRow = body.FirstRowNumber;
                int firstColumn = body.FirstColumnNumber;
                var unitParsers = new Func<string, bool>[fields.Length];
                var columns = ScheduleZeroColumns.Find(fields.Length, body.NumberOfRows,
                    (row, column) => schedule.GetCellText(SectionType.Body, firstRow + row, firstColumn + column),
                    (column, text) =>
                    {
                        var parser = unitParsers[column] ??
                            (unitParsers[column] = CreateUnitParser(fields[column], units));
                        return parser(text);
                    });

                return columns.Select(index =>
                {
                    var field = fields[index];
                    string name = string.IsNullOrWhiteSpace(field.ColumnHeading) ? field.GetName() : field.ColumnHeading;
                    return (field.FieldId, name);
                }).ToList();
            }
        }

        private static Func<string, bool> CreateUnitParser(ScheduleField field, Units units)
        {
            ForgeTypeId spec = field.GetSpecTypeId();
            if (spec.Empty() || !UnitUtils.IsMeasurableSpec(spec)) return _ => false;

            using (FormatOptions format = field.GetFormatOptions())
            {
                if (!format.UseDefault)
                    return CreateUnitParser(units, spec, format.GetUnitTypeId());
            }

            using (FormatOptions format = units.GetFormatOptions(spec))
                return CreateUnitParser(units, spec, format.GetUnitTypeId());
        }

        private static Func<string, bool> CreateUnitParser(Units units, ForgeTypeId spec, ForgeTypeId unit)
        {
            if (!UnitUtils.IsUnit(unit)) return _ => false;

            double zero = UnitUtils.ConvertToInternalUnits(0.0, unit);
            return text => UnitFormatUtils.TryParse(units, spec, text, out double value) && value == zero;
        }
    }

    internal static class ScheduleZeroColumns
    {
        private static readonly Regex ZeroLiteral = new Regex(
            @"\A[+\-\u2212]?\s*(?:0+(?:[ \u00A0\u202F]0{3})*(?:[.,]0*)?|[.,]0+)(?:[eE][+\-\u2212]?[0-9]+)?\s*[%‰]?\z",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal static List<int> Find(int columnCount, int rowCount, Func<int, int, string> read,
            Func<int, string, bool> isZeroWithUnits)
        {
            var columns = new List<int>();
            if (rowCount == 0) return columns;

            for (int column = 0; column < columnCount; column++)
            {
                bool canHide = true;
                for (int row = 0; row < rowCount; row++)
                {
                    string text = read(row, column)?.Trim();
                    if (string.IsNullOrEmpty(text) || IsMultipleValuesMarker(text) ||
                        IsPlainZero(text) || isZeroWithUnits(column, text))
                        continue;

                    canHide = false;
                    break;
                }

                if (canHide) columns.Add(column);
            }
            return columns;
        }

        internal static bool IsPlainZero(string text) =>
            !string.IsNullOrWhiteSpace(text) && ZeroLiteral.IsMatch(text.Trim());

        private static bool IsMultipleValuesMarker(string text)
        {
            if (text.Length < 3 || text[0] != '<' || text[text.Length - 1] != '>') return false;

            string label = text.Substring(1, text.Length - 2).Trim();
            return string.Equals(label, "варианты", StringComparison.OrdinalIgnoreCase)
                || string.Equals(label, "varies", StringComparison.OrdinalIgnoreCase);
        }
    }
}
