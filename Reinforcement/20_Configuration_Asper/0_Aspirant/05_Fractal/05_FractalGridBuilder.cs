// AUDIT 2026-12-19. Генератор и один вектор нагрузок работают. Для P0.2 нужны
// отдельные случаи/сочетания нагрузок; для P0.3 — группы и сортамент.
// См. 05_Fractal/AUDIT.md.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Reinforcement.Aspirant
{
    /// <summary>Результат построения фрактальной схемы.</summary>
    public sealed class FractalBuildResult
    {
        public FModel Model;
        internal readonly List<AspLoadFace> LoadFaces = new List<AspLoadFace>();
        public int Supports;
        public double AreaMm2;
        public int Triangles;
        public int RectangularCells;
        public int MaxLevel;
        public readonly List<string> Warnings = new List<string>();
        public int[] BarsByLevel;
        public FractalGeometry Geometry;
        public double StructuralDepthMm;
        public double VariableLoadedAreaMm2;
        public double PermanentLoadN;
        public double VariableLoadN;
        public double SelfWeightN;
        public double MaxSupportOffsetMm;
    }

    /// <summary>
    /// Перекрытие → пространственная фрактальная решётка:
    /// рекурсивное дробление прямоугольных либо треугольных ячеек,
    /// параллельные пояса с решёткой или однослойный купол,
    /// закрепление опорных узлов и нагрузки по грузовым площадям.
    /// </summary>
    public static class FractalGridBuilder
    {
        private const double G = 9.80665;

        public static FractalBuildResult Build(IList<FVec3> contourMm, IList<FVec3> supportsMm,
                                               AspFractalSettings settings) =>
            Build(contourMm, supportsMm, settings, CancellationToken.None);

        internal static FractalBuildResult Build(IList<FVec3> contourMm, IList<FVec3> supportsMm,
                                                  AspFractalSettings settings, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (contourMm == null || contourMm.Count < 3)
                throw new InvalidOperationException("Контур перекрытия содержит меньше трёх точек.");

            if (settings == null) throw new ArgumentNullException(nameof(settings));
            bool flat = settings.Geometry == FractalGeometry.Flat;
            if (!flat && settings.Geometry != FractalGeometry.Dome)
                throw new InvalidOperationException("Неизвестная форма фрактальной схемы.");
            if (flat && (!(settings.StructuralDepthMm > 0) || double.IsInfinity(settings.StructuralDepthMm)))
                throw new InvalidOperationException("Задайте положительную строительную высоту.");
            if (settings.VariableLoadSector < 0 || settings.VariableLoadSector > 6)
                throw new InvalidOperationException("Укажите номер сектора временной нагрузки от 0 до 6.");

            var result = new FractalBuildResult
            {
                Geometry = settings.Geometry,
                StructuralDepthMm = flat ? settings.StructuralDepthMm : 0
            };
            var polygon = CleanPolygon(contourMm);
            if (polygon.Count < 3)
                throw new InvalidOperationException("Не удалось построить корректный контур перекрытия.");

            EnsureCounterClockwise(polygon);

            double areaMm2 = Math.Abs(SignedArea(polygon));
            if (!(areaMm2 > 1e-6) || double.IsInfinity(areaMm2))
                throw new InvalidOperationException("Площадь контура в плане должна быть положительной.");
            result.AreaMm2 = areaMm2;

            if (flat) FlattenContour(polygon);
            var center = ContourCenter(polygon);
            double maxR = 0;
            for (int i = 0; i < polygon.Count; i++)
            {
                double dx = polygon[i].X - center.X;
                double dy = polygon[i].Y - center.Y;
                maxR = Math.Max(maxR, Math.Sqrt(dx * dx + dy * dy));
            }

            bool regularHexagon = IsRegularHexagon(polygon, center, maxR);
            if (settings.VariableLoadSector != 0 && !regularHexagon)
                throw new InvalidOperationException("Нагрузка на один сектор сейчас доступна для правильного шестиугольника.");
            if (regularHexagon)
            {
                StartAtEastVertex(polygon);
                center = ContourCenter(polygon);
            }

            if (flat && settings.TrussMode && TryRectangle(polygon, out var origin, out var sideU, out var sideV))
            {
                settings.ValidateTruss();
                return BuildRectangle(origin, sideU, sideV, supportsMm, settings, result, token);
            }

            var model = new FModel();
            for (int i = 0; i < polygon.Count; i++)
                model.AddNode(polygon[i].X, polygon[i].Y, polygon[i].Z);

            List<GridTriangle> triangles;
            if (regularHexagon)
            {
                int centerIndex = model.AddNode(center.X, center.Y, center.Z).Index;
                triangles = new List<GridTriangle>(polygon.Count);
                for (int i = 0; i < polygon.Count; i++)
                    triangles.Add(new GridTriangle(centerIndex, i, (i + 1) % polygon.Count, i + 1));
            }
            else
            {
                triangles = Triangulate(polygon, token);
                if (triangles.Count != polygon.Count - 2)
                    throw new InvalidOperationException("Не удалось полностью триангулировать контур плиты.");
            }
            if (settings.TrussMode)
            {
                settings.ValidateTruss();
                InsertSupportNodes(model, triangles, polygon, supportsMm, settings.TrussSupportToleranceMm, result, token);
            }

            // 3. Рекурсивное дробление с общими серединами рёбер.
            var midpointCache = new Dictionary<long, int>();
            var edgeLevel = new Dictionary<long, int>();
            var edgeOrder = new List<long>();
            int depth = Math.Max(0, Math.Min(settings.Depth, 5));

            for (int t = 0; t < triangles.Count; t++)
            {
                AddEdges(triangles[t], 0, edgeLevel, edgeOrder);
            }

            var current = triangles;
            for (int level = 1; level <= depth; level++)
            {
                var next = new List<GridTriangle>(current.Count * 4);
                for (int t = 0; t < current.Count; t++)
                {
                    if ((t & 255) == 0) token.ThrowIfCancellationRequested();
                    var triangle = current[t];
                    int a = triangle.A, b = triangle.B, c = triangle.C;
                    int ab = SplitEdge(model, midpointCache, edgeLevel, edgeOrder, a, b);
                    int bc = SplitEdge(model, midpointCache, edgeLevel, edgeOrder, b, c);
                    int ca = SplitEdge(model, midpointCache, edgeLevel, edgeOrder, c, a);

                    var t1 = new GridTriangle(a, ab, ca, triangle.Sector);
                    var t2 = new GridTriangle(ab, b, bc, triangle.Sector);
                    var t3 = new GridTriangle(ca, bc, c, triangle.Sector);
                    var t4 = new GridTriangle(ab, bc, ca, triangle.Sector);
                    next.Add(t1); next.Add(t2); next.Add(t3); next.Add(t4);

                    AddEdges(t1, level, edgeLevel, edgeOrder);
                    AddEdges(t2, level, edgeLevel, edgeOrder);
                    AddEdges(t3, level, edgeLevel, edgeOrder);
                    AddEdges(t4, level, edgeLevel, edgeOrder);
                }
                current = next;
            }

            result.Triangles = current.Count;
            result.MaxLevel = depth;

            if (!flat) RaiseDome(model, center, maxR, settings.RiseMm, areaMm2, settings.TrussMode);

            int baseNodeCount = model.Nodes.Count;
            if (flat) AddSecondChord(model, baseNodeCount, settings);

            settings.GetSection(out double area, out double inertia, out _, out _);
            settings.ValidateStiffness();
            var barsByLevel = new int[depth + 1];
            var nodesByLevel = new int[baseNodeCount];
            for (int i = 0; i < nodesByLevel.Length; i++) nodesByLevel[i] = depth;

            void AddMember(int a, int b, int level, FBarRole role, bool crossing = false)
            {
                var bar = model.AddBar(a, b, level);
                bar.Role = role;
                bar.CrossesAnother = crossing;
                settings.SetBarSectionAndStiffness(bar, area, inertia);
                barsByLevel[level]++;
            }

            // Конечные рёбра задают оба пояса и вертикальные панели с раскосами.
            int processedEdges = 0;
            foreach (long key in edgeOrder)
            {
                if ((processedEdges++ & 255) == 0) token.ThrowIfCancellationRequested();
                if (midpointCache.ContainsKey(key)) continue;
                int level = edgeLevel[key];
                int a = (int)(key >> 32);
                int b = (int)(key & uint.MaxValue);
                AddMember(a, b, level, flat ? FBarRole.LowerChord : FBarRole.Surface);
                if (!flat) continue;
                AddMember(a + baseNodeCount, b + baseNodeCount, level, FBarRole.UpperChord);

                var first = model.Nodes[a];
                var second = model.Nodes[b];
                if (first.X < second.X || (first.X == second.X && first.Y <= second.Y))
                    AddMember(a, b + baseNodeCount, level, FBarRole.Diagonal, settings.TrussMode);
                else
                    AddMember(b, a + baseNodeCount, level, FBarRole.Diagonal, settings.TrussMode);
                if (settings.TrussMode)
                {
                    // Пересечение раскосов в середине панели не образует узла.
                    if (first.X < second.X || (first.X == second.X && first.Y <= second.Y))
                        AddMember(b, a + baseNodeCount, level, FBarRole.Diagonal, settings.TrussMode);
                    else AddMember(a, b + baseNodeCount, level, FBarRole.Diagonal, settings.TrussMode);
                }

                nodesByLevel[a] = Math.Min(nodesByLevel[a], level);
                nodesByLevel[b] = Math.Min(nodesByLevel[b], level);
            }
            if (flat)
                for (int i = 0; i < baseNodeCount; i++)
                    AddMember(i, i + baseNodeCount, nodesByLevel[i], FBarRole.Vertical);
            result.BarsByLevel = barsByLevel;

            if (!settings.TrussMode)
            {
                int supportOffset = flat && settings.BuildDownward ? baseNodeCount : 0;
                result.Supports = AssignSupports(model, supportOffset, baseNodeCount, supportsMm, result, token);
            }
            int loadOffset = flat ? baseNodeCount : 0;
            for (int i = 0; i < current.Count; i++)
            {
                var triangle = current[i];
                result.LoadFaces.Add(new AspLoadFace
                {
                    A = triangle.A + loadOffset, B = triangle.B + loadOffset, C = triangle.C + loadOffset,
                    Sector = triangle.Sector
                });
            }
            IdentifyPerimeter(model, result.LoadFaces, settings);
            AssignLoads(model, result.LoadFaces, settings, result, token);
            result.Model = model;
            return result;
        }

        private static bool TryRectangle(List<FVec3> polygon, out FVec3 origin, out FVec3 u, out FVec3 v)
        {
            var corners = new List<FVec3>(4);
            for (int i = 0; i < polygon.Count; i++)
            {
                var prev = polygon[(i + polygon.Count - 1) % polygon.Count];
                var next = polygon[(i + 1) % polygon.Count];
                var incoming = (polygon[i] - prev).Normalized();
                var outgoing = (next - polygon[i]).Normalized();
                if (incoming.Dot(outgoing) < 1 - 1e-12) corners.Add(polygon[i]);
            }

            origin = u = v = FVec3.Zero;
            if (corners.Count != 4) return false;
            StartAtEastVertex(corners);
            origin = corners[0];
            u = corners[1] - origin;
            v = corners[3] - origin;
            return Math.Abs(u.Normalized().Dot(v.Normalized())) <= 1e-9 &&
                (corners[2] - origin - u - v).Length <= 1e-9 * Math.Max(u.Length, v.Length);
        }

        private static FractalBuildResult BuildRectangle(FVec3 origin, FVec3 u, FVec3 v, IList<FVec3> supports,
            AspFractalSettings settings, FractalBuildResult result, CancellationToken token)
        {
            double width = u.Length;
            double height = v.Length;
            var alongU = u.Normalized();
            var alongV = v.Normalized();
            var uCuts = new List<double> { 0, width };
            var vCuts = new List<double> { 0, height };
            var supportPoints = new List<(double U, double V)>();
            if (supports != null)
            {
                foreach (var support in supports)
                {
                    token.ThrowIfCancellationRequested();
                    var local = support - origin;
                    double x = local.Dot(alongU);
                    double y = local.Dot(alongV);
                    double clampedU = Math.Max(0, Math.Min(width, x));
                    double clampedV = Math.Max(0, Math.Min(height, y));
                    double outside = new FVec3(x - clampedU, y - clampedV, 0).Length;
                    if (outside > settings.TrussSupportToleranceMm + 0.01)
                        throw new InvalidOperationException($"Опора находится дальше {settings.TrussSupportToleranceMm:0.##} мм от внешнего контура.");
                    double snappedU = AddCut(uCuts, clampedU);
                    double snappedV = AddCut(vCuts, clampedV);
                    result.MaxSupportOffsetMm = Math.Max(result.MaxSupportOffsetMm,
                        new FVec3(x - snappedU, y - snappedV, 0).Length);
                    supportPoints.Add((snappedU, snappedV));
                }
            }

            int depth = Math.Max(0, Math.Min(settings.Depth, 5));
            var axisU = RefineAxis(uCuts, depth);
            var axisV = RefineAxis(vCuts, depth);
            var uIndices = axisU.Select((entry, i) => (entry.Coordinate, Index: i)).ToDictionary(e => e.Coordinate, e => e.Index);
            var vIndices = axisV.Select((entry, i) => (entry.Coordinate, Index: i)).ToDictionary(e => e.Coordinate, e => e.Index);
            var model = new FModel();
            int columns = axisU.Count;
            int rows = axisV.Count;

            int Node(int x, int y) => y * columns + x;
            for (int y = 0; y < rows; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 0; x < columns; x++)
                {
                    var point = origin + alongU * axisU[x].Coordinate + alongV * axisV[y].Coordinate;
                    model.AddNode(point.X, point.Y, point.Z);
                }
            }

            foreach (var point in supportPoints)
            {
                var node = model.Nodes[Node(uIndices[point.U], vIndices[point.V])];
                if (!node.Fixed) result.Supports++;
                node.Fixed = true;
            }

            int upper = model.Nodes.Count;
            AddSecondChord(model, upper, settings);
            settings.GetSection(out double area, out double inertia, out _, out _);
            settings.ValidateStiffness();
            result.BarsByLevel = new int[depth + 1];
            result.MaxLevel = depth;

            void Add(int a, int b, int level, FBarRole role, bool crosses = false, int planCrossing = 0)
            {
                var bar = model.AddBar(a, b, level);
                bar.Role = role;
                bar.CrossesAnother = crosses;
                bar.PlanCrossing = planCrossing;
                settings.SetBarSectionAndStiffness(bar, area, inertia);
                result.BarsByLevel[level]++;
            }

            void AddPanel(int a, int b, int level, int planCrossing = 0)
            {
                bool crosses = planCrossing != 0;
                Add(a, b, level, FBarRole.LowerChord, crosses, planCrossing);
                Add(a + upper, b + upper, level, FBarRole.UpperChord, crosses, planCrossing);
                Add(a, b + upper, level, FBarRole.Diagonal, true, planCrossing);
                Add(b, a + upper, level, FBarRole.Diagonal, true, planCrossing);
            }

            for (int y = 0; y < rows; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 0; x < columns; x++)
                {
                    int a = Node(x, y);
                    Add(a, a + upper, Math.Min(axisU[x].Level, axisV[y].Level), FBarRole.Vertical);
                    if (x + 1 < columns) AddPanel(a, Node(x + 1, y), axisV[y].Level);
                    if (y + 1 < rows) AddPanel(a, Node(x, y + 1), axisU[x].Level);
                    if (x + 1 >= columns || y + 1 >= rows) continue;

                    int b = Node(x + 1, y);
                    int c = Node(x + 1, y + 1);
                    int d = Node(x, y + 1);
                    int cell = ++result.RectangularCells;
                    AddPanel(a, c, depth, cell);
                    AddPanel(b, d, depth, -cell);
                    result.LoadFaces.Add(new AspLoadFace { A = a + upper, B = b + upper, C = c + upper, D = d + upper });
                }
            }
            IdentifyPerimeter(model, result.LoadFaces, settings);
            AssignLoads(model, result.LoadFaces, settings, result, token);
            result.Model = model;
            return result;
        }

        private static double AddCut(List<double> cuts, double coordinate)
        {
            foreach (double cut in cuts)
                if (Math.Abs(cut - coordinate) <= 0.01) return cut;
            cuts.Add(coordinate);
            return coordinate;
        }

        private static List<(double Coordinate, int Level)> RefineAxis(List<double> cuts, int depth)
        {
            cuts.Sort();
            var current = cuts.Select(value => (Coordinate: value, Level: 0)).ToList();
            for (int level = 1; level <= depth; level++)
            {
                var next = new List<(double Coordinate, int Level)>(current.Count * 2 - 1);
                for (int i = 0; i + 1 < current.Count; i++)
                {
                    next.Add(current[i]);
                    next.Add(((current[i].Coordinate + current[i + 1].Coordinate) * 0.5, level));
                }
                next.Add(current[current.Count - 1]);
                current = next;
            }
            return current;
        }

        private static void AddSecondChord(FModel model, int count, AspFractalSettings settings)
        {
            for (int i = 0; i < count; i++)
            {
                var lower = model.Nodes[i];
                double originalZ = lower.Z;
                var upper = model.AddNode(lower.X, lower.Y, originalZ + (settings.BuildDownward ? 0 : settings.StructuralDepthMm));
                if (!settings.BuildDownward) continue;
                lower.Z = originalZ - settings.StructuralDepthMm;
                upper.Fixed = lower.Fixed;
                lower.Fixed = false;
            }
        }

        internal static void IdentifyPerimeter(FModel model, IReadOnlyList<AspLoadFace> faces, AspFractalSettings settings)
        {
            if (!settings.TrussMode || settings.Geometry != FractalGeometry.Flat || faces.Count == 0) return;
            int offset = model.Nodes.Count / 2;
            if (offset == 0 || model.Nodes.Count != 2 * offset) return;
            // Ребро внешней границы встречается только в одной грузовой ячейке.
            var edges = new HashSet<long>();
            void Toggle(int a, int b)
            {
                long key = Key(a % offset, b % offset);
                if (!edges.Add(key)) edges.Remove(key);
            }
            foreach (var face in faces)
            {
                Toggle(face.A, face.B);
                Toggle(face.B, face.C);
                if (face.D < 0) Toggle(face.C, face.A);
                else { Toggle(face.C, face.D); Toggle(face.D, face.A); }
            }
            var boundary = new HashSet<int>();
            foreach (long key in edges)
            {
                boundary.Add((int)(key >> 32));
                boundary.Add((int)(key & uint.MaxValue));
            }
            model.PerimeterBars = new HashSet<int>();
            foreach (var bar in model.Bars)
            {
                int a = bar.NodeA % offset, b = bar.NodeB % offset;
                if (bar.Role == FBarRole.Vertical ? boundary.Contains(a) :
                    (bar.Role == FBarRole.UpperChord || bar.Role == FBarRole.LowerChord) && edges.Contains(Key(a, b)))
                    model.PerimeterBars.Add(bar.Index);
            }
        }

        internal static void AssignLoads(FModel model, IReadOnlyList<AspLoadFace> faces,
            AspFractalSettings settings, FractalBuildResult result, CancellationToken token = default)
        {
            if (faces.Count == 0 && (settings.PermanentLoadKPa > 0 || settings.AreaLoadKPa > 0 || settings.LongLoad > 0))
                throw new InvalidOperationException("В схеме отсутствуют грузовые грани для нагрузки по площади.");
            if (settings.VariableLoadSector != 0 && !faces.Any(face => face.Sector == settings.VariableLoadSector))
                throw new InvalidOperationException("В схеме отсутствует заданный сектор временной нагрузки.");

            model.ClearLoads();
            if (settings.IncludeSelfWeight)
            {
                foreach (var bar in model.Bars)
                {
                    if ((bar.Index & 255) == 0) token.ThrowIfCancellationRequested();
                    if (bar.Disabled) continue;
                    double length = (model.Nodes[bar.NodeB].Position - model.Nodes[bar.NodeA].Position).Length;
                    double weight = bar.MassPerMm * length * G;
                    model.Nodes[bar.NodeA].Fz -= weight * 0.5;
                    model.Nodes[bar.NodeB].Fz -= weight * 0.5;
                    model.Nodes[bar.NodeA].WeightZ -= weight * 0.5;
                    model.Nodes[bar.NodeB].WeightZ -= weight * 0.5;
                    result.SelfWeightN += weight;
                }
            }

            double sumArea = 0;
            for (int i = 0; i < faces.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                var face = faces[i];
                var a = model.Nodes[face.A];
                var b = model.Nodes[face.B];
                var c = model.Nodes[face.C];
                var d = face.D >= 0 ? model.Nodes[face.D] : null;
                double faceArea = 0.5 * Sign(a.Position, b.Position, c.Position);
                if (d != null) faceArea += 0.5 * Sign(a.Position, c.Position, d.Position);
                if (!(faceArea > 0))
                    throw new InvalidOperationException("В расчётной сетке найдена вырожденная грузовая грань.");
                sumArea += faceArea;
                bool variableLoadApplies = settings.VariableLoadSector == 0 || face.Sector == settings.VariableLoadSector;
                double permanentForce = (settings.PermanentLoadKPa + settings.LongLoad) * 1e-3 * faceArea;
                double variableForce = variableLoadApplies ? settings.AreaLoadKPa * 1e-3 * faceArea : 0;
                result.PermanentLoadN += permanentForce;
                result.VariableLoadN += variableForce;
                if (variableLoadApplies) result.VariableLoadedAreaMm2 += faceArea;
                double forcePerNode = (permanentForce + variableForce) / (d == null ? 3.0 : 4.0);
                a.Fz -= forcePerNode;
                b.Fz -= forcePerNode;
                c.Fz -= forcePerNode;
                if (d != null) d.Fz -= forcePerNode;
                if (settings.Separate)
                {
                    double count = d == null ? 3 : 4;
                    foreach (var node in new[] { a, b, c, d })
                        if (node != null)
                        {
                            node.ShortZ -= variableForce / count;
                            node.LongZ -= settings.LongLoad * 1e-3 * faceArea / count;
                        }
                }
            }
            if (result.AreaMm2 > 0 && Math.Abs(sumArea - result.AreaMm2) > 1e-8 * result.AreaMm2)
                throw new InvalidOperationException("Площади расчётной сетки и контура не совпадают.");

            if (settings.NodeLoadN > 0)
            {
                for (int i = 0; i < model.Nodes.Count; i++)
                    if (!model.Nodes[i].Fixed) model.Nodes[i].Fz -= settings.NodeLoadN;
            }

        }

        private static void AddEdges(GridTriangle triangle, int level,
                                     Dictionary<long, int> edgeLevelCount,
                                     List<long> order)
        {
            AddEdge(triangle.A, triangle.B, level, edgeLevelCount, order);
            AddEdge(triangle.B, triangle.C, level, edgeLevelCount, order);
            AddEdge(triangle.C, triangle.A, level, edgeLevelCount, order);
        }

        private static void AddEdge(int a, int b, int level,
                                    Dictionary<long, int> edgeLevel,
                                    List<long> order)
        {
            if (a == b) return;
            long key = Key(a, b);
            int existing;
            if (edgeLevel.TryGetValue(key, out existing))
            {
                if (level < existing) edgeLevel[key] = level;
                return;
            }
            edgeLevel[key] = level;
            order.Add(key);
        }

        private static long Key(int a, int b)
        {
            int min = Math.Min(a, b);
            int max = Math.Max(a, b);
            return ((long)min << 32) | (uint)max;
        }

        private static int SplitEdge(FModel model, Dictionary<long, int> midpoints,
                                     Dictionary<long, int> levels, List<long> order, int a, int b)
        {
            long key = Key(a, b);
            int index;
            if (!midpoints.TryGetValue(key, out index))
            {
                var mid = (model.Nodes[a].Position + model.Nodes[b].Position) * 0.5;
                index = model.AddNode(mid.X, mid.Y, mid.Z).Index;
                midpoints.Add(key, index);
            }

            int level = levels[key];
            AddEdge(a, index, level, levels, order);
            AddEdge(index, b, level, levels, order);
            return index;
        }

        private static void InsertSupportNodes(FModel model, List<GridTriangle> triangles, List<FVec3> outline,
            IList<FVec3> supports, double toleranceMm, FractalBuildResult result, CancellationToken token)
        {
            if (supports == null) return;
            foreach (var support in supports)
            {
                token.ThrowIfCancellationRequested();
                const double mergeTolerance = 0.01;
                var point = new FVec3(support.X, support.Y, outline[0].Z);
                bool inside = triangles.Exists(t => Contains(t, point));
                if (!inside)
                {
                    double nearest = double.PositiveInfinity;
                    FVec3 projection = point;
                    for (int i = 0; i < outline.Count; i++)
                    {
                        var a = outline[i];
                        var b = outline[(i + 1) % outline.Count];
                        var edge = new FVec3(b.X - a.X, b.Y - a.Y, 0);
                        double parameter = Math.Max(0, Math.Min(1, (point - a).Dot(edge) / edge.Dot(edge)));
                        var candidate = new FVec3(a.X + parameter * edge.X, a.Y + parameter * edge.Y, point.Z);
                        double distance = (candidate - point).Length;
                        if (distance < nearest) { nearest = distance; projection = candidate; }
                    }
                    if (nearest > toleranceMm + mergeTolerance)
                        throw new InvalidOperationException($"Опора находится дальше {toleranceMm:0.##} мм от внешнего контура.");
                    result.MaxSupportOffsetMm = Math.Max(result.MaxSupportOffsetMm, nearest);
                    point = projection;
                }
                var existing = model.Nodes.Find(n => Math.Abs(n.X - point.X) <= mergeTolerance &&
                    Math.Abs(n.Y - point.Y) <= mergeTolerance);
                if (existing != null)
                {
                    if (!existing.Fixed) result.Supports++;
                    existing.Fixed = true;
                    continue;
                }
                var face = triangles.Find(t => Contains(t, point));
                var origin = model.Nodes[face.A].Position;
                var normal = (model.Nodes[face.B].Position - origin).Cross(model.Nodes[face.C].Position - origin);
                if (Math.Abs(normal.Z) <= 1e-6)
                    throw new InvalidOperationException("Не удалось включить опору в триангуляцию.");
                double z = point.Z - (point - origin).Dot(normal) / normal.Z;
                var node = model.AddNode(point.X, point.Y, z);
                node.Fixed = true;
                result.Supports++;
                int updated = 0;
                for (int i = triangles.Count - 1; i >= 0; i--)
                {
                    var t = triangles[i];
                    if (!Contains(t, point)) continue;
                    updated++;
                    triangles.RemoveAt(i);
                    Add(t.A, t.B); Add(t.B, t.C); Add(t.C, t.A);
                    void Add(int a, int b)
                    {
                        if (Sign(model.Nodes[a].Position, model.Nodes[b].Position, point) > 1e-6)
                            triangles.Add(new GridTriangle(a, b, node.Index, t.Sector));
                    }
                }
                if (updated == 0) throw new InvalidOperationException("Не удалось включить опору в триангуляцию.");
            }
            bool Contains(GridTriangle t, FVec3 p) =>
                Sign(model.Nodes[t.A].Position, model.Nodes[t.B].Position, p) >= -1e-6 &&
                Sign(model.Nodes[t.B].Position, model.Nodes[t.C].Position, p) >= -1e-6 &&
                Sign(model.Nodes[t.C].Position, model.Nodes[t.A].Position, p) >= -1e-6;
        }

        private static int AssignSupports(FModel model, int offset, int countOfNodes, IList<FVec3> supportsMm, FractalBuildResult result, CancellationToken token)
        {
            var warnings = result.Warnings;
            if (supportsMm == null || supportsMm.Count == 0)
            {
                warnings.Add("Опорные точки не найдены — все узлы свободны.");
                return 0;
            }

            double averageEdge = 0;
            for (int i = 0; i < model.Bars.Count; i++)
            {
                var bar = model.Bars[i];
                averageEdge += (model.Nodes[bar.NodeB].Position - model.Nodes[bar.NodeA].Position).Length;
            }
            averageEdge = model.Bars.Count > 0 ? averageEdge / model.Bars.Count : 1000;

            int count = 0;
            for (int s = 0; s < supportsMm.Count; s++)
            {
                token.ThrowIfCancellationRequested();
                var support = supportsMm[s];
                int nearest = -1;
                double best = double.MaxValue;
                for (int i = offset; i < offset + countOfNodes; i++)
                {
                    var node = model.Nodes[i];
                    // опоры ищем в плане: узлы подняты на купол, отметка не должна влиять
                    double dx = node.X - support.X;
                    double dy = node.Y - support.Y;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    if (d < best)
                    {
                        best = d;
                        nearest = i;
                    }
                }
                if (nearest >= 0)
                {
                    result.MaxSupportOffsetMm = Math.Max(result.MaxSupportOffsetMm, best);
                    if (!model.Nodes[nearest].Fixed)
                    {
                        model.Nodes[nearest].Fixed = true;
                        count++;
                    }
                    if (best > 0.35 * averageEdge)
                    {
                        warnings.Add(string.Format(
                            "Опорная точка {0} удалена от ближайшего узла на {1:F0} мм — узел закреплён по ближайшему.",
                            s + 1, best));
                    }
                }
            }
            if (count < supportsMm.Count)
                warnings.Add("Некоторые опорные точки попали в один узел сетки.");
            return count;
        }

        // ----------------------------- геометрия -----------------------------

        private static void RaiseDome(FModel model, FVec3 center, double radius, double rise, double area, bool keepSupports)
        {
            radius = Math.Max(radius, 1e-6);
            if (rise <= 0) rise = 0.1 * Math.Sqrt(area);
            foreach (var node in model.Nodes)
            {
                if (keepSupports && node.Fixed) continue;
                double dx = node.X - center.X;
                double dy = node.Y - center.Y;
                double radiusSquared = (dx * dx + dy * dy) / (radius * radius);
                node.Z = center.Z + rise * (1.0 - Math.Min(1.0, radiusSquared));
            }
        }

        private static void FlattenContour(List<FVec3> polygon)
        {
            var origin = polygon[0];
            var direction = polygon[1] - origin;
            for (int i = 2; i < polygon.Count; i++)
            {
                var normal = direction.Cross(polygon[i] - origin);
                if (Math.Abs(normal.Z) <= 1e-6) continue;
                var unit = normal.Normalized();
                for (int j = 0; j < polygon.Count; j++)
                {
                    var point = polygon[j];
                    double verticalOffset = (point - origin).Dot(unit) / unit.Z;
                    if (Math.Abs(verticalOffset) > 1.0)
                        throw new InvalidOperationException("Для плоской решётки контур должен лежать в одной плоскости с допуском 1 мм по высоте.");
                    polygon[j] = new FVec3(point.X, point.Y, point.Z - verticalOffset);
                }
                return;
            }
            throw new InvalidOperationException("Не удалось определить плоскость перекрытия.");
        }

        private static void StartAtEastVertex(List<FVec3> polygon)
        {
            int index = 0;
            for (int i = 1; i < polygon.Count; i++)
            {
                double dx = polygon[i].X - polygon[index].X;
                if (dx > 1e-6 || (Math.Abs(dx) <= 1e-6 && polygon[i].Y < polygon[index].Y))
                    index = i;
            }
            if (index == 0) return;
            var first = polygon.GetRange(0, index);
            polygon.RemoveRange(0, index);
            polygon.AddRange(first);
        }

        private static List<FVec3> CleanPolygon(IList<FVec3> contourMm)
        {
            var result = new List<FVec3>();
            for (int i = 0; i < contourMm.Count; i++)
            {
                var p = contourMm[i];
                if (result.Count > 0)
                {
                    var last = result[result.Count - 1];
                    if (Math.Abs(last.X - p.X) < 1e-6 && Math.Abs(last.Y - p.Y) < 1e-6)
                        continue;
                }
                result.Add(p);
            }
            if (result.Count > 1)
            {
                var first = result[0];
                var last = result[result.Count - 1];
                if (Math.Abs(first.X - last.X) < 1e-6 && Math.Abs(first.Y - last.Y) < 1e-6)
                    result.RemoveAt(result.Count - 1);
            }
            return result;
        }

        private static double SignedArea(List<FVec3> polygon)
        {
            double sum = 0;
            var origin = polygon[0];
            for (int i = 1; i < polygon.Count - 1; i++)
                sum += Sign(origin, polygon[i], polygon[i + 1]);
            return sum * 0.5;
        }

        private static void EnsureCounterClockwise(List<FVec3> polygon)
        {
            if (SignedArea(polygon) < 0) polygon.Reverse();
        }

        private static FVec3 ContourCenter(List<FVec3> polygon)
        {
            var sum = FVec3.Zero;
            foreach (var point in polygon) sum += point;
            return new FVec3(sum.X / polygon.Count, sum.Y / polygon.Count, sum.Z / polygon.Count);
        }

        private static bool IsRegularHexagon(List<FVec3> polygon, FVec3 center, double radius)
        {
            if (polygon.Count != 6) return false;

            // Допуск учитывает погрешность координат, сохраняя исходный контур плиты.
            double tolerance = Math.Min(1.0, radius * 1e-4);
            double sin60 = Math.Sqrt(3.0) * 0.5;
            for (int i = 0; i < polygon.Count; i++)
            {
                var current = polygon[i] - center;
                var next = polygon[(i + 1) % polygon.Count] - center;
                double dx = 0.5 * current.X - sin60 * current.Y - next.X;
                double dy = sin60 * current.X + 0.5 * current.Y - next.Y;
                if (dx * dx + dy * dy > tolerance * tolerance) return false;
            }
            return true;
        }

        private static List<GridTriangle> Triangulate(List<FVec3> polygon, CancellationToken token)
        {
            int n = polygon.Count;
            var result = new List<GridTriangle>();
            var indices = new List<int>();
            for (int i = 0; i < n; i++) indices.Add(i);

            int guard = 0;
            while (indices.Count > 3 && guard++ < 4 * n + 100)
            {
                token.ThrowIfCancellationRequested();
                bool earFound = false;
                for (int i = 0; i < indices.Count; i++)
                {
                    int i0 = indices[(i + indices.Count - 1) % indices.Count];
                    int i1 = indices[i];
                    int i2 = indices[(i + 1) % indices.Count];

                    FVec3 a = polygon[i0], b = polygon[i1], c = polygon[i2];
                    if (!IsConvex(a, b, c)) continue;

                    bool contains = false;
                    for (int k = 0; k < indices.Count; k++)
                    {
                        int j = indices[k];
                        if (j == i0 || j == i1 || j == i2) continue;
                        if (PointInTriangle(polygon[j], a, b, c)) { contains = true; break; }
                    }
                    if (contains) continue;

                    result.Add(new GridTriangle(i0, i1, i2));
                    indices.RemoveAt(i);
                    earFound = true;
                    break;
                }
                if (!earFound) break;
            }

            if (indices.Count == 3)
                result.Add(new GridTriangle(indices[0], indices[1], indices[2]));

            return result;
        }

        private readonly struct GridTriangle
        {
            internal readonly int A, B, C, Sector;

            internal GridTriangle(int a, int b, int c, int sector = 0)
            {
                A = a;
                B = b;
                C = c;
                Sector = sector;
            }
        }

        private static bool IsConvex(FVec3 a, FVec3 b, FVec3 c)
        {
            double cross = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
            return cross > 1e-9;
        }

        private static bool PointInTriangle(FVec3 p, FVec3 a, FVec3 b, FVec3 c)
        {
            double d1 = Sign(p, a, b);
            double d2 = Sign(p, b, c);
            double d3 = Sign(p, c, a);
            bool hasNeg = d1 < 0 || d2 < 0 || d3 < 0;
            bool hasPos = d1 > 0 || d2 > 0 || d3 > 0;
            return !(hasNeg && hasPos);
        }

        private static double Sign(FVec3 p1, FVec3 p2, FVec3 p3)
        {
            return (p1.X - p3.X) * (p2.Y - p3.Y) - (p2.X - p3.X) * (p1.Y - p3.Y);
        }
    }
}
