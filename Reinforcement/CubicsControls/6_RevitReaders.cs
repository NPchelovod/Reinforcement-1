using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitApprovalAudit
{
    internal static class CubeReader
    {
        private static readonly Guid NumberId = new Guid("20d4179b-f499-4be2-a100-21d861636cab");
        private static readonly Guid[] ApprovalIds = {
            new Guid("7d7e55c9-8352-4063-bdca-8691f093fcce"),
            new Guid("7954d4ae-0acf-4250-a47a-8ff4024780f0"),
            new Guid("06abeb91-970f-4055-a2f8-d3c30f59047b")
        };
        private static readonly string[] ApprovalNames = { "Согласовано АР", "Согласовано КР", "Согласовано ИОС" };

        public static Dictionary<long, CubeState> ReadModel(Document document)
        {
            using (var collector = new FilteredElementCollector(document))
            {
                return collector.OfClass(typeof(FamilyInstance)).OfCategory(BuiltInCategory.OST_GenericModel)
                    .OfType<FamilyInstance>().Select(Read).Where(x => x != null).ToDictionary(x => x.Id);
            }
        }

        public static CubeState Read(FamilyInstance instance)
        {
            if (instance == null || instance.Category == null || instance.Category.BuiltInCategory != BuiltInCategory.OST_GenericModel)
                return null;

            var type = instance.Symbol;
            var number = Find(instance, NumberId, "№ кубика");
            var flags = new char[ApprovalIds.Length];
            int fieldsFound = 0;
            for (int i = 0; i < flags.Length; i++)
            {
                Parameter parameter = Find(instance, ApprovalIds[i], ApprovalNames[i]);
                if (parameter == null && type != null) parameter = Find(type, ApprovalIds[i], ApprovalNames[i]);
                if (parameter == null || parameter.StorageType != StorageType.Integer ||
                    !parameter.Definition.GetDataType().Equals(SpecTypeId.Boolean.YesNo))
                {
                    flags[i] = '-';
                    continue;
                }
                fieldsFound++;
                flags[i] = !parameter.HasValue ? '?' : parameter.AsInteger() == 0 ? '0' : '1';
            }
            if (fieldsFound == 0 || (number == null && fieldsFound < flags.Length)) return null;

            ElementId typeId = instance.GetTypeId();
            var family = type == null ? null : type.Family;
            return new CubeState(instance.Id.Value, instance.UniqueId, Number(number), new string(flags), typeId.Value,
                family == null ? -1 : family.Id.Value, type == null ? null : type.FamilyName,
                type == null ? null : type.Name, ReadPosition(instance));
        }

        private static Parameter Find(Element element, Guid guid, string name)
        {
            Parameter shared = element.get_Parameter(guid);
            if (shared != null) return shared;
            IList<Parameter> matches = element.GetParameters(name);
            return matches.Count == 1 ? matches[0] : null;
        }

        private static string Number(Parameter parameter)
        {
            if (parameter == null || !parameter.HasValue) return null;
            if (parameter.StorageType == StorageType.String)
            {
                string text = parameter.AsString();
                if (string.IsNullOrWhiteSpace(text) || text.Trim() == "0") return null;
                return text.Trim();
            }
            if (parameter.StorageType != StorageType.Integer) return null;
            int value = parameter.AsInteger();
            return value > 0 ? value.ToString(CultureInfo.InvariantCulture) : null;
        }

        private static CubePosition ReadPosition(FamilyInstance cube)
        {
            var location = cube.Location;
            XYZ point;
            if (location is LocationPoint) point = ((LocationPoint)location).Point;
            else if (location is LocationCurve)
            {
                var curve = ((LocationCurve)location).Curve;
                point = curve == null || !curve.IsBound ? null : curve.Evaluate(0.5, true);
            }
            else point = null;
            return point == null ? null : new CubePosition(point.X * 304.8, point.Y * 304.8, point.Z * 304.8);
        }
    }

    internal sealed class FutureBimStatus
    {
        private const string Prefix = "UpdateMonitorId [";
        private static readonly AddInId Engine = new AddInId(new Guid("06fecbdc-3902-4e8f-8f54-65e0be321033"));
        public readonly string State;
        public readonly string Updater;

        private FutureBimStatus(string state, string updater = null)
        {
            State = state;
            Updater = updater;
        }

        public static FutureBimStatus Read(Document document)
        {
            try
            {
                var matches = UpdaterRegistry.GetRegisteredUpdaterInfos(document)
                    .Where(x => x.UpdaterName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length == 0) return new FutureBimStatus("NOT_REGISTERED");
                if (matches.Length != 1) return new FutureBimStatus("AMBIGUOUS");

                string name = matches[0].UpdaterName;
                int end = name.IndexOf(']', Prefix.Length);
                Guid guid;
                if (end < 0 || !Guid.TryParse(name.Substring(Prefix.Length, end - Prefix.Length), out guid))
                    return new FutureBimStatus("UNKNOWN");

                var id = new UpdaterId(Engine, guid);
                if (!UpdaterRegistry.IsUpdaterRegistered(id, document)) return new FutureBimStatus("UNKNOWN", guid.ToString());
                return new FutureBimStatus(UpdaterRegistry.IsUpdaterEnabled(id) ? "ENABLED" : "DISABLED", guid.ToString());
            }
            catch (Exception) { return new FutureBimStatus("UNKNOWN"); }
        }

        public bool SameAs(FutureBimStatus other)
        {
            return other != null && State == other.State && Updater == other.Updater;
        }
    }
}
