using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    [Transaction(TransactionMode.ReadOnly)]
    public sealed class CalculateMaterialVolumeCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var application = commandData.Application;
            if (application.ActiveUIDocument == null)
            {
                message = "Откройте проект Revit.";
                return Result.Cancelled;
            }

            try
            {
                var window = RevitModelessWindow.Show(application, session => new MaterialVolumeWindow(session));
                window.Calculate();
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                message = error.Message;
                return Result.Failed;
            }
        }
    }

    internal static class MaterialVolumeCalculator
    {
        internal const string DefaultAmount = "Объем";
        internal const string DefaultGrouping = "ADSK_группирование";
        private const string AlternateVolume = "Объём";
        private const string AdskMaterial = "ADSK_Основной материал элемента";
        private const string StructuralMaterial = "Материал несущих конструкций";
        private const string Unassigned = "Не задано";

        internal static MaterialVolumeResult Calculate(UIDocument uiDoc, string amountName, string groupingName)
        {
            var doc = uiDoc.Document;
            ICollection<ElementId> selected = uiDoc.Selection.GetElementIds();
            var activeView = uiDoc.ActiveView;
            bool useSelection = selected.Count > 0;
            if (!useSelection && (activeView == null || activeView.IsTemplate ||
                !FilteredElementCollector.IsViewValidForElementIteration(doc, activeView.Id)))
            {
                throw new InvalidOperationException("Откройте план, разрез или другой вид с элементами либо выделите элементы для расчёта.");
            }

            var result = new MaterialVolumeResult
            {
                Scope = useSelection ? "Выделенные элементы" : "Вид «" + activeView.Name + "»"
            };
            bool volumeOnly = IsVolumeName(amountName);
            var batchNames = new List<string> { amountName, StructuralMaterial, AdskMaterial, groupingName };
            if (volumeOnly)
            {
                batchNames.Add(DefaultAmount);
                batchNames.Add(AlternateVolume);
            }
            var cache = new ParameterCache(doc, batchNames);
            var numberReader = new QuantityReader(doc.GetUnits(), volumeOnly);
            var referenceNames = new Dictionary<ElementId, string>();
            var totals = new QuantityGroups();
            var materials = new QuantityGroups();
            var adsk = new QuantityGroups();
            var custom = new QuantityGroups();
            bool temporaryIsolation = !useSelection && activeView.IsTemporaryHideIsolateActive();
            using (var collector = useSelection
                ? new FilteredElementCollector(doc, selected)
                : new FilteredElementCollector(doc, activeView.Id))
            {
                foreach (Element element in collector.WhereElementIsNotElementType())
                {
                    if (temporaryIsolation && !activeView.IsElementVisibleInTemporaryViewMode(
                        TemporaryViewMode.TemporaryHideIsolate, element.Id))
                        continue;

                    Parameter amount = FindAmount(element, cache, amountName, numberReader.VolumeOnly);
                    if (!numberReader.TryRead(amount, out QuantityUnit unit, out double value))
                    {
                        result.Skipped++;
                        continue;
                    }

                    result.Included++;
                    totals.Add("Итого", unit, value);
                    string material = ReadGroup(element.get_Parameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM), doc, referenceNames)
                        ?? ReadGroup(cache.GetTypeElement(element)?.get_Parameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM), doc, referenceNames)
                        ?? ReadGroup(cache.Find(element, StructuralMaterial), doc, referenceNames);
                    materials.Add(material ?? Unassigned, unit, value);

                    string adskMaterial = ReadGroup(cache.Find(element, AdskMaterial), doc, referenceNames);
                    adsk.Add(adskMaterial ?? Unassigned, unit, value);
                    if (groupingName.Length > 0)
                    {
                        string group = ReadGroup(cache.Find(element, groupingName), doc, referenceNames);
                        custom.Add(group ?? Unassigned, unit, value);
                    }
                }
            }

            result.Totals = totals.ToRows();
            result.ByMaterial = materials.ToRows();
            result.ByAdsk = adsk.ToRows();
            result.ByCustom = custom.ToRows();
            return result;
        }

        private static bool IsVolumeName(string name)
        {
            return string.Equals(name.Replace('ё', 'е').Replace('Ё', 'Е'), DefaultAmount, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "Volume", StringComparison.OrdinalIgnoreCase);
        }

        private static Parameter FindAmount(Element element, ParameterCache cache, string name, bool volumeOnly)
        {
            if (!volumeOnly) return cache.Find(element, name);

            Parameter builtIn = element.get_Parameter(BuiltInParameter.HOST_VOLUME_COMPUTED);
            if (builtIn != null && builtIn.HasValue) return builtIn;
            Parameter amount = cache.Find(element, name);
            if (amount == null && !string.Equals(name, DefaultAmount, StringComparison.Ordinal))
                amount = cache.Find(element, DefaultAmount);
            if (amount == null && !string.Equals(name, AlternateVolume, StringComparison.Ordinal))
                amount = cache.Find(element, AlternateVolume);
            return amount;
        }

        private static string ReadGroup(Parameter parameter, Document doc, Dictionary<ElementId, string> names)
        {
            if (parameter == null || !parameter.HasValue) return null;
            if (parameter.StorageType != StorageType.ElementId)
                return ParameterCache.ReadValueOrNull(parameter);

            ElementId id = parameter.AsElementId();
            if (id == null || id.Value < 0) return null;
            if (!names.TryGetValue(id, out string name))
            {
                name = doc.GetElement(id)?.Name ?? id.Value.ToString(CultureInfo.InvariantCulture);
                names.Add(id, name);
            }
            return name;
        }

        private sealed class QuantityReader
        {
            private readonly Units _units;
            private readonly Dictionary<ForgeTypeId, QuantityUnit> _bySpec = new Dictionary<ForgeTypeId, QuantityUnit>();
            private readonly Dictionary<ForgeTypeId, QuantityUnit> _byUnit = new Dictionary<ForgeTypeId, QuantityUnit>();
            private readonly QuantityUnit _unitless = new QuantityUnit(null, "—");
            private readonly QuantityUnit _cubicMeters = new QuantityUnit(UnitTypeId.CubicMeters, "м³");

            internal bool VolumeOnly { get; }

            internal QuantityReader(Units units, bool volumeOnly)
            {
                _units = units;
                VolumeOnly = volumeOnly;
            }

            internal bool TryRead(Parameter parameter, out QuantityUnit unit, out double value)
            {
                unit = null;
                value = 0;
                if (parameter == null || !parameter.HasValue) return false;

                ForgeTypeId spec = parameter.Definition.GetDataType();
                switch (parameter.StorageType)
                {
                    case StorageType.Integer when !VolumeOnly && !spec.Equals(SpecTypeId.Boolean.YesNo):
                        unit = _unitless;
                        value = parameter.AsInteger();
                        return true;
                    case StorageType.Double:
                        unit = GetUnit(spec);
                        if (unit == null || (VolumeOnly && unit != _cubicMeters)) return false;
                        value = parameter.AsDouble();
                        if (double.IsNaN(value) || double.IsInfinity(value)) return false;
                        if (unit.Id != null) value = UnitUtils.ConvertFromInternalUnits(value, unit.Id);
                        return true;
                    default:
                        return false;
                }
            }

            private QuantityUnit GetUnit(ForgeTypeId spec)
            {
                if (_bySpec.TryGetValue(spec, out QuantityUnit quantity)) return quantity;
                if (spec.Equals(SpecTypeId.Number) || !UnitUtils.IsMeasurableSpec(spec))
                    quantity = _unitless;
                else if (UnitUtils.IsValidUnit(spec, UnitTypeId.CubicMeters))
                    quantity = _cubicMeters;
                else if (!VolumeOnly)
                {
                    ForgeTypeId unit = _units.GetFormatOptions(spec).GetUnitTypeId();
                    if (UnitUtils.IsUnit(unit) && !_byUnit.TryGetValue(unit, out quantity))
                    {
                        quantity = new QuantityUnit(unit, LabelUtils.GetLabelForUnit(unit));
                        _byUnit.Add(unit, quantity);
                    }
                }

                _bySpec.Add(spec, quantity);
                return quantity;
            }
        }

        private sealed class QuantityUnit
        {
            internal QuantityUnit(ForgeTypeId id, string label)
            {
                Id = id;
                Label = label;
            }

            internal ForgeTypeId Id { get; }
            internal string Label { get; }
        }

        private sealed class QuantityGroups
        {
            private readonly Dictionary<string, Dictionary<QuantityUnit, MaterialVolumeRow>> _groups =
                new Dictionary<string, Dictionary<QuantityUnit, MaterialVolumeRow>>(StringComparer.OrdinalIgnoreCase);

            internal void Add(string group, QuantityUnit unit, double value)
            {
                if (!_groups.TryGetValue(group, out var units))
                {
                    units = new Dictionary<QuantityUnit, MaterialVolumeRow>();
                    _groups.Add(group, units);
                }
                if (!units.TryGetValue(unit, out MaterialVolumeRow row))
                {
                    row = new MaterialVolumeRow { Group = group, Unit = unit.Label };
                    units.Add(unit, row);
                }
                row.Total += value;
                row.Count++;
            }

            internal List<MaterialVolumeRow> ToRows()
            {
                return _groups.Values.SelectMany(units => units.Values)
                    .OrderBy(row => row.Group, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(row => row.Unit, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }
        }
    }

    internal sealed class MaterialVolumeResult
    {
        internal string Scope { get; set; }
        internal int Included { get; set; }
        internal int Skipped { get; set; }
        internal List<MaterialVolumeRow> Totals { get; set; }
        internal List<MaterialVolumeRow> ByMaterial { get; set; }
        internal List<MaterialVolumeRow> ByAdsk { get; set; }
        internal List<MaterialVolumeRow> ByCustom { get; set; }
    }

    public sealed class MaterialVolumeRow
    {
        public string Group { get; internal set; }
        public string Unit { get; internal set; }
        public int Count { get; internal set; }
        public double Total { get; internal set; }
    }
}
