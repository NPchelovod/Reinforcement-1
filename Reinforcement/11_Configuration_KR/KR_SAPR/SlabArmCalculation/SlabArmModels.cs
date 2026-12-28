using System;
using System.Collections.Generic;

namespace Reinforcement
{
    internal enum SlabSupportMode
    {
        Walls,
        HingedContour,
        FixedContour
    }

    // Геометрия в координатах основного проекта, без объектов Revit.
    internal sealed class SlabWallTrace
    {
        public long WallId;
        public double KnPerM;
        public double OnSlabM, TransferredM;
        public double TonnesPerM => KnPerM / PlatePressure.KnPerTonneForce;
        public readonly List<List<SlabPoint>> Paths = new List<List<SlabPoint>>();

        // Соседние КЭ вдоль одной хорды объединяем. На повороте сохраняем вершину.
        internal void Append(SlabPoint start, SlabPoint end, bool sameChord)
        {
            var path = Paths.Count == 0 ? null : Paths[Paths.Count - 1];
            if (path == null || Math.Abs(path[path.Count - 1].X - start.X) > 1e-6 ||
                Math.Abs(path[path.Count - 1].Y - start.Y) > 1e-6)
            {
                Paths.Add(new List<SlabPoint> { start, end });
                return;
            }
            if (sameChord) path[path.Count - 1] = end;
            else path.Add(end);
        }
    }

    internal sealed class SlabPointLoad
    {
        public double XMm;
        public double YMm;
        /// <summary>Положительное значение — вниз, отрицательное — вверх; единица — кН.</summary>
        public double LoadKn;
    }

    // В решатель и экспорт всегда передаём кН/м² (кПа).
    internal static class PlatePressure
    {
        public const double KnPerTonneForce = 9.80665;
        public static double ToKpa(double value, bool tonnes) => tonnes ? value * KnPerTonneForce : value;
        public static double FromKpa(double kpa, bool tonnes) => tonnes ? kpa / KnPerTonneForce : kpa;
    }

    internal sealed class SlabArmOptions
    {
        public double ThicknessMm { get; set; } = 200.0;
        public double CoverMm { get; set; } = 30.0;
        public bool OuterY { get; set; }
        public double BackgroundSpacingMm { get; set; } = 0.0;
        public double BarDiameterMm { get; set; } = 12.0;
        public double LoadKnPerM2 { get; set; } = 10.0;
        public bool IncludeSelfWeight { get; set; } = true;
        public SlabSupportMode SupportMode { get; set; } = SlabSupportMode.Walls;
        public double MeshSizeMm { get; set; } = 400.0;
        public string ConcreteClass { get; set; } = "B25";
        public string RebarClass { get; set; } = "A500C";
        public string LoadCaseName { get; set; } = "";
        /// <summary>Вертикальная равномерно распределённая нагрузка в плоскости стены, кН/м².</summary>
        public double VerticalLoadKnPerM2 { get; set; }
        /// <summary>Боковая нагрузка на стену: интенсивность у верха, кН/м².</summary>
        public double LateralLoadTopKnPerM2 { get; set; }
        /// <summary>Боковая нагрузка на стену: интенсивность у низа, кН/м².</summary>
        public double LateralLoadBottomKnPerM2 { get; set; }
    }

    internal struct SlabPoint
    {
        public double X;
        public double Y;

        public SlabPoint(double x, double y)
        {
            X = x;
            Y = y;
        }
    }

    internal sealed class SlabFeNode
    {
        public int I = -1;
        public int J = -1;
        public bool Moved;
        public int Index;
        public double X;
        public double Y;
    }

    internal sealed class SlabFeQuad
    {
        public int Index;
        public int[] Nodes;
    }

    internal sealed class SlabFeMesh
    {
        public readonly List<SlabFeNode> Nodes = new List<SlabFeNode>();
        public readonly List<SlabFeQuad> Elements = new List<SlabFeQuad>();
        public double TopZmm;
        public double MinX;
        public double MaxX;
        public double MinY;
        public double MaxY;
        public string OpeningInfo = "";
        public int SmallOpenings;
        public double DxMm;
        public double DyMm;

        public double Area(int e)
        {
            int[] v = Elements[e].Nodes;
            var a = Nodes[v[0]];
            var b = Nodes[v[1]];
            var c = Nodes[v[2]];
            var d = Nodes[v[3]];
            return 0.5 * ((c.X-a.X)*(d.Y-b.Y) - (c.Y-a.Y)*(d.X-b.X));
        }

        public double CharacteristicSizeMm
        {
            get { return Math.Max(DxMm, DyMm); }
        }
    }

    internal sealed class SlabSupportWall
    {
        public int Index;
        public string Name;
        public HashSet<int> RegionNodes;
        public long? WallId;
        public double WidthMm;
        public bool IsRigid;
        public List<SlabPoint> Polyline = new List<SlabPoint>();
    }

    internal sealed class SlabSupportSet
    {
        public bool[] Hinged;
        public bool[] Rigid;
        public readonly HashSet<long> ColumnIds = new HashSet<long>();
        public readonly HashSet<long> SnappedColumns = new HashSet<long>();
        // Вертикальные пружины Вариатора, Н/мм. Без них w опор остаётся заданным нулём.
        public double[] SpringNmm;
        public int RigidWallCount;
        public int HingedWallCount;
        public int RigidNodeCount;
        public int HingedNodeCount;
        public bool IsStable;
        public string Warning;
    }

    internal sealed class SlabConcreteClass
    {
        public string Name;
        public double Rb;
        public double Rbt;
        public double Eb;
    }

    internal static class SlabMaterialTable
    {
        private static readonly SlabConcreteClass[] Classes =
        {
            new SlabConcreteClass { Name = "B15", Rb = 8.5, Rbt = 0.75, Eb = 24000.0 },
            new SlabConcreteClass { Name = "B20", Rb = 11.5, Rbt = 0.90, Eb = 27500.0 },
            new SlabConcreteClass { Name = "B25", Rb = 14.5, Rbt = 1.05, Eb = 30000.0 },
            new SlabConcreteClass { Name = "B30", Rb = 17.0, Rbt = 1.15, Eb = 32500.0 },
            new SlabConcreteClass { Name = "B35", Rb = 19.5, Rbt = 1.30, Eb = 34500.0 },
            new SlabConcreteClass { Name = "B40", Rb = 22.0, Rbt = 1.40, Eb = 36000.0 }
        };

        public static string[] Names
        {
            get
            {
                var names = new string[Classes.Length];
                for (int i = 0; i < Classes.Length; i++) names[i] = Classes[i].Name;
                return names;
            }
        }

        public static SlabConcreteClass Get(string name)
        {
            for (int i = 0; i < Classes.Length; i++)
                if (string.Equals(Classes[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return Classes[i];
            return Classes[2];
        }

        public static string ParseConcreteClass(string materialName)
        {
            if (string.IsNullOrWhiteSpace(materialName)) return null;
            string upper = materialName.ToUpperInvariant().Replace('В', 'B').Replace(" ", "");
            for (int i = 0; i < Classes.Length; i++)
            {
                if (upper.IndexOf(Classes[i].Name, StringComparison.Ordinal) >= 0)
                    return Classes[i].Name;
            }
            return null;
        }
    }

    internal sealed class SlabRebarClass
    {
        public string Name;
        public double Rs;
    }

    internal static class SlabRebarTable
    {
        private static readonly SlabRebarClass[] Classes =
        {
            new SlabRebarClass { Name = "A240", Rs = 210.0 },
            new SlabRebarClass { Name = "A400", Rs = 340.0 },
            new SlabRebarClass { Name = "A500C", Rs = 435.0 }
        };

        public static string[] Names
        {
            get
            {
                var names = new string[Classes.Length];
                for (int i = 0; i < Classes.Length; i++) names[i] = Classes[i].Name;
                return names;
            }
        }

        public static SlabRebarClass Get(string name)
        {
            for (int i = 0; i < Classes.Length; i++)
                if (string.Equals(Classes[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return Classes[i];
            return Classes[2];
        }
    }

    internal sealed class SlabArmResult
    {
        public bool IsSpatial { get; set; }
        public bool Success;
        public string Message = "";
        public SlabFeMesh Mesh;
        public SlabSupportSet Supports;
        public double[] W;
        public double[] Mx;
        public double[] My;
        public double[] Mxy;
        public double[] AsXBottom;
        public double[] AsYBottom;
        public double[] AsXTop;
        public double[] AsYTop;
        public int NodeCount;
        public int ElementCount;
        public int FreeDofCount;
        public int Iterations;
        public double MaxDeflectionMm;
        public double MaxMx;
        public double MaxMy;
        public double MaxAsXBottom;
        public double MaxAsYBottom;
        public double MaxAsXTop;
        public double MaxAsYTop;
        public double TopZmm;
        public double ThicknessMm;
        public double CoverMm;
        public double H0X;
        public double H0Y;
        public SlabWindResult Wind;
        public double BackgroundArea;
        public double BackgroundSpacing;
        public double Diameter;
        public double[] ElementW;
        public double[] LimitRatio;
        public double[] Areas(int layer)
        {
            switch (layer)
            {
                case 0: return AsXBottom;
                case 1: return AsYBottom;
                case 2: return AsXTop;
                case 3: return AsYTop;
                default: throw new ArgumentOutOfRangeException(nameof(layer));
            }
        }
        public double AsMinMm2PerM;
        public double QTotalKnPerM2;
        public double SelfWeightKnPerM2;
        public double[] WallNodeLoadsKn;
        public List<SlabWallTrace> WallTraces;
        public int PointLoadCount;
        public double PointLoadTotalKn;
        public double SolveMs;
        public string ConcreteClass = "";
        public string RebarClass = "";
        public string SlabName = "";
        public string LevelName = "";
        public string LoadCaseName = "";
        public int RigidWalls;
        public int HingedWalls;
        public int RigidNodes;
        public int HingedNodes;
        public string SupportDescription = "";
        public string WallName = "";
        public int CoaxialWallCount;
        public double VerticalLoadKnPerM2;
        public double MaxVerticalForceKnPerM;
        public double MaxVerticalStressMpa;
    }

    internal sealed class SlabField
    {
        public string Key;
        public string Title;
        public string Unit;
        public double[] Values;
        public double Min;
        public double Max;
        public double ScaleMin;
        public double ScaleMax;
        public bool Diverging;
        public bool Reinforcement;
        /// <summary>Дискретная мозаика по сортаменту: Values — индекс типа армирования.</summary>
        public bool Discrete;
        public List<SlabRgb> DiscreteColors;
        public List<string> DiscreteLabels;
        public List<string> DiscreteShortLabels;
        public IList<PlateRebarOption> RebarOptions;
        public Dictionary<int, List<PlatePatch>> SplitCells;
        public List<PlateRegion> DrawnRegions;
        public bool WithLap;
        public double[] BandAreasMm2;

        public SlabRgb[] Colors() => Discrete ? DiscreteColors.ToArray() : SlabPalette.GetColors(Diverging, 10);

        public int Band(int e)
        {
            if (Discrete) return (int)Values[e];
            double range = ScaleMax - ScaleMin;
            double fraction = range > 0 ? (Values[e] - ScaleMin) / range : 0;
            return Math.Max(0, Math.Min(9, (int)Math.Floor(10 * fraction)));
        }
    }

    internal struct SlabRgb
    {
        public byte R;
        public byte G;
        public byte B;

        public SlabRgb(byte r, byte g, byte b)
        {
            R = r;
            G = g;
            B = b;
        }
    }

    internal static class SlabFieldFactory
    {
        public static SlabField Create(SlabArmResult result, string key)
        {
            if (result == null) return null;
            SlabField field = new SlabField { Key = key };
            int count = result.ElementCount;
            double t = Math.Max(1.0, result.ThicknessMm);
            if (key == "W")
                field = new SlabField { Values = result.ElementW, Title = "w в центрах КЭ, мм", Unit = "мм", Diverging = true };
            else if (key == "Limit")
                field = new SlabField { Values = result.LimitRatio, Title = "Максимум Mрасч / Mlim по 4 слоям, %", Unit = "%" };
            else if (key.StartsWith("WindAs", StringComparison.Ordinal) && result.Wind != null)
            {
                int j = Array.IndexOf(PlateSection.Keys, key.Substring(4));
                var growth = new double[count];
                for (int e=0;e<count;e++) growth[e]=result.Wind.Increment(result,e,j)/100;
                field=new SlabField { Values=growth, Title="Ветер · прирост As · "+PlateSection.LayerName(j,false)+", см²/м",Unit="см²/м" };
            }
            else if (key.StartsWith("Delta", StringComparison.Ordinal))
            {
                int layer = Array.IndexOf(PlateSection.Keys, key.Substring(5));
                double[] required = result.Areas(layer);
                double[] delta = new double[count];
                for (int i = 0; i < count; i++)
                    delta[i] = Math.Max(0, required[i] - result.BackgroundArea) / 100;
                field = new SlabField { Values = delta, Title = "ΔAs · " + PlateSection.LayerName(layer, !string.IsNullOrEmpty(result.WallName))
                    + " сверх фона, см²/м", Unit = "см²/м" };
            }
            else if (key == "Mx") field = MakeMoment(result.Mx, count, "Mx, кН·м/м", "кН·м/м");
            else if (key == "My") field = MakeMoment(result.My, count, "My, кН·м/м", "кН·м/м");
            else if (key == "Mxy") field = MakeMoment(result.Mxy, count, "Mxy, кН·м/м", "кН·м/м");
            else if (key == "Sx") field = MakeStress(result.Mx, count, t, "σx (изгиб), МПа");
            else if (key == "Sy") field = MakeStress(result.My, count, t, "σy (изгиб), МПа");
            else if (key == "AsXBottom") field = MakeReinforcement(result.AsXBottom, count, "X низ, см²/м");
            else if (key == "AsYBottom") field = MakeReinforcement(result.AsYBottom, count, "Y низ, см²/м");
            else if (key == "AsXTop") field = MakeReinforcement(result.AsXTop, count, "X верх, см²/м");
            else if (key == "AsYTop") field = MakeReinforcement(result.AsYTop, count, "Y верх, см²/м");
            else if (key == "As200") field = MakeReinforcement200(result, count, "Требуемая площадь армирования (шаг 200 мм), см²/200 мм");
            else field = MakeMoment(result.Mx, count, "Mx, кН·м/м", "кН·м/м");

            field.Key = key;
            ComputeRange(field);
            return field;
        }

        private static SlabField MakeMoment(double[] source, int count, string title, string unit)
        {
            double[] values = new double[count];
            if (source != null)
                for (int i = 0; i < count && i < source.Length; i++) values[i] = source[i] * 0.001;
            return new SlabField { Values = values, Title = title, Unit = unit, Diverging = true };
        }

        private static SlabField MakeStress(double[] moments, int count, double thickness, string title)
        {
            double[] values = new double[count];
            double factor = 6.0 / (thickness * thickness);
            if (moments != null)
                for (int i = 0; i < count && i < moments.Length; i++) values[i] = moments[i] * factor;
            return new SlabField { Values = values, Title = title, Unit = "МПа", Diverging = true };
        }

        private static SlabField MakeReinforcement(double[] source, int count, string title)
        {
            double[] values = new double[count];
            if (source != null)
                for (int i = 0; i < count && i < source.Length; i++) values[i] = source[i] / 100.0;
            return new SlabField { Values = values, Title = title, Unit = "см²/м", Diverging = false, Reinforcement = true };
        }

        /// <summary>
        /// Огибающая требуемой арматуры по X/Y низ/верх, приведённая к шагу 200 мм.
        /// Значения — см² на одну полосу (200 мм).
        /// </summary>
        private static SlabField MakeReinforcement200(SlabArmResult result, int count, string title)
        {
            double[] values = new double[count];
            for (int i = 0; i < count; i++)
            {
                double max = 0.0;
                if (result.AsXBottom != null && i < result.AsXBottom.Length) max = Math.Max(max, result.AsXBottom[i]);
                if (result.AsYBottom != null && i < result.AsYBottom.Length) max = Math.Max(max, result.AsYBottom[i]);
                if (result.AsXTop != null && i < result.AsXTop.Length) max = Math.Max(max, result.AsXTop[i]);
                if (result.AsYTop != null && i < result.AsYTop.Length) max = Math.Max(max, result.AsYTop[i]);
                values[i] = max * 0.002;
            }
            return new SlabField
            {
                Values = values,
                Title = title,
                Unit = "см²/200 мм",
                Diverging = false,
                Reinforcement = true
            };
        }

        private static void ComputeRange(SlabField field)
        {
            double min = double.MaxValue;
            double max = double.MinValue;
            if (field.Values != null)
            {
                for (int i = 0; i < field.Values.Length; i++)
                {
                    double v = field.Values[i];
                    if (v < min) min = v;
                    if (v > max) max = v;
                }
            }
            if (field.Values == null || field.Values.Length == 0 || min > max)
            {
                min = 0.0;
                max = 1.0;
            }

            field.Min = min;
            field.Max = max;

            if (field.Diverging)
            {
                double peak = Math.Max(Math.Abs(min), Math.Abs(max));
                if (peak < 1e-9) peak = 1.0;
                field.ScaleMin = -peak;
                field.ScaleMax = peak;
            }
            else
            {
                field.ScaleMin = min;
                field.ScaleMax = max;
                if (field.ScaleMax - field.ScaleMin < 1e-9)
                {
                    double pad = Math.Max(0.1, Math.Abs(field.ScaleMax) * 0.1);
                    field.ScaleMin = Math.Max(0.0, field.ScaleMin - pad);
                    field.ScaleMax = field.ScaleMax + pad;
                }
            }
        }
    }

    internal static class SlabPalette
    {
        private static readonly SlabRgb[] Sequential =
        {
            new SlabRgb(44, 123, 182), new SlabRgb(171, 217, 233), new SlabRgb(255, 255, 191),
            new SlabRgb(253, 174, 97), new SlabRgb(215, 25, 28)
        };

        private static readonly SlabRgb[] DivergingColors =
        {
            new SlabRgb(33, 102, 172), new SlabRgb(146, 197, 222), new SlabRgb(255, 255, 255),
            new SlabRgb(244, 165, 130), new SlabRgb(178, 24, 43)
        };

        public static SlabRgb[] GetColors(bool diverging, int count)
        {
            SlabRgb[] source = diverging ? DivergingColors : Sequential;
            SlabRgb[] result = new SlabRgb[count];
            for (int i = 0; i < count; i++)
            {
                double t = count <= 1 ? 0.5 : (double)i / (count - 1);
                result[i] = Interpolate(source, t);
            }
            return result;
        }

        private static SlabRgb Interpolate(SlabRgb[] anchors, double t)
        {
            if (t <= 0.0) return anchors[0];
            if (t >= 1.0) return anchors[anchors.Length - 1];
            double scaled = t * (anchors.Length - 1);
            int index = (int)Math.Floor(scaled);
            double f = scaled - index;
            SlabRgb a = anchors[index];
            SlabRgb b = anchors[index + 1];
            return new SlabRgb(
                (byte)Math.Round(a.R + (b.R - a.R) * f),
                (byte)Math.Round(a.G + (b.G - a.G) * f),
                (byte)Math.Round(a.B + (b.B - a.B) * f));
        }
    }
}
