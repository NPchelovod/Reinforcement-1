using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Reinforcement
{
    internal static class SlabSupportBuilder
    {
        public static SlabSupportSet Build(SlabFeMesh mesh, SlabSupportMode mode,
            IList<SlabSupportWall> walls, double wallBandToleranceMm)
        {
            int nodeCount = mesh.Nodes.Count;
            var set = new SlabSupportSet
            {
                Hinged = new bool[nodeCount],
                Rigid = new bool[nodeCount]
            };

            if (mode == SlabSupportMode.Walls)
            {
                var rigidWalls = new HashSet<int>();
                var hingedWalls = new HashSet<int>();
                if (walls != null)
                {
                    for (int w = 0; w < walls.Count; w++)
                    {
                        SlabSupportWall wall = walls[w];
                        if (wall == null || wall.Polyline == null || wall.Polyline.Count < 2) continue;
                        double halfWidth = Math.Max(0.0, wall.WidthMm) * 0.5;
                        for (int n = 0; n < nodeCount; n++)
                        {
                            SlabFeNode node = mesh.Nodes[n];
                            double distance = DistanceToPolyline(node.X, node.Y, wall.Polyline);
                            if (distance > halfWidth + wallBandToleranceMm) continue;
                            if (wall.IsRigid)
                            {
                                set.Rigid[n] = true;
                                rigidWalls.Add(w);
                            }
                            else
                            {
                                set.Hinged[n] = true;
                                hingedWalls.Add(w);
                            }
                        }
                    }
                }
                set.RigidWallCount = rigidWalls.Count;
                set.HingedWallCount = hingedWalls.Count;
            }
            else
            {
                var edgeCounts = new Dictionary<long, int>();
                for (int e = 0; e < mesh.Elements.Count; e++)
                {
                    int[] nodes = mesh.Elements[e].Nodes;
                    for (int k = 0; k < 4; k++)
                    {
                        int a = nodes[k];
                        int b = nodes[(k + 1) % 4];
                        long key = MakeEdgeKey(a, b);
                        int count;
                        edgeCounts.TryGetValue(key, out count);
                        edgeCounts[key] = count + 1;
                    }
                }
                bool fixedContour = mode == SlabSupportMode.FixedContour;
                foreach (var pair in edgeCounts)
                {
                    if (pair.Value != 1) continue;
                    int a = (int)(pair.Key >> 32);
                    int b = (int)(pair.Key & 0xffffffffL);
                    if (fixedContour)
                    {
                        set.Rigid[a] = true;
                        set.Rigid[b] = true;
                    }
                    else
                    {
                        set.Hinged[a] = true;
                        set.Hinged[b] = true;
                    }
                }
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

        private static long MakeEdgeKey(int a, int b)
        {
            int min = Math.Min(a, b);
            int max = Math.Max(a, b);
            return ((long)min << 32) | (uint)max;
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
        private const int MaxIterations = 4000;
        private const double RelativeTolerance = 1e-9;

        public static SlabArmResult Solve(SlabFeMesh mesh, SlabSupportSet supports,
            SlabArmOptions options, SlabConcreteClass concrete, SlabRebarClass rebar,
            double[] elementLoadKnPerM2 = null, IList<SlabPointLoad> pointLoads = null)
        {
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
            if (concrete == null) concrete = SlabMaterialTable.Get("B25");
            if (rebar == null) rebar = SlabRebarTable.Get("A500C");

            double thickness = Math.Max(1.0, options.ThicknessMm);
            double cover = Math.Max(0.0, options.CoverMm);
            double barDiameter = Math.Max(1.0, options.BarDiameterMm);
            double h0 = thickness - cover - barDiameter * 0.5;
            if (h0 <= 10.0)
            {
                result.Message = "Защитный слой и диаметр арматуры не оставляют рабочей высоты сечения.";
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
            int dofCount = nodeCount * 3;
            int[] freeIndex = new int[dofCount];
            for (int i = 0; i < dofCount; i++) freeIndex[i] = -1;
            int freeCount = 0;
            for (int n = 0; n < nodeCount; n++)
            {
                bool rigid = supports.Rigid[n];
                bool hinged = supports.Hinged[n];
                if (!rigid && !hinged)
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

            double[] Ke = BuildElementStiffness(mesh.DxMm, mesh.DyMm, D, Ds);
            double[] zero = new double[12];
            double[] F = new double[freeCount];
            double[] diag = new double[freeCount];
            int[][] elemFree = new int[elementCount][];
            double area = mesh.DxMm * mesh.DyMm;
            for (int e = 0; e < elementCount; e++)
            {
                double qElement = qTotal;
                if (elementLoadKnPerM2 != null && e < elementLoadKnPerM2.Length)
                    qElement = Math.Max(0.0, elementLoadKnPerM2[e]);
                double nodeLoad = qElement * 0.001 * area / 4.0;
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
                    if (wFree >= 0) F[wFree] += nodeLoad;
                }
                for (int i = 0; i < 12; i++)
                {
                    int fi = localFree[i];
                    if (fi >= 0) diag[fi] += Ke[i * 12 + i];
                }
                elemFree[e] = localFree;
            }

            if (pointLoads != null && pointLoads.Count > 0)
                ApplyPointLoads(mesh, freeIndex, F, pointLoads);

            var watch = Stopwatch.StartNew();
            double[] u = new double[freeCount];
            int iterations = 0;
            bool converged = true;
            if (freeCount > 0)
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
                if (bnorm > 1e-12)
                {
                    for (iterations = 1; iterations <= MaxIterations; iterations++)
                    {
                        Multiply(mesh, Ke, elemFree, p, ap, freeCount);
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
            }

            double[] mx = new double[elementCount];
            double[] my = new double[elementCount];
            double[] mxy = new double[elementCount];
            double[] elementW = new double[elementCount];
            double[] Bcenter = BuildBendingMatrix(mesh.DxMm, mesh.DyMm, 0.0, 0.0);
            double[] curvature = new double[3];
            double[] moments = new double[3];
            for (int e = 0; e < elementCount; e++)
            {
                int[] lf = elemFree[e];
                for (int i = 0; i < 12; i++) zero[i] = lf[i] >= 0 ? u[lf[i]] : 0.0;
                elementW[e] = zero[0] * 0.25 + zero[3] * 0.25 + zero[6] * 0.25 + zero[9] * 0.25;
                curvature[0] = 0.0; curvature[1] = 0.0; curvature[2] = 0.0;
                for (int c = 0; c < 3; c++)
                {
                    double s = 0.0;
                    for (int j = 0; j < 12; j++) s += Bcenter[c * 12 + j] * zero[j];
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
                double absMxy = Math.Abs(mxy[e]);
                double mxb = Math.Max(0.0, mx[e] + absMxy);
                double myb = Math.Max(0.0, my[e] + absMxy);
                double mxt = Math.Max(0.0, -mx[e] + absMxy);
                double myt = Math.Max(0.0, -my[e] + absMxy);
                double axb = mxb * 1000.0 / (0.9 * rebar.Rs * h0);
                double ayb = myb * 1000.0 / (0.9 * rebar.Rs * h0);
                double axt = mxt * 1000.0 / (0.9 * rebar.Rs * h0);
                double ayt = myt * 1000.0 / (0.9 * rebar.Rs * h0);
                asXBottom[e] = Math.Max(AsMin, axb);
                asYBottom[e] = Math.Max(AsMin, ayb);
                asXTop[e] = Math.Max(AsMin, axt);
                asYTop[e] = Math.Max(AsMin, ayt);
                if (Math.Abs(mx[e]) > maxMx) maxMx = Math.Abs(mx[e]);
                if (Math.Abs(my[e]) > maxMy) maxMy = Math.Abs(my[e]);
                if (asXBottom[e] > maxAsXb) maxAsXb = asXBottom[e];
                if (asYBottom[e] > maxAsYb) maxAsYb = asYBottom[e];
                if (asXTop[e] > maxAsXt) maxAsXt = asXTop[e];
                if (asYTop[e] > maxAsYt) maxAsYt = asYTop[e];
            }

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
            result.H0Mm = h0;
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
                ? "стены: жёстких " + supports.RigidWallCount + ", шарнирных " + supports.HingedWallCount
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

        private static void ApplyPointLoads(SlabFeMesh mesh, int[] freeIndex, double[] forces,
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

                    double dx = n1.X - n0.X;
                    double dy = n3.Y - n0.Y;
                    if (Math.Abs(dx) < 1e-9 || Math.Abs(dy) < 1e-9) continue;
                    double xi = (load.XMm - n0.X) / dx;
                    double eta = (load.YMm - n0.Y) / dy;
                    if (xi < -tolerance || xi > 1.0 + tolerance ||
                        eta < -tolerance || eta > 1.0 + tolerance)
                        continue;

                    xi = Math.Max(0.0, Math.Min(1.0, xi));
                    eta = Math.Max(0.0, Math.Min(1.0, eta));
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

                // Точка на границе/в вырезе: не теряем нагрузку, относим к ближайшему узлу.
                if (!applied && mesh.Nodes.Count > 0)
                {
                    int nearest = 0;
                    double best = double.MaxValue;
                    for (int n = 0; n < mesh.Nodes.Count; n++)
                    {
                        double dx = mesh.Nodes[n].X - load.XMm;
                        double dy = mesh.Nodes[n].Y - load.YMm;
                        double distance = dx * dx + dy * dy;
                        if (distance < best)
                        {
                            best = distance;
                            nearest = n;
                        }
                    }
                    AddNodeForce(forces, freeIndex, nearest, forceN);
                }
            }
        }

        private static void AddNodeForce(double[] forces, int[] freeIndex, int node, double force)
        {
            int free = freeIndex[3 * node];
            if (free >= 0) forces[free] += force;
        }

        private static void Multiply(SlabFeMesh mesh, double[] ke, int[][] elemFree,
            double[] vector, double[] result, int freeCount)
        {
            Array.Clear(result, 0, freeCount);
            double[] local = new double[12];
            for (int e = 0; e < elemFree.Length; e++)
            {
                int[] lf = elemFree[e];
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

        private static double[] BuildElementStiffness(double a, double b, double[,] D, double[,] Ds)
        {
            double[] K = new double[144];
            double detJ = a * b / 4.0;
            double g = 1.0 / Math.Sqrt(3.0);
            double[] points = { -g, g };
            for (int ix = 0; ix < 2; ix++)
            {
                for (int iy = 0; iy < 2; iy++)
                {
                    double xi = points[ix];
                    double eta = points[iy];
                    double[] B = BuildBendingMatrix(a, b, xi, eta);
                    AccumulateBending(K, B, D, detJ);
                }
            }
            double[] Bs = BuildShearMatrix(a, b, 0.0, 0.0);
            AccumulateShear(K, Bs, Ds, detJ * 4.0);
            return K;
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

        private static double[] BuildBendingMatrix(double a, double b, double xi, double eta)
        {
            double[] B = new double[36];
            double[] dNdx = new double[4];
            double[] dNdy = new double[4];
            Derivatives(a, b, xi, eta, dNdx, dNdy);
            for (int i = 0; i < 4; i++)
            {
                int c = i * 3;
                B[0 * 12 + c + 1] = dNdx[i];
                B[1 * 12 + c + 2] = dNdy[i];
                B[2 * 12 + c + 1] = dNdy[i];
                B[2 * 12 + c + 2] = dNdx[i];
            }
            return B;
        }

        private static double[] BuildShearMatrix(double a, double b, double xi, double eta)
        {
            double[] B = new double[24];
            double[] N = new double[4];
            double[] dNdx = new double[4];
            double[] dNdy = new double[4];
            Derivatives(a, b, xi, eta, dNdx, dNdy);
            N[0] = 0.25 * (1.0 - xi) * (1.0 - eta);
            N[1] = 0.25 * (1.0 + xi) * (1.0 - eta);
            N[2] = 0.25 * (1.0 + xi) * (1.0 + eta);
            N[3] = 0.25 * (1.0 - xi) * (1.0 + eta);
            for (int i = 0; i < 4; i++)
            {
                int c = i * 3;
                B[0 * 12 + c] = dNdx[i];
                B[0 * 12 + c + 1] = N[i];
                B[1 * 12 + c] = dNdy[i];
                B[1 * 12 + c + 2] = N[i];
            }
            return B;
        }

        private static void Derivatives(double a, double b, double xi, double eta, double[] dNdx, double[] dNdy)
        {
            double[] dndxi = { -0.25 * (1.0 - eta), 0.25 * (1.0 - eta), 0.25 * (1.0 + eta), -0.25 * (1.0 + eta) };
            double[] dndeta = { -0.25 * (1.0 - xi), -0.25 * (1.0 + xi), 0.25 * (1.0 + xi), 0.25 * (1.0 - xi) };
            double sx = 2.0 / a;
            double sy = 2.0 / b;
            for (int i = 0; i < 4; i++)
            {
                dNdx[i] = dndxi[i] * sx;
                dNdy[i] = dndeta[i] * sy;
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
