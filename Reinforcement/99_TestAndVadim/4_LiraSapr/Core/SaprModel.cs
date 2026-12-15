using System;
using System.Collections.Generic;
using System.Linq;

namespace LiraSapr.Core
{
    /// <summary>Что за элемент плана мы отдаём в SAPFIR.</summary>
    public enum SaprKind
    {
        Other = 0,
        Wall,
        Window,
        Door,
        Opening,
        Slab,
        Column,
        Beam,
        Pile,
        Balcony,
        Stairs,
        RoofWall
    }

    /// <summary>Один элемент плана: контуры (полилинии) и/или точки на слое SAPFIR.</summary>
    public sealed class SaprElement
    {
        public SaprKind Kind = SaprKind.Other;
        public string Layer = string.Empty;
        public List<Poly2> Polylines = new List<Poly2>();
        public List<Pt2> Points = new List<Pt2>();

        /// <summary>Имя типоразмера/семейства — для отчёта и диагностики.</summary>
        public string SourceName = string.Empty;

        /// <summary>Id элемента Revit.</summary>
        public long SourceId;

        /// <summary>Толщина элемента, мм (для стен).</summary>
        public double ThicknessMm;

        public int PointCount
        {
            get
            {
                int n = Points.Count;
                for (int i = 0; i < Polylines.Count; i++) n += Polylines[i].Points.Count;
                return n;
            }
        }

        public void AddPolyline(Poly2 poly)
        {
            if (poly == null || !poly.IsValid) return;
            Poly2 cleaned = poly.RemoveDuplicates();
            if (cleaned.IsValid) Polylines.Add(cleaned);
        }
    }

    /// <summary>Геометрия одного уровня Revit (этажа), уже переведённая в мм и в план XY.</summary>
    public sealed class SaprLevelData
    {
        public long LevelId;
        public string LevelName = string.Empty;

        /// <summary>Отметка уровня (ProjectElevation), м.</summary>
        public double ElevationM;

        /// <summary>Максимальная высота стен на уровне, мм (нужна для «Кровли»).</summary>
        public double MaxWallHeightMm;

        public List<SaprElement> Elements = new List<SaprElement>();

        public IEnumerable<SaprElement> OfKind(SaprKind kind)
        {
            for (int i = 0; i < Elements.Count; i++)
                if (Elements[i].Kind == kind) yield return Elements[i];
        }

        public int CountOfKind(SaprKind kind)
        {
            int n = 0;
            for (int i = 0; i < Elements.Count; i++) if (Elements[i].Kind == kind) n++;
            return n;
        }

        public IEnumerable<Pt2> AllPoints()
        {
            for (int i = 0; i < Elements.Count; i++)
            {
                var el = Elements[i];
                for (int p = 0; p < el.Points.Count; p++) yield return el.Points[p];
                for (int p = 0; p < el.Polylines.Count; p++)
                {
                    var poly = el.Polylines[p];
                    for (int v = 0; v < poly.Points.Count; v++) yield return poly.Points[v];
                }
            }
        }
    }

    /// <summary>Прочитанная из Revit модель: уровни с геометрией + габариты.</summary>
    public sealed class SaprModel
    {
        public string DocumentTitle = string.Empty;
        public List<SaprLevelData> Levels = new List<SaprLevelData>();

        public double MinX, MinY, MaxX, MaxY;

        public int TotalElements
        {
            get { return Levels.Sum(l => l.Elements.Count); }
        }

        public void RecalcBounds()
        {
            MinX = double.MaxValue; MinY = double.MaxValue;
            MaxX = double.MinValue; MaxY = double.MinValue;
            bool any = false;
            foreach (var level in Levels)
            {
                foreach (var p in level.AllPoints())
                {
                    any = true;
                    if (p.X < MinX) MinX = p.X;
                    if (p.Y < MinY) MinY = p.Y;
                    if (p.X > MaxX) MaxX = p.X;
                    if (p.Y > MaxY) MaxY = p.Y;
                }
            }
            if (!any) { MinX = MinY = MaxX = MaxY = 0.0; }
        }

        public double WidthMm { get { return MaxX - MinX; } }
        public double HeightMm { get { return MaxY - MinY; } }
    }

    /// <summary>
    /// Типовой этаж: один или несколько уровней с одинаковой геометрией.
    /// В шаблон попадает один контур-рамка STOREY(...) и один план.
    /// </summary>
    public sealed class SaprStorey
    {
        public string Name = string.Empty;
        public List<SaprLevelData> Levels = new List<SaprLevelData>();

        public bool IsSelected = true;

        /// <summary>Высота парапета/стен для «Кровли», мм (пишется в имя слоя как H-XXXX).</summary>
        public double RoofParapetMm;

        /// <summary>Уровень, чья геометрия попадёт в рамку (самый нижний в группе).</summary>
        public SaprLevelData Representative
        {
            get { return Levels.Count == 0 ? null : Levels[0]; }
        }

        public List<SaprElement> Elements
        {
            get
            {
                var rep = Representative;
                return rep == null ? new List<SaprElement>() : rep.Elements;
            }
        }

        public double FirstElevationM
        {
            get { return Levels.Count == 0 ? 0.0 : Levels.Min(l => l.ElevationM); }
        }

        public int WallCount { get { return Representative == null ? 0 : Representative.CountOfKind(SaprKind.Wall); } }
        public int OpeningCount
        {
            get
            {
                var rep = Representative;
                if (rep == null) return 0;
                return rep.CountOfKind(SaprKind.Window) + rep.CountOfKind(SaprKind.Door) + rep.CountOfKind(SaprKind.Opening);
            }
        }
        public int SlabCount { get { return Representative == null ? 0 : Representative.CountOfKind(SaprKind.Slab); } }

        /// <summary>Строка отметок: «+7,250 … +10,250» / «+43,100».</summary>
        public string ElevationsText
        {
            get
            {
                if (Levels.Count == 0) return string.Empty;
                var list = Levels.OrderBy(l => l.ElevationM).Select(l => FormatElevation(l.ElevationM)).ToList();
                if (list.Count == 1) return list[0];
                return list[0] + " … " + list[list.Count - 1] + " (" + list.Count + ")";
            }
        }

        public static string FormatElevation(double elevationM)
        {
            string sign = elevationM < -0.0005 ? "-" : "+";
            double abs = Math.Abs(elevationM);
            return sign + abs.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');
        }

        /// <summary>Имя слоя рамки типового этажа в терминах SAPFIR.</summary>
        public string LayerName
        {
            get { return SaprLayers.StoreyLayerName(Name, Levels.Select(l => l.ElevationM), RoofParapetMm); }
        }
    }
}
