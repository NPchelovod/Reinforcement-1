using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Reinforcement
{
    internal static class PlateChecks
    {
        private static void Check(bool ok, string name)
        {
            if (!ok) throw new Exception(name);
            Console.WriteLine("OK  " + name);
        }

        private static SlabFeMesh Square(int n, bool opening = false)
        {
            var m = new SlabFeMesh { DxMm = 6000.0/n, DyMm = 6000.0/n, MaxX = 6000, MaxY = 6000 };
            for (int y = 0; y <= n; y++)
                for (int x = 0; x <= n; x++)
                    m.Nodes.Add(new SlabFeNode { Index = m.Nodes.Count, X = x*m.DxMm, Y = y*m.DyMm });
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    if (opening && x == n/2 && y == n/2) continue;
                    int k = y*(n+1)+x;
                    m.Elements.Add(new SlabFeQuad { Index = m.Elements.Count, Nodes = new[] { k,k+1,k+n+2,k+n+1 } });
                }
            return m;
        }

        private static SlabArmResult Solve(SlabFeMesh mesh, SlabArmOptions options,
            SlabPointLoad[] points = null, double[] loads = null, double[] wallForces = null)
        {
            var supports = SlabSupportBuilder.Build(mesh, options.SupportMode, null, 0);
            return SlabPlateSolver.Solve(mesh, supports, options, SlabMaterialTable.Get("B25"),
                SlabRebarTable.Get("A500C"), loads, points, wallForces);
        }

        private static void Lengths()
        {
            var input = new RebarAnchorageInput
            {
                Mode = RebarAnchorageMode.Anchorage, RsMpa = 435, RbtMpa = 1.05, DiameterMm = 8,
                Alpha = 1.0, Eta1 = 2.5, Kisp = 0.2
            };
            Check(RebarAnchorageCalculator.Calculate(input).LengthMm == 200, "anchor minimum");
            input.Mode = RebarAnchorageMode.Lap;
            input.Alpha = 1.2;
            Check(RebarAnchorageCalculator.Calculate(input).LengthMm == 250, "lap minimum");
            double Lap(double d, double share) =>
                RebarAnchorageCalculator.TensionLap(d,435,1.05,RebarSurfaceType.HotRolled,share);
            Check(Math.Ceiling(Lap(16,50)) == 796 && Math.Ceiling(Lap(16,100)) == 1326, "splice share");
            Check(Math.Abs(Lap(16,75) - (Lap(16,50)+Lap(16,100))/2) < 1e-7, "alpha interpolation");
            Check(Math.Abs(Lap(36,50)/Lap(16,50)-2.5) < 1e-8, "eta2");
        }

        private static void Openings()
        {
            var a = new SlabPoint(0,0);
            var b = new SlabPoint(4000,0);
            var c = new SlabPoint(4000,4000);
            var d = new SlabPoint(0,4000);
            var face = new List<SlabTriangle2> {
                new SlabTriangle2 { A = a, B = b, C = c }, new SlabTriangle2 { A = a, B = c, C = d } };
            var op = new PlateOpenings();
            SlabFeMesh Build() => PlateGrid.BuildMeshFromTriangles(face,0,4000,0,4000,16e6,400,3000,0,"test",op);
            Check(Build().Elements.Count == 100, "grid");
            op.Loops.Add(new List<SlabPoint> { new SlabPoint(1350,1300),new SlabPoint(2650,1300),
                new SlabPoint(2650,2700),new SlabPoint(1350,2700) });
            var fitted = Build();
            double total = 0;
            for (int i = 0; i < fitted.Elements.Count; i++) total += fitted.Area(i);
            Check(Math.Abs(total - (16e6-1300*1400)) < 0.01, "fitted area");
            Check(fitted.Nodes.Exists(v => v.Moved && v.X == 1350 && v.Y == 1300), "corner fit");
            var fix = SlabSupportBuilder.Build(fitted, SlabSupportMode.HingedContour,null,0);
            var answer = SlabPlateSolver.Solve(fitted,fix,new SlabArmOptions(),null,null);
            Check(answer.Success, "fitted solve");
            double imbalance = 0;
            foreach (var aNode in fitted.Nodes)
            {
                var mirror = fitted.Nodes.Find(v => v.I == 10-aNode.I && v.J == aNode.J);
                imbalance = Math.Max(imbalance,Math.Abs(answer.W[aNode.Index]-answer.W[mirror.Index]));
            }
            Check(imbalance < 1e-7, "fitted symmetry");
            // Поворот опорной плоскости должен давать нулевую энергию даже у трапеций.
            var stiffness = typeof(SlabPlateSolver).GetMethod("BuildElementStiffness",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var bend = new double[,] { { 1,0,0 },{ 0,1,0 },{ 0,0,1 } };
            var shear = new double[,] { { 1,0 },{ 0,1 } };
            double sum = 0, torque = 0, rigidResidual = 0;
            foreach (var quad in fitted.Elements)
            {
                var nodes = Array.ConvertAll(quad.Nodes,i => fitted.Nodes[i]);
                var force = new double[4];
                var matrix = (double[])stiffness.Invoke(null,new object[] { nodes,bend,shear,force,10.0,null,fitted });
                var u = new double[12];
                for (int k = 0; k < 4; k++)
                {
                    u[3*k] = 1 + nodes[k].X*0.1 - nodes[k].Y*0.2;
                    u[3*k+1] = -0.1;
                    u[3*k+2] = 0.2;
                    sum += force[k];
                    torque += force[k]*(nodes[k].Y-2000);
                }
                for (int k = 0; k < 12; k++)
                {
                    double residual = 0;
                    for (int j = 0; j < 12; j++) residual += matrix[12*k+j]*u[j];
                    rigidResidual = Math.Max(rigidResidual, Math.Abs(residual));
                }
            }
            Check(rigidResidual < 1e-7, "distorted element rigid rotation");
            Check(Math.Abs(sum-total*0.01) < 1e-6 && Math.Abs(torque) < 1e-5, "load resultant and moment");
            op.Loops.Clear();
            op.Loops.Add(new List<SlabPoint> { new SlabPoint(810,810), new SlabPoint(890,810),
                new SlabPoint(890,890), new SlabPoint(810,890) });
            Check(Build().Elements.Count == 99 && Build().SmallOpenings == 1, "subcell native opening");
            var cut = new List<SlabTriangle2> {
                new SlabTriangle2 { A = new SlabPoint(1600,1600), B = new SlabPoint(2400,1600), C = new SlabPoint(2400,2400) },
                new SlabTriangle2 { A = new SlabPoint(1600,1600), B = new SlabPoint(2400,2400), C = new SlabPoint(1600,2400) } };
            op.Cuts.Add(cut);
            op.Cuts.Add(cut);
            Check(Build().Elements.Count == 95 && op.Contains(1800,1800) && !op.Contains(2600,1800), "overlapping cubes and pile exclusion");
            op.Cuts.Add(new List<SlabTriangle2> { new SlabTriangle2 { A = new SlabPoint(3100,3100),
                B = new SlabPoint(3180,3100), C = new SlabPoint(3180,3180) } });
            var mesh = Build();
            Check(mesh.Elements.Count == 94 && mesh.SmallOpenings == 2, "subcell cube");
            var support = SlabSupportBuilder.Build(mesh,SlabSupportMode.FixedContour,null,0);
            Check(support.RigidNodeCount == 40, "opening rims not fixed");
            var r = SlabPlateSolver.Solve(mesh,support,new SlabArmOptions(),null,null);
            Check(r.Success, "perforated plate " + r.Message);
        }

        private static SlabRegion Rect(double x, double y, double width, double height, double z = 0)
        {
            var r = new SlabRegion { MinX = x, MinY = y, MaxX = x + width, MaxY = y + height,
                AreaMm2 = width * height, TopZmm = z };
            var a = new SlabPoint(x,y);
            var b = new SlabPoint(x+width,y);
            var c = new SlabPoint(x+width,y+height);
            var d = new SlabPoint(x,y+height);
            r.FaceTriangles.Add(new SlabTriangle2 { A=a, B=b, C=c });
            r.FaceTriangles.Add(new SlabTriangle2 { A=a, B=c, C=d });
            return r;
        }

        private static void SpringChecks()
        {
            var m=Square(6);
            var sp=SlabSupportBuilder.Build(m,SlabSupportMode.HingedContour,null,0);
            var options=new SlabArmOptions{IncludeSelfWeight=false,LoadKnPerM2=10};
            var zero=SlabPlateSolver.Solve(m,sp,options,null,null);
            var loads=new double[m.Nodes.Count];
            sp.SpringNmm=sp.Hinged.Select(v=>v ? 50000.0 : 0).ToArray();
            var soft=SlabPlateSolver.Solve(m,sp,options,null,null,uniformReactionsKn:loads);
            Check(soft.Success && Math.Abs(loads.Sum()-360)<1e-5 &&
                soft.MaxDeflectionMm>zero.MaxDeflectionMm,"spring force equilibrium");
            Check(Math.Abs(m.Nodes.Sum(p=>p.X*loads[p.Index])-1080000)<0.01 &&
                soft.W.All(PlateSection.Finite),"spring reaction symmetry");
            sp.SpringNmm=sp.Hinged.Select(v=>v ? 5e11 : 0).ToArray();
            var stiff=SlabPlateSolver.Solve(m,sp,options,null,null);
            Check(stiff.Success && Math.Abs(stiff.MaxDeflectionMm-zero.MaxDeflectionMm)<1e-5,"spring rigid limit");
            sp.SpringNmm[0]=-1;
            bool invalid=false;
            try { SlabPlateSolver.Solve(m,sp,options,null,null); } catch(ArgumentException) {invalid=true;}
            Check(invalid,"no negative spring stiffness");
        }

        private static void BoundaryLoads()
        {
            Check(new SlabArmOptions().BackgroundSpacingMm==0, "background disabled by default");
            var floor=Rect(0,0,5000,4730);
            var step=Rect(4000,4730,1000,270);
            var parts=new[]{floor,step};
            var wall=new SlabSupportWall { RegionNodes=floor.NodeIndices, WidthMm=200,
                Polyline=new List<SlabPoint>{new SlabPoint(2110,1200),new SlabPoint(2110,3200)} };
            var col=new SlabColumn { Region=floor, Section=Rect(3010,2020,200,200).FaceTriangles };
            var m=SlabAssembly.BuildMesh(parts,500,3000,new[]{wall},new[]{col});
            Check(m.Nodes.Any(n=>Math.Abs(n.X-2110)<1e-6 && n.Y==2000) &&
                m.Nodes.Any(n=>Math.Abs(n.X-3110)+Math.Abs(n.Y-2120)<1e-6), "wall axis and column centre");
            Check(m.Nodes.Any(n=>Math.Abs(n.Y-4730)<0.01 && n.X==2000) &&
                m.Elements.All(e=>m.Area(e.Index)>0),"exterior fit and positive cells");
            var trace=new SlabWallTrace();
            var f=new double[m.Nodes.Count];
            double length=SlabLineLoad.ApplyToSlab(m,new[]{new SlabPoint(500,4605),new SlabPoint(3500,4605)},2,f,parts,trace);
            Check(Math.Abs(length-3)<1e-7 && Math.Abs(f.Sum()-6)<1e-7 &&
                Math.Abs(m.Nodes.Sum(p=>f[p.Index]*p.X)-12000)<1e-3 &&
                Math.Abs(m.Nodes.Sum(p=>f[p.Index]*p.Y)-27630)<1e-3,"ledge at 125 mm, force and moments");
            var ring=Rect(0,0,5000,5000);
            ring.Openings.Loops.Add(new List<SlabPoint>{new SlabPoint(2000,2000),new SlabPoint(3000,2000),
                new SlabPoint(3000,3000),new SlabPoint(2000,3000)});
            var r=SlabAssembly.BuildMesh(new[]{ring},500,3000);
            var g=new double[r.Nodes.Count];
            var gap=new SlabWallTrace();
            length=SlabLineLoad.ApplyToSlab(r,new[]{new SlabPoint(-500,2500),new SlabPoint(5500,2500)},4,g,new[]{ring,ring},gap);
            Check(Math.Abs(length-4)<1e-7 && Math.Abs(g.Sum()-16)<1e-7 && gap.Paths.Count==2 &&
                Math.Abs(gap.OnSlabM-4)<1e-7,"physical opening, outside and duplicate faces");
            // Граница фактического отверстия лежит внутри вырезанной ячейки.
            var reduced=Square(6,true);
            var slab=Rect(0,0,6000,6000);
            slab.NodeIndices.UnionWith(reduced.Nodes.Select(n=>n.Index));
            slab.Openings.Loops.Add(new List<SlabPoint>{new SlabPoint(3400,3400),new SlabPoint(3600,3400),
                new SlabPoint(3600,3600),new SlabPoint(3400,3600)});
            var v=new double[reduced.Nodes.Count];
            var path=new SlabWallTrace();
            length=SlabLineLoad.ApplyToSlab(reduced,new[]{new SlabPoint(3200,3100),new SlabPoint(3800,3100)},
                5,v,new[]{slab},path);
            Check(Math.Abs(length-0.6)<1e-9 && Math.Abs(path.TransferredM-0.6)<1e-9 &&
                v.All(value=>value>=0) && Math.Abs(v.Sum()-3)<1e-8 &&
                Math.Abs(reduced.Nodes.Sum(p=>v[p.Index]*p.X)-10500)<1e-5 &&
                Math.Abs(reduced.Nodes.Sum(p=>v[p.Index]*p.Y)-9300)<1e-5, "local load transfer preserves resultant and moments");
            var outside=new SlabWallTrace();
            length=SlabLineLoad.ApplyToSlab(reduced,new[]{new SlabPoint(3420,3500),new SlabPoint(3580,3500)},
                5,v,new[]{slab},outside);
            Check(length==0 && outside.OnSlabM==0 && outside.Paths.Count==0, "no transfer across physical void");
            int passes=0;
            var best=SlabAssembly.BuildBalanced(parts,500,3000,null,null,mesh=>
                new SlabGridLoads{Forces=new double[mesh.Nodes.Count],MissingKn=++passes==2?1:2},out var loads);
            Check(passes==4 && loads.MissingKn==1 && best.Nodes.Count==loads.Forces.Length &&
                parts.SelectMany(p=>p.NodeIndices).Distinct().Count()==best.Nodes.Count &&
                parts.SelectMany(p=>p.NodeIndices).All(i=>i<best.Nodes.Count),"restore best mesh and regions");
        }

        private static void Assemblies()
        {
            var a = Rect(0,0,2000,6000);
            var b = Rect(2000,0,2000,6000,60);
            var c = Rect(4000,0,2000,6000,-30);
            var group = SlabAssembly.Connected(a, part => new[] { c, a, b, Rect(0,0,6000,6000,3000) });
            Check(group.Count == 3 && group[2] == c, "connected chain with offsets, other storey excluded");
            Check(!SlabAssembly.Touches(a,Rect(2000,6000,200,300)) &&
                !SlabAssembly.Touches(a,Rect(2001,0,2000,6000)) &&
                !SlabAssembly.Touches(a,Rect(0,0,2000,6000,200)), "corner, gap and stacked layer excluded");
            Check(SlabAssembly.Touches(a,Rect(2000,2500,2000,1000)), "partial edge");
            var cut = Rect(0,0,2000,6000);
            cut.FaceTriangles.RemoveAt(1);
            Check(!SlabAssembly.Touches(cut, Rect(5,5000,300,300)), "bounding boxes alone are not contact");
            var otherHalf = Rect(0,0,2000,6000);
            otherHalf.FaceTriangles.RemoveAt(0);
            Check(SlabAssembly.Touches(cut,otherHalf), "diagonal shared edge");
            var high = Rect(2000,0,2000,6000,100);
            high.SupportZmm = 10;
            Check(!SlabAssembly.Touches(a,high), "actual underside above adjacent slab");
            var mesh = SlabAssembly.BuildMesh(group,250,3000);
            Check(mesh.Elements.Count == 576 && mesh.Nodes.Count == 625 &&
                SlabSupportBuilder.IsConnected(mesh), "one grid and shared nodes");
            var opt = new SlabArmOptions { SupportMode = SlabSupportMode.HingedContour, IncludeSelfWeight = false };
            var whole = Solve(Square(24), opt);
            var joined = Solve(mesh,opt);
            Check(joined.Success && Math.Abs(joined.MaxDeflectionMm-whole.MaxDeflectionMm)<1e-7 &&
                Math.Abs(joined.MaxMx-whole.MaxMx)<1e-6, "identical response to one continuous slab");
            var overlap = SlabAssembly.BuildMesh(new[] {a,Rect(1500,0,2500,6000)},250,3000);
            Check(overlap.Elements.Count == 384, "overlap loaded once");

            var rim = Rect(0,0,2000,2000);
            rim.Openings.Loops.Add(new List<SlabPoint> { new SlabPoint(500,500), new SlabPoint(1500,500),
                new SlabPoint(1500,1500), new SlabPoint(500,1500) });
            var infill = SlabAssembly.BuildMesh(new[] {rim,Rect(500,500,1000,1000)},250,3000);
            Check(infill.Elements.Count == 64, "neighbour fills inner contour");
            c.Openings.Cuts.Add(Rect(4500,2500,1000,1000).FaceTriangles);
            c.Openings.Ids.Add(123);
            mesh = SlabAssembly.BuildMesh(group,250,3000);
            Check(mesh.Elements.Count == 560 && mesh.OpeningInfo.Contains("123"), "opening in neighbour");
            var columns = new List<SlabColumn>();
            void Column(long id, SlabRegion part, double x, double y) =>
                columns.Add(new SlabColumn { Id=id, Region=part, Section=Rect(x-60,y-60,120,120).FaceTriangles });
            Column(1,a,500,500);
            Column(2,a,500,5500);
            Column(3,c,5500,500);
            Column(4,c,5500,5500);
            Column(5,c,5000,3000);
            Column(6,a,3500,3000);
            Column(7,b,3110,3110);
            var fix = SlabSupportBuilder.Build(mesh,SlabSupportMode.Walls,null,125,columns);
            Check(fix.IsStable && fix.ColumnIds.SetEquals(new long[] {1,2,3,4,7}) &&
                fix.HingedNodeCount == 5 && fix.SnappedColumns.SetEquals(new long[] {7}),
                "columns only, opening, outside and subcell support");
            var frozen = SlabSupportBuilder.Build(mesh,SlabSupportMode.FixedContour,null,125,columns);
            Check(frozen.ColumnIds.Count == 0, "contour mode ignores columns");
            var result = SlabPlateSolver.Solve(mesh,fix,new SlabArmOptions { LoadKnPerM2 = 1,
                IncludeSelfWeight = false },null,null);
            Check(result.Success && result.MaxDeflectionMm > 0, "solve on columns only " + result.Message);
            foreach (var node in mesh.Nodes)
                if (fix.Hinged[node.Index] && result.W[node.Index] != 0) throw new Exception("support displacement");
            var wall = new SlabSupportWall { IsRigid = true, RegionNodes = a.NodeIndices,
                Polyline = new List<SlabPoint> { new SlabPoint(0,500), new SlabPoint(6000,500) } };
            var mixed = SlabSupportBuilder.Build(mesh,SlabSupportMode.Walls,new[] {wall},0,columns);
            Check(mixed.RigidNodeCount == 9 && mixed.HingedNodeCount == 4, "local wall and rigid priority");
        }

        private static void LapZones()
        {
            // Шаг КЭ 500 мм, Ø12 нужен в двух ячейках. Длина стыка округляется до 600 мм.
            var mesh = Square(12);
            int count = mesh.Elements.Count;
            double[] Area() => Enumerable.Repeat(240.0, count).ToArray();
            var result = new SlabArmResult
            {
                Mesh = mesh, ElementCount = count, AsXBottom = Area(), AsXTop = Area(),
                AsYBottom = Area(), AsYTop = Area()
            };
            var lap = new SlabLapSettings
            {
                UseLap = true, RsMpa = 416.5, RbtMpa = 1, Surface = RebarSurfaceType.HotRolled, Percent = 50
            };
            Check(lap.LengthMm(12) == 600, "600 mm lap");
            int start = 5*12 + 5;
            result.AsXBottom[start] = result.AsXBottom[start+1] = 550;
            var x = PlateRebarLayout.DisplayField(result, "AsXBottom", lap, null);
            double Length(SlabField field, int row)
            {
                double length = 0;
                for (int i = row*12; i < (row+1)*12; i++)
                    foreach (var patch in PlatePatch.ForCell(mesh,field,i,field.Band(i)))
                        if (patch.Band == 1) length += patch.Corners[1].X - patch.Corners[0].X;
                return length;
            }
            Check(Math.Abs(Length(x,5)-2200) < 1e-6 && Length(x,4) == 0, "X: 600 + 1000 + 600 mm");
            Check(x.Band(start-2) == 0 && x.Band(start-1) == 1 && x.SplitCells.Count == 2,
                "partial cells and labels at centres");
            var plain = PlateRebarLayout.DisplayField(result, "AsXBottom", null, null);
            Check(plain.BandAreasMm2[1] == 500000 && plain.BandAreasMm2.Sum() == 36000000,
                "area by diameter before lap");
            Check(Math.Abs(x.BandAreasMm2[1] - 1100000) < 1e-6 &&
                Math.Abs(x.BandAreasMm2[0] - 34900000) < 1e-6, "lap area includes partial cells");
            var unchanged = SlabFieldFactory.Create(result, "AsXBottom");
            Check(result.AsXBottom[start-1] == 240 && unchanged.Values[start-1] == 2.4 &&
                !unchanged.Discrete, "lap off and original demand");
            result.AsYTop[start-13] = 550;
            var y = PlateRebarLayout.DisplayField(result,"AsYTop",lap,null);
            Check(y.Band(start-1) == 1 && y.Band(start-12) == 0 && y.Band(start-25) == 1, "Y top only");
            var envelope = PlateRebarLayout.DisplayField(result,"As200",lap,null);
            Check(envelope.Band(start-25) == 1 && envelope.Band(start+2) == 1 &&
                envelope.Band(start+12) == 0, "envelope after independent layer extension");
            Check(Math.Abs(envelope.BandAreasMm2.Sum() - 36000000) < 1e-6,
                "envelope intersections counted once");
            result.AsXBottom[start+4] = 550;
            var merged = PlateRebarLayout.DisplayField(result,"AsXBottom",lap,"s200d8,s200d12");
            Check(Math.Abs(Length(merged,5)-3700) < 1e-6, "merged laps without repeated extension");
            result.AsXBottom[start+4] = 800;
            var larger = PlateRebarLayout.DisplayField(result,"AsXBottom",lap,"s200d8,s200d12,s200d16");
            Check(larger.Band(start+3) == 2 && larger.Band(start+2) == 2 && larger.Band(start+1) == 1, "larger bar takes priority");
            result.Mesh = Square(12,true);
            result.ElementCount--;
            result.AsXBottom = Enumerable.Repeat(240.0,count-1).ToArray();
            int left = 6*12+5;
            result.AsXBottom[left] = 550;
            var hole = PlateRebarLayout.DisplayField(result,"AsXBottom",lap,null);
            Check(hole.Band(left-1) == 1 && hole.Band(left+1) == 0 &&
                !hole.SplitCells.ContainsKey(left+1), "extension stops at opening");
            Check(Math.Abs(hole.BandAreasMm2.Sum() - 35750000) < 1e-6, "opening excluded from total area");

            result.Mesh.Nodes[0].X = 100;
            result.AsXBottom[0] = 750;
            var custom = PlateRebarLayout.DisplayField(result, "AsXBottom", null, "s200d8,s200d10,s200d12");
            Check(custom.BandAreasMm2[1] == 0 && custom.BandAreasMm2[3] == 225000 &&
                custom.BandAreasMm2.Sum() == 35725000, "distorted cell, unused band and overflow");
        }

        private static void PressureUnits()
        {
            double q = PlatePressure.ToKpa(0.312, true);
            Check(Math.Abs(q - 3.0596748) < 1e-10 && PlatePressure.ToKpa(q, false) == q, "pressure conversion");
            Check(Math.Abs(PlatePressure.FromKpa(q, true) - 0.312) < 1e-12 &&
                PlatePressure.FromKpa(q, false) == q, "pressure display");
            var options = new SlabArmOptions { ThicknessMm = 200, LoadKnPerM2 = q,
                IncludeSelfWeight = true, SupportMode = SlabSupportMode.HingedContour };
            var result = Solve(Square(6), options);
            Check(result.Success && Math.Abs(result.QTotalKnPerM2 - 8.0596748) < 1e-10,
                "self-weight added once after pressure conversion");
            options.IncludeSelfWeight = false;
            options.LoadKnPerM2 = 8.0596748;
            var total = Solve(Square(6), options);
            Check(total.Success && Math.Abs(total.MaxMx - result.MaxMx) < 1e-7 &&
                Math.Abs(total.MaxMy - result.MaxMy) < 1e-7, "equivalent input gives same bending moments");
        }

        private static void ReferenceLoads()
        {
            double floor = LoadReference.Layer(50, 1800);
            double live = LoadReference.Surface(150);
            Check(Math.Abs((floor + live) * 1.3 - 3.0596748) < 1e-10, "apartment loads");
            double line = LoadReference.PartitionLine(120, 1800, 2.8);
            Check(Math.Abs(line - 5.93106192) < 1e-8 &&
                Math.Abs(LoadReference.Spread(line, 10, 100) - line / 10) < 1e-10, "partition load");
            bool rejected = false;
            try { LoadReference.Spread(line, 10, 0); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            Check(rejected, "partition requires positive area");
            Check(LoadReference.SolverWeight(200) == 5, "solver weight for reference");
        }

        private static void LineLoads()
        {
            var mesh = Square(6);
            var forces = new double[mesh.Nodes.Count];
            var axis = new[] { new SlabPoint(-1000, 3000), new SlabPoint(7000, 3000) };
            var trace = new SlabWallTrace { KnPerM = 2 };
            double m = SlabLineLoad.Apply(mesh, axis, 2, forces, trace: trace);
            Check(trace.Paths.Count == 1 && trace.Paths[0].Count == 2 &&
                Math.Abs(trace.Paths[0][0].X) < 1e-6 && Math.Abs(trace.Paths[0][1].X - 6000) < 1e-6,
                "one visible span across shared edges");
            Check(Math.Abs(trace.TonnesPerM * 9.80665 - 2) < 1e-10, "wall label in tonnes per metre");
            Check(Math.Abs(m - 6) < 1e-9 && Math.Abs(forces.Sum() - 12) < 1e-9 &&
                Math.Abs(forces[24] - 2) < 1e-9 && Math.Abs(forces[21] - 1) < 1e-9, "shared edge and clipped ends");
            var filter = new double[forces.Length];
            SlabLineLoad.Apply(mesh, axis, 2, filter, n => mesh.Nodes[n[0]].X < 3000);
            Check(Math.Abs(filter.Sum() - 6) < 1e-9, "wall over matching slab regions only");
            var hole = Square(6, true);
            var partial = new double[forces.Length];
            var gap = new SlabWallTrace();
            SlabLineLoad.Apply(hole, new[] { new SlabPoint(3500, 6000), new SlabPoint(3500, 0) }, 4, partial, trace: gap);
            Check(gap.Paths.Count == 2 && gap.Paths.All(p => p.Count == 2) &&
                Math.Abs(gap.Paths[0][1].Y - 4000) < 1e-6 && Math.Abs(gap.Paths[1][0].Y - 3000) < 1e-6,
                "no visible line over opening");
            var bent = new SlabWallTrace();
            var bendForces = new double[forces.Length];
            var polyline = new[] { new SlabPoint(0,1000), new SlabPoint(2500,1000), new SlabPoint(5500,5000) };
            SlabLineLoad.Apply(mesh, polyline, 3, bendForces, trace: bent);
            Check(bent.Paths.Count == 1 && bent.Paths[0].Count == 3 && bent.Paths[0][1].X == 2500 &&
                Math.Abs(bendForces.Sum() - 22.5) < 1e-8, "visible path retains bends without changing force");
            Check(Math.Abs(partial.Sum() - 20) < 1e-8, "wall across opening");
            var skew = Square(6);
            skew.Nodes[24].X += 150;
            skew.Nodes[24].Y += 220;
            var diagonal = new double[forces.Length];
            var path = new[] { new SlabPoint(500,1000), new SlabPoint(4500,4000) };
            SlabLineLoad.Apply(skew, path, 3, diagonal);
            Check(Math.Abs(diagonal.Sum() - 15) < 1e-8 &&
                Math.Abs(skew.Nodes.Sum(n => n.X * diagonal[n.Index]) - 37500) < 1e-4 &&
                Math.Abs(skew.Nodes.Sum(n => n.Y * diagonal[n.Index]) - 37500) < 1e-4, "line resultant and moments on distorted grid");
            var options = new SlabArmOptions { SupportMode = SlabSupportMode.HingedContour,
                LoadKnPerM2 = 0, IncludeSelfWeight = false };
            var line = Solve(mesh, options, wallForces: forces);
            var points = Solve(mesh, options, Enumerable.Range(1,5).Select(i =>
                new SlabPointLoad { XMm = i*1000, YMm = 3000, LoadKn = 2 }).ToArray());
            Check(line.Success && points.Success && line.MaxDeflectionMm > 0 &&
                Math.Abs(line.MaxDeflectionMm - points.MaxDeflectionMm) < 1e-8, "line vs equivalent nodal forces");
            options.LoadKnPerM2 = 1;
            var sum = Solve(mesh, options, wallForces: forces);
            var baseLoad = Solve(mesh, options);
            Check(sum.Success && baseLoad.Success && sum.QTotalKnPerM2 == 1 &&
                Math.Abs(sum.Mx[14] - baseLoad.Mx[14] - line.Mx[14]) < 1e-4, "line and uniform pressure add once");
            Check(!Solve(mesh, options, wallForces: new double[1]).Success, "reject wrong nodal vector");
            var file = Path.GetTempFileName();
            try
            {
                PlateLiraExport.ExportSlab(sum, options, file);
                string[] data = File.ReadAllLines(file, System.Text.Encoding.GetEncoding(1251));
                Check(data.Contains("25 0 3 5 1 /") && data.Contains("1 16 3 1 1 /"), "LIRA nodal and uniform loads");
            }
            finally { File.Delete(file); }
        }

        private static void ContourRegions()
        {
            var m=Square(6);
            var f=new SlabField{Discrete=true,Values=new double[36]};
            var full=PlateRegions.Build(m,f).Single();
            Check(full.Loops.Single().Length==4 && full.Parts.Count==36,"36 cells into a single rectangle");
            f.Values[10]=1;
            var ring=PlateRegions.Build(m,f).ToList();
            Check(ring.Count==2 && ring.Single(p=>p.Band==0).Loops.Count==2,"inner loop for another colour");
            var hole=Square(6,true);
            var f2=new SlabField{Discrete=true,Values=new double[35]};
            var area=PlateRegions.Build(hole,f2).Single();
            Check(area.Loops.Count==2 && Math.Abs(area.Loops.Sum(PlateRegions.SignedArea)-35e6)<.01,"opening retained");
            var label=area.LabelPoint(3.5);
            Check(label.X<3000 || label.Y<3000 || label.X>4000 || label.Y>4000,"label outside opening");
            var numeric=new SlabField{ScaleMin=-100,ScaleMax=100,Values=Enumerable.Repeat(-1.0,36).ToArray()};
            numeric.Values[25]=-9;
            Check(PlateRegions.Build(m,numeric).Single().LabelValue==-9,"signed peak per region");
            m=Square(2);
            f=new SlabField{Discrete=true,Values=new double[]{0,1,1,0}};
            Check(PlateRegions.Build(m,f).Count()==4,"corner contact stays separate");
            f.Values[1]=0;
            m.Nodes[4].Moved=true;m.Nodes[4].X=3220;
            var shape=PlateRegions.Build(m,f).Single(p=>p.Band==0);
            Check(shape.Loops[0].Length==6 && Math.Abs(shape.Loops.Sum(PlateRegions.SignedArea)-shape.Parts.Sum(p=>p.AreaMm2))<.01,"concave outline with moved node");
            m=Square(2);
            PlatePatch Strip(double lo,double hi,int band) => new PlatePatch{Band=band,Corners=new[]{
                new SlabPoint(0,lo),new SlabPoint(3000,lo),new SlabPoint(3000,hi),new SlabPoint(0,hi)}};
            f=new SlabField{Discrete=true,Values=new double[4],
                SplitCells=new Dictionary<int,List<PlatePatch>>{[0]=new List<PlatePatch>{Strip(0,900,1),Strip(900,3000,0)}}};
            var t=PlateRegions.Build(m,f).ToList();
            Check(t.Count==2 && Math.Abs(t.Single(p=>p.Band==0).Loops.Sum(PlateRegions.SignedArea)-33300000)<.01,"lap T junction");
            var narrow=t.Single(p=>p.Band==1);
            var where=narrow.LabelPoint(5,0,1);
            Check(narrow.LabelValue==1 && where.X<3000 && where.Y<900,"lap label takes actual part band");
            f.SplitCells[0]=new List<PlatePatch>{Strip(0,2999.7,1),Strip(2999.7,3000,0)};
            var drawn=PlateRegions.ForDrawing(m,f,.8);
            Check(drawn.Count==2 && drawn.SelectMany(g=>g.Loops).All(loop=>loop.Length>=3) &&
                Math.Abs(f.SplitCells[0][1].AreaMm2-900)<.01,"short drawing edge does not change calculated patch");
            m=Square(10);
            f=new SlabField{Discrete=true,Values=new double[100]};
            var rng=new Random(424);
            for(int j=0;j<120;j++)
            {
                for(int i=0;i<100;i++) f.Values[i]=rng.Next(5)<3?0:1;
                var regions=PlateRegions.Build(m,f).ToList();
                foreach(var reg in regions)
                {
                    var pt=reg.LabelPoint(2);
                    if(!reg.Parts.Any(p=>pt.X>=p.Corners[0].X && pt.X<=p.Corners[2].X && pt.Y>=p.Corners[0].Y && pt.Y<=p.Corners[2].Y))
                        throw new Exception("label outside region");
                }
                for(int band=0;band<2;band++)
                {
                    double expected=360000*f.Values.Count(x=>x==band);
                    double actual=regions.Where(r=>r.Band==band).SelectMany(r=>r.Loops).Sum(PlateRegions.SignedArea);
                    if(Math.Abs(actual-expected)>.001)throw new Exception("contour area mismatch");
                }
            }
            Check(true,"120 contour maps including point contacts");
        }

        private static void Diaphragm()
        {
            Check(SlabWindInput.EquivalentHeight(5,10,12)==10 &&
                SlabWindInput.EquivalentHeight(8,20,12)==20 &&
                SlabWindInput.EquivalentHeight(5,20,12)==12 &&
                SlabWindInput.EquivalentHeight(35,60,12)==35 &&
                SlabWindInput.EquivalentHeight(55,60,12)==60,"equivalent wind height");
            Check(Math.Abs(SlabWindInput.K(15,1)-.75)<1e-12 && SlabWindInput.K(5,2)==.4 &&
                SlabWindInput.K(300,0)==2.75,"wind profile k");
            bool refused=false;
            try {SlabWindInput.EquivalentHeight(-1,70,20);} catch(ArgumentException){refused=true;}
            Check(refused,"below grade");
            var m=Square(16);
            // Прикладываем растяжение к правой кромке. Левая кромка заделана в плоскости.
            // Интеграл Nx по любому вертикальному сечению должен дать 60 кН.
            var support=new SlabSupportSet { Hinged=m.Nodes.Select(p=>p.X==0).ToArray(),Rigid=new bool[m.Nodes.Count] };
            var f=SlabDiaphragm.Facade(m,0,false,0,1,60);
            var field=new SlabDiaphragm(m,support,30000*200).Solve(f,"X");
            Check(Enumerable.Range(0,16).All(x=>Math.Abs(Enumerable.Range(0,16)
                .Sum(y=>field.Nx[16*y+x]*.375)-60)<.001),"Q4 membrane equilibrium on all sections");
            var hole=Square(12,true);
            var other=SlabDiaphragm.Facade(hole,1,true,.8,.5,60);
            Check(Math.Abs(other.Sum()+60000)<1e-5 && hole.Nodes.All(p=>p.Y==0 || p.Y==6000 || other[p.Index*2+1]==0),"facade projection excludes opening");
            var walls=new[]{new SlabSupportWall{WidthMm=200,Polyline=new List<SlabPoint>{new SlabPoint(3000,0),new SlabPoint(3000,6000)}},
                new SlabSupportWall{WidthMm=200,Polyline=new List<SlabPoint>{new SlabPoint(0,3000),new SlabPoint(6000,3000)}}};
            var sp=SlabSupportBuilder.Build(m,SlabSupportMode.Walls,walls,0);
            var o=new SlabArmOptions{LoadKnPerM2=5,ThicknessMm=200,BarDiameterMm=6,BackgroundSpacingMm=200,IncludeSelfWeight=true};
            var r=SlabPlateSolver.Solve(m,sp,o,SlabMaterialTable.Get("B25"),SlabRebarTable.Get("A500C"));
            Check(r.Success && Math.Abs(r.BackgroundArea-45*Math.PI)<1e-6 && r.H0X==167 && r.H0Y==161 && r.QTotalKnPerM2==10,"background, depth and gravity");
            var mx=(double[])r.Mx.Clone();var w=(double[])r.W.Clone();
            var wind=new SlabWindInput{Manual=true,Fx=600,Fy=800,Front=.8,Back=.5};
            SlabDiaphragm.Apply(r,wind);
            Check(r.Wind.Cases.Count==4 && r.Wind.Cases.All(c=>c.Error<1e-5) &&
                r.W.SequenceEqual(w) && r.Mx.SequenceEqual(mx) && r.QTotalKnPerM2==10,"four wind directions independent of gravity");
            var increments=Enumerable.Range(0,4).SelectMany(j=>Enumerable.Range(0,r.ElementCount).Select(e=>r.Wind.Increment(r,e,j)));
            Check(increments.Min()>=0 && increments.Max()>0 && r.AsXTop.Max()==r.MaxAsXTop,"wind steel envelope");
            var csv=Path.GetTempFileName();
            try
            {
                PlateSection.Export(r,false,csv);
                Check(File.ReadAllLines(csv).All(s=>s.Split(';').Length==56),"wind export");
            }
            finally { File.Delete(csv); }
            var r2=SlabPlateSolver.Solve(m,sp,o,SlabMaterialTable.Get("B25"),SlabRebarTable.Get("A500C"));
            r2.TopZmm=30000;
            SlabDiaphragm.Apply(r2,new SlabWindInput{Height=60,Strip=3,W0=.3,Front=.8,Back=.5,Factor=1,Terrain=1,Direction=1});
            Check(r2.Wind.Cases.Count==2 && Math.Abs(r2.Wind.Cases[0].Force-.3*.975*1.3*3*6)<1e-7,"floor force from pressure");
        }

        public static void Main()
        {
            ContourRegions();
            Diaphragm();
            LineLoads();
            ReferenceLoads();
            PressureUnits();
            Assemblies();
            BoundaryLoads();
            SpringChecks();
            Openings();
            Lengths();
            LapZones();
            const double x = 35, h0 = 164;
            double moment = 14.5 * 1000 * x * (h0 - x/2);
            Check(Math.Abs(PlateSection.Required(moment,h0,14.5,435,200) - 14500*x/435) < 1e-7, "section equilibrium");
            Check(PlateSection.Required(0,h0,14.5,435,200) == 200, "minimum area");
            Check(PlateSection.DesignMoment(-6000,0,-8000,0) == 2e6 &&
                PlateSection.DesignMoment(-6000,0,8000,2) == 14e6, "twisting and signs");
            var supports = SlabSupportBuilder.Build(Square(7,true),SlabSupportMode.HingedContour,null,0);
            Check(supports.HingedNodeCount == 28 && !supports.Hinged[27], "free opening");
            var opt = new SlabArmOptions { BackgroundSpacingMm = 200, IncludeSelfWeight = false, SupportMode = SlabSupportMode.HingedContour };
            var m = Square(24);
            var r = Solve(m,opt);
            Check(r.Success, "hinged square " + r.Message);
            int center = 12*24+12;
            Console.WriteLine("w={0:F5} mm, Mx={1:F5} kNm/m",r.MaxDeflectionMm,r.Mx[center]/1000);
            // Navier, nu = 0.2. Thin plate limit. Allow transverse shear and cell-centre sampling.
            double thin = 0.00406235*0.01*Math.Pow(6000,4)/(30000*Math.Pow(200,3)/(12*0.96));
            Check(Math.Abs(r.MaxDeflectionMm/thin - 1) < 0.03, "Navier displacement");
            Check(Math.Abs(r.Mx[center]/(0.0442*0.01*6000*6000) - 1) < 0.03, "Navier moment");
            Check(Math.Abs(r.Mx[center]-r.My[center]) < 0.01 && r.AsXBottom[center] > 200 &&
                r.AsYBottom[center] > r.AsXBottom[center] && r.AsXTop[center] == 200, "faces and depths");
            opt.BackgroundSpacingMm = 0;
            var noBackground = Solve(m,opt);
            Check(noBackground.Success && noBackground.BackgroundArea == 0 &&
                noBackground.H0X == r.H0X && noBackground.H0Y == r.H0Y, "zero spacing preserves depths");
            for (int k = 0; k < 4; k++)
            {
                var key = PlateSection.Keys[k];
                var full = SlabFieldFactory.Create(r,key).Values;
                var extra = SlabFieldFactory.Create(r,"Delta"+key).Values;
                var zero = SlabFieldFactory.Create(noBackground,"Delta"+key).Values;
                Check(Enumerable.Range(0, r.ElementCount).All(i =>
                    Math.Abs(full[i]-zero[i]) < 1e-8 &&
                    Math.Abs(extra[i]-Math.Max(0,full[i]-r.BackgroundArea/100)) < 1e-8), "full and extra " + key);
            }
            opt.OuterY = true;
            var rotated = Solve(m,opt);
            Check(rotated.H0Y == 164 && rotated.H0X == 152 &&
                Math.Abs(rotated.AsYBottom[center]-r.AsXBottom[center]) < 1e-4, "layer order");
            Check(SlabFieldFactory.Create(rotated,"DeltaAsXBottom").Min == 2 &&
                SlabFieldFactory.Create(r,"DeltaAsXBottom").Values[center] == 0, "background subtraction");
            var csv = Path.GetTempFileName();
            try
            {
                PlateSection.Export(r,false,csv);
                string[] lines = File.ReadAllLines(csv);
                Check(lines.Length == 577 && lines[0].Split(';').Length == 28 && lines[1].Split(';').Length == 28, "CSV");
            }
            finally { File.Delete(csv); }
            opt.LoadKnPerM2 = 500;
            Check(!Solve(m,opt).Success, "compression limit");
            opt.LoadKnPerM2 = 0;
            var up = Solve(m,opt,new[] { new SlabPointLoad { XMm = 3000, YMm = 3000, LoadKn = -70 } });
            Console.WriteLine("pile {0} {1}", up.Message, up.Success ? up.Mx[center] : 0);
            Check(up.Success && up.Mx[center] < 0 && up.AsXTop[center] > up.AsXBottom[center], "upward pile");
            Check(!Solve(m,opt,new[] { new SlabPointLoad { XMm = -100, LoadKn = -10 } }).Success, "pile outside mesh");
            Check(!Solve(m,opt,null,new double[1]).Success, "load array length");
            opt.SupportMode = SlabSupportMode.FixedContour;
            opt.VerticalLoadKnPerM2 = 20;
            double[] lateral = new double[m.Elements.Count];
            for (int i = 0; i < lateral.Length; i++) lateral[i] = 15*(i/24+0.5)/24;
            var wall = Solve(m,opt,null,lateral);
            Check(wall.Success && wall.MaxVerticalStressMpa == 0.6 && wall.MaxDeflectionMm > 0, "wall loads");
            Check(!Solve(Square(1),opt).Success, "all nodes restrained");
            opt.ThicknessMm = 100;
            Check(!Solve(m,opt).Success, "overlapping reinforcement");
        }
    }
}
