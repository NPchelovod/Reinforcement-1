using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace Reinforcement
{
    // Revit может обновить представление спецификации при чтении её содержимого.
    [Transaction(TransactionMode.Manual)]
    public sealed class ExportScheduleDiagnosticsCommand : IExternalCommand
    {
        private const string Title = "Экспорт базы данных спецификации";

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (!(commandData.Application.ActiveUIDocument?.ActiveView is ViewSchedule schedule) || schedule.IsTemplate)
            {
                TaskDialog.Show(Title, "Откройте нужную спецификацию Revit и запустите команду ещё раз.");
                return Result.Cancelled;
            }

            try
            {
                var dialog = new SaveFileDialog
                {
                    Title = Title,
                    Filter = "JSON (*.json)|*.json",
                    DefaultExt = ".json",
                    AddExtension = true,
                    RestoreDirectory = true,
                    FileName = ScheduleDiagnosticsExporter.FileNameFor(schedule.Name)
                };
                if (dialog.ShowDialog() != true) return Result.Cancelled;

                int count = ScheduleDiagnosticsExporter.Save(schedule, dialog.FileName);
                TaskDialog.Show(Title, $"Сохранено записей об элементах: {count}.\n{dialog.FileName}");
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                AppErrors.LogError(error);
                message = error.Message;
                return Result.Failed;
            }
        }

    }

    internal sealed class ScheduleDiagnosticsExporter
    {
        private readonly ViewSchedule _schedule;
        private readonly Document _document;
        private readonly HashSet<ElementId> _parameterIds = new HashSet<ElementId>();
        private readonly HashSet<Guid> _sharedParameterGuids = new HashSet<Guid>();
        private readonly HashSet<string> _parameterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _warnings = new List<string>();
        private readonly HashSet<ScheduleFieldType> _fieldTypes = new HashSet<ScheduleFieldType>();
        private bool _hasCalculatedFields;

        private static readonly HashSet<string> DiagnosticNames = new HashSet<string>(new[]
        {
            ArmSpecParameters.Section, ArmSpecParameters.ConstructionMark, ArmSpecParameters.ConstructionCount,
            ArmSpecParameters.AssemblyMark, ArmSpecParameters.AssemblyCount, ArmSpecParameters.ElementMark,
            ArmSpecParameters.ElementType, ArmSpecParameters.IncludeInSpec, ArmSpecParameters.SpecAssembly,
            ArmSpecParameters.Quantity, ArmSpecParameters.Length, ArmSpecParameters.Diameter, ArmSpecParameters.Mass,
            ArmSpecParameters.SteelClass, ArmSpecParameters.Naimenovanie
        }.Select(ArmSpecParameters.WithoutPrefix), StringComparer.OrdinalIgnoreCase);

        private ScheduleDiagnosticsExporter(ViewSchedule schedule)
        {
            _schedule = schedule;
            _document = schedule.Document;
        }

        internal static string FileNameFor(string scheduleName)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            string name = new string(scheduleName.Select(character => invalid.Contains(character) ? '_' : character)
                .Take(120).ToArray()).Trim().TrimEnd('.');
            return (name.Length == 0 ? "Спецификация" : "Спецификация - " + name) + ".json";
        }

        internal static string AvailablePath(string folder, string scheduleName)
        {
            string fileName = FileNameFor(scheduleName);
            string path = Path.Combine(folder, fileName);
            string stem = Path.GetFileNameWithoutExtension(fileName);
            for (int suffix = 2; File.Exists(path) || Directory.Exists(path); suffix++)
                path = Path.Combine(folder, $"{stem} ({suffix}).json");

            return path;
        }

        internal static int Save(ViewSchedule schedule, string path, bool overwrite = true)
        {
            var export = new ScheduleDiagnosticsExporter(schedule);
            return WriteFile(path, export.Write, overwrite);
        }

        internal static int WriteFile(string path, Func<JsonTextWriter, int> write, bool overwrite = true)
        {
            // Публикуем только законченный JSON. При ошибке прежний файл остаётся на месте.
            string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)),
                Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                int count;
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var text = new StreamWriter(stream, new UTF8Encoding(false)))
                using (var json = new JsonTextWriter(text) { Formatting = Formatting.Indented })
                    count = write(json);

                if (overwrite && File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                return count;
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        private int Write(JsonTextWriter writer)
        {
            object definition = ReadDefinition(_schedule.Definition);
            if (_hasCalculatedFields)
                _warnings.Add("Для расчётных полей выгружен отображаемый результат в table.body. Текст формул API Revit 2024 не выдаёт.");
            if (_schedule.Definition.IsFilteredBySheet)
                _warnings.Add("Выгружен активный вид спецификации. Отбор экземпляра на конкретном листе может отличаться.");
            if (_schedule.Definition.HasEmbeddedSchedule || _fieldTypes.Contains(ScheduleFieldType.Material) ||
                _fieldTypes.Contains(ScheduleFieldType.MaterialQuantity) || _fieldTypes.Contains(ScheduleFieldType.Room) ||
                _fieldTypes.Contains(ScheduleFieldType.FromRoom) || _fieldTypes.Contains(ScheduleFieldType.ToRoom))
                _warnings.Add("Для вложенных строк и полей помещений или материалов Revit может не вернуть связь строки с ID элемента. Сверяйте отображаемые ячейки в table.body.");

            var serializer = new JsonSerializer { ContractResolver = new CamelCasePropertyNamesContractResolver() };
            writer.WriteStartObject();
            Property(writer, serializer, "schemaVersion", 1);
            Property(writer, serializer, "exportedAtUtc", DateTime.UtcNow);
            Property(writer, serializer, "revitVersion", _document.Application.VersionNumber);
            Property(writer, serializer, "documentTitle", _document.Title);
            Property(writer, serializer, "schedule", new
            {
                id = _schedule.Id.Value,
                _schedule.UniqueId,
                _schedule.Name,
                viewType = _schedule.ViewType.ToString(),
                viewTemplateId = IdValue(_schedule.ViewTemplateId),
                phase = ReadViewReference(BuiltInParameter.VIEW_PHASE),
                phaseFilter = ReadViewReference(BuiltInParameter.VIEW_PHASE_FILTER),
                sheetPlacements = ReadPlacements()
            });
            Property(writer, serializer, "definition", definition);

            using (TableData table = _schedule.GetTableData())
            using (TableSectionData header = table.GetSectionData(SectionType.Header))
            using (TableSectionData body = table.GetSectionData(SectionType.Body))
            {
                Property(writer, serializer, "table", new
                {
                    header = ReadSection(header, SectionType.Header),
                    body = ReadSection(body, SectionType.Body)
                });
            }

            bool valid = FilteredElementCollector.IsViewValidForElementIteration(_document, _schedule.Id);
            if (!valid) _warnings.Add("Активный вид не поддерживает сбор элементов. Доступны настройки и отображаемая таблица.");
            int count = 0;
            writer.WritePropertyName("elementSources");
            writer.WriteStartArray();
            if (valid)
            {
                using (var collector = new FilteredElementCollector(_document, _schedule.Id))
                    count += WriteSource(writer, serializer, _document, null, Collect(collector));

                if (_schedule.Definition.IncludeLinkedFiles)
                    count += WriteLinkedSources(writer, serializer);
            }
            writer.WriteEndArray();

            Property(writer, serializer, "elementCount", count);
            Property(writer, serializer, "warnings", _warnings);
            writer.WriteEndObject();
            return count;
        }

        private object ReadDefinition(ScheduleDefinition definition)
        {
            ElementId category = definition.CategoryId;
            return new
            {
                categoryId = IdValue(category),
                categoryName = IdValue(category).HasValue ? Category.GetCategory(_document, category)?.Name : null,
                definition.IsItemized,
                definition.IsKeySchedule,
                definition.IsMaterialTakeoff,
                definition.IsFilteredBySheet,
                definition.IncludeLinkedFiles,
                definition.ShowTitle,
                definition.ShowHeaders,
                definition.ShowGrandTotal,
                definition.ShowGrandTotalTitle,
                definition.ShowGrandTotalCount,
                definition.GrandTotalTitle,
                fields = definition.GetFieldOrder().Select(id => ReadField(definition.GetField(id))).ToArray(),
                filters = definition.GetFilters().Select(ReadFilter).ToArray(),
                sortAndGroup = definition.GetSortGroupFields().Select(field => new
                {
                    fieldId = field.FieldId.IntegerValue,
                    order = field.SortOrder.ToString(),
                    field.ShowHeader,
                    field.ShowFooter,
                    field.ShowFooterTitle,
                    field.ShowFooterCount,
                    field.ShowBlankLine
                }).ToArray(),
                embeddedDefinition = definition.HasEmbeddedSchedule ? ReadDefinition(definition.EmbeddedDefinition) : null
            };
        }

        private object ReadField(ScheduleField field)
        {
            _hasCalculatedFields |= field.IsCalculatedField;
            _fieldTypes.Add(field.FieldType);
            using (FormatOptions format = field.GetFormatOptions())
            {
                return new
                {
                    id = field.FieldId.IntegerValue,
                    name = field.GetName(),
                    field.ColumnHeading,
                    type = field.FieldType.ToString(),
                    displayType = field.DisplayType.ToString(),
                    field.IsHidden,
                    field.IsCalculatedField,
                    parameter = TrackParameter(field.ParameterId),
                    dataType = field.GetSpecTypeId()?.TypeId,
                    useProjectUnits = format.UseDefault,
                    displayUnit = format.UseDefault ? null : format.GetUnitTypeId()?.TypeId,
                    percentageOfFieldId = field.FieldType == ScheduleFieldType.Percentage
                        ? field.PercentageOf?.IntegerValue : null,
                    percentageByFieldId = field.FieldType == ScheduleFieldType.Percentage
                        ? field.PercentageBy?.IntegerValue : null,
                    combinedParameters = field.IsCombinedParameterField
                        ? field.GetCombinedParameters().Select(part => new
                        {
                            parameter = TrackParameter(part.ParamId),
                            categoryId = IdValue(part.CategoryId),
                            part.Prefix,
                            part.Suffix,
                            part.Separator
                        }).ToArray()
                        : null
                };
            }
        }

        private object TrackParameter(ElementId id)
        {
            if (!IdValue(id).HasValue) return null;

            _parameterIds.Add(id);
            var parameter = id.Value > 0 ? _document.GetElement(id) as ParameterElement : null;
            Guid? guid = (parameter as SharedParameterElement)?.GuidValue;
            if (guid.HasValue) _sharedParameterGuids.Add(guid.Value);
            if (parameter != null) _parameterNames.Add(parameter.Name);

            return new
            {
                id = id.Value,
                name = parameter?.Name,
                sharedGuid = guid,
                builtIn = id.Value < 0 && id.Value >= int.MinValue
                    ? ((BuiltInParameter)(int)id.Value).ToString() : null
            };
        }

        private object ReadFilter(ScheduleFilter filter)
        {
            object value = null;
            string type = "none";
            string referenceName = null;
            if (filter.IsElementIdValue)
            {
                ElementId id = filter.GetElementIdValue();
                type = "elementId";
                value = id?.Value;
                referenceName = ReferenceName(_document, id);
            }
            else if (filter.IsDoubleValue)
            {
                type = "doubleInternalUnits";
                value = filter.GetDoubleValue();
            }
            else if (filter.IsIntegerValue)
            {
                type = "integer";
                value = filter.GetIntegerValue();
            }
            else if (filter.IsStringValue)
            {
                type = "string";
                value = filter.GetStringValue();
            }

            return new
            {
                fieldId = filter.FieldId.IntegerValue,
                rule = filter.FilterType.ToString(),
                valueType = type,
                value,
                referenceName
            };
        }

        private object ReadSection(TableSectionData section, SectionType type)
        {
            int rowCount = section.NumberOfRows;
            int columnCount = section.NumberOfColumns;
            int firstRow = section.FirstRowNumber;
            int firstColumn = section.FirstColumnNumber;
            return new { firstRow, firstColumn, rowCount, columnCount,
                rows = ReadCells(type, firstRow, firstColumn, rowCount, columnCount) };
        }

        private IEnumerable<string[]> ReadCells(SectionType type, int firstRow, int firstColumn, int rowCount, int columnCount)
        {
            for (int row = 0; row < rowCount; row++)
            {
                var cells = new string[columnCount];
                for (int column = 0; column < cells.Length; column++)
                    cells[column] = _schedule.GetCellText(type, firstRow + row, firstColumn + column);
                yield return cells;
            }
        }

        private object ReadViewReference(BuiltInParameter parameter)
        {
            ElementId id = _schedule.get_Parameter(parameter)?.AsElementId();
            return new { id = IdValue(id), name = ReferenceName(_document, id) };
        }

        private object[] ReadPlacements()
        {
            using (var collector = new FilteredElementCollector(_document))
            {
                return collector.OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>()
                    .Where(instance => instance.ScheduleId == _schedule.Id)
                    .Select(instance => (Instance: instance, Sheet: _document.GetElement(instance.OwnerViewId) as ViewSheet))
                    .OrderBy(item => item.Sheet?.SheetNumber, StringComparer.OrdinalIgnoreCase)
                    .Select(item => (object)new
                    {
                        instanceId = item.Instance.Id.Value,
                        sheetId = IdValue(item.Sheet?.Id),
                        sheetNumber = item.Sheet?.SheetNumber,
                        sheetName = item.Sheet?.Name,
                        segmentIndex = item.Instance.SegmentIndex
                    }).ToArray();
            }
        }

        private static List<Element> Collect(FilteredElementCollector collector)
        {
            using (var instances = new ElementIsElementTypeFilter(true))
            using (var types = new ElementIsElementTypeFilter())
            using (var both = new LogicalOrFilter(instances, types))
                return collector.WherePasses(both).ToElements().OrderBy(element => element.Id.Value).ToList();
        }

        private int WriteLinkedSources(JsonTextWriter writer, JsonSerializer serializer)
        {
            int count = 0;
            using (var links = new FilteredElementCollector(_document))
            {
                foreach (RevitLinkInstance link in links.OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                {
                    Document linked = link.GetLinkDocument();
                    if (linked == null)
                    {
                        _warnings.Add($"Связь {link.Id.Value} не загружена. Её элементы не выгружены.");
                        continue;
                    }

                    List<Element> elements;
                    try
                    {
                        using (var collector = new FilteredElementCollector(_document, _schedule.Id, link.Id))
                            elements = Collect(collector);
                    }
                    catch (Exception error) when (error is Autodesk.Revit.Exceptions.ArgumentException ||
                        error is Autodesk.Revit.Exceptions.InvalidOperationException)
                    {
                        _warnings.Add($"Связь {link.Id.Value}: Revit не вернул состав для этого вида. {error.Message}");
                        continue;
                    }

                    if (elements.Count > 0)
                        count += WriteSource(writer, serializer, linked, link, elements);
                }
            }
            return count;
        }

        private int WriteSource(JsonTextWriter writer, JsonSerializer serializer, Document document,
            RevitLinkInstance link, List<Element> elements)
        {
            var memberIds = new HashSet<ElementId>(elements.Select(element => element.Id));
            var types = elements.Where(element => !(element is ElementType)).Select(element => element.GetTypeId())
                .Where(id => IdValue(id).HasValue && !memberIds.Contains(id)).Distinct().OrderBy(id => id.Value)
                .Select(document.GetElement).OfType<ElementType>();
            bool linked = link != null;

            writer.WriteStartObject();
            Property(writer, serializer, "documentTitle", document.Title);
            Property(writer, serializer, "linkInstance", link == null ? null : ReadElement(link, false));
            if (linked && _fieldTypes.Contains(ScheduleFieldType.RevitLinkType) &&
                _document.GetElement(link.GetTypeId()) is ElementType linkType)
                Property(writer, serializer, "linkType", ReadElement(linkType, false));

            if (_fieldTypes.Contains(ScheduleFieldType.ProjectInfo) && document.ProjectInformation != null)
                Property(writer, serializer, "projectInformation", ReadElement(document.ProjectInformation, linked));

            Property(writer, serializer, "collection", linked ? "revitLinkedViewCollector" : "revitScheduleViewCollector");
            Property(writer, serializer, "members", elements.Select(element => ReadElement(element, linked)));
            Property(writer, serializer, "referencedTypes", types.Select(element => ReadElement(element, linked)));
            writer.WriteEndObject();
            return elements.Count;
        }

        private object ReadElement(Element element, bool linked)
        {
            return new
            {
                id = element.Id.Value,
                element.UniqueId,
                element.Name,
                categoryId = IdValue(element.Category?.Id),
                category = element.Category?.Name,
                isType = element is ElementType,
                family = (element as ElementType)?.FamilyName,
                typeId = IdValue(element.GetTypeId()),
                ownerViewId = IdValue(element.OwnerViewId),
                parentFamilyId = IdValue((element as FamilyInstance)?.SuperComponent?.Id),
                parameters = element.Parameters.Cast<Parameter>()
                    .Where(parameter => IsRelevantParameter(parameter, linked))
                    .OrderBy(parameter => parameter.Id.Value)
                    .Select(parameter => ReadParameter(element.Document, parameter))
            };
        }

        private bool IsRelevantParameter(Parameter parameter, bool linked)
        {
            string name = parameter.Definition?.Name;
            if (string.IsNullOrEmpty(name)) return false;
            return ((!linked || parameter.Id.Value < 0) && _parameterIds.Contains(parameter.Id)) ||
                (parameter.IsShared && _sharedParameterGuids.Contains(parameter.GUID)) ||
                (linked && _parameterNames.Contains(name)) ||
                DiagnosticNames.Contains(ArmSpecParameters.WithoutPrefix(name)) ||
                name.StartsWith(ArmSpecParameters.InnerMassPrefix, StringComparison.OrdinalIgnoreCase);
        }

        private static object ReadParameter(Document document, Parameter parameter)
        {
            object value = null;
            string referenceName = null;
            if (parameter.HasValue)
            {
                switch (parameter.StorageType)
                {
                    case StorageType.String: value = parameter.AsString(); break;
                    case StorageType.Integer: value = parameter.AsInteger(); break;
                    case StorageType.Double: value = parameter.AsDouble(); break;
                    case StorageType.ElementId:
                        ElementId id = parameter.AsElementId();
                        value = id?.Value;
                        referenceName = ReferenceName(document, id);
                        break;
                }
            }

            return new
            {
                id = parameter.Id.Value,
                name = parameter.Definition.Name,
                sharedGuid = parameter.IsShared ? (Guid?)parameter.GUID : null,
                dataType = parameter.Definition.GetDataType()?.TypeId,
                storageType = parameter.StorageType.ToString(),
                parameter.HasValue,
                value,
                displayedValue = ParameterCache.ReadValueOrNull(parameter),
                referenceName
            };
        }

        private static long? IdValue(ElementId id) =>
            id == null || id == ElementId.InvalidElementId ? (long?)null : id.Value;

        private static string ReferenceName(Document document, ElementId id) =>
            id != null && id.Value > 0 ? document.GetElement(id)?.Name : null;

        private static void Property(JsonTextWriter writer, JsonSerializer serializer, string name, object value)
        {
            writer.WritePropertyName(name);
            serializer.Serialize(writer, value);
        }
    }
}
