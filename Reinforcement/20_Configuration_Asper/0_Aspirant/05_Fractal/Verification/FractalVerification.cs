using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Reinforcement.Aspirant;

internal static class FractalVerification
{
    private static int _passed;

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        _passed++;
    }

    private static void Near(double actual, double expected, double tolerance, string description) =>
        Check(Math.Abs(actual - expected) <= tolerance,
            $"{description} (actual {actual:R}, expected {expected:R}, tolerance {tolerance:R})");

    private static void Reject(Action action, string description)
    {
        try { action(); }
        catch (InvalidOperationException) { _passed++; return; }
        throw new InvalidOperationException(description);
    }

    private static List<FVec3> Square() => new List<FVec3>
    {
        new FVec3(0, 0, 3000), new FVec3(6000, 0, 3000),
        new FVec3(6000, 6000, 3000), new FVec3(0, 6000, 3000)
    };

    private static void Geometry()
    {
        var contour = Square();
        var supports = new[] { contour[0], contour[1], contour[3] };
        var settings = new AspFractalSettings { RiseMm = 500 };
        var flat = FractalGridBuilder.Build(contour, supports, settings);
        int count = flat.Model.Nodes.Count / 2;
        Check(flat.Geometry == FractalGeometry.Flat, "Flat is the default even with old RiseMm values");
        Check(flat.Triangles == 32, "square triangulation at depth 2");
        Near(flat.AreaMm2, 36e6, 0.001, "square area");
        Check(flat.Model.Nodes.Take(count).All(n => n.Z == 3000), "flat lower chord keeps slab elevation");
        Check(flat.Model.Nodes.Skip(count).All(n => n.Z == 4000), "flat upper chord has constant height");
        Check(flat.Model.Nodes.Where(n => n.Fixed).Count() == 3 &&
              flat.Model.Nodes.Where(n => n.Fixed).All(n => n.Index < count), "only lower chord nodes are supported");
        var groups = flat.Model.Bars.GroupBy(b => b.Role).ToDictionary(g => g.Key, g => g.Count());
        Check(groups[FBarRole.LowerChord] == groups[FBarRole.UpperChord] &&
              groups[FBarRole.LowerChord] == groups[FBarRole.Diagonal] &&
              groups[FBarRole.Vertical] == count, "two chords, one diagonal per edge, and one vertical per base node");
        Check(flat.Model.Bars.Select(b => Tuple.Create(Math.Min(b.NodeA, b.NodeB), Math.Max(b.NodeA, b.NodeB)))
              .Distinct().Count() == flat.Model.Bars.Count, "no duplicate bars");
        foreach (var b in flat.Model.Bars.Where(b => b.Role == FBarRole.Diagonal))
        {
            var a = flat.Model.Nodes[b.NodeA];
            var z = flat.Model.Nodes[b.NodeB];
            Check(a.Index < count && z.Index >= count, "diagonal connects the two chords");
        }
        Near(flat.SelfWeightN, flat.Model.GetMassKg() * 9.80665, 1e-7, "self-weight includes both chords and web");
        settings.Geometry = FractalGeometry.Dome;
        var dome = FractalGridBuilder.Build(contour, supports, settings);
        Near(dome.Model.Nodes.Max(n => n.Z), 3500, 1e-8, "explicit dome rise");
        Check(dome.Model.Bars.All(b => b.Role == FBarRole.Surface), "Dome preserves the one-layer variant");

        settings.Geometry = FractalGeometry.Flat;
        var slope = contour.Select(p => new FVec3(p.X, p.Y, p.Z + p.X / 100)).ToList();
        var sloped = FractalGridBuilder.Build(slope, supports, settings);
        Check(sloped.Model.Nodes.Take(count).All(n => Math.Abs(n.Z - 3000 - n.X / 100) < 1e-8),
            "inclined planar contour keeps its plane");
        slope[3] = slope[3] + new FVec3(0, 0, 2);
        Reject(() => FractalGridBuilder.Build(slope, supports, settings), "nonplanar contour must be rejected");
        settings.VariableLoadSector = 1;
        Reject(() => FractalGridBuilder.Build(contour, supports, settings), "sectors require a regular hexagon");

        var coincident = FractalGridBuilder.Build(contour, new[] { contour[0], contour[0], contour[3] }, new AspFractalSettings());
        Check(coincident.Supports == 2 && coincident.Warnings.Any(), "coincident support assignments are reported");
    }

    private static void LoadCases()
    {
        const double area = 374.1e6;
        double radius = Math.Sqrt(area / (1.5 * Math.Sqrt(3)));
        var hexagon = Enumerable.Range(0, 6)
            .Select(i => new FVec3(radius * Math.Cos(i * Math.PI / 3), radius * Math.Sin(i * Math.PI / 3), 3000)).ToList();
        var settings = new AspFractalSettings { IncludeSelfWeight = false };
        var full = FractalGridBuilder.Build(hexagon, hexagon, settings);
        Check(full.Triangles == 96 && full.Supports == 6, "six-support hexagon at depth 2");
        Near(full.PermanentLoadN + full.VariableLoadN, 935250, 1e-5, "full-area load total");
        Near(full.VariableLoadedAreaMm2, area, 1e-4, "full variable-load area");
        Check(full.Model.Nodes.Take(full.Model.Nodes.Count / 2).All(n => n.Fz == 0), "surface pressure on upper chord only");
        settings.VariableLoadSector = 1;
        var sector = FractalGridBuilder.Build(hexagon, hexagon, settings);
        Near(sector.PermanentLoadN + sector.VariableLoadN, 467625, 1e-5, "sector load total");
        Near(sector.VariableLoadedAreaMm2, area / 6, 1e-4, "sector area");
        var reversed = hexagon.Skip(3).Concat(hexagon.Take(3)).Reverse().ToList();
        var equivalent = FractalGridBuilder.Build(reversed, hexagon, settings);
        Check(sector.Model.Nodes.Select(n => n.Fz).SequenceEqual(equivalent.Model.Nodes.Select(n => n.Fz)),
            "sector numbering independent of contour order");
        var solver = new FCgSolver();
        foreach (var model in new[] { full.Model, sector.Model })
        {
            var result = solver.Solve(model, 1e-8, 20000, null);
            Check(result.Converged && result.MaxVerticalDisplacement > 0, "loaded hexagon converges");
            Near(result.TotalReactionZ, -result.TotalAppliedLoadZ, 1e-2, "global vertical reaction balance");
            string loadCase = ReferenceEquals(model, full.Model) ? "full area" : "one sector";
            Console.WriteLine($"{loadCase}: P={-result.TotalAppliedLoadZ / 1000:F3} kN |Uz|={result.MaxVerticalDisplacement:F3} mm " +
                              $"mass={model.GetMassKg() / 1000:F3} t residual={result.Residual:E3}");
        }
    }

    private static void Cantilever()
    {
        const double length = 3000, young = 200000, iy = 3e6, iz = 5e6, axialArea = 450;
        const double fx = 400, fy = 600, fz = -1000;
        var model = new FModel();
        var root = model.AddNode(0, 0, 0);
        root.Fixed = true;
        var tip = model.AddNode(length, 0, 0);
        tip.Fx = fx; tip.Fy = fy; tip.Fz = fz;
        var bar = model.AddBar(root.Index, tip.Index, 0);
        bar.E = young; bar.G = young / 2.6; bar.A = axialArea; bar.Iy = iy; bar.Iz = iz; bar.J = 8e6;
        var solver = new FCgSolver();
        var result = solver.Solve(model, 1e-10, 100, null);
        Check(result.Converged, "cantilever converges");
        Near(result.U[6], fx * length / (young * axialArea), 1e-10, "analytical axial displacement");
        Near(result.U[7], fy * Math.Pow(length, 3) / (3 * young * iz), 1e-10, "analytical deflection along Y");
        Near(result.U[8], fz * Math.Pow(length, 3) / (3 * young * iy), 1e-10, "analytical deflection along Z");
        Near(result.TotalReactionZ, -fz, 1e-8, "cantilever reaction");
        Near(result.MaxBendingMoment, Math.Sqrt(fy * fy + fz * fz) * length, 1e-5, "bending moment resultant");
        Near(result.BendingMoments[0], result.MaxBendingMoment, 1e-8, "bending moment by bar index");
        Near(result.AxialForces[0], fx, 1e-8, "axial tension");
        var lost = solver.Solve(model, 1e-10, 100, null, 0, CancellationToken.None);
        Check(!lost.Converged, "isolated loaded node after member loss");
        Console.WriteLine($"cantilever: Uz={result.U[8]:F6} mm, theory={fz * Math.Pow(length, 3) / (3 * young * iy):F6} mm");
    }

    private static void RelativeStiffness()
    {
        var folder = Path.Combine(Path.GetTempPath(), "AspSettings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "settings.txt");
            File.WriteAllText(path, "E_MPa=210000");
            var settings = AspFractalSettings.LoadFrom(path);
            Check(settings.UsePipeCatalog, "old standalone settings enable pipe selection for new calculations");
            Check(settings.TrussMode && !AspFractalSettings.FromText("E_MPa=210000").TrussMode,
                "new builds default to hinged joints and old snapshots retain the frame");
            Check(!AspFractalSettings.FromText("E_MPa=210000").UsePipeCatalog, "old snapshots retain their stiffness model");
            settings.TrussMode = false;
            settings.UsePipeCatalog = false;
            Near(settings.GetStiffnessFactor(0, FBarRole.LowerChord), 1, 0, "legacy stiffness");
            settings.Depth = 0;
            settings.SetLevelFactor(0, 2);
            settings.SetRoleFactor(FBarRole.LowerChord, 0.75);
            settings.PoissonRatio = 0.27;
            settings.SaveTo(path);

            var restored = AspFractalSettings.LoadFrom(path);
            Near(restored.PoissonRatio, 0.27, 0, "Poisson ratio persists");
            Near(restored.GetStiffnessFactor(0, FBarRole.LowerChord), 1.5, 0, "levels and roles multiply after reloading");
            restored.SetRoleFactor(FBarRole.UpperChord, 3);
            Check(restored.SameMeshAndLoads(settings), "stiffness changes allow re-solving an existing mesh");
            restored.StructuralDepthMm++;
            Check(!restored.SameMeshAndLoads(settings), "geometry changes require a rebuild");

            var contour = Square();
            var model = FractalGridBuilder.Build(contour, contour, settings).Model;
            var chord = model.Bars.First(bar => bar.Role == FBarRole.LowerChord);
            Near(chord.E, 315000, 0, "E on initial build");
            Near(chord.G, chord.E / 2.54, 1e-9, "G follows the same factor");
            double mass = model.GetMassKg();
            var loads = model.Nodes.Select(node => node.Fz).ToArray();
            restored.SetLevelFactor(0, 1);
            restored.ApplyStiffness(model);
            Near(chord.E, 157500, 0, "E on re-solving");
            Near(model.GetMassKg(), mass, 0, "scaling stiffness preserves mass");
            Check(loads.SequenceEqual(model.Nodes.Select(node => node.Fz)), "scaling stiffness preserves loads");
            Reject(() => restored.SetLevelFactor(0, double.NaN), "invalid factor is rejected");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static void CatalogSections()
    {
        var settings = new AspFractalSettings { Depth = 0 };
        settings.GetSection(out double area, out double inertia, out _, out _);
        var target = new AspFractalSettings { DiameterMm = 76, WallMm = 3 };
        target.GetSection(out double pipeArea, out double pipeInertia, out _, out _);
        var bar = new FBar { MemberFactor = pipeInertia / inertia };
        settings.SetBarSectionAndStiffness(bar, area, inertia);
        var pipe = settings.DisplayPipe(bar);
        Near(pipe.Diameter, 76, 0, "catalog diameter");
        Near(pipe.Wall, 3, 0, "catalog wall");
        Near(bar.E, settings.E_MPa, 0, "catalog tube retains the steel modulus");
        Near(bar.A, pipeArea, 0, "catalog area");
        Near(bar.Iy, pipeInertia, 0, "catalog inertia");
        Near(bar.J, pipeInertia * 2, 0, "catalog torsional constant");
        Near(bar.MassPerMm, pipeArea * settings.DensityKgM3 * 1e-9, 0, "catalog mass per length");
        Check(AspFractalSettings.FromText(settings.ToText()).UsePipeCatalog, "catalog mode persisted");
    }

    private static void LiraExport(string samplePath)
    {
        var model = new FModel();
        model.AddNode(0, 0, 0).Fixed = true;
        var tip = model.AddNode(3000, 0, 0);
        tip.Fx = 400;
        tip.Fy = 600;
        tip.Fz = -1000;
        var bar = model.AddBar(0, 1, 0);
        bar.E = 200000;
        bar.G = bar.E / 2.6;
        bar.A = 450;
        bar.Iy = bar.Iz = 3e6;
        bar.J = 6e6;
        string file;
        using (var writer = new StringWriter(CultureInfo.GetCultureInfo("ru-RU")) { NewLine = "\r\n" })
        {
            AspLiraExport.Write(writer, model.Nodes, model.Bars);
            file = writer.ToString();
        }

        var documents = file.Split(new[] { ")\r\n" }, StringSplitOptions.RemoveEmptyEntries)
            .ToDictionary(part => int.Parse(part.Substring(2, part.IndexOf('/') - 2), CultureInfo.InvariantCulture),
                part => part.Substring(part.IndexOf('/') + 1).Split('/')
                    .Select(row => row.Trim()).Where(row => row.Length > 0).ToArray());
        Check(documents.Keys.OrderBy(number => number).SequenceEqual(new[] { 0, 1, 3, 4, 5, 6, 7 }), "expected LIRA documents");
        Check(documents[0].Contains("2; 5") && documents[0].Contains("33; M 1 CM 100 T 1 C 1"), "spatial scheme and units");
        Check(documents[1].SequenceEqual(new[] { "5 1 1 2" }), "frame element, stiffness and node numbers");
        Check(documents[4].SequenceEqual(new[] { "0 0 0", "3 0 0" }), "coordinates in metres");
        Check(documents[5].SequenceEqual(new[] { "1 1 2 3 4 5 6" }), "all six degrees of freedom fixed");
        Check(documents[6].SequenceEqual(new[] { "2 0 1 1 1", "2 0 2 2 1", "2 0 3 3 1" }), "global nodal loads and one static case");

        Func<string, double[]> numbers = row => row.Split(' ').Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        var section = numbers(documents[3].Single());
        Near(section[1] * 9806.65, 90e6, 1e-7, "EA in ton-force");
        Near(section[2] * 9806.65, 600000, 1e-9, "EIy in ton-force metre squared");
        Near(section[3] * 9806.65, 600000, 1e-9, "EIz in ton-force metre squared");
        Near(section[4] * 9806.65, bar.G * bar.J / 1e6, 1e-9, "GJ in ton-force metre squared");
        var force = documents[7].Select(row => numbers(row)[1]).ToArray();
        Near(-force[0] * 9806.65, 400, 1e-9, "X load sign and ton-force conversion");
        Near(-force[1] * 9806.65, 600, 1e-9, "Y load sign and ton-force conversion");
        Near(-force[2] * 9806.65, -1000, 1e-9, "downward Z load sign and ton-force conversion");
        Near(-force[2] * Math.Pow(3, 3) / (3 * section[2]) * 1000, -15, 1e-10, "vertical tip displacement from exported data");
        var solution = new FCgSolver().Solve(model, 1e-10, 100, null);
        Check(solution.Converged, "LIRA sample model converges in our solver");
        Near(solution.U[8], -15, 1e-10, "our solver matches the exported cantilever displacement");

        model.AddNode(3000, 2000, 0);
        var added = model.AddBar(1, 2, 0);
        added.E = bar.E;
        added.G = bar.G;
        added.A = bar.A;
        added.Iy = bar.Iy;
        added.Iz = bar.Iz;
        added.J = bar.J;
        var closing = model.AddBar(2, 0, 0);
        closing.E = bar.E;
        closing.G = bar.G;
        closing.A = bar.A;
        closing.Iy = bar.Iy;
        closing.Iz = bar.Iz;
        closing.J = bar.J;
        using (var writer = new StringWriter { NewLine = "\r\n" })
        {
            AspLiraExport.Write(writer, model.Nodes, model.Bars, 1);
            var damaged = writer.ToString();
            Check(damaged.Contains("( 1/\r\n5 1 1 2 /\r\n5 1 3 1 /\r\n)"), "selected element omitted and stiffness reused");
            Check(damaged.Contains("( 7/\r\n" + string.Join(" /\r\n", documents[7]) + " /\r\n)"),
                "scenario preserves the same nodal loads");
        }

        bar.Iy *= 2;
        Reject(() => AspLiraExport.Write(TextWriter.Null, model.Nodes, model.Bars), "unsupported section axis orientation");
        if (!string.IsNullOrWhiteSpace(samplePath)) File.WriteAllText(samplePath, file, Encoding.ASCII);
    }


    private static void HingedTruss()
    {
        var settings = new AspFractalSettings { TrussMode = true, IncludeSelfWeight = false, FailureScenarioCount = 2 };
        var model = new FModel();
        model.AddNode(-1000, 0, 0).Fixed = true;
        model.AddNode(1000, 0, 0).Fixed = true;
        model.AddNode(0, -1000, 0).Fixed = true;
        model.AddNode(0, 1000, 0).Fixed = true;
        model.AddNode(0, 0, 1000).Fz = -10000;
        settings.GetSection(out double area, out double inertia, out _, out _);
        for (int i = 0; i < 4; i++)
            settings.SetBarSectionAndStiffness(model.AddBar(i, 4, i / 2), area, inertia);
        var baseline = AspTrussSolver.Solve(model, -1, null, false, CancellationToken.None);
        Check(baseline.Converged && baseline.BendingMoments.All(m => m == 0), "hinged bars only carry N");
        Near(baseline.TotalReactionZ, 10000, 1e-8, "truss force balance");
        double verticalStiffness = model.Bars.Sum(b => b.E * b.A / Math.Sqrt(2e6) / 2);
        Near(baseline.U[26], -10000 / verticalStiffness, 1e-8, "closed form displacement");
        Near(baseline.AxialForces[0], -10000 / verticalStiffness * model.Bars[0].E * area / 2000, 1e-7,
            "force follows axial stiffness and bar inclination");

        var damaged = AspTrussSolver.Solve(model, 0, baseline, false, CancellationToken.None);
        var direct = AspTrussSolver.Solve(model, 0, null, false, CancellationToken.None);
        Check(damaged.Converged && direct.Converged && damaged.AxialForces[0] == 0, "one member removed");
        for (int i = 0; i < direct.U.Length; i++)
            Near(damaged.U[i], direct.U[i], 1e-9, "release and direct removal are equivalent");
        var result = AspTrussOptimization.Run(model, settings, 0, false, null, CancellationToken.None);
        Check(result.Initial != null && result.Baseline.Converged && result.Summary.Contains("подобран допустимый"),
            "optimization obtains a feasible candidate");
        Check(model.Bars.GroupBy(b => b.Level).All(g => g.Select(b => b.A).Distinct().Count() == 1),
            "single section per level");
        Check(result.Scenarios.All(c => c.Solution.Converged && c.Solution.RemovedNodes.Length == 0),
            "final scenario retest does not silently drop joints");

        var joint = model.AddNode(400, 200, 300);
        joint.Fz = -1200;
        settings.SetBarSectionAndStiffness(model.AddBar(4, joint.Index, 0), area, inertia);
        var singular = AspTrussSolver.Solve(model, -1, null, false, CancellationToken.None);
        Check(!singular.Converged, "mechanism with positive diagonal is detected");
        var retained = AspTrussSolver.Solve(model, -1, null, true, CancellationToken.None);
        Check(retained.Converged && retained.RemovedNodes.SequenceEqual(new[] { joint.Index }),
            "null mode identifies the unstable joint");
        Near(retained.RemovedLoadZ, -1200, 1e-8, "load lost with the joint is reported");
        using (var writer = new StringWriter { NewLine = "\r\n" })
        {
            AspLiraExport.Write(writer, model.Nodes, model.Bars, -1, true, new HashSet<int>(retained.RemovedNodes));
            var file = writer.ToString();
            Check(file.Contains("2; 4 /") && file.Contains("( 1/\r\n4 "), "LIRA uses a space-truss element");
            Check(file.Contains("( 5/\r\n1 1 2 3 /"), "LIRA restrains translations only");
            Check(!file.Contains(" 5 6 /"), "LIRA omits lost joint and its incident member");
        }
        var contour = Square();
        var built = FractalGridBuilder.Build(contour, new[]
        {
            contour[0], new FVec3(6170, 4000, 3000), new FVec3(1111, 2222, 3000), contour[3]
        }, settings);
        Check(built.Supports == 4 && built.Model.Nodes.Any(n => n.Fixed && n.X == 1111 && n.Y == 2222),
            "interior columns are inserted at their coordinates");
        Near(built.MaxSupportOffsetMm, 170, 1e-8, "default tolerance accepts a column 170 mm beyond the edge");
        settings.TrussSupportToleranceMm = 150;
        try
        {
            FractalGridBuilder.Build(contour, new[] { new FVec3(6170, 4000, 3000) }, settings);
            Check(false, "a column outside the configured tolerance must be rejected");
        }
        catch (InvalidOperationException ex)
        {
            Check(ex.Message.Contains("150"), "the chosen support tolerance limits edge projection");
        }
        settings.TrussSupportToleranceMm = 200;
        var grid = AspTrussSolver.Solve(built.Model, -1, null, false, CancellationToken.None);
        Check(grid.Converged, "generated crossed-diagonal grid has full rank");
        Check(built.Model.Bars.GroupBy(b => b.Level).All(g => g.All(b =>
            Math.Abs(b.E / settings.E_MPa - Math.Pow(settings.TrussLevelRatio, g.Key)) < 1e-12)), "EA hierarchy for initial mesh");
        var hexagon = Enumerable.Range(0, 6).Select(i =>
            new FVec3(6000 * Math.Cos(i * Math.PI / 3), 6000 * Math.Sin(i * Math.PI / 3), 3000)).ToArray();
        settings.IncludeSelfWeight = true;
        settings.VariableLoadSector = 4;
        var hex = FractalGridBuilder.Build(hexagon, hexagon, settings);
        double externalLoad = hex.PermanentLoadN + hex.VariableLoadN;
        var crossedPanels = AspTrussOptimization.FindCrossedDiagonals(hex.Model);
        Check(crossedPanels.Length > 0, "initial truss includes crossed panels");
        settings.TrussPipeTypesPerLevel = 4;
        var savedSettings = AspFractalSettings.FromText(settings.ToText());
        Check(savedSettings.TrussPipeTypesPerLevel == 4 && savedSettings.TrussSupportToleranceMm == 200 &&
            !savedSettings.TrussUseCatalog, "new settings are retained in snapshots");
        var cover = AspTrussOptimization.Run(hex.Model, settings, -1, false, null, CancellationToken.None);
        Check(crossedPanels.All(pair => hex.Model.Bars[pair.First].Disabled != hex.Model.Bars[pair.Second].Disabled),
            "the final cover retains exactly one diagonal per crossed panel");
        Check(crossedPanels.All(pair => !cover.Initial.Model.Bars[pair.First].Disabled &&
            !cover.Initial.Model.Bars[pair.Second].Disabled), "the first pass retains both diagonals");
        var sizesByLevel = hex.Model.Bars.Where(b => !b.Disabled).GroupBy(b => b.Level)
            .Select(g => g.Select(settings.DisplayPipe).Distinct().Count()).ToArray();
        Check(sizesByLevel.All(count => count <= 4), "each level respects the four-size limit");
        Check(cover.Baseline.Converged && cover.Scenarios.Count >= settings.FailureScenarioCount,
            "generated six-support cover runs through optimization and final scenarios");
        Near(-cover.Baseline.TotalAppliedLoadZ, externalLoad + hex.Model.GetMassKg() * 9.80665, 1e-6,
            "optimized sections update self-weight while keeping the sector pressure");
        Console.WriteLine($"Six-support truss: {hex.Model.Nodes.Count} joints, {hex.Model.Bars.Count} members. " +
            $"{cover.Summary.Split('\n')[0]} {cover.Summary.Split('\n')[1]}");
        Console.WriteLine($"Truss: uz={baseline.U[26]:F4} mm. {result.Summary.Split('\n')[1]}");
    }

    private static void MixedPipeSizes()
    {
        var settings = new AspFractalSettings
        {
            TrussMode = true, IncludeSelfWeight = false, FailureScenarioCount = 0
        };
        var model = new FModel();
        settings.GetSection(out double area, out double inertia, out _, out _);
        for (int bay = 0; bay < 2; bay++)
        {
            int first = model.Nodes.Count;
            int offset = bay * 1600;
            model.AddNode(offset - 500, 0, 0).Fixed = true;
            model.AddNode(offset + 500, 0, 0).Fixed = true;
            model.AddNode(offset, -500, 0).Fixed = true;
            model.AddNode(offset, 500, 0).Fixed = true;
            var top = model.AddNode(offset, 0, 500);
            top.Fz = bay == 0 ? -250 : -150000;
            for (int i = first; i < top.Index; i++)
                settings.SetBarSectionAndStiffness(model.AddBar(i, top.Index, 0), area, inertia);
        }
        var uniform = new FModel();
        uniform.Nodes.AddRange(model.Nodes.Select(n => n.Copy()));
        uniform.Bars.AddRange(model.Bars.Select(b => b.Copy()));
        AspTrussOptimization.Run(uniform, settings, -1, false, null, CancellationToken.None);
        settings.TrussPipeTypesPerLevel = 4;
        var mixed = AspTrussOptimization.Run(model, settings, -1, false, null, CancellationToken.None);
        int sizes = model.Bars.Where(b => !b.Disabled).Select(settings.DisplayPipe).Distinct().Count();
        Check(mixed.Baseline.Converged && sizes > 1 && sizes <= 4 && model.GetMassKg() < uniform.GetMassKg(),
            "different demands on a level benefit from more than one pipe size");
    }

    public static void Main(string[] args)
    {
        LiraExport(args.Length > 0 ? args[0] : null);
        Geometry();
        LoadCases();
        Cantilever();
        RelativeStiffness();
        CatalogSections();
        HingedTruss();
        MixedPipeSizes();
        Console.WriteLine($"Passed {_passed} checks.");
    }
}
