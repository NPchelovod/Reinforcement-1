using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    public class CoordElement : CoordCorrectData
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
        public double pX { get; set; }
        public double pY { get; set; }
        public double pZ { get; set; }
        public Element Element { get; set; }
        public long IdValue => Element.Id.Value;
        public HashSet<CoordCorrectData> Neighbours { get; set; } = new HashSet<CoordCorrectData>();

        public CoordElement(Element element)
        {
            Element = element;
            if (!(element.Location is LocationPoint location)) return;
            pX = X = UnitUtils.ConvertFromInternalUnits(location.Point.X, NumPiles.units);
            pY = Y = UnitUtils.ConvertFromInternalUnits(location.Point.Y, NumPiles.units);
            pZ = Z = UnitUtils.ConvertFromInternalUnits(location.Point.Z, NumPiles.units);
        }

        public CoordElement(double x, double y, double z, string name)
        {
            pX = X = x;
            pY = Y = y;
            pZ = Z = z;
        }

        public void SetCoordElement()
        {
            pX = X;
            pY = Y;
            pZ = Z;
        }

        public double Dist(CoordCorrectData other)
        {
            double dx = X - other.X;
            double dy = Y - other.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }

    public sealed class PileData : CoordElement
    {
        private static readonly Regex FirstNumber = new Regex(@"\d+", RegexOptions.CultureInvariant);
        private readonly double rowStep;
        private readonly double levelStep;

        public string TypePile { get; }
        public ElementId TypeId { get; }
        public string Commentary { get; set; }
        public int CommentaryNum { get; set; }
        public string AdskGroup { get; }
        public int AdskGroupNumber { get; }
        public string MarkPastString { get; }
        public string MarkNewString { get; set; }
        public string UgoName { get; }
        public int UgoNumber { get; }
        public int PlannedUgoNumber { get; set; }
        public string Cutoff { get; }

        public double RowX => RoundToStep(X, rowStep);
        public double RowY => RoundToStep(Y, rowStep);
        public double Zs => RoundToStep(Z, levelStep);

        public PileData(Element element, double rowStep, double levelStep, string cutoffParameter) : base(element)
        {
            this.rowStep = rowStep;
            this.levelStep = levelStep;
            TypeId = element.GetTypeId();
            TypePile = element.Name;
            Cutoff = string.IsNullOrWhiteSpace(cutoffParameter) ? ""
                : ReadValue(element.LookupParameter(cutoffParameter), element.Document);
            Commentary = ReadValue(element.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)
                ?? element.LookupParameter("Комментарии"), element.Document);
            CommentaryNum = ReadNumber(Commentary, -1);
            AdskGroup = ReadValue(element.LookupParameter("ADSK_Группирование"), element.Document);
            AdskGroupNumber = ReadNumber(AdskGroup, -1);
            MarkPastString = ReadValue(element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)
                ?? element.LookupParameter("Марка"), element.Document);
            UgoName = ReadValue(element.LookupParameter(NumPiles.nameYGO), element.Document);
            if (UgoName.Length == 0)
                UgoName = ReadValue(element.LookupParameter(NumPiles.nameYGO2), element.Document);
            UgoNumber = ReadNumber(UgoName.Substring(UgoName.LastIndexOf(':') + 1), 0);
        }

        internal static double RoundToStep(double value, double step) => Math.Round(value / step) * step;

        private static string ReadValue(Parameter parameter, Document document)
        {
            if (parameter == null || !parameter.HasValue) return "";
            switch (parameter.StorageType)
            {
                case StorageType.String:
                    return (parameter.AsString() ?? "").Trim();
                case StorageType.Integer:
                    return parameter.AsInteger().ToString(CultureInfo.InvariantCulture);
                case StorageType.ElementId:
                    ElementId id = parameter.AsElementId();
                    if (id == ElementId.InvalidElementId) return "";
                    if (document.GetElement(id) is FamilySymbol symbol) return $"{symbol.FamilyName} : {symbol.Name}";
                    break;
            }
            return (parameter.AsValueString() ?? "").Trim();
        }

        private static int ReadNumber(string text, int fallback)
        {
            return int.TryParse(FirstNumber.Match(text).Value, NumberStyles.None, CultureInfo.InvariantCulture,
                out int number) ? number : fallback;
        }
    }

    internal sealed class DisjointSetUnion
    {
        private readonly int[] parent;

        internal int[] Size { get; }

        internal DisjointSetUnion(int count)
        {
            parent = new int[count];
            Size = new int[count];
            for (int i = 0; i < count; i++)
            {
                parent[i] = i;
                Size[i] = 1;
            }
        }

        internal int Find(int i)
        {
            if (parent[i] != i) parent[i] = Find(parent[i]);
            return parent[i];
        }

        internal void Join(int left, int right, int limit)
        {
            left = Find(left);
            right = Find(right);
            if (left == right || (long)Size[left] + Size[right] > limit) return;
            if (Size[left] < Size[right]) (left, right) = (right, left);
            parent[right] = left;
            Size[left] += Size[right];
        }
    }
}
