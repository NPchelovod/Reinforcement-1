using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    // Геометрия в мм без ссылок на Revit. Одно перекрытие до объединения сеток.
    internal class SlabRegion
    {
        public double TopZmm;
        public double ThicknessMm = 200;
        public double? SupportZmm;
        public double BottomZmm => SupportZmm ?? (TopZmm - ThicknessMm);
        public double MinX, MaxX, MinY, MaxY, AreaMm2;
        public readonly PlateOpenings Openings = new PlateOpenings();
        public readonly List<SlabTriangle2> FaceTriangles = new List<SlabTriangle2>();
        public readonly HashSet<int> NodeIndices = new HashSet<int>();

        public bool Contains(double x, double y) =>
            x >= MinX && x <= MaxX && y >= MinY && y <= MaxY &&
            PlateGrid.IsInsideFace(FaceTriangles, x, y) && !Openings.Contains(x, y);
    }

    internal sealed class SlabColumn
    {
        public long Id;
        public SlabRegion Region;
        public List<SlabTriangle2> Section;
    }

    // Изменяем только координаты. Нумерация, общие рёбра Q4 и границы проёмов сохраняются.
    internal static class SlabMeshFit
    {
        internal static void Apply(SlabFeMesh mesh, IReadOnlyList<SlabRegion> parts,
            IList<SlabSupportWall> walls, IList<SlabColumn> columns)
        {
            var nodes = mesh.Nodes;
            var edgeCount = new Dictionary<(int,int),int>();
            (int,int) Key(int a,int b) => a < b ? (a,b) : (b,a);
            foreach (var cell in mesh.Elements)
            for (int k = 0; k < 4; k++)
            {
                var key = Key(cell.Nodes[k], cell.Nodes[(k+1)%4]);
                edgeCount.TryGetValue(key, out int count);
                edgeCount[key] = count + 1;
            }
            bool[] outer = SlabSupportBuilder.Build(mesh, SlabSupportMode.FixedContour, null, 0).Rigid;
            bool[] rim = new bool[nodes.Count];
            var moves = new SlabPoint[nodes.Count];
            var nx = new int[nodes.Count];
            var ny = new int[nodes.Count];
            bool Material(double x,double y) => parts.Any(p => p.Contains(x,y));
            // Пересечение нормали к свободному ребру с объединением исходных граней.
            // По обе стороны проверяем центры ячеек, чтобы не тянуть узлы к внутреннему шву.
            foreach (var cell in mesh.Elements)
            for (int k = 0; k < 4; k++)
            {
                int u = cell.Nodes[k], v = cell.Nodes[(k+1)%4];
                if (edgeCount[Key(u,v)] != 1) continue;
                rim[u] = rim[v] = true;
                if (!outer[u] || !outer[v]) continue;
                var a = nodes[u]; var b = nodes[v];
                double x = (a.X+b.X)/2, y = (a.Y+b.Y)/2;
                double dx = (b.J-a.J)*mesh.DxMm, dy = (a.I-b.I)*mesh.DyMm;
                bool Inside(double t) => Material(x+t*dx, y+t*dy);
                if (!Inside(-0.5) || Inside(0.5)) continue;
                double lo = -0.5, hi = 0.5;
                for (int i = 0; i < 28; i++)
                {
                    double mid = (lo+hi)/2;
                    if (Inside(mid)) lo = mid; else hi = mid;
                }
                double offset = Math.Abs(lo) < 1e-7 ? 0 : lo;
                foreach (int n in new[] {u,v})
                {
                    if (dx != 0) { moves[n].X += offset*dx; nx[n]++; }
                    if (dy != 0) { moves[n].Y += offset*dy; ny[n]++; }
                }
            }
            for (int i=0; i<nodes.Count; i++)
            {
                moves[i].X /= Math.Max(1,nx[i]);
                moves[i].Y /= Math.Max(1,ny[i]);
            }
            int limited = OpeningFit.MoveChecked(mesh, moves, out int border);
            // Опора уже наружной границы или выреза не должна сдвигать эту границу.
            // На участке, где шаг не разрешает обе грани, используем ось опоры.
            moves = new SlabPoint[nodes.Count];
            var best = Enumerable.Repeat(double.MaxValue,nodes.Count).ToArray();
            void Target(int n, double x, double y)
            {
                var p = nodes[n];
                double dx = x-p.X, dy = y-p.Y;
                double d = dx*dx/(mesh.DxMm*mesh.DxMm)+dy*dy/(mesh.DyMm*mesh.DyMm);
                if (d > 0.25 || d >= best[n] || !Material(x,y)) return;
                best[n] = d;
                moves[n] = new SlabPoint(dx,dy);
            }
            if (walls != null)
            foreach (var wall in walls)
            for (int k=1; k<wall.Polyline.Count; k++)
            {
                var a = wall.Polyline[k-1]; var b = wall.Polyline[k];
                double dx = b.X-a.X, dy = b.Y-a.Y, len2 = dx*dx+dy*dy;
                if (len2 < 1e-8) continue;
                for (int n=0; n<nodes.Count; n++)
                {
                    if (rim[n] || (wall.RegionNodes != null && !wall.RegionNodes.Contains(n))) continue;
                    var p = nodes[n];
                    double t = Math.Max(0, Math.Min(1, ((p.X-a.X)*dx+(p.Y-a.Y)*dy)/len2));
                    double x = a.X+t*dx, y = a.Y+t*dy;
                    // Для широких стен две линии узлов могут совпасть с гранями.
                    double length = Math.Sqrt(len2);
                    double normalStep = (Math.Abs(dy)*mesh.DxMm+Math.Abs(dx)*mesh.DyMm)/length;
                    if (wall.WidthMm >= normalStep && t>0 && t<1)
                    {
                        double side = Math.Sign((p.Y-y)*dx-(p.X-x)*dy)*wall.WidthMm/(2*length);
                        x -= side*dy; y += side*dx;
                    }
                    Target(n,x,y);
                }
            }
            if (columns != null)
            foreach (var column in columns)
            {
                var pts = column.Section.SelectMany(t=>new[]{t.A,t.B,t.C}).ToList();
                if (pts.Count == 0) continue;
                double x = (pts.Min(p=>p.X)+pts.Max(p=>p.X))/2;
                double y = (pts.Min(p=>p.Y)+pts.Max(p=>p.Y))/2;
                if (!PlateGrid.IsInsideFace(column.Section,x,y)) continue;
                int n = column.Region.NodeIndices.Where(i=>!rim[i])
                    .OrderBy(i=>Math.Pow(nodes[i].X-x,2)+Math.Pow(nodes[i].Y-y,2)).DefaultIfEmpty(-1).First();
                if (n >= 0) Target(n,x,y);
            }
            limited += OpeningFit.MoveChecked(mesh, moves, out int support);
            mesh.OpeningInfo += $"\nСмещено узлов у наружной границы {border}, у опор {support}.";
            if (limited > 0) mesh.OpeningInfo += " Привязка частично ограничена качеством КЭ.";
        }
    }

    internal sealed class SlabGridLoads
    {
        public double[] Forces;
        public double MissingKn;
        public string Summary;
        public readonly List<SlabWallTrace> Traces = new List<SlabWallTrace>();
    }

    internal static class SlabAssembly
    {
        // Только погрешность координат. Шаг сетки не является допуском для стыка.
        private const double Eps = 0.001;

        public static List<T> Connected<T>(T seed, Func<T, IEnumerable<T>> candidates) where T : SlabRegion
        {
            var result = new List<T> { seed };
            var seen = new HashSet<T> { seed };
            for (int i = 0; i < result.Count; i++)
            {
                T part = result[i];
                foreach (T other in candidates(part))
                {
                    if (seen.Contains(other) || !Touches(part, other)) continue;
                    seen.Add(other);
                    result.Add(other);
                }
            }
            return result;
        }

        internal static bool Touches(SlabRegion a, SlabRegion b)
        {
            if (Math.Min(a.TopZmm, b.TopZmm) - Math.Max(a.BottomZmm, b.BottomZmm) <= Eps ||
                a.MaxX < b.MinX - Eps || b.MaxX < a.MinX - Eps ||
                a.MaxY < b.MinY - Eps || b.MaxY < a.MinY - Eps) return false;
            return Intersects(a.FaceTriangles, b.FaceTriangles);
        }

        // Разделяющие оси треугольников. При касании проверяем длину общей
        // части ребра, чтобы не передавать усилия через единственную точку.
        internal static bool Intersects(List<SlabTriangle2> first, List<SlabTriangle2> second)
        {
            foreach (var a in first)
            foreach (var b in second)
            {
                if (AxesOverlap(a, b) && AxesOverlap(b, a)) return true;
            }
            return false;
        }

        private static bool AxesOverlap(SlabTriangle2 a, SlabTriangle2 b)
        {
            return Edge(a.A, a.B, a.C) && Edge(a.B, a.C, a.A) && Edge(a.C, a.A, a.B);

            bool Edge(SlabPoint p, SlabPoint q, SlabPoint inside)
            {
                double dx = q.X - p.X, dy = q.Y - p.Y;
                double length = Math.Sqrt(dx*dx + dy*dy);
                if (length <= Eps) return false;
                dx /= length;
                dy /= length;
                double Distance(SlabPoint v) => dx*(v.Y-p.Y) - dy*(v.X-p.X);
                double height = Distance(inside);
                if (Math.Abs(height) <= Eps) return false;
                double sign = Math.Sign(height);
                double da = sign*Distance(b.A), db = sign*Distance(b.B), dc = sign*Distance(b.C);
                double max = Math.Max(da, Math.Max(db, dc));
                if (max > Eps) return true;
                if (max < -Eps) return false;
                double left = length, right = 0;
                void Project(SlabPoint v, double distance)
                {
                    if (distance < -Eps) return;
                    double t = dx*(v.X-p.X) + dy*(v.Y-p.Y);
                    left = Math.Min(left, t);
                    right = Math.Max(right, t);
                }
                Project(b.A, da);
                Project(b.B, db);
                Project(b.C, dc);
                return right - left > Eps;
            }
        }

        public static SlabFeMesh BuildMesh(IReadOnlyList<SlabRegion> parts, double step, int limit,
            IList<SlabSupportWall> walls = null, IList<SlabColumn> columns = null)
        {
            var faces = new List<SlabTriangle2>();
            var openings = new PlateOpenings();
            foreach (var part in parts)
            {
                part.NodeIndices.Clear();
                faces.AddRange(part.FaceTriangles);
                openings.Loops.AddRange(part.Openings.Loops);
                openings.Cuts.AddRange(part.Openings.Cuts);
                openings.Ids.UnionWith(part.Openings.Ids);
                openings.BoxIds.UnionWith(part.Openings.BoxIds);
            }
            // Если в вырезе одного Floor лежит другой, его материал остаётся в пластине.
            if (parts.Count > 1) openings.Filled = (x, y) => parts.Any(p => p.Contains(x, y));
            var mesh = PlateGrid.BuildMeshFromTriangles(faces, parts.Min(p => p.MinX), parts.Max(p => p.MaxX),
                parts.Min(p => p.MinY), parts.Max(p => p.MaxY), parts.Sum(p => p.AreaMm2),
                step, limit, parts[0].TopZmm, "плиты", openings);

            // Для локального подбора опор сохраняем оба набора узлов на общем шве.
            foreach (var element in mesh.Elements)
            {
                var corner = mesh.Nodes[element.Nodes[0]];
                double x = mesh.MinX + (corner.I + 0.5) * mesh.DxMm;
                double y = mesh.MinY + (corner.J + 0.5) * mesh.DyMm;
                foreach (var part in parts)
                    if (part.Contains(x, y)) part.NodeIndices.UnionWith(element.Nodes);
            }
            for (int i = 0; i < parts.Count; i++)
                if (parts[i].NodeIndices.Count == 0)
                    throw new InvalidOperationException("Плита № " + (i+1) +
                        " не попала в общую сетку. Уменьшите шаг или проверьте проёмы.");
            SlabMeshFit.Apply(mesh, parts, walls, columns);
            return mesh;
        }

        // При потерях геометрически допустимой нагрузки пробуем более мелкие сетки.
        // Решаем СЛАУ только для выбранной сетки, восстанавливаем и привязку плит к узлам.
        internal static SlabFeMesh BuildBalanced(IReadOnlyList<SlabRegion> parts, double step, int limit,
            IList<SlabSupportWall> walls, IList<SlabColumn> columns, Func<SlabFeMesh,SlabGridLoads> evaluate,
            out SlabGridLoads loads)
        {
            var best = BuildMesh(parts,step,limit,walls,columns);
            loads = evaluate?.Invoke(best);
            if (loads == null || loads.MissingKn <= 1e-6) return best;
            var saved = parts.Select(p=>p.NodeIndices.ToArray()).ToArray();
            double h=best.CharacteristicSizeMm;
            int original=best.Elements.Count, attempts=0;
            foreach(double ratio in new[]{0.75,0.60,0.50})
            {
                double target=Math.Max(50,25*Math.Round(h*ratio/25));
                if (target >= best.CharacteristicSizeMm-0.01) continue;
                attempts++;
                SlabFeMesh candidate;
                try { candidate=BuildMesh(parts,target,4*limit,walls,columns); }
                catch (InvalidOperationException) { continue; }
                if (candidate.Elements.Count<=best.Elements.Count || !SlabSupportBuilder.IsConnected(candidate)) continue;
                var trial=evaluate(candidate);
                if (trial.MissingKn >= loads.MissingKn-1e-8) continue;
                best=candidate;
                loads=trial;
                saved=parts.Select(p=>p.NodeIndices.ToArray()).ToArray();
                if (loads.MissingKn <= 1e-6) break;
            }
            for (int i=0;i<parts.Count;i++)
            {
                parts[i].NodeIndices.Clear();
                parts[i].NodeIndices.UnionWith(saved[i]);
            }
            best.OpeningInfo += $"\nПроверка передачи нагрузки · уточнений {attempts} · КЭ {original} → {best.Elements.Count}.";
            return best;
        }

        // Вертикальная опора по сечению колонны. Для малых сечений берём узел
        // только из ячейки, которую действительно пересекает опора.
        public static void AddColumns(SlabFeMesh mesh, SlabSupportSet supports, IList<SlabColumn> columns)
        {
            if (columns == null) return;
            foreach (var column in columns)
            {
                var region = column.Region;
                var section = column.Section;
                if (section.Count == 0 || !Intersects(region.FaceTriangles, section)) continue;
                bool found = false;
                foreach (int n in region.NodeIndices)
                {
                    var node = mesh.Nodes[n];
                    if (!PlateGrid.IsInsideFace(section, node.X, node.Y) ||
                        region.Openings.Cuts.Any(c => PlateGrid.IsInsideFace(c, node.X, node.Y))) continue;
                    supports.Hinged[n] = true;
                    found = true;
                }
                if (!found)
                {
                    int closest = ClosestContactNode(mesh, region, section);
                    if (closest < 0) continue;
                    supports.Hinged[closest] = true;
                    supports.SnappedColumns.Add(column.Id);
                }
                supports.ColumnIds.Add(column.Id);
            }
        }

        private static int ClosestContactNode(SlabFeMesh mesh, SlabRegion region, List<SlabTriangle2> section)
        {
            var points = section.SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
            double left = points.Min(p => p.X), right = points.Max(p => p.X);
            double bottom = points.Min(p => p.Y), top = points.Max(p => p.Y);
            double cx = (left + right) / 2, cy = (bottom + top) / 2;
            double best = double.MaxValue;
            int nearest = -1;
            foreach (var element in mesh.Elements)
            {
                var nodes = element.Nodes;
                double minX = double.MaxValue, minY = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue;
                foreach (int n in nodes)
                {
                    var v = mesh.Nodes[n];
                    minX = Math.Min(minX, v.X);
                    maxX = Math.Max(maxX, v.X);
                    minY = Math.Min(minY, v.Y);
                    maxY = Math.Max(maxY, v.Y);
                }
                if (minX > right || maxX < left || minY > top || maxY < bottom ||
                    !nodes.All(region.NodeIndices.Contains)) continue;
                SlabPoint Point(int k) => new SlabPoint(mesh.Nodes[nodes[k]].X, mesh.Nodes[nodes[k]].Y);
                var cell = new List<SlabTriangle2>
                {
                    new SlabTriangle2 { A = Point(0), B = Point(1), C = Point(2) },
                    new SlabTriangle2 { A = Point(0), B = Point(2), C = Point(3) }
                };
                if (!Intersects(cell, section)) continue;
                foreach (int n in nodes)
                {
                    double dx = mesh.Nodes[n].X - cx, dy = mesh.Nodes[n].Y - cy;
                    double distance = dx*dx + dy*dy;
                    if (distance >= best) continue;
                    best = distance;
                    nearest = n;
                }
            }
            return nearest;
        }
    }
}
