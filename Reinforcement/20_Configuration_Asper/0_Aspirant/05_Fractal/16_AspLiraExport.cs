// AUDIT 2026-12-19. Экспорт линейной схемы; проверка в ЛИРА-САПР 2024 ещё не выполнена.
// Поддерживаются только Iy=Iz. Для других сечений нужны местные оси.
// См. 05_Fractal/AUDIT.md, P0/P1.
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

        internal static void Write(TextWriter writer, IReadOnlyList<FNode> nodes, IReadOnlyList<FBar> bars, int excludedBar = -1,
            bool truss = false, ISet<int> lost = null, double[] pullDownLoads = null)
        {
            if (nodes == null || bars == null || nodes.Count == 0 || bars.Count == 0 ||
                excludedBar < -1 || excludedBar >= bars.Count || (bars.Count == 1 && excludedBar >= 0))
                throw new InvalidOperationException("Для экспорта нужна схема хотя бы с одним активным стержнем.");

            if (pullDownLoads != null && (excludedBar < 0 || pullDownLoads.Length != 12 ||
                Array.Exists(pullDownLoads, value => !IsFinite(value))))
                throw new InvalidOperationException("Неверный вектор догрузки PullDown для экспорта.");

            var stiffnessIds = new Dictionary<(double EA, double EIy, double EIz, double GJ), int>();
            var stiffnesses = new List<(double EA, double EIy, double EIz, double GJ)>();
            var supportedNodes = new List<int>();
            var loads = new List<(int Node, int Direction, double Value)>();
            var elements = new List<(int Section, int Start, int End)>(bars.Count);
            var usedNodes = new bool[nodes.Count];
            var nodeNumbers = new int[nodes.Count];
            int nextNode = 0;
            for (int i = 0; i < nodes.Count; i++)
                if (lost == null || !lost.Contains(i)) nodeNumbers[i] = ++nextNode;

            // Н и Н·мм² переводятся в тс и тс·м².
            double momentScale = NewtonsPerTonForce * MillimetresPerMetre * MillimetresPerMetre;
            for (int i = 0; i < bars.Count; i++)
            {
                var bar = bars[i];
                if (bar == null || bar.Index != i || bar.NodeA < 0 || bar.NodeA >= nodes.Count ||
                    bar.NodeB < 0 || bar.NodeB >= nodes.Count || bar.NodeA == bar.NodeB)
                    throw new InvalidOperationException("Ошибка связности стержня №" + (i + 1) + ".");
                if (!AspTrussSolver.IsActive(bar, excludedBar, lost)) continue;
                // AUDIT: для некруглых сечений нужны местные оси; текущий экспорт
                // проверен только для Iy=Iz. См. AUDIT.md, P0/P1.
                if (!truss && Math.Abs(bar.Iy - bar.Iz) > 1e-10 * Math.Max(bar.Iy, bar.Iz))
                    throw new InvalidOperationException("Стержень №" + (i + 1) +
                        " имеет разные Iy и Iz. Для него нужно явно согласовать местные оси ВИЗОР-САПР.");

                var stiffness = (EA: bar.E * bar.A / NewtonsPerTonForce,
                    EIy: truss ? 0 : bar.E * bar.Iy / momentScale, EIz: truss ? 0 : bar.E * bar.Iz / momentScale,
                    GJ: truss ? 0 : bar.G * bar.J / momentScale);
                if (!(stiffness.EA > 0 && (truss || stiffness.EIy > 0 && stiffness.EIz > 0 && stiffness.GJ > 0)) ||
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
                elements.Add((id, nodeNumbers[bar.NodeA], nodeNumbers[bar.NodeB]));
            }
            if (elements.Count == 0) throw new InvalidOperationException("В выбранном сценарии нет активных стержней.");

            var failedBar = pullDownLoads == null ? null : bars[excludedBar];
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                int number = nodeNumbers[i];
                if (number == 0) continue;
                if (node == null || node.Index != i || !IsFinite(node.X) || !IsFinite(node.Y) || !IsFinite(node.Z) ||
                    !IsFinite(node.Fx) || !IsFinite(node.Fy) || !IsFinite(node.Fz))
                    throw new InvalidOperationException("Неверные координаты или нагрузки узла №" + (i + 1) + ".");
                if (!usedNodes[i] && !node.Fixed)
                    throw new InvalidOperationException("В сценарии узел №" + (i + 1) + " не закреплён и не связан со стержнями.");

                if (node.Fixed) supportedNodes.Add(number);
                // Во входном языке сила положительна, если направлена против соответствующей оси.
                int end = failedBar == null ? -1 : i == failedBar.NodeA ? 0 : i == failedBar.NodeB ? 6 : -1;
                AddForce(1, node.Fx);
                AddForce(2, node.Fy);
                AddForce(3, node.Fz);
                if (end >= 0 && !truss)
                    for (int direction = 4; direction <= 6; direction++)
                    {
                        double moment = pullDownLoads[end + direction - 1];
                        if (moment != 0) loads.Add((number, direction, moment / (NewtonsPerTonForce * MillimetresPerMetre)));
                    }

                void AddForce(int direction, double force)
                {
                    if (end >= 0) force += pullDownLoads[end + direction - 1];
                    if (force != 0) loads.Add((number, direction, -force / NewtonsPerTonForce));
                }
            }
            if (supportedNodes.Count == 0)
                throw new InvalidOperationException("Для экспорта нужна схема с закреплениями.");
            if (loads.Count == 0) loads.Add((elements[0].Start, 3, 0));

            writer.WriteLine("( 0/");
            writer.WriteLine("1; Reinforcement Fractal /");
            writer.WriteLine(truss ? "2; 4 /" : "2; 5 /");
            writer.WriteLine("33; M 1 CM 100 T 1 C 1 /");
            writer.WriteLine("39; 1: Fractal static load; /");
            writer.WriteLine(")");

            writer.WriteLine("( 1/");
            foreach (var item in elements)
                Row(writer, truss ? 4 : SpaceFrameElement, item.Section, item.Start, item.End);
            writer.WriteLine(")");

            writer.WriteLine("( 3/");
            for (int i = 0; i < stiffnesses.Count; i++)
            {
                var item = stiffnesses[i];
                if (truss) Row(writer, i + 1, item.EA);
                else Row(writer, i + 1, item.EA, item.EIy, item.EIz, item.GJ);
            }
            writer.WriteLine(")");

            writer.WriteLine("( 4/");
            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodeNumbers[i] == 0) continue;
                var node = nodes[i];
                Row(writer, node.X / MillimetresPerMetre, node.Y / MillimetresPerMetre, node.Z / MillimetresPerMetre);
            }
            writer.WriteLine(")");

            writer.WriteLine("( 5/");
            foreach (int node in supportedNodes)
                if (truss) Row(writer, node, 1, 2, 3);
                else Row(writer, node, 1, 2, 3, 4, 5, 6);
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
