using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Autodesk.Revit.DB;

namespace Reinforcement.Worksets
{
    public enum WorksetRuleKind { ModelCategory, RevitLink, CadLink, CadImport }

    public sealed class WorksetRule
    {
        public string WorksetName { get; set; }
        public WorksetRuleKind Kind { get; set; }
        public List<BuiltInCategory> Categories { get; set; } = new List<BuiltInCategory>();
        public string FamilyNameContains { get; set; }
        public string TypeNameContains { get; set; }
        public string TypeNameExcludes { get; set; }
        public string LinkNameContains { get; set; }
        public bool IsEnabled { get; set; } = true;

        [JsonIgnore]
        public string Description
        {
            get
            {
                var parts = new List<string>
                {
                    Kind == WorksetRuleKind.ModelCategory
                        ? string.Join(", ", Categories.Select(category => category.ToString().Replace("OST_", "")))
                        : KindLabel(Kind)
                };
                if (!string.IsNullOrWhiteSpace(FamilyNameContains)) parts.Add($"семейство содержит «{FamilyNameContains}»");
                if (!string.IsNullOrWhiteSpace(TypeNameContains)) parts.Add($"тип содержит «{TypeNameContains}»");
                if (!string.IsNullOrWhiteSpace(TypeNameExcludes)) parts.Add($"тип без «{TypeNameExcludes}»");
                if (!string.IsNullOrWhiteSpace(LinkNameContains)) parts.Add($"файл содержит «{LinkNameContains}»");
                return string.Join(" · ", parts);
            }
        }

        internal WorksetRule Copy()
        {
            var copy = (WorksetRule)MemberwiseClone();
            copy.Categories = new List<BuiltInCategory>(Categories);
            return copy;
        }

        internal void Validate()
        {
            WorksetName = WorksetName?.Trim();
            FamilyNameContains = FamilyNameContains?.Trim();
            TypeNameContains = TypeNameContains?.Trim();
            TypeNameExcludes = TypeNameExcludes?.Trim();
            LinkNameContains = LinkNameContains?.Trim();

            if (string.IsNullOrWhiteSpace(WorksetName) || WorksetName.IndexOfAny("{}[]|;<>?\x0060~".ToCharArray()) >= 0 ||
                WorksetName.Any(char.IsControl))
                throw new InvalidOperationException("Укажите допустимое имя рабочего набора.");

            if (!Enum.IsDefined(typeof(WorksetRuleKind), Kind) || Categories == null ||
                Categories.Any(category => category == BuiltInCategory.INVALID || !Enum.IsDefined(typeof(BuiltInCategory), category)))
                throw new InvalidOperationException("В правиле указан неизвестный вид элемента или категория.");

            if (Kind == WorksetRuleKind.ModelCategory && Categories.Count == 0)
                throw new InvalidOperationException("Выберите хотя бы одну категорию модели.");
            if (Kind == WorksetRuleKind.ModelCategory && !string.IsNullOrEmpty(LinkNameContains))
                throw new InvalidOperationException("Фильтр по имени файла доступен для связей и импорта CAD.");
            if (Kind != WorksetRuleKind.ModelCategory && !string.IsNullOrEmpty(FamilyNameContains))
                throw new InvalidOperationException("Фильтр по семейству доступен для элементов модели.");
        }

        internal static string KindLabel(WorksetRuleKind kind)
        {
            switch (kind)
            {
                case WorksetRuleKind.RevitLink: return "Связь Revit";
                case WorksetRuleKind.CadLink: return "Связь CAD";
                case WorksetRuleKind.CadImport: return "Импорт CAD";
                default: return "Элементы модели";
            }
        }
    }
}
