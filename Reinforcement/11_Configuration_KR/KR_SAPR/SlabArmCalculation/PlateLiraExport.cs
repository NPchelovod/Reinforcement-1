using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Reinforcement
{
    /// <summary>
    /// Экспорт плиты или стены в текстовую задачу ЛИРА-САПР 2024.
    /// Проверено импортом в ЛИРА-САПР 2024 R2.3: пластины КЭ 44, признак схемы 5,
    /// жёсткость "GEI", равномерная и трапециевидная нагрузки на пластину.
    /// </summary>
    internal static class PlateLiraExport
    {
        private const double KnPerTf = 9.80665;
        private const double MmPerM = 1000.0;

        public static void ExportSlab(SlabArmResult result, SlabArmOptions options, string path)
        {
            if (result == null || !result.Success || result.Mesh == null)
                throw new InvalidOperationException("Нет успешного расчёта плиты для экспорта.");
            if (result.Supports == null)
                throw new InvalidOperationException("Для экспорта плиты не найдены данные об опорах.");

            if (result.IsSpatial)
                throw new InvalidOperationException("Для плиты в составе дома экспорт отдельной схемы с неподвижными опорами некорректен.");
            if (result.Supports.SpringNmm != null)
                throw new InvalidOperationException("Экспорт не передаёт жёсткости вертикальных пружин. Отключите укорочение в Вариаторе и пересчитайте вариант для экспорта с неподвижными опорами.");
            var nodes = new List<Node3>();
            for (int i = 0; i < result.Mesh.Nodes.Count; i++)
            {
                SlabFeNode node = result.Mesh.Nodes[i];
                nodes.Add(new Node3(node.X, node.Y, result.TopZmm));
            }

            var supports = new List<int[]>();
            for (int i = 0; i < result.Mesh.Nodes.Count; i++)
            {
                var dofs = new List<int> { 1, 2, 6 }; // X, Y и UZ — исключаем мембранные и drilling-механизмы
                if (result.Supports.Rigid != null && i < result.Supports.Rigid.Length && result.Supports.Rigid[i])
                {
                    dofs.Add(3); dofs.Add(4); dofs.Add(5);
                }
                else if (result.Supports.Hinged != null && i < result.Supports.Hinged.Length && result.Supports.Hinged[i])
                {
                    dofs.Add(3);
                }
                supports.Add(dofs.ToArray());
            }

            var loads = new List<LoadLine>();
            var values = new List<ValueLine>();
            if (result.QTotalKnPerM2 > 0.0)
            {
                for (int e = 0; e < result.Mesh.Elements.Count; e++)
                    loads.Add(new LoadLine { Element = e + 1, Code = 16, Direction = 3, ValueId = 1, Case = 1 });
                values.Add(new ValueLine { Id = 1, V1 = result.QTotalKnPerM2 / KnPerTf, V2 = 0.0, V3 = 0.0, V4 = 0.0 });
            }

            // Код 0 — сосредоточенная сила в узле. Берём тот же вектор, что и в решателе.
            if (result.WallNodeLoadsKn != null)
            {
                for (int n = 0; n < result.WallNodeLoadsKn.Length; n++)
                {
                    double force = result.WallNodeLoadsKn[n];
                    if (force <= 0) continue;
                    int valueId = values.Count + 1;
                    values.Add(new ValueLine { Id = valueId, V1 = force / KnPerTf });
                    loads.Add(new LoadLine { Element = n + 1, Code = 0, Direction = 3, ValueId = valueId, Case = 1 });
                }
            }
            WriteFile(path, result, options, nodes, supports, loads, values);
        }

        public static void ExportWall(SlabArmResult result, SlabArmOptions options, string path,
            double originXmm, double originYmm, double directionX, double directionY, double baseZmm)
        {
            if (result == null || !result.Success || result.Mesh == null)
                throw new InvalidOperationException("Нет успешного расчёта стены для экспорта.");
            if (result.Supports == null)
                throw new InvalidOperationException("Для экспорта стены не найдены данные об опорах.");

            var nodes = new List<Node3>();
            for (int i = 0; i < result.Mesh.Nodes.Count; i++)
            {
                SlabFeNode node = result.Mesh.Nodes[i];
                nodes.Add(new Node3(
                    originXmm + directionX * node.X,
                    originYmm + directionY * node.X,
                    baseZmm + node.Y));
            }

            var supports = new List<int[]>();
            for (int i = 0; i < result.Mesh.Nodes.Count; i++)
            {
                bool rigid = result.Supports.Rigid != null && i < result.Supports.Rigid.Length && result.Supports.Rigid[i];
                bool hinged = result.Supports.Hinged != null && i < result.Supports.Hinged.Length && result.Supports.Hinged[i];
                if (rigid) supports.Add(new[] { 1, 2, 3, 4, 5, 6 });
                else if (hinged) supports.Add(new[] { 3 });
            }

            var loads = new List<LoadLine>();
            var values = new List<ValueLine>();
            double vertical = result.VerticalLoadKnPerM2;
            if (vertical > 0.0)
            {
                for (int e = 0; e < result.Mesh.Elements.Count; e++)
                    loads.Add(new LoadLine { Element = e + 1, Code = 16, Direction = 3, ValueId = 1, Case = 1 });
                values.Add(new ValueLine { Id = 1, V1 = vertical / KnPerTf, V2 = 0.0, V3 = 0.0, V4 = 0.0 });
            }

            double lateralTop = options != null ? options.LateralLoadTopKnPerM2 : 0.0;
            double lateralBottom = options != null ? options.LateralLoadBottomKnPerM2 : 0.0;
            if (lateralTop > 0.0 || lateralBottom > 0.0)
            {
                double height = result.Mesh.MaxY - result.Mesh.MinY;
                if (height < 1e-6) height = 1.0;
                int valueId = 2;
                for (int e = 0; e < result.Mesh.Elements.Count; e++)
                {
                    int[] elementNodes = result.Mesh.Elements[e].Nodes;
                    double[] q = new double[4];
                    for (int k = 0; k < 4; k++)
                    {
                        double y = result.Mesh.Nodes[elementNodes[k]].Y;
                        double t = (y - result.Mesh.MinY) / height;
                        if (t < 0.0) t = 0.0;
                        else if (t > 1.0) t = 1.0;
                        q[k] = (lateralBottom + (lateralTop - lateralBottom) * t) / KnPerTf;
                    }
                    loads.Add(new LoadLine { Element = e + 1, Code = 7, Direction = 3, ValueId = valueId, Case = 1 });
                    // Порядок узлов КЭ 44 в ЛИРА: BL, BR, TL, TR. У нас в сетке: BL, BR, TR, TL.
                    values.Add(new ValueLine { Id = valueId, V1 = q[0], V2 = q[1], V3 = q[3], V4 = q[2] });
                    valueId++;
                }
            }

            WriteFile(path, result, options, nodes, supports, loads, values);
        }

        private static void WriteFile(string path, SlabArmResult result, SlabArmOptions options,
            List<Node3> nodes, List<int[]> supports, List<LoadLine> loads, List<ValueLine> values)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("Не задан путь для экспорта.");
            string fullPath = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            string title = SafeName(Path.GetFileNameWithoutExtension(fullPath), "LIRA_Model");
            string loadCase = SafeName(result.LoadCaseName, "Нагрузка");
            double eTf = SlabMaterialTable.Get(result.ConcreteClass).Eb * MmPerM / KnPerTf;
            double hM = Math.Max(1.0, result.ThicknessMm) / MmPerM;

            using (var writer = new StreamWriter(fullPath, false, Encoding.GetEncoding(1251)))
            {
                writer.WriteLine("( 0/");
                writer.WriteLine("1; " + title + " /");
                writer.WriteLine("2; 5 /");
                writer.WriteLine("33; M 1 CM 100 T 1 C 1 /");
                writer.WriteLine("39; 1: " + loadCase + "; /");
                writer.WriteLine(")");

                writer.WriteLine("( 1/");
                for (int e = 0; e < result.Mesh.Elements.Count; e++)
                {
                    int[] elementNodes = result.Mesh.Elements[e].Nodes;
                    if (elementNodes == null || elementNodes.Length != 4)
                        throw new InvalidOperationException("Экспорт поддерживает только четырёхугольные КЭ.");
                    writer.Write("44 1 ");
                    // ЛИРА ждёт порядок BL, BR, TL, TR (1, 2, 4, 3); сетка хранит BL, BR, TR, TL.
                    writer.Write(elementNodes[0] + 1); writer.Write(' ');
                    writer.Write(elementNodes[1] + 1); writer.Write(' ');
                    writer.Write(elementNodes[3] + 1); writer.Write(' ');
                    writer.Write(elementNodes[2] + 1);
                    writer.WriteLine(" /");
                }
                writer.WriteLine(")");

                writer.WriteLine("( 3/");
                writer.WriteLine("1 GEI " + Number(eTf) + " 0.2 " + Number(hM) + " RO 2.5 /");
                writer.WriteLine(")");

                writer.WriteLine("( 4/");
                for (int i = 0; i < nodes.Count; i++)
                {
                    Node3 node = nodes[i];
                    writer.WriteLine(Number(node.X / MmPerM) + " " + Number(node.Y / MmPerM) + " " +
                                     Number(node.Z / MmPerM) + " /");
                }
                writer.WriteLine(")");

                writer.WriteLine("( 5/");
                for (int i = 0; i < supports.Count; i++)
                {
                    writer.Write((i + 1).ToString(CultureInfo.InvariantCulture));
                    for (int k = 0; k < supports[i].Length; k++)
                    {
                        writer.Write(' ');
                        writer.Write(supports[i][k].ToString(CultureInfo.InvariantCulture));
                    }
                    writer.WriteLine(" /");
                }
                writer.WriteLine(")");

                writer.WriteLine("( 6/");
                for (int i = 0; i < loads.Count; i++)
                {
                    LoadLine load = loads[i];
                    writer.WriteLine(load.Element + " " + load.Code + " " + load.Direction + " " +
                                     load.ValueId + " " + load.Case + " /");
                }
                writer.WriteLine(")");

                writer.WriteLine("( 7/");
                for (int i = 0; i < values.Count; i++)
                {
                    ValueLine value = values[i];
                    writer.WriteLine(value.Id + " " + Number(value.V1) + " " + Number(value.V2) + " " +
                                     Number(value.V3) + " " + Number(value.V4) + " /");
                }
                writer.WriteLine(")");
            }
        }

        private static string Number(double value)
        {
            return value.ToString("G17", CultureInfo.InvariantCulture);
        }

        private static string SafeName(string text, string fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            var builder = new StringBuilder();
            const string bad = "():?*/\\,;";
            foreach (char c in text.Trim())
            {
                if (bad.IndexOf(c) >= 0 || c == '\r' || c == '\n') builder.Append('_');
                else builder.Append(c);
            }
            string result = builder.ToString().Trim();
            return result.Length == 0 ? fallback : result;
        }

        private struct Node3
        {
            public double X, Y, Z;
            public Node3(double x, double y, double z) { X = x; Y = y; Z = z; }
        }

        private struct LoadLine
        {
            public int Element, Code, Direction, ValueId, Case;
        }

        private struct ValueLine
        {
            public int Id;
            public double V1, V2, V3, V4;
        }
    }
}
