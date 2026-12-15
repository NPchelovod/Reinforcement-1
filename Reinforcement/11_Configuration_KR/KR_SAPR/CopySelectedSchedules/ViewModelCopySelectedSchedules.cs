using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement.CopySelectedSchedules
{
    public class ViewModelCopySelectedSchedules
    {
        private const string DestinationParameter = "ADSK_Назначение вида";
        private static readonly Guid DestinationGuid = new Guid("e313f126-7e51-4a5d-a45a-7c6dfe02124a");
        private static readonly Guid[] ConstructionMarkGuids =
        {
            new Guid("468bb38b-9b41-4292-b1a4-040d0661e3d9"),
            new Guid("5d369dfb-17a2-4ae2-a1a1-bdfc33ba7405")
        };
        private readonly Document document;
        private readonly IReadOnlyList<ViewSchedule> sources;
        private readonly bool copy;

        internal ViewModelCopySelectedSchedules(Document document, IReadOnlyList<ViewSchedule> sources, bool copy)
        {
            this.document = document;
            this.sources = sources;
            this.copy = copy;
            SourceNames = sources.Select(schedule => schedule.Name).ToArray();
            var destinations = new FilteredElementCollector(document).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>()
                .Select(schedule => GetDestination(schedule)?.AsString())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(value => value).ToArray();
            Destinations = destinations;
            var commonDestination = sources.Select(schedule => GetDestination(schedule)?.AsString())
                .Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
            ViewDestination = !copy && commonDestination.Count == 1 ? commonDestination[0] : string.Empty;
        }

        public string Title => copy ? "Копирование спецификаций" : "Групповая правка спецификаций";
        public string ApplyLabel => copy ? "Создать копии" : "Применить";
        public string MarkHint => copy
            ? "Марка обязательна. Она попадёт в имя копии и в существующие фильтры марки конструкции."
            : "Марка необязательна. Пустое поле сохраняет текущие фильтры, введённая марка обновляет существующие фильтры.";
        public string[] SourceNames { get; }
        public string[] Destinations { get; }
        public string ConstrMark { get; set; }
        public string ViewDestination { get; set; }

        internal string Apply()
        {
            string destination = ViewDestination?.Trim();
            string mark = ConstrMark?.Trim();
            if (string.IsNullOrWhiteSpace(destination))
                throw new ArgumentException("Укажите назначение вида.");
            if (copy && string.IsNullOrWhiteSpace(mark))
                throw new ArgumentException("Укажите марку конструкции.");
            if (copy && mark.IndexOf('_') >= 0)
                throw new ArgumentException("В марке конструкции для имени копии не должно быть знака подчёркивания.");
            string prefix = destination.Split('_')[0].Trim();
            if (copy && prefix.Length == 0)
                throw new ArgumentException("Введите часть назначения до первого подчёркивания.");

            var usedNames = copy ? new HashSet<string>(new FilteredElementCollector(document).OfClass(typeof(View))
                .Cast<View>().Select(view => view.Name), StringComparer.OrdinalIgnoreCase) : null;
            var withoutFilter = new List<string>();
            var markIds = new HashSet<ElementId>(ConstructionMarkGuids
                .Select(guid => SharedParameterElement.Lookup(document, guid))
                .Where(parameter => parameter != null)
                .Select(parameter => parameter.Id));
            int changedFilters = 0;
            using (var transaction = new Transaction(document, Title))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать изменение спецификаций.");

                foreach (ViewSchedule source in sources)
                {
                    ViewSchedule target = source;
                    if (copy)
                    {
                        target = (ViewSchedule)document.GetElement(source.Duplicate(ViewDuplicateOption.Duplicate));
                        string[] parts = source.Name.Split(new[] { '_' }, 3);
                        string suffix = parts.Length == 3 ? parts[2] : source.Name;
                        string baseName = prefix + "_" + mark + "_" + suffix;
                        string name = baseName;
                        for (int ordinal = 2; !usedNames.Add(name); ordinal++)
                            name = baseName + " (" + ordinal + ")";
                        target.Name = name;
                    }

                    Parameter parameter = GetDestination(target);
                    if (parameter?.StorageType != StorageType.String)
                        throw new InvalidOperationException($"В спецификации «{source.Name}» не найден текстовый параметр {DestinationParameter}.");
                    if (!string.Equals(parameter.AsString(), destination, StringComparison.Ordinal))
                    {
                        if (parameter.IsReadOnly || !parameter.Set(destination))
                            throw new InvalidOperationException($"Не удалось изменить назначение спецификации «{source.Name}». Проверьте шаблон вида и права редактирования.");
                    }

                    if (!string.IsNullOrWhiteSpace(mark))
                    {
                        ScheduleDefinition definition = target.Definition;
                        IList<ScheduleFilter> filters = definition.GetFilters();
                        bool found = false;
                        for (int i = 0; i < filters.Count; i++)
                        {
                            ScheduleFilter filter = filters[i];
                            ScheduleField field = definition.GetField(filter.FieldId);
                            if (!filter.IsStringValue || (!markIds.Contains(field.ParameterId) &&
                                field.GetName().IndexOf("марка констр", StringComparison.OrdinalIgnoreCase) < 0))
                                continue;

                            found = true;
                            if (filter.GetStringValue() == mark)
                                continue;
                            filter.SetValue(mark);
                            definition.SetFilter(i, filter);
                            changedFilters++;
                        }
                        if (!found)
                            withoutFilter.Add(target.Name);
                    }
                }

                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не сохранил изменения спецификаций.");
            }

            string result = $"{(copy ? "Создано копий" : "Обработано спецификаций")}: {sources.Count}.";
            if (!string.IsNullOrWhiteSpace(mark))
                result += $" Изменено фильтров марки: {changedFilters}.";
            if (withoutFilter.Count > 0)
            {
                result += "\n\nБез текстового фильтра марки конструкции:\n" + string.Join("\n", withoutFilter.Take(12));
                if (withoutFilter.Count > 12)
                    result += $"\nИ ещё {withoutFilter.Count - 12}.";
            }
            return result;
        }

        private static Parameter GetDestination(ViewSchedule schedule)
        {
            return schedule.get_Parameter(DestinationGuid) ?? schedule.LookupParameter(DestinationParameter);
        }
    }
}
