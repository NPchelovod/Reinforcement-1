using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement.Worksets
{
    internal static class WorksetDefaults
    {
        internal static List<WorksetProfile> Create()
        {
            var arch = CreateArchitectureRules();
            var links = new[] { "ВК", "КР", "ОВ", "ЭЛ" }.Select(code => new WorksetRule
            {
                WorksetName = $"!Связь_{code}",
                Kind = WorksetRuleKind.RevitLink,
                LinkNameContains = code
            }).ToList();

            return new List<WorksetProfile>
            {
                Profile("АР и связи", arch.Concat(links)),
                Profile("АР", arch),
                Profile("Связи", links),
                Profile("КР", new[]
                {
                    Example("КР_Каркас", BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_StructuralFraming),
                    Example("КР_Фундаменты", BuiltInCategory.OST_StructuralFoundation),
                    Example("КР_Арматура", BuiltInCategory.OST_Rebar)
                }),
                Profile("ОВ", new[]
                {
                    Example("ОВ_Воздуховоды", BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting),
                    Example("ОВ_Оборудование", BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_DuctTerminal)
                }),
                Profile("ВК", new[]
                {
                    Example("ВК_Трубы", BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting),
                    Example("ВК_Сантехника", BuiltInCategory.OST_PlumbingFixtures)
                }),
                Profile("ЭЛ", new[]
                {
                    Example("ЭЛ_Освещение", BuiltInCategory.OST_LightingFixtures),
                    Example("ЭЛ_Оборудование", BuiltInCategory.OST_ElectricalEquipment, BuiltInCategory.OST_ElectricalFixtures),
                    Example("ЭЛ_Лотки", BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting)
                })
            };
        }

        private static WorksetProfile Profile(string name, IEnumerable<WorksetRule> rules) =>
            new WorksetProfile
            {
                Name = name,
                Rules = new ObservableCollection<WorksetRule>(rules.Select(rule => rule.Copy()))
            };

        private static WorksetRule Example(string name, params BuiltInCategory[] categories) =>
            new WorksetRule { WorksetName = name, Categories = categories.ToList(), IsEnabled = false };

        private static List<WorksetRule> CreateArchitectureRules()
        {
            var rules = new List<WorksetRule>();
            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Витражи",
                Categories = new List<BuiltInCategory>
                {
                    BuiltInCategory.OST_CurtainWallPanels,
                    BuiltInCategory.OST_CurtainWallMullions
                },
            });
            // Вентфасад — стены с таким типом тоже относятся к наружным
            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Наружные стены (Фасад)",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_Walls },
                TypeNameContains = "Вентфасад",
                TypeNameExcludes = "Бетон",
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Наружные стены (Фасад)",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_Walls },
                TypeNameContains = "Наружные",
                TypeNameExcludes = "Бетон",
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Монолит",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_Walls },
                TypeNameContains = "Бетон",
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Внутренние стены и перегородки",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_Walls },
                TypeNameExcludes = "Наружные",
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Двери",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_Doors },
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Окна",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_Windows },
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Кровля",
                Categories = new List<BuiltInCategory>
                {
                    BuiltInCategory.OST_Roofs,
                    BuiltInCategory.OST_RoofSoffit,
                    BuiltInCategory.OST_EdgeSlab
                },
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Лестницы",
                Categories = new List<BuiltInCategory>
                {
                    BuiltInCategory.OST_Stairs,
                    BuiltInCategory.OST_StairsRailing,
                    BuiltInCategory.OST_StairsRuns,
                    BuiltInCategory.OST_StairsLandings,
                    BuiltInCategory.OST_StairsSupports
                },
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Машиноместа",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_Parking },
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Мебель",
                Categories = new List<BuiltInCategory>
                {
                    BuiltInCategory.OST_Furniture,
                    BuiltInCategory.OST_FurnitureSystems
                },
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Оборудование",
                Categories = new List<BuiltInCategory>
                {
                    BuiltInCategory.OST_MechanicalEquipment,
                    BuiltInCategory.OST_ElectricalEquipment,
                    BuiltInCategory.OST_SpecialityEquipment
                },
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Ограждение",
                Categories = new List<BuiltInCategory>
                {
                    BuiltInCategory.OST_Railings,        // обычные ограждения
                    BuiltInCategory.OST_StairsRailing,   // лестничные ограждения
                    BuiltInCategory.OST_Ramps            // пандусы
                },
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Отверстия",
                Categories = new List<BuiltInCategory>
                {
                    BuiltInCategory.OST_SWallRectOpening,
                    BuiltInCategory.OST_ShaftOpening
                },
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_ПБ/ОДИ",
                Categories = new List<BuiltInCategory>
                {
                    BuiltInCategory.OST_FireAlarmDevices,
                    BuiltInCategory.OST_SecurityDevices,
                    BuiltInCategory.OST_LightingFixtures
                },
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Перемычки",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_StructuralFraming },
                TypeNameContains = "Перемычка",
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Полы",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_Floors },
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Помещения",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_RoomSeparationLines },
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Потолки",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_Ceilings },
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Сантехника непечатная",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_PlumbingFixtures },
                TypeNameContains = "непечатн",
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Сантехприборы и электроприборы",
                Categories = new List<BuiltInCategory>
                {
                    BuiltInCategory.OST_PlumbingFixtures,
                    BuiltInCategory.OST_ElectricalFixtures,
                    BuiltInCategory.OST_LightingFixtures
                },
                TypeNameExcludes = "непечатн",
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Формы",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_GenericModel },
            });

            // Импортированные DWG (не связи!) — по классу, а не по категории
            rules.Add(new WorksetRule
            {
                WorksetName = "АР_Чертежи автокад",
                Kind = WorksetRuleKind.CadImport,
            });

            rules.Add(new WorksetRule
            {
                WorksetName = "АР_двери непечатные",
                Categories = new List<BuiltInCategory> { BuiltInCategory.OST_Doors },
                TypeNameContains = "непечатн",
            });
            return rules;
        }
    }
}
