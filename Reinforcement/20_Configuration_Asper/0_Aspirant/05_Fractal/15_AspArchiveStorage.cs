using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace Reinforcement.Aspirant
{
    internal static class AspArchiveStorage
    {
        private static readonly Guid ArchiveSchemaId = new Guid("8ce5dc8c-bace-44a7-a854-1f140b44ee02");
        private static readonly Guid VisibilitySchemaId = new Guid("38e2d8fe-720c-4ae1-968c-907ae2008565");
        private static readonly Guid BeamSchemaId = new Guid("e876452d-3d69-42fe-aabf-4c564407ed98");

        internal static IEnumerable<DataStorage> Find(Document document) =>
            new FilteredElementCollector(document).OfClass(typeof(DataStorage)).Cast<DataStorage>()
                .Where(storage => Read(storage).IsValid());

        internal static string Scheme(DataStorage storage) => Read(storage).Get<string>("Scheme");
        internal static string Revision(DataStorage storage)
        {
            var entity = Read(storage);
            return entity.IsValid() ? entity.Get<string>("Revision") : null;
        }
        internal static long SavedTicks(DataStorage storage) =>
            long.Parse(Read(storage).Get<string>("SavedUtc"), CultureInfo.InvariantCulture);

        internal static AspArchive Load(DataStorage storage)
        {
            var archive = AspArchiveFiles.Unpack(Read(storage).Get<IList<string>>("Payload"));
            archive.Validate();
            AspArchive.Require(archive.SchemeId.ToString("D") == Scheme(storage), "Повреждён идентификатор сохранённой схемы.");
            return archive;
        }

        internal static string Save(DataStorage storage, AspArchive archive, IList<string> payload = null)
        {
            var schema = Schema.Lookup(ArchiveSchemaId);
            if (schema == null)
            {
                var builder = MakeBuilder(ArchiveSchemaId, "EnsAspFractalArchive");
                builder.AddSimpleField("Scheme", typeof(string));
                builder.AddSimpleField("Revision", typeof(string));
                builder.AddSimpleField("SavedUtc", typeof(string));
                builder.AddArrayField("Payload", typeof(string));
                schema = builder.Finish();
            }

            var entity = new Entity(schema);
            string revision = Guid.NewGuid().ToString("N");
            entity.Set("Scheme", archive.SchemeId.ToString("D"));
            entity.Set("Revision", revision);
            entity.Set("SavedUtc", DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
            entity.Set("Payload", payload ?? AspArchiveFiles.Pack(archive));
            storage.SetEntity(entity);
            return revision;
        }

        internal static void Bind(FamilyInstance beam, Guid schemeId, int index)
        {
            var schema = Schema.Lookup(BeamSchemaId);
            if (schema == null)
            {
                var builder = MakeBuilder(BeamSchemaId, "EnsAspFractalBeam");
                builder.AddSimpleField("Scheme", typeof(string));
                builder.AddSimpleField("BarIndex", typeof(int));
                schema = builder.Finish();
            }
            var entity = new Entity(schema);
            entity.Set("Scheme", schemeId.ToString("D"));
            entity.Set("BarIndex", index);
            beam.SetEntity(entity);
        }

        // Только экземпляры с меткой этого модуля. Имя семейства и ID из внешнего
        // файла сами по себе не дают права изменять элемент.
        internal static IEnumerable<FamilyInstance> TaggedBeams(Document doc)
        {
            if (Schema.Lookup(BeamSchemaId) == null) yield break;
            using (var filter = new ExtensibleStorageFilter(BeamSchemaId))
            using (var collector = new FilteredElementCollector(doc))
            {
                foreach (FamilyInstance beam in collector.OfClass(typeof(FamilyInstance)).WherePasses(filter))
                    yield return beam;
            }
        }

        internal static bool Matches(FamilyInstance beam, Guid schemeId, int index) =>
            TryGetBarIndex(beam, schemeId, out int taggedIndex) && taggedIndex == index;

        internal static bool TryGetBarIndex(FamilyInstance beam, Guid schemeId, out int index)
        {
            index = -1;
            var schema = Schema.Lookup(BeamSchemaId);
            if (beam == null || schema == null) return false;
            var entity = beam.GetEntity(schema);
            if (!entity.IsValid() || entity.Get<string>("Scheme") != schemeId.ToString("D")) return false;
            index = entity.Get<int>("BarIndex");
            return true;
        }

        internal static void ApplyVariantVisibility(View view, List<(FamilyInstance Beam, bool Disabled)> beams)
        {
            if (view == null || !view.AreGraphicsOverridesAllowed()) return;
            var schema = Schema.Lookup(VisibilitySchemaId);
            var saved = schema == null ? new Entity() : view.GetEntity(schema);
            var pluginHidden = saved.IsValid()
                ? new HashSet<string>(saved.Get<IList<string>>("Hidden"))
                : new HashSet<string>();
            if (pluginHidden.Count == 0 && !beams.Any(item => item.Disabled)) return;

            var hide = new List<ElementId>();
            var reveal = new List<ElementId>();
            bool changed = false;
            foreach (var item in beams)
            {
                var beam = item.Beam;
                if (item.Disabled && !beam.IsHidden(view) && beam.CanBeHidden(view))
                {
                    hide.Add(beam.Id);
                    pluginHidden.Add(beam.UniqueId);
                    changed = true;
                }
                else if (!item.Disabled && pluginHidden.Remove(beam.UniqueId))
                {
                    if (beam.IsHidden(view)) reveal.Add(beam.Id);
                    changed = true;
                }
            }
            if (!changed) return;
            if (hide.Count > 0) view.HideElements(hide);
            if (reveal.Count > 0) view.UnhideElements(reveal);
            if (schema == null)
            {
                var builder = MakeBuilder(VisibilitySchemaId, "EnsAspFractalView");
                builder.AddArrayField("Hidden", typeof(string));
                schema = builder.Finish();
            }
            pluginHidden.RemoveWhere(id => view.Document.GetElement(id) == null);
            var entity = new Entity(schema);
            entity.Set<IList<string>>("Hidden", pluginHidden.OrderBy(id => id).ToList());
            view.SetEntity(entity);
        }

        private static Entity Read(DataStorage storage)
        {
            var schema = Schema.Lookup(ArchiveSchemaId);
            return storage == null || schema == null ? new Entity() : storage.GetEntity(schema);
        }

        private static SchemaBuilder MakeBuilder(Guid id, string name)
        {
            var builder = new SchemaBuilder(id);
            builder.SetSchemaName(name);
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            return builder;
        }
    }

    internal static class AspBeamParameters
    {
        internal const string SectionSideA = "СтерженьСечениеСторонаА";
        internal const string SectionSideB = "СтерженьСечениеСторонаБ";

        internal static void WriteMemberFactor(Element element, double value) =>
            Set(element, "ЕС_Расчёт_КоэффициентСтержня", value);

        internal static bool Write(Element element, Guid schemeId, FBar bar, AspFractalSettings settings, AspCalculation run,
            AspResultCase scenario, double? inputFactor = null)
        {
            Set(element, "ЕС_Расчёт_Схема", schemeId.ToString("D"));
            Set(element, "ЕС_Расчёт_Стержень", bar.Index + 1);
            Set(element, "ЕС_Расчёт_Уровень", bar.Level);
            Set(element, "ЕС_Расчёт_Роль", AspBarRow.RoleName(bar.Role));
            double factor = run == null ? bar.MemberFactor : 1.0;
            double stiffnessFactor = bar.StiffnessFactor * factor;
            Set(element, "ЕС_Расчёт_Коэффициент", stiffnessFactor);
            WriteMemberFactor(element, inputFactor ?? bar.MemberFactor);
            Set(element, "ЕС_Расчёт_E_МПа", bar.E * (settings.UsePipeCatalog ? 1 : factor));
            Set(element, "ЕС_Расчёт_G_МПа", bar.G * (settings.UsePipeCatalog ? 1 : factor));
            Set(element, "ЕС_Расчёт_A_мм2", bar.A);
            Set(element, "ЕС_Расчёт_Iy_мм4", bar.Iy);
            Set(element, "ЕС_Расчёт_Iz_мм4", bar.Iz);
            Set(element, "ЕС_Расчёт_J_мм4", bar.J);
            Set(element, "ЕС_Расчёт_Вариант", run == null ? string.Empty : run.Title + " / " + scenario.Name);
            var removedNodes = scenario?.Solution.RemovedNodes;
            bool excluded = bar.Disabled || scenario?.ExcludedBar == bar.Index ||
                (removedNodes != null && (removedNodes.Contains(bar.NodeA) || removedNodes.Contains(bar.NodeB)));
            Set(element, "ЕС_Расчёт_Исключён", excluded ? 1 : 0);
            bool hasForces = scenario?.Solution.Converged == true && !excluded;
            Set(element, "ЕС_Расчёт_N_кН", hasForces ? (double?)(scenario.Solution.AxialForces[bar.Index] / 1000) : null);
            Set(element, "ЕС_Расчёт_M_кНм", hasForces ? (double?)(scenario.Solution.BendingMoments[bar.Index] / 1e6) : null);
            Set(element, "ЕС_Расчёт_ЕстьУсилия", hasForces ? 1 : 0);

            var pipe = settings.DisplayPipe(bar);
            Set(element, "ЕС_Расчёт_Сечение", AspBarRow.PipeName(pipe.Diameter, pipe.Wall));
            double sideMm = settings.UsePipeCatalog ? pipe.Diameter :
                AspFractalSettings.VisualSectionSideMm(pipe.Diameter, stiffnessFactor);
            if (!(sideMm > 0) || !AspFractalSettings.IsFinite(sideMm)) return false;
            var sideA = Find(element, SectionSideA, StorageType.Double);
            var sideB = Find(element, SectionSideB, StorageType.Double);
            if (!TryConvertSide(sideA, sideMm, out double a) || !TryConvertSide(sideB, sideMm, out double b))
                return false;
            return SetSide(sideA, a) && SetSide(sideB, b);
        }

        private static bool TryConvertSide(Parameter parameter, double sideMm, out double value)
        {
            value = sideMm;
            if (parameter == null) return false;
            var spec = parameter.Definition.GetDataType();
            if (spec.Equals(SpecTypeId.Number)) return true;
            if (!spec.Equals(SpecTypeId.Length)) return false;
            value = UnitUtils.ConvertToInternalUnits(sideMm, UnitTypeId.Millimeters);
            return true;
        }

        private static bool SetSide(Parameter parameter, double value) =>
            (parameter.HasValue && Math.Abs(parameter.AsDouble() - value) <= Math.Abs(value) * 1e-10) ||
            parameter.Set(value);

        private static Parameter Find(Element element, string name, StorageType storage)
        {
            var parameters = element.GetParameters(name);
            if (parameters.Count != 1) return null;
            var parameter = parameters[0];
            return !parameter.IsReadOnly && parameter.StorageType == storage ? parameter : null;
        }

        private static void Set(Element element, string name, string value)
        {
            var parameter = Find(element, name, StorageType.String);
            if (parameter != null && parameter.AsString() != value) parameter.Set(value);
        }

        private static void Set(Element element, string name, int value)
        {
            var parameter = Find(element, name, StorageType.Integer);
            if (parameter != null && (!parameter.HasValue || parameter.AsInteger() != value)) parameter.Set(value);
        }

        private static void Set(Element element, string name, double? value)
        {
            var parameter = Find(element, name, StorageType.Double);
            if (parameter == null || !parameter.Definition.GetDataType().Equals(SpecTypeId.Number)) return;
            if (value.HasValue)
            {
                if (!parameter.HasValue || parameter.AsDouble() != value.Value) parameter.Set(value.Value);
            }
            else if (parameter.HasValue)
            {
                // Флаг «ЕстьУсилия» отличает обнулённое поле от расчётного нулевого усилия.
                if (parameter.AsDouble() != 0) parameter.Set(0.0);
            }
        }
    }
}
