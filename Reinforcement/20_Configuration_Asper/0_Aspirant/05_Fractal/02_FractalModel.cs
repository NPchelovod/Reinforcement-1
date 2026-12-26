// AUDIT 2026-12-19. Модель данных линейного расчёта. Для P0.3 нужны GroupId/SectionId,
// для P0.2 — нагрузки по случаям, для P0.1 — полный вектор усилий по концам.
// Подробности и порядок доработки: 05_Fractal/AUDIT.md.
using System;
using System.Collections.Generic;

namespace Reinforcement.Aspirant
{
    /// <summary>Узел фрактальной схемы. Координаты в мм, силы в Н.</summary>
    public sealed class FNode
    {
        public int Index;
        public double X;
        public double Y;
        public double Z;
        public bool Fixed;
        public double Fx, Fy, Fz;
        // Компоненты нормативной нагрузки повторно собираются из грузовых граней.
        internal double WeightZ, LongZ, ShortZ;

        internal FNode Copy() => (FNode)MemberwiseClone();

        public FVec3 Position
        {
            get { return new FVec3(X, Y, Z); }
        }
    }

    internal sealed class AspMassPoint
    {
        public double Seconds;
        public double MassKg;

        internal static void Record(List<AspMassPoint> history, double seconds, double mass)
        {
            if (history.Count == 0 || Math.Abs(history[history.Count - 1].MassKg - mass) > 1e-9)
                history.Add(new AspMassPoint { Seconds = seconds, MassKg = mass });
        }
    }

    public enum FBarRole { Surface, LowerChord, UpperChord, Vertical, Diagonal }

    // AUDIT: для дискретной оптимизации нужны GroupId/SectionId. Сейчас есть только
    // Level/Role/StiffnessFactor/MemberFactor; группы сечений не представлены.
    /// <summary>Стержень фрактальной схемы. Level задаёт уровень вложенности.</summary>
    public sealed class FBar
    {
        public int Index;
        public int NodeA;
        public int NodeB;
        public int Level;
        public FBarRole Role;
        public double StiffnessFactor = 1.0;
        public double MemberFactor = 1.0;
        public bool Disabled;
        // Отмечает наличие альтернативы в исходной схеме. Знак PlanCrossing задаёт направление в плане.
        public bool CrossesAnother;
        public int PlanCrossing;
        /// <summary>Идентификатор балки в Revit, синхронизируется из AspArchive.Beams.</summary>
        public long RevitId;
        public string UniqueId = "";

        internal FBar Copy() => (FBar)MemberwiseClone();

        public double E;      // МПа (Н/мм²)
        public double G;      // МПа
        public double A;      // мм²
        public double Iy;     // мм⁴
        public double Iz;     // мм⁴
        public double J;      // мм⁴
        public double MassPerMm; // кг/мм
    }

    internal sealed class AspLoadFace
    {
        public int A;
        public int B;
        public int C;
        public int D = -1;
        public int Sector;
    }

    /// <summary>Фрактальная стержневая модель.</summary>
    public sealed class FModel
    {
        public readonly List<FNode> Nodes = new List<FNode>();
        public readonly List<FBar> Bars = new List<FBar>();

        // Индексы поясов и стоек внешней границы. Вычисляются по грузовым граням.
        internal HashSet<int> PerimeterBars;

        public int DofCount
        {
            get { return Nodes.Count * 6; }
        }

        public FNode AddNode(double x, double y, double z)
        {
            var node = new FNode { Index = Nodes.Count, X = x, Y = y, Z = z };
            Nodes.Add(node);
            return node;
        }

        public FBar AddBar(int a, int b, int level)
        {
            var bar = new FBar { Index = Bars.Count, NodeA = a, NodeB = b, Level = level };
            Bars.Add(bar);
            return bar;
        }

        public double GetSize()
        {
            if (Nodes.Count == 0) return 1000;
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            for (int i = 0; i < Nodes.Count; i++)
            {
                var n = Nodes[i];
                if (n.X < minX) minX = n.X;
                if (n.Y < minY) minY = n.Y;
                if (n.Z < minZ) minZ = n.Z;
                if (n.X > maxX) maxX = n.X;
                if (n.Y > maxY) maxY = n.Y;
                if (n.Z > maxZ) maxZ = n.Z;
            }
            double dx = maxX - minX, dy = maxY - minY, dz = maxZ - minZ;
            double diag = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            return diag > 1e-9 ? diag : 1000;
        }

        public double GetMassKg()
        {
            double mass = 0;
            for (int i = 0; i < Bars.Count; i++)
            {
                var b = Bars[i];
                if (b.Disabled) continue;
                double length = (Nodes[b.NodeB].Position - Nodes[b.NodeA].Position).Length;
                mass += b.MassPerMm * length;
            }
            return mass;
        }

        public void ClearLoads()
        {
            for (int i = 0; i < Nodes.Count; i++)
            {
                Nodes[i].Fx = 0;
                Nodes[i].Fy = 0;
                Nodes[i].Fz = 0;
                Nodes[i].WeightZ = Nodes[i].LongZ = Nodes[i].ShortZ = 0;
            }
        }

        // AUDIT: только силы в узлах. Для будущих моментных нагрузок и сочетаний
        // потребуется расширение; сейчас один вектор на схему. См. AUDIT.md, P0.2.
        public double[] GetLoadVector()
        {
            var f = new double[DofCount];
            for (int i = 0; i < Nodes.Count; i++)
            {
                int d = i * 6;
                f[d] = Nodes[i].Fx;
                f[d + 1] = Nodes[i].Fy;
                f[d + 2] = Nodes[i].Fz;
            }
            return f;
        }
    }
}
