using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Reinforcement
{
    internal static class SlabSupportBuilder
    {
        public static SlabSupportSet Build(SlabFeMesh mesh, SlabSupportMode mode,
            IList<SlabSupportWall> walls, double wallBandToleranceMm, IList<SlabColumn> columns = null)
        {
            int nodeCount = mesh.Nodes.Count;
            var set = new SlabSupportSet
            {
                Hinged = new bool[nodeCount],
                Rigid = new bool[nodeCount]
            };

            if (mode == SlabSupportMode.Walls)
            {
                var rigidWalls = new HashSet<long>();
                var hingedWalls = new HashSet<long>();
                if (walls != null)
                {
                    for (int w = 0; w < walls.Count; w++)
                    {
                        SlabSupportWall wall = walls[w];
                        if (wall == null || wall.Polyline == null || wall.Polyline.Count < 2) continue;
                        double halfWidth = Math.Max(0.0, wall.WidthMm) * 0.5;
                        for (int n = 0; n < nodeCount; n++)
                        {
                            if (wall.RegionNodes != null && !wall.RegionNodes.Contains(n)) continue;
                            SlabFeNode node = mesh.Nodes[n];
                            double distance = DistanceToPolyline(node.X, node.Y, wall.Polyline);
                            if (distance > halfWidth + wallBandToleranceMm) continue;
                            if (wall.IsRigid)
                            {
                                set.Rigid[n] = true;
                                rigidWalls.Add(wall.WallId ?? w);
                            }
                            else
                            {
                                set.Hinged[n] = true;
                                hingedWalls.Add(wall.WallId ?? w);
                            }
                        }
                    }
                }
                set.RigidWallCount = rigidWalls.Count;
                set.HingedWallCount = hingedWalls.Count;
                SlabAssembly.AddColumns(mesh, set, columns);
            }
            else
            {
                FixExterior(mesh, set, mode == SlabSupportMode.FixedContour);
            }

            for (int n = 0; n < nodeCount; n++)
            {
                if (set.Rigid[n]) set.Hinged[n] = false;
            }
            for (int n = 0; n < nodeCount; n++)
            {
                if (set.Rigid[n]) set.RigidNodeCount++;
                else if (set.Hinged[n]) set.HingedNodeCount++;
            }

            bool hasRigid = set.RigidNodeCount > 0;
            bool stable = hasRigid;
            if (!stable)
            {
                var constrained = new List<SlabPoint>();
                for (int n = 0; n < nodeCount; n++)
                {
                    if (set.Hinged[n])
                        constrained.Add(new SlabPoint(mesh.Nodes[n].X, mesh.Nodes[n].Y));
                }
                stable = HasNonCollinearPoints(constrained);
                if (!stable)
                {
                    set.Warning = constrained.Count < 3
                        ? "Недостаточно опор: закреплено менее трёх неколлинеарных узлов по w."
                        : "Недостаточно опор: все закреплённые по w узлы лежат на одной прямой.";
                }
            }

            set.IsStable = stable;
            if (stable && set.Warning == null) set.Warning = "";
            return set;
        }

        // Обходим пустые ячейки от внешней границы по сторонам. Проёмы остаются свободными.
        private static void FixExterior(SlabFeMesh mesh, SlabSupportSet set, bool rigid)
        {
            int width = (int)Math.Round((mesh.MaxX - mesh.MinX) / mesh.DxMm) + 2;
            int height = (int)Math.Round((mesh.MaxY - mesh.MinY) / mesh.DyMm) + 2;
            var cells = new int[width * height];
            var indices = new int[mesh.Elements.Count];
            for (int i = 0; i < indices.Length; i++)
            {
                var node = mesh.Nodes[mesh.Elements[i].Nodes[0]];
                int x = (node.I >= 0 ? node.I : (int)Math.Round((node.X - mesh.MinX) / mesh.DxMm)) + 1;
                int y = (node.J >= 0 ? node.J : (int)Math.Round((node.Y - mesh.MinY) / mesh.DyMm)) + 1;
                indices[i] = x + width * y;
                cells[indices[i]] = 1;
            }
            int[] offsets = { -width, 1, width, -1 };
            var queue = new Queue<int>();
            cells[0] = -1;
            queue.Enqueue(0);
            while (queue.Count > 0)
            {
                int cell = queue.Dequeue();
                foreach (int offset in offsets)
                {
                    int next = cell + offset;
                    if (next < 0 || next >= cells.Length || cells[next] != 0) continue;
                    if (Math.Abs(cell % width - next % width) > 1) continue;
                    cells[next] = -1;
                    queue.Enqueue(next);
                }
            }
            bool[] fixedNodes = rigid ? set.Rigid : set.Hinged;
            for (int i = 0; i < indices.Length; i++)
            {
                int[] nodes = mesh.Elements[i].Nodes;
                for (int k = 0; k < 4; k++)
                {
                    if (cells[indices[i] + offsets[k]] != -1) continue;
                    fixedNodes[nodes[k]] = fixedNodes[nodes[(k + 1) % 4]] = true;
                }
            }
        }

        public static bool IsConnected(SlabFeMesh mesh)
        {
            // Контакт в единственном узле не заменяет общее ребро.
            var edges = new Dictionary<long, int>();
            var parent = new int[mesh.Elements.Count];
            int Root(int index)
            {
                while (parent[index] != index)
                {
                    parent[index] = parent[parent[index]];
                    index = parent[index];
                }
                return index;
            }

            int parts = parent.Length;
            for (int i = 0; i < parent.Length; i++)
            {
                parent[i] = i;
                int[] nodes = mesh.Elements[i].Nodes;
                for (int k = 0; k < 4; k++)
                {
                    int a = nodes[k], b = nodes[(k + 1) % 4];
                    long edge = ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
                    if (edges.TryGetValue(edge, out int other))
                    {
                        int first = Root(i), second = Root(other);
                        if (first == second) continue;
                        parent[second] = first;
                        parts--;
                    }
                    else edges.Add(edge, i);
                }
            }
            return parts == 1;
        }

        private static bool HasNonCollinearPoints(List<SlabPoint> points)
        {
            if (points.Count < 3) return false;
            SlabPoint p0 = points[0];
            int second = -1;
            for (int i = 1; i < points.Count; i++)
            {
                double dx = points[i].X - p0.X;
                double dy = points[i].Y - p0.Y;
                if (dx * dx + dy * dy > 1e-6)
                {
                    second = i;
                    break;
                }
            }
            if (second < 0) return false;
            SlabPoint p1 = points[second];
            double ax = p1.X - p0.X;
            double ay = p1.Y - p0.Y;
            for (int i = 0; i < points.Count; i++)
            {
                if (i == 0 || i == second) continue;
                double bx = points[i].X - p0.X;
                double by = points[i].Y - p0.Y;
                double cross = ax * by - ay * bx;
                if (Math.Abs(cross) > 1e-3) return true;
            }
            return false;
        }

        private static double DistanceToPolyline(double x, double y, List<SlabPoint> points)
        {
            double best = double.MaxValue;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                double distance = DistanceToSegment(x, y, points[i], points[i + 1]);
                if (distance < best) best = distance;
            }
            return best;
        }

        private static double DistanceToSegment(double x, double y, SlabPoint a, SlabPoint b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double length2 = dx * dx + dy * dy;
            if (length2 <= 1e-12)
            {
                double ex = x - a.X;
                double ey = y - a.Y;
                return Math.Sqrt(ex * ex + ey * ey);
            }
            double t = ((x - a.X) * dx + (y - a.Y) * dy) / length2;
            if (t < 0.0) t = 0.0;
            else if (t > 1.0) t = 1.0;
            double px = a.X + t * dx;
            double py = a.Y + t * dy;
            double rx = x - px;
            double ry = y - py;
            return Math.Sqrt(rx * rx + ry * ry);
        }
    }

    internal static class SlabPlateSolver
    {
        private const double Poisson = 0.2;
        private const double ShearFactor = 5.0 / 6.0;
        // Для плиты 24×30 м с четырьмя стенами при сетке 500 мм (2880 КЭ) нужно ~5300 итераций;
        // прежний лимит 4000 не давал сходимости.
        private const int MaxIterations = 20000;
        private const double RelativeTolerance = 1e-9;

        public static SlabArmResult Solve(SlabFeMesh mesh, SlabSupportSet supports,
            SlabArmOptions options, SlabConcreteClass concrete, SlabRebarClass rebar,
            double[] elementLoadKnPerM2 = null, IList<SlabPointLoad> pointLoads = null,
            double[] wallNodeLoadsKn = null, double[] uniformReactionsKn = null,
            System.Threading.CancellationToken cancellation = default(System.Threading.CancellationToken),
            Func<double[][],double[],double[]> spatialSolve = null)
        {
            // Для вариатора возвращаем F - K*u в закреплённых вертикальных степенях свободы.
            // Здесь F собирается только для равномерной нагрузки на плиту.
            if (uniformReactionsKn != null)
            {
                if (mesh == null || uniformReactionsKn.Length != mesh.Nodes.Count ||
                    elementLoadKnPerM2 != null || pointLoads != null || wallNodeLoadsKn != null)
                    throw new ArgumentException("Для реакций задайте только равномерную нагрузку и массив по числу узлов.");
                Array.Clear(uniformReactionsKn, 0, uniformReactionsKn.Length);
            }
            var result = new SlabArmResult { Message = "", Supports = supports };
            if (mesh == null || mesh.Nodes.Count == 0 || mesh.Elements.Count == 0)
            {
                result.Message = "Не удалось построить конечные элементы плиты.";
                return result;
            }
            if (supports == null || !supports.IsStable)
            {
                result.Message = supports != null && !string.IsNullOrEmpty(supports.Warning)
                    ? supports.Warning
                    : "Недостаточно опор для расчёта плиты.";
                result.SlabName = "";
                return result;
            }
            if (!SlabSupportBuilder.IsConnected(mesh))
            {
                result.Message = "Сетка распалась на части. Уменьшите шаг или разделите расчётные участки.";
                return result;
            }
            if (concrete == null) concrete = SlabMaterialTable.Get("B25");
            if (rebar == null) rebar = SlabRebarTable.Get("A500C");

            double thickness = options.ThicknessMm;
            double cover = options.CoverMm;
            double dBar = options.BarDiameterMm;
            double spacing = options.BackgroundSpacingMm;
            if (!PlateSection.Finite(thickness) || !PlateSection.Finite(cover) ||
                !PlateSection.Finite(dBar) || !PlateSection.Finite(spacing) ||
                cover < 0 || dBar < 6 || dBar > 40 || spacing < 0 ||
                (spacing > 0 && spacing <= dBar) || thickness <= 2 * cover + 4 * dBar)
            {
                result.Message = "Проверьте сечение. Ø 6–40 мм, шаг фона больше Ø или 0. Две сетки должны помещаться между защитными слоями.";
                return result;
            }
            double outer = thickness - cover - 0.5 * dBar;
            result.H0X = options.OuterY ? outer - dBar : outer;
            result.H0Y = options.OuterY ? outer : outer - dBar;
            result.Diameter = dBar;
            result.BackgroundSpacing = spacing;
            result.BackgroundArea = spacing == 0 ? 0 : Math.PI * dBar * dBar * 250 / spacing;

            if (elementLoadKnPerM2 != null && elementLoadKnPerM2.Length != mesh.Elements.Count)
            {
                result.Message = "Число нагрузок не соответствует числу КЭ.";
                return result;
            }

            double selfWeight = options.IncludeSelfWeight ? 25.0 * thickness / 1000.0 : 0.0;
            double qTotal = Math.Max(0.0, options.LoadKnPerM2) + selfWeight;
            if (elementLoadKnPerM2 != null && elementLoadKnPerM2.Length > 0)
            {
                double maxQ = 0.0;
                for (int i = 0; i < elementLoadKnPerM2.Length; i++)
                    if (elementLoadKnPerM2[i] > maxQ) maxQ = elementLoadKnPerM2[i];
                qTotal = maxQ;
            }

            double E = Math.Max(1000.0, concrete.Eb);
            double D0 = E * thickness * thickness * thickness / (12.0 * (1.0 - Poisson * Poisson));
            double G = E / (2.0 * (1.0 + Poisson));
            double shearStiffness = ShearFactor * G * thickness;

            double[,] D = new double[3, 3];
            D[0, 0] = D0;
            D[0, 1] = D0 * Poisson;
            D[1, 0] = D0 * Poisson;
            D[1, 1] = D0;
            D[2, 2] = D0 * (1.0 - Poisson) * 0.5;
            double[,] Ds = new double[2, 2];
            Ds[0, 0] = shearStiffness;
            Ds[1, 1] = shearStiffness;

            int nodeCount = mesh.Nodes.Count;
            int elementCount = mesh.Elements.Count;
            var spring = supports.SpringNmm;
            // Сборка всех степеней Q4 для конденсации. Возвращаются перемещения одного этажа.
            if (spatialSolve!=null && (spring!=null || uniformReactionsKn!=null || pointLoads!=null || elementLoadKnPerM2!=null))
                throw new ArgumentException("Для пространственной схемы нужны типовое загружение плиты и опоры без пружин.");
            result.IsSpatial = spatialSolve!=null;
            if (spring != null)
            {
                if (spring.Length!=nodeCount) throw new ArgumentException("Неверный размер массива жёсткостей.");
                for (int n=0;n<nodeCount;n++)
                    if (!PlateSection.Finite(spring[n]) || spring[n]<0 || supports.Rigid[n] ||
                        (spring[n]>0) != supports.Hinged[n])
                        throw new ArgumentException("Для каждой упругой опоры требуется положительная жёсткость и свободный поворот.");
            }
            int dofCount = nodeCount * 3;
            int[] freeIndex = new int[dofCount];
            for (int i = 0; i < dofCount; i++) freeIndex[i] = -1;
            int freeCount = 0;
            for (int n = 0; n < nodeCount; n++)
            {
                bool rigid = supports.Rigid[n];
                bool hinged = supports.Hinged[n];
                if (spatialSolve!=null || !rigid && (!hinged || spring != null))
                {
                    freeIndex[3 * n] = freeCount++;
                    freeIndex[3 * n + 1] = freeCount++;
                    freeIndex[3 * n + 2] = freeCount++;
                }
                else if (rigid)
                {
                    // w, tx, ty constrained
                }
                else
                {
                    // w constrained, rotations free
                    freeIndex[3 * n + 1] = freeCount++;
                    freeIndex[3 * n + 2] = freeCount++;
                }
            }
            result.FreeDofCount = freeCount;
            if (spring == null && supports.RigidNodeCount + supports.HingedNodeCount >= nodeCount)
            {
                result.Message = "Все перемещения w закреплены. Уменьшите шаг сетки и проверьте опоры.";
                return result;
            }

            var matrices = new double[elementCount][];
            var centers = new double[elementCount][];
            double[] zero = new double[12];
            double[] F = new double[freeCount];
            double[] diag = new double[freeCount];
            int[][] elemFree = new int[elementCount][];
            for (int e = 0; e < elementCount; e++)
            {
                double qElement = qTotal;
                if (elementLoadKnPerM2 != null && e < elementLoadKnPerM2.Length)
                    qElement = Math.Max(0.0, elementLoadKnPerM2[e]);
                double[] nodal = new double[4];
                SlabFeNode[] vertices = Array.ConvertAll(mesh.Elements[e].Nodes, i => mesh.Nodes[i]);
                double[] Ke = matrices[e] = BuildElementStiffness(vertices,D,Ds,nodal,qElement,
                    elementLoadKnPerM2 != null ? options : null, mesh);
                centers[e] = Bending(vertices,0,0);
                int[] nodes = mesh.Elements[e].Nodes;
                int[] localFree = new int[12];
                for (int k = 0; k < 4; k++)
                {
                    int baseDof = 3 * nodes[k];
                    int local = 3 * k;
                    localFree[local] = freeIndex[baseDof];
                    localFree[local + 1] = freeIndex[baseDof + 1];
                    localFree[local + 2] = freeIndex[baseDof + 2];
                    int wFree = freeIndex[baseDof];
                    if (wFree >= 0) F[wFree] += nodal[k];
                    else if (uniformReactionsKn != null) uniformReactionsKn[nodes[k]] += nodal[k] / 1000;
                }
                for (int i = 0; i < 12; i++)
                {
                    int fi = localFree[i];
                    if (fi >= 0) diag[fi] += Ke[i * 12 + i];
                }
                elemFree[e] = localFree;
            }

            // K опоры входит в тот же оператор и диагональный предобуславливатель, что и плита.
            if (spring != null)
                for (int n=0;n<nodeCount;n++) diag[freeIndex[3*n]] += spring[n];

            if (wallNodeLoadsKn != null)
            {
                if (wallNodeLoadsKn.Length != mesh.Nodes.Count ||
                    Array.Exists(wallNodeLoadsKn, value => !PlateSection.Finite(value) || value < 0))
                {
                    result.Message = "Некорректные узловые нагрузки от стен.";
                    return result;
                }
                result.WallNodeLoadsKn = wallNodeLoadsKn;
                for (int n = 0; n < wallNodeLoadsKn.Length; n++)
                    AddNodeForce(F, freeIndex, n, 1000 * wallNodeLoadsKn[n]);
            }

            if (pointLoads != null && pointLoads.Count > 0)
            {
                if (!ApplyPointLoads(mesh, freeIndex, F, pointLoads))
                {
                    result.Message = "Свая за пределами сетки КЭ. Проверьте контур и проёмы, уменьшите шаг сетки.";
                    return result;
                }
            }

            var watch = Stopwatch.StartNew();
            double[] u = new double[freeCount];
            int iterations = 0;
            bool converged = true;
            if (spatialSolve!=null)
            {
                u=spatialSolve(matrices,F);
                if (u==null || u.Length!=dofCount || Array.Exists(u,x=>!PlateSection.Finite(x)))
                    throw new InvalidOperationException("Некорректное решение пространственной схемы.");
            }
            else if (freeCount > 0)
            {
                double[] r = new double[freeCount];
                double[] z = new double[freeCount];
                double[] p = new double[freeCount];
                double[] ap = new double[freeCount];
                Array.Copy(F, r, freeCount);
                for (int i = 0; i < freeCount; i++)
                {
                    double d = diag[i];
                    if (!(d > 0.0) || double.IsInfinity(d)) d = 1.0;
                    z[i] = r[i] / d;
                    p[i] = z[i];
                }
                double rz = Dot(r, z);
                double bnorm = Math.Sqrt(Dot(F, F));
                if (!PlateSection.Finite(bnorm))
                {
                    result.Message = "Недопустимая величина нагрузки.";
                    return result;
                }
                if (bnorm > 1e-12)
                {
                    for (iterations = 1; iterations <= MaxIterations; iterations++)
                    {
                        if ((iterations & 15) == 1) cancellation.ThrowIfCancellationRequested();
                        Multiply(matrices, elemFree, p, ap, freeCount);
                        if (spring != null)
                            for (int n=0;n<nodeCount;n++)
                            {
                                int fi=freeIndex[3*n];
                                ap[fi]+=spring[n]*p[fi];
                            }
                        double pap = Dot(p, ap);
                        if (!(pap > 0.0) || double.IsInfinity(pap) || double.IsNaN(pap))
                        {
                            converged = false;
                            break;
                        }
                        double alpha = rz / pap;
                        for (int i = 0; i < freeCount; i++)
                        {
                            u[i] += alpha * p[i];
                            r[i] -= alpha * ap[i];
                        }
                        double rnorm = Math.Sqrt(Dot(r, r));
                        if (rnorm / bnorm <= RelativeTolerance) break;
                        for (int i = 0; i < freeCount; i++)
                        {
                            double d = diag[i];
                            if (!(d > 0.0) || double.IsInfinity(d)) d = 1.0;
                            z[i] = r[i] / d;
                        }
                        double rz2 = Dot(r, z);
                        if (!(rz2 > 0.0) || double.IsInfinity(rz2) || double.IsNaN(rz2))
                        {
                            converged = false;
                            break;
                        }
                        double beta = rz2 / rz;
                        for (int i = 0; i < freeCount; i++) p[i] = z[i] + beta * p[i];
                        rz = rz2;
                    }
                    if (iterations > MaxIterations) converged = false;
                }
            }
            watch.Stop();

            result.SolveMs = watch.Elapsed.TotalMilliseconds;
            result.Iterations = iterations;
            if (!converged)
            {
                result.Message = "Итерационный решатель не сошёлся. Проверьте опоры и сетку.";
                result.NodeCount = nodeCount;
                result.ElementCount = elementCount;
                return result;
            }

            double[] W = new double[nodeCount];
            for (int n = 0; n < nodeCount; n++)
            {
                int fi = freeIndex[3 * n];
                if (fi >= 0) W[n] = u[fi];
                if (spring != null && uniformReactionsKn != null)
                    uniformReactionsKn[n]=spring[n]*W[n]/1000;
            }

            double[] mx = new double[elementCount];
            double[] my = new double[elementCount];
            double[] mxy = new double[elementCount];
            double[] elementW = new double[elementCount];
            double[] curvature = new double[3];
            double[] moments = new double[3];
            for (int e = 0; e < elementCount; e++)
            {
                int[] lf = elemFree[e];
                for (int i = 0; i < 12; i++) zero[i] = lf[i] >= 0 ? u[lf[i]] : 0.0;
                if (uniformReactionsKn != null)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        if (lf[3 * k] >= 0) continue;
                        double internalN = 0;
                        for (int j = 0; j < 12; j++) internalN += matrices[e][36 * k + j] * zero[j];
                        uniformReactionsKn[mesh.Elements[e].Nodes[k]] -= internalN / 1000;
                    }
                }
                elementW[e] = zero[0] * 0.25 + zero[3] * 0.25 + zero[6] * 0.25 + zero[9] * 0.25;
                curvature[0] = 0.0; curvature[1] = 0.0; curvature[2] = 0.0;
                for (int c = 0; c < 3; c++)
                {
                    double s = 0.0;
                    for (int j = 0; j < 12; j++) s += centers[e][c * 12 + j] * zero[j];
                    curvature[c] = s;
                }
                for (int r = 0; r < 3; r++)
                {
                    double s = 0.0;
                    for (int c = 0; c < 3; c++) s += D[r, c] * curvature[c];
                    moments[r] = s;
                }
                mx[e] = moments[0];
                my[e] = moments[1];
                mxy[e] = moments[2];
            }

            double AsMin = 0.001 * 1000.0 * thickness; // 0.1% of b*h, mm2/m
            double[] asXBottom = new double[elementCount];
            double[] asYBottom = new double[elementCount];
            double[] asXTop = new double[elementCount];
            double[] asYTop = new double[elementCount];
            result.LimitRatio = new double[elementCount];
            double[][] areas = { asXBottom, asYBottom, asXTop, asYTop };
            double[] depths = { result.H0X, result.H0Y, result.H0X, result.H0Y };
            double worst = 1;
            int critical = -1, direction = -1, over = 0;
            double maxMx = 0.0, maxMy = 0.0;
            double maxAsXb = 0.0, maxAsYb = 0.0, maxAsXt = 0.0, maxAsYt = 0.0;
            double maxDeflection = 0.0;
            for (int n = 0; n < nodeCount; n++)
            {
                double absW = Math.Abs(W[n]);
                if (absW > maxDeflection) maxDeflection = absW;
            }
            for (int e = 0; e < elementCount; e++)
            {
                for (int j = 0; j < 4; j++)
                {
                    double moment = PlateSection.DesignMoment(mx[e], my[e], mxy[e], j);
                    double limit = PlateSection.Limit(depths[j], concrete.Rb, rebar.Rs);
                    double ratio = moment / limit;
                    if (!PlateSection.Finite(ratio))
                    {
                        result.Message = "Некорректный результат в КЭ " + (e + 1) + ". Проверьте нагрузки и размеры.";
                        return result;
                    }
                    result.LimitRatio[e] = Math.Max(result.LimitRatio[e], 100 * ratio);
                    if (moment > limit)
                    {
                        if (ratio > worst)
                        {
                            worst = ratio;
                            critical = e;
                            direction = j;
                        }
                        continue;
                    }
                    areas[j][e] = PlateSection.Required(moment, depths[j], concrete.Rb, rebar.Rs, AsMin);
                }
                if (result.LimitRatio[e] > 100) over++;
                if (Math.Abs(mx[e]) > maxMx) maxMx = Math.Abs(mx[e]);
                if (Math.Abs(my[e]) > maxMy) maxMy = Math.Abs(my[e]);
                if (asXBottom[e] > maxAsXb) maxAsXb = asXBottom[e];
                if (asYBottom[e] > maxAsYb) maxAsYb = asYBottom[e];
                if (asXTop[e] > maxAsXt) maxAsXt = asXTop[e];
                if (asYTop[e] > maxAsYt) maxAsYt = asYTop[e];
            }

            if (critical >= 0)
            {
                SlabPoint center = PlateSection.Center(mesh, critical);
                result.Message = string.Format("Подбор остановлен. В {0} КЭ превышен предел сечения без сжатой арматуры. " +
                    "КЭ №{1} (X {2:F0}, Y {3:F0} мм), {4}, Mрасч = {5:F2} при Mlim = {6:F2} кН·м/м. " +
                    "Проверьте локальные пики, толщину и расчётную схему.",
                    over, critical + 1, center.X, center.Y, PlateSection.LayerName(direction, elementLoadKnPerM2 != null),
                    PlateSection.DesignMoment(mx[critical], my[critical], mxy[critical], direction) / 1e6,
                    PlateSection.Limit(depths[direction], concrete.Rb, rebar.Rs) / 1e6);
                return result;
            }
            result.ElementW = elementW;
            result.Success = true;
            result.Mesh = mesh;
            result.W = W;
            result.Mx = mx;
            result.My = my;
            result.Mxy = mxy;
            result.AsXBottom = asXBottom;
            result.AsYBottom = asYBottom;
            result.AsXTop = asXTop;
            result.AsYTop = asYTop;
            result.NodeCount = nodeCount;
            result.ElementCount = elementCount;
            result.MaxDeflectionMm = maxDeflection;
            result.MaxMx = maxMx;
            result.MaxMy = maxMy;
            result.MaxAsXBottom = maxAsXb;
            result.MaxAsYBottom = maxAsYb;
            result.MaxAsXTop = maxAsXt;
            result.MaxAsYTop = maxAsYt;
            result.TopZmm = mesh.TopZmm;
            result.ThicknessMm = thickness;
            result.CoverMm = cover;
            result.AsMinMm2PerM = AsMin;
            result.QTotalKnPerM2 = qTotal;
            result.SelfWeightKnPerM2 = selfWeight;
            if (pointLoads != null)
            {
                result.PointLoadCount = pointLoads.Count;
                double pointLoadTotal = 0.0;
                for (int i = 0; i < pointLoads.Count; i++)
                    if (pointLoads[i] != null) pointLoadTotal += pointLoads[i].LoadKn;
                result.PointLoadTotalKn = pointLoadTotal;
            }
            result.ConcreteClass = concrete.Name;
            result.RebarClass = rebar.Name;
            result.LoadCaseName = options.LoadCaseName ?? "";
            result.RigidWalls = supports.RigidWallCount;
            result.HingedWalls = supports.HingedWallCount;
            result.RigidNodes = supports.RigidNodeCount;
            result.HingedNodes = supports.HingedNodeCount;
            result.SupportDescription = options.SupportMode == SlabSupportMode.Walls
                ? "стены: жёстких " + supports.RigidWallCount + ", шарнирных " + supports.HingedWallCount +
                    (supports.ColumnIds.Count == 0 ? "" : ", колонн " + supports.ColumnIds.Count)
                : (options.SupportMode == SlabSupportMode.HingedContour ? "шарнирно по контуру" : "жёстко по контуру");
            if (options.VerticalLoadKnPerM2 > 0.0)
            {
                double heightM = (mesh.MaxY - mesh.MinY) / 1000.0;
                result.VerticalLoadKnPerM2 = options.VerticalLoadKnPerM2;
                result.MaxVerticalForceKnPerM = options.VerticalLoadKnPerM2 * heightM;
                result.MaxVerticalStressMpa = result.MaxVerticalForceKnPerM / thickness;
            }
            return result;
        }

        private static bool ApplyPointLoads(SlabFeMesh mesh, int[] freeIndex, double[] forces,
            IList<SlabPointLoad> pointLoads)
        {
            for (int p = 0; p < pointLoads.Count; p++)
            {
                SlabPointLoad load = pointLoads[p];
                if (load == null || Math.Abs(load.LoadKn) < 1e-12) continue;
                double forceN = load.LoadKn * 1000.0;

                bool applied = false;
                for (int e = 0; e < mesh.Elements.Count; e++)
                {
                    int[] nodes = mesh.Elements[e].Nodes;
                    if (nodes == null || nodes.Length < 4) continue;

                    SlabFeNode n0 = mesh.Nodes[nodes[0]];
                    SlabFeNode n1 = mesh.Nodes[nodes[1]];
                    SlabFeNode n2 = mesh.Nodes[nodes[2]];
                    SlabFeNode n3 = mesh.Nodes[nodes[3]];
                    double minX = Math.Min(Math.Min(n0.X, n1.X), Math.Min(n2.X, n3.X));
                    double maxX = Math.Max(Math.Max(n0.X, n1.X), Math.Max(n2.X, n3.X));
                    double minY = Math.Min(Math.Min(n0.Y, n1.Y), Math.Min(n2.Y, n3.Y));
                    double maxY = Math.Max(Math.Max(n0.Y, n1.Y), Math.Max(n2.Y, n3.Y));
                    const double tolerance = 1e-6;
                    if (load.XMm < minX - tolerance || load.XMm > maxX + tolerance ||
                        load.YMm < minY - tolerance || load.YMm > maxY + tolerance)
                        continue;

                    double xi, eta;
                    if (!TryNaturalCoordinates(mesh, nodes, load.XMm, load.YMm, out xi, out eta)) continue;
                    double n0w = (1.0 - xi) * (1.0 - eta);
                    double n1w = xi * (1.0 - eta);
                    double n2w = xi * eta;
                    double n3w = (1.0 - xi) * eta;
                    AddNodeForce(forces, freeIndex, nodes[0], forceN * n0w);
                    AddNodeForce(forces, freeIndex, nodes[1], forceN * n1w);
                    AddNodeForce(forces, freeIndex, nodes[2], forceN * n2w);
                    AddNodeForce(forces, freeIndex, nodes[3], forceN * n3w);
                    applied = true;
                    break;
                }

                if (!applied) return false;
            }
            return true;
        }

        internal static bool TryNaturalCoordinates(SlabFeMesh mesh, int[] nodes, double x, double y,
            out double xi, out double eta)
        {
            const double tolerance = 1e-6;
            var n0 = mesh.Nodes[nodes[0]];
            var n1 = mesh.Nodes[nodes[1]];
            var n2 = mesh.Nodes[nodes[2]];
            var n3 = mesh.Nodes[nodes[3]];
            // Обратное билинейное отображение для нагрузки внутри Q4.
            xi = 0.5; eta = 0.5;
            bool located = false;
            for (int iter = 0; iter < 12; iter++)
            {
                double bx = n1.X - n0.X, by = n1.Y - n0.Y;
                double cx = n3.X - n0.X, cy = n3.Y - n0.Y;
                double dx = n2.X - n3.X - bx, dy = n2.Y - n3.Y - by;
                double rx = x - n0.X - xi*bx - eta*cx - xi*eta*dx;
                double ry = y - n0.Y - xi*by - eta*cy - xi*eta*dy;
                if (Math.Abs(rx)+Math.Abs(ry) < tolerance) { located = true; break; }
                bx += eta*dx; by += eta*dy;
                cx += xi*dx; cy += xi*dy;
                double det = bx*cy-by*cx;
                if (Math.Abs(det) < 1e-10) break;
                xi += (rx*cy-ry*cx)/det;
                eta += (ry*bx-rx*by)/det;
            }
            if (!located) return false;
            if (xi < -tolerance || xi > 1.0 + tolerance ||
                eta < -tolerance || eta > 1.0 + tolerance)
                return false;

            xi = Math.Max(0.0, Math.Min(1.0, xi));
            eta = Math.Max(0.0, Math.Min(1.0, eta));
            return true;
        }

        private static void AddNodeForce(double[] forces, int[] freeIndex, int node, double force)
        {
            int free = freeIndex[3 * node];
            if (free >= 0) forces[free] += force;
        }

        private static void Multiply(double[][] matrices, int[][] elemFree,
            double[] vector, double[] result, int freeCount)
        {
            Array.Clear(result, 0, freeCount);
            double[] local = new double[12];
            for (int e = 0; e < elemFree.Length; e++)
            {
                int[] lf = elemFree[e];
                double[] ke = matrices[e];
                for (int i = 0; i < 12; i++) local[i] = lf[i] >= 0 ? vector[lf[i]] : 0.0;
                for (int i = 0; i < 12; i++)
                {
                    int fi = lf[i];
                    if (fi < 0) continue;
                    double s = 0.0;
                    int row = i * 12;
                    for (int j = 0; j < 12; j++) s += ke[row + j] * local[j];
                    result[fi] += s;
                }
            }
        }

        private static readonly int[] U = { -1, 1, 1, -1 };
        private static readonly int[] V = { -1, -1, 1, 1 };

        private static double[] BuildElementStiffness(SlabFeNode[] vertices, double[,] D, double[,] Ds,
            double[] nodal, double q, SlabArmOptions wall, SlabFeMesh mesh)
        {
            double[] K = new double[144];
            double g = 1/Math.Sqrt(3);
            for (int p = 0; p < 4; p++)
            {
                double u = U[p]*g, v = V[p]*g;
                double[] shear = new double[24];
                double[] bend = Bending(vertices,u,v,shear,out double det);
                AccumulateBending(K,bend,D,det);
                AccumulateShear(K,shear,Ds,det);
                double intensity = q;
                if (wall != null && (wall.LateralLoadTopKnPerM2 != 0 || wall.LateralLoadBottomKnPerM2 != 0))
                {
                    double y = 0;
                    for (int i = 0; i < 4; i++) y += Shape(i,u,v)*vertices[i].Y;
                    double t = (y-mesh.MinY)/(mesh.MaxY-mesh.MinY);
                    intensity = (1-t)*wall.LateralLoadBottomKnPerM2 + t*wall.LateralLoadTopKnPerM2;
                }
                for (int i = 0; i < 4; i++) nodal[i] += Shape(i,u,v)*det*intensity*0.001;
            }
            return K;
        }

        private static double Shape(int i, double u, double v) => 0.25*(1+U[i]*u)*(1+V[i]*v);

        private static double[] Bending(SlabFeNode[] nodes, double u, double v)
        {
            return Bending(nodes,u,v,null,out _);
        }

        // Изопараметрический Q4. Сдвиг MITC4 интерполируется в ковариантных
        // компонентах с середин рёбер, затем переносится в X,Y через J^(-T).
        internal static double[] Bending(SlabFeNode[] nodes, double u, double v, double[] shear, out double det)
        {
            var b = new double[36];
            double xu = 0, yu = 0, xv = 0, yv = 0;
            for (int i = 0; i < 4; i++)
            {
                double du = 0.25*U[i]*(1+V[i]*v), dv = 0.25*V[i]*(1+U[i]*u);
                xu += du*nodes[i].X; yu += du*nodes[i].Y;
                xv += dv*nodes[i].X; yv += dv*nodes[i].Y;
            }
            det = xu*yv-xv*yu;
            if (!(det > 1e-8)) throw new InvalidOperationException("Недопустимый якобиан четырёхугольника.");
            for (int i = 0; i < 4; i++)
            {
                int k = 3*i;
                double du = 0.25*U[i]*(1+V[i]*v), dv = 0.25*V[i]*(1+U[i]*u);
                double dx = (yv*du-yu*dv)/det, dy = (xu*dv-xv*du)/det;
                b[k+1] = b[24+k+2] = dx;
                b[12+k+2] = b[24+k+1] = dy;
                if (shear == null) continue;
                shear[k] = dx;
                shear[12+k] = dy;
                var acrossU = nodes[i ^ 1];
                var acrossV = nodes[i ^ 3];
                for (int axis = 0; axis < 2; axis++)
                {
                    double value = axis == 0 ? nodes[i].X : nodes[i].Y;
                    double su = 0.5*du*(value - (axis == 0 ? acrossU.X : acrossU.Y));
                    double sv = 0.5*dv*(value - (axis == 0 ? acrossV.X : acrossV.Y));
                    shear[k+1+axis] = (yv*su-yu*sv)/det;
                    shear[12+k+1+axis] = (xu*sv-xv*su)/det;
                }
            }
            return b;
        }

        private static void AccumulateBending(double[] K, double[] B, double[,] D, double detJ)
        {
            for (int i = 0; i < 12; i++)
            {
                for (int j = 0; j < 12; j++)
                {
                    double s = 0.0;
                    for (int r = 0; r < 3; r++)
                    {
                        double br = B[r * 12 + i];
                        if (br == 0.0) continue;
                        for (int c = 0; c < 3; c++)
                            s += br * D[r, c] * B[c * 12 + j];
                    }
                    K[i * 12 + j] += s * detJ;
                }
            }
        }

        private static void AccumulateShear(double[] K, double[] B, double[,] D, double detJ)
        {
            for (int i = 0; i < 12; i++)
            {
                for (int j = 0; j < 12; j++)
                {
                    double s = 0.0;
                    for (int r = 0; r < 2; r++)
                    {
                        double br = B[r * 12 + i];
                        if (br == 0.0) continue;
                        for (int c = 0; c < 2; c++)
                            s += br * D[r, c] * B[c * 12 + j];
                    }
                    K[i * 12 + j] += s * detJ;
                }
            }
        }

        private static double Dot(double[] a, double[] b)
        {
            double s = 0.0;
            for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
            return s;
        }
    }
}
