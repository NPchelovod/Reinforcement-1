using System;
using System.Collections.Generic;
using System.IO;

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
            SlabPointLoad[] points = null, double[] loads = null)
        {
            var supports = SlabSupportBuilder.Build(mesh, options.SupportMode, null, 0);
            return SlabPlateSolver.Solve(mesh, supports, options, SlabMaterialTable.Get("B25"),
                SlabRebarTable.Get("A500C"), loads, points);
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

        public static void Main()
        {
            Assemblies();
            Openings();
            Lengths();
            const double x = 35, h0 = 164;
            double moment = 14.5 * 1000 * x * (h0 - x/2);
            Check(Math.Abs(PlateSection.Required(moment,h0,14.5,435,200) - 14500*x/435) < 1e-7, "section equilibrium");
            Check(PlateSection.Required(0,h0,14.5,435,200) == 200, "minimum area");
            Check(PlateSection.DesignMoment(-6000,0,-8000,0) == 2e6 &&
                PlateSection.DesignMoment(-6000,0,8000,2) == 14e6, "twisting and signs");
            var supports = SlabSupportBuilder.Build(Square(7,true),SlabSupportMode.HingedContour,null,0);
            Check(supports.HingedNodeCount == 28 && !supports.Hinged[27], "free opening");
            var opt = new SlabArmOptions { IncludeSelfWeight = false, SupportMode = SlabSupportMode.HingedContour };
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
            opt.OuterY = true;
            opt.BackgroundSpacingMm = 0;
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
