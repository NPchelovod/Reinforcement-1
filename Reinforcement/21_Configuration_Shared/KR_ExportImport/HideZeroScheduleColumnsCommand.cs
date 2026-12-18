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
                    TaskDialog.Show(Title, "Видимых столбцов с одними нулями нет.");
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
                    if (schedule.IsDataOutOfDate() && !schedule.RefreshData())
                        throw new InvalidOperationException("Revit не смог обновить данные спецификации.");

                    var definition = schedule.Definition;
                    var fields = definition.GetFieldOrder().Select(definition.GetField)
                        .Where(field => !field.IsHidden).ToArray();
                    var body = schedule.GetTableData().GetSectionData(SectionType.Body);
                    if (body.NumberOfRows == 0 || fields.Length == 0)
                    {
                        transaction.RollBack();
                        return new List<string>();
                    }

                    if (fields.Length != body.NumberOfColumns)
                        throw new InvalidOperationException("Не удалось сопоставить видимые столбцы с полями спецификации.");

                    int firstRow = body.FirstRowNumber;
                    int firstColumn = body.FirstColumnNumber;
                    var headings = fields.Select(field => field.ColumnHeading).ToArray();
                    Units units = doc.GetUnits();
                    var unitParsers = new Func<string, bool>[fields.Length];
                    var columns = ScheduleZeroColumns.Find(headings, body.NumberOfRows, definition.ShowHeaders,
                        (row, column) => schedule.GetCellText(SectionType.Body, firstRow + row, firstColumn + column),
                        (column, text) =>
                        {
                            var parser = unitParsers[column] ??
                                (unitParsers[column] = CreateUnitParser(fields[column], units));
                            return parser(text);
                        });

                    if (columns.Count == 0)
                    {
                        transaction.RollBack();
                        return new List<string>();
                    }

                    var fieldsToHide = columns.Select(index => fields[index].FieldId).ToArray();
                    var hidden = columns.Select(index => string.IsNullOrWhiteSpace(headings[index])
                        ? fields[index].GetName()
                        : headings[index]).ToList();

                    foreach (ScheduleFieldId id in fieldsToHide)
                        schedule.Definition.GetField(id).IsHidden = true;

                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit не сохранил изменения спецификации.");

                    return hidden;
                }
                catch
                {
                    if (transaction.GetStatus() == TransactionStatus.Started)
                        transaction.RollBack();
                    throw;
                }
            }
        }

        private static Func<string, bool> CreateUnitParser(ScheduleField field, Units units)
        {
            ForgeTypeId spec = field.GetSpecTypeId();
            if (spec.Empty() || !UnitUtils.IsMeasurableSpec(spec)) return _ => false;

            FormatOptions format = field.GetFormatOptions();
            if (format.UseDefault) format = units.GetFormatOptions(spec);

            ForgeTypeId unit = format.GetUnitTypeId();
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

        private static readonly Regex Whitespace = new Regex(@"\s+", RegexOptions.Compiled);

        internal static List<int> Find(IReadOnlyList<string> headings, int rowCount, bool showHeaders,
            Func<int, int, string> read, Func<int, string, bool> isZeroWithUnits)
        {
            var columns = new List<int>();
            if (rowCount == 0) return columns;

            int firstDataRow = showHeaders && MatchesHeadings(headings, read) ? 1 : 0;
            for (int column = 0; column < headings.Count; column++)
            {
                bool hasZero = false;
                for (int row = firstDataRow; row < rowCount; row++)
                {
                    string text = read(row, column);
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    text = text.Trim();
                    if (!IsPlainZero(text) && !isZeroWithUnits(column, text))
                    {
                        hasZero = false;
                        break;
                    }
                    hasZero = true;
                }

                if (hasZero) columns.Add(column);
            }
            return columns;
        }

        internal static bool IsPlainZero(string text) =>
            !string.IsNullOrWhiteSpace(text) && ZeroLiteral.IsMatch(text.Trim());

        private static bool MatchesHeadings(IReadOnlyList<string> headings, Func<int, int, string> read)
        {
            bool hasLabel = false;
            for (int column = 0; column < headings.Count; column++)
            {
                string heading = Whitespace.Replace(headings[column] ?? string.Empty, " ").Trim();
                string text = Whitespace.Replace(read(0, column) ?? string.Empty, " ").Trim();
                if (!string.Equals(heading, text, StringComparison.Ordinal)) return false;
                hasLabel |= heading.Any(char.IsLetter);
            }
            return hasLabel;
        }
    }
}
