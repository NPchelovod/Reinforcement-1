using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Reinforcement.Aspirant
{
    /// <summary>Входной текстовый файл ВИЗОР-САПР для линейной пространственной рамы.</summary>
    internal static class AspLiraExport
    {
        private const double NewtonsPerTonForce = 9806.65;
        private const double MillimetresPerMetre = 1000;
        private const int SpaceFrameElement = 5;
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        internal static void Write(TextWriter writer, IReadOnlyList<FNode> nodes, IReadOnlyList<FBar> bars, int excludedBar = -1)
        {
            if (nodes == null || bars == null || nodes.Count == 0 || bars.Count == 0 ||
                excludedBar < -1 || excludedBar >= bars.Count || (bars.Count == 1 && excludedBar >= 0))
                throw new InvalidOperationException("Для экспорта нужна схема хотя бы с одним активным стержнем.");

            var stiffnessIds = new Dictionary<(double EA, double EIy, double EIz, double GJ), int>();
            var stiffnesses = new List<(double EA, double EIy, double EIz, double GJ)>();
            var supportedNodes = new List<int>();
            var loads = new List<(int Node, int Direction, double Value)>();
            var elements = new List<(int Section, int Start, int End)>(bars.Count);
            var usedNodes = new bool[nodes.Count];

            // Н и Н·мм² переводятся в тс и тс·м².
            double momentScale = NewtonsPerTonForce * MillimetresPerMetre * MillimetresPerMetre;
            for (int i = 0; i < bars.Count; i++)
            {
                if (i == excludedBar) continue;
                var bar = bars[i];
                if (bar == null || bar.Index != i || bar.NodeA < 0 || bar.NodeA >= nodes.Count ||
                    bar.NodeB < 0 || bar.NodeB >= nodes.Count || bar.NodeA == bar.NodeB)
                    throw new InvalidOperationException("Ошибка связности стержня №" + (i + 1) + ".");
                if (Math.Abs(bar.Iy - bar.Iz) > 1e-10 * Math.Max(bar.Iy, bar.Iz))
                    throw new InvalidOperationException("Стержень №" + (i + 1) +
                        " имеет разные Iy и Iz. Для него нужно явно согласовать местные оси ВИЗОР-САПР.");

                var stiffness = (EA: bar.E * bar.A / NewtonsPerTonForce,
                    EIy: bar.E * bar.Iy / momentScale, EIz: bar.E * bar.Iz / momentScale, GJ: bar.G * bar.J / momentScale);
                if (!(stiffness.EA > 0 && stiffness.EIy > 0 && stiffness.EIz > 0 && stiffness.GJ > 0) ||
                    !IsFinite(stiffness.EA) || !IsFinite(stiffness.EIy) || !IsFinite(stiffness.EIz) || !IsFinite(stiffness.GJ))
                    throw new InvalidOperationException("Недопустимая жёсткость стержня №" + (i + 1) + ".");

                if (!stiffnessIds.TryGetValue(stiffness, out int id))
                {
                    id = stiffnesses.Count + 1;
                    stiffnessIds.Add(stiffness, id);
                    stiffnesses.Add(stiffness);
                }
                usedNodes[bar.NodeA] = true;
                usedNodes[bar.NodeB] = true;
                elements.Add((id, bar.NodeA + 1, bar.NodeB + 1));
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (node == null || node.Index != i || !IsFinite(node.X) || !IsFinite(node.Y) || !IsFinite(node.Z) ||
                    !IsFinite(node.Fx) || !IsFinite(node.Fy) || !IsFinite(node.Fz))
                    throw new InvalidOperationException("Неверные координаты или нагрузки узла №" + (i + 1) + ".");
                if (!usedNodes[i] && !node.Fixed)
                    throw new InvalidOperationException("В сценарии узел №" + (i + 1) + " не закреплён и не связан со стержнями.");

                if (node.Fixed) supportedNodes.Add(i + 1);
                // Во входном языке сила положительна, если направлена против соответствующей оси.
                if (node.Fx != 0) loads.Add((i + 1, 1, -node.Fx / NewtonsPerTonForce));
                if (node.Fy != 0) loads.Add((i + 1, 2, -node.Fy / NewtonsPerTonForce));
                if (node.Fz != 0) loads.Add((i + 1, 3, -node.Fz / NewtonsPerTonForce));
            }
            if (supportedNodes.Count == 0)
                throw new InvalidOperationException("Для экспорта нужна схема с закреплениями.");
            if (loads.Count == 0) loads.Add((elements[0].Start, 3, 0));

            writer.WriteLine("( 0/");
            writer.WriteLine("1; Reinforcement Fractal /");
            writer.WriteLine("2; 5 /");
            writer.WriteLine("33; M 1 CM 100 T 1 C 1 /");
            writer.WriteLine("39; 1: Fractal static load; /");
            writer.WriteLine(")");

            writer.WriteLine("( 1/");
            foreach (var item in elements)
                Row(writer, SpaceFrameElement, item.Section, item.Start, item.End);
            writer.WriteLine(")");

            writer.WriteLine("( 3/");
            for (int i = 0; i < stiffnesses.Count; i++)
            {
                var item = stiffnesses[i];
                Row(writer, i + 1, item.EA, item.EIy, item.EIz, item.GJ);
            }
            writer.WriteLine(")");

            writer.WriteLine("( 4/");
            foreach (var node in nodes)
                Row(writer, node.X / MillimetresPerMetre, node.Y / MillimetresPerMetre, node.Z / MillimetresPerMetre);
            writer.WriteLine(")");

            writer.WriteLine("( 5/");
            foreach (int node in supportedNodes) Row(writer, node, 1, 2, 3, 4, 5, 6);
            writer.WriteLine(")");

            writer.WriteLine("( 6/");
            for (int i = 0; i < loads.Count; i++)
                Row(writer, loads[i].Node, 0, loads[i].Direction, i + 1, 1);
            writer.WriteLine(")");

            writer.WriteLine("( 7/");
            for (int i = 0; i < loads.Count; i++)
                Row(writer, i + 1, loads[i].Value);
            writer.WriteLine(")");
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        private static void Row(TextWriter writer, params IFormattable[] fields)
        {
            foreach (var field in fields)
            {
                writer.Write(field.ToString(field is double ? "G17" : null, Invariant));
                writer.Write(' ');
            }
            writer.WriteLine("/");
        }
    }
}
