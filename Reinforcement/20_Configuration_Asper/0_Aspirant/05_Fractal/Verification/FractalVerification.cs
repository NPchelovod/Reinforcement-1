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
            Check(settings.TrussPipeTypesPerLevel == 3 &&
                AspFractalSettings.FromText("TrussPipeTypesPerLevel=1").TrussPipeTypesPerLevel == 1,
                "missing limits default to three and explicitly stored limits are preserved");
            Check(settings.BeamFamilyName == "ЕСБалкаАдапV1" &&
                AspFractalSettings.FromText("BeamFamilyName=   ").BeamFamilyName == "ЕСБалкаАдапV1",
                "settings and old snapshots use the adaptive family by default");
            settings.BeamFamilyName = "ЕСБалка Труба";
            Check(AspFractalSettings.FromText(settings.ToText()).BeamFamilyName == settings.BeamFamilyName,
                "custom family name survives scenario snapshots");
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
            Check(restored.BeamFamilyName == settings.BeamFamilyName, "custom family name survives saving and reloading");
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
        var settings = new AspFractalSettings { TrussMode = true, IncludeSelfWeight = false, FailureScenarioCount = 2, TrussPipeTypesPerLevel = 1 };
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

    private static void RectangularTruss()
    {
        var settings = new AspFractalSettings
        {
            Depth = 2, TrussMode = true, StructuralDepthMm = 1000, IncludeSelfWeight = false,
            PermanentLoadKPa = 1, AreaLoadKPa = 0, FailureScenarioCount = 3
        };
        var contour = new[] { new FVec3(0, 0, 3000), new FVec3(12000, 0, 3000),
            new FVec3(12000, 10000, 3000), new FVec3(0, 10000, 3000) };
        var upward = FractalGridBuilder.Build(contour, contour, settings);
        settings.BuildDownward = true;
        var downward = FractalGridBuilder.Build(contour, contour, settings);
        var model = downward.Model;
        var panels = AspTrussOptimization.FindCrossedDiagonals(model);
        var cells = model.Bars.Where(b => b.PlanCrossing != 0).GroupBy(b => Math.Abs(b.PlanCrossing)).ToArray();
        Check(downward.RectangularCells == 16 && cells.Length == 16 && panels.Length == 72,
            "12 by 10 m grid has sixteen plan crosses and seventy-two candidate vertical panels");
        Check(cells.All(cell => cell.GroupBy(b => b.PlanCrossing).Count() == 2 &&
            cell.GroupBy(b => b.PlanCrossing).All(side => side.Count() == 4 && side.All(b => b.CrossesAnother && !b.Disabled))),
            "both axes in each plan cell have two chords and two crossing webs");
        Check(panels.All(pair => model.Bars[pair.First].CrossesAnother && model.Bars[pair.Second].CrossesAnother) &&
            model.Bars.Where(b => b.Role == FBarRole.Vertical).All(b => !b.CrossesAnother),
            "crossing marker covers the pairs but leaves the posts unmarked");
        Check(downward.Supports == 4 && model.Nodes.Where(n => n.Fixed).All(n => n.Z == 3000) &&
            upward.Supports == 4 && upward.Model.Nodes.Where(n => n.Fixed).All(n => n.Z == 3000),
            "supports stay on the slab plane in both directions");
        Check(model.Nodes.Take(model.Nodes.Count / 2).All(n => n.Z == 2000 && !n.Fixed && n.Fz == 0) &&
            model.Nodes.Skip(model.Nodes.Count / 2).All(n => n.Z == 3000 && n.Fz < 0) &&
            upward.Model.Nodes.Skip(upward.Model.Nodes.Count / 2).All(n => n.Z == 4000 && !n.Fixed),
            "downward mode fixes and loads the upper chord above the lower chord");
        Near(model.Nodes.Sum(n => n.Fz), -120000, 1e-7, "the rectangular mesh conserves the area load");
        Near(model.Nodes.Single(n => n.X == 0 && n.Y == 0 && n.Z == 3000).Fz, -1875, 1e-7,
            "the load from one rectangular cell is divided into four equal nodal forces");
        var stored = AspFractalSettings.FromText(settings.ToText());
        Check(stored.BuildDownward && settings.SameGeometry(stored), "build direction is stored");
        stored.BuildDownward = false;
        Check(!settings.SameGeometry(stored), "reversing the build direction requires a new geometry");
        double angle = Math.PI / 7;
        var rotated = contour.Reverse().Select(p => new FVec3(p.X * Math.Cos(angle) - p.Y * Math.Sin(angle),
            p.X * Math.Sin(angle) + p.Y * Math.Cos(angle), p.Z)).ToArray();
        var rotatedGrid = FractalGridBuilder.Build(rotated, rotated, settings);
        Check(rotatedGrid.RectangularCells == 16 && rotatedGrid.Supports == 4,
            "rectangle recognition works with rotated axes and reversed perimeter");

        var result = AspTrussOptimization.Run(model, settings, -1, false, null, CancellationToken.None);
        Check(result.Initial.Baseline.Converged && result.Baseline.Converged && result.Scenarios.Count >= 3 &&
            result.Scenarios.All(c => c.Solution.Converged && c.Solution.RemovedNodes.Length == 0),
            "rectangular layouts with upper supports pass intact and selected single-member removal solves");
        Check(cells.All(cell =>
        {
            var retained = cell.Where(b => !b.Disabled).ToArray();
            return retained.Length == 3 && retained.Select(b => b.PlanCrossing).Distinct().Count() == 1 &&
                retained.Count(b => b.Role == FBarRole.Diagonal) == 1;
        }), "each cell retains two chords and only one web along its surviving plan axis");
        Check(panels.All(pair =>
        {
            var first = model.Bars[pair.First];
            var second = model.Bars[pair.Second];
            return first.Disabled != second.Disabled || (first.Disabled && first.PlanCrossing != 0 &&
                cells.Single(cell => cell.Key == Math.Abs(first.PlanCrossing))
                    .All(b => b.PlanCrossing != first.PlanCrossing || b.Disabled));
        }), "each retained side panel keeps exactly one brace");
        Check(result.Initial.Model.Bars.All(b => !b.Disabled), "the first calculation retains all candidates");
        Console.WriteLine($"Rectangular truss: {downward.RectangularCells} plan cells, " +
            $"{panels.Count(p => !model.Bars[p.First].Disabled || !model.Bars[p.Second].Disabled)} retained side panels. " +
            result.Summary.Split('\n')[0]);
    }

    private static void AlternatePaths()
    {
        foreach (bool intact in new[] { false, true })
        foreach (bool seed in new[] { false, true })
        {
            var s = new AspFractalSettings { TrussMode = true, Solver = AspSolverKind.AlternatePaths,
                PerimeterFrameProtection = false, IncludeSelfWeight = false, IntactOnly = intact, ExhaustiveUseFractalSeed = seed,
                TrussUseCatalog = true, AllowedTrussPipes = "89x2.5 114x3", TrussPipeTypesPerLevel = 1,
                ExhaustiveSeconds = 0, SolveLimit = 2000, SeparateCombinations = true, FailureSpanMm = 2000 };
            var m = new FModel();
            m.AddNode(-500, -Math.Sqrt(750000), 0).Fixed = true;
            m.AddNode(1000, 0, 0).Fixed = true;
            m.AddNode(-500, Math.Sqrt(750000), 0).Fixed = true;
            m.AddNode(1000, 200, 500).Fixed = true;
            m.AddNode(0, 0, 500).Fz = -100;
            s.GetSection(out double area, out double inertia, out _, out _);
            for (int i = 0; i < 4; i++) s.SetBarSectionAndStiffness(m.AddBar(i, 4, 0), area, inertia);
            var stored = AspFractalSettings.FromText(s.ToText());
            var run = AspTrussMethods.Get(stored.Solver).Solve(m, stored, -1, false, null, CancellationToken.None);
            Check(run.Baseline.Converged && run.Baseline.Service.Converged && !run.SearchCompleted &&
                run.Scenarios.Count == (intact ? 0 : 4) && run.Scenarios.All(x => x.Solution.Converged) &&
                run.Summary.Contains(seed ? "FD+AP+DS" : "AP+DS") &&
                run.Summary.Contains(intact ? "отказы отключены" : "Диагностических отказов 4"),
                "Alternate paths, separate loads, seed=" + seed + ", intact=" + intact);
            // Fourth link has zero extension in the intact symmetric vertical load case.
            if (!intact && !seed) Check(run.Summary.Contains("добавлено связей 1") &&
                Math.Abs(run.Baseline.AxialForces[3]) < 1e-7 &&
                run.Scenarios.Any(c => Math.Abs(c.Solution.AxialForces[3]) > 1),
                "Reinstate a dormant link carrying load after damage");
            if (!intact) Check(m.Bars.All(b => !b.Disabled), "All four ties needed for single failures");
        }
    }

    private static void ExhaustiveTruss()
    {
        var settings = new AspFractalSettings
        {
            Solver = AspSolverKind.Exhaustive, ExhaustiveSeconds = 0, ExhaustiveWorkers = 1, ExhaustiveUseFractalSeed = false,
            TrussMode = true, TrussUseCatalog = true, IncludeSelfWeight = false, TrussPipeTypesPerLevel = 1
        };
        var stored = AspFractalSettings.FromText(settings.ToText());
        Check(stored.Solver == AspSolverKind.Exhaustive && stored.ExhaustiveSeconds == 0 && !stored.ExhaustiveUseFractalSeed &&
            stored.ExhaustiveWorkers == 1 && stored.ExhaustiveRemoveOtherBars &&
            AspFractalSettings.FromText("Depth=2").Solver == AspSolverKind.Fractal,
            "solver mode and exhaustive settings persist and old settings use the fractal solver");
        var model = new FModel();
        model.AddNode(-1000, 0, 0).Fixed = true;
        model.AddNode(1000, 0, 0).Fixed = true;
        model.AddNode(0, -1000, 0).Fixed = true;
        model.AddNode(0, 1000, 0).Fixed = true;
        model.AddNode(0, 0, 500).Fz = -100;
        settings.GetSection(out double area, out double inertia, out _, out _);
        for (int i = 0; i < 4; i++)
            settings.SetBarSectionAndStiffness(model.AddBar(i, 4, 0), area, inertia);
        // This bar only connects supports. Its removal cannot change any free displacement or bar force.
        settings.SetBarSectionAndStiffness(model.AddBar(0, 1, 0), area, inertia);
        Check(stored.SolveLimit == 0 && AspFractalSettings.FromText("TrussMode=true").SolveLimit == 0,
            "Legacy and default settings have no call limit");
        settings.SolveLimit = 2;
        Check(AspFractalSettings.FromText(settings.ToText()).SolveLimit == 2, "Solver budget round trip");
        foreach (var method in AspTrussMethods.All.Where(m => m.SupportsBudget))
        foreach (int workers in new[] { 1, 4 })
        {
            settings.ExhaustiveWorkers = workers;
            settings.ExhaustiveUseFractalSeed = true;
            settings.FractalStartKind = workers == 1 ? AspFractalStartKind.Optimized : AspFractalStartKind.Hierarchy;
            var stopped = method.Solve(model, settings, -1, false, null, CancellationToken.None);
            Check(stopped.Interrupted && !stopped.SearchCompleted && stopped.SolverCalls == 2 &&
                stopped.FirstFeasibleCall == null && !stopped.Baseline.Converged && stopped.Scenarios.Count == 0 &&
                stopped.Summary.Contains("лимит вызовов"), method.Name + " shared call budget, no partial solution");
        }
        settings.SolveLimit = 0;
        settings.ExhaustiveWorkers = 1;
        settings.ExhaustiveUseFractalSeed = false;
        settings.FractalStartKind = AspFractalStartKind.Optimized;
        var exact = AspExhaustiveTruss.Run(model, settings, null, CancellationToken.None);
        Check(exact.FirstFeasibleCall == 5 && exact.SolverCalls >= 5, "First admissible pyramid includes all four failures");
        Check(exact.SearchCompleted && exact.Baseline.Converged && exact.Scenarios.Count == 4 &&
            exact.Scenarios.All(c => c.Solution.Converged), "complete optimum covers all four individual failures");
        Check(model.Bars[4].Disabled && model.Bars.Take(4).All(b => !b.Disabled),
            "only the mechanically redundant member can be left out");
        double minArea = settings.GetTrussPipes().Min(pipe => pipe.Area);
        double expected = 4 * Math.Sqrt(1250000) * minArea * settings.DensityKgM3 * 1e-9;
        Near(model.GetMassKg(), expected, 1e-8, "enumeration reaches a separately calculated minimum mass");
        Console.WriteLine($"Exact pyramid: known optimum {expected:F3} kg, pool {settings.GetTrussPipes().Length} entries.");
        settings.ExhaustiveRemoveOtherBars = false;
        settings.ExhaustiveWorkers = 4;
        var sectionParallel = AspExhaustiveTruss.Run(model, settings, null, CancellationToken.None);
        Check(sectionParallel.SearchCompleted && sectionParallel.Scenarios.Count == 4,
            "workers can split the section ranges of a single topology");
        Near(model.GetMassKg(), expected, 1e-8, "partitioned sections preserve the minimum");
        settings.ExhaustiveRemoveOtherBars = true;
        settings.ExhaustiveWorkers = 1;

        model.Bars[0].Disabled = true;
        var impossible = AspExhaustiveTruss.Run(model, settings, null, CancellationToken.None);
        Check(impossible.SearchCompleted && !impossible.Baseline.Converged && impossible.Scenarios.Count == 0,
            "three members at a free joint cannot survive any single-member loss");

        settings.Depth = 0;
        settings.StructuralDepthMm = 700;
        settings.PermanentLoadKPa = 0.25;
        settings.AreaLoadKPa = 0;
        settings.ExhaustiveUseFractalSeed = true;
        settings.ExhaustiveRemoveOtherBars = false;
        var contour = new[] { new FVec3(0, 0, 3000), new FVec3(3600, 0, 3000),
            new FVec3(3600, 3000, 3000), new FVec3(0, 3000, 3000) };
        var rectangle = FractalGridBuilder.Build(contour, contour, settings).Model;
        // Extra supports on the upper layer make this tiny test exercise both crossing rules
        // while retaining full rank after removal of any single active member.
        int upper = rectangle.Nodes.Count / 2;
        rectangle.Nodes[upper].Fixed = true;
        rectangle.Nodes[upper + 3].Fixed = true;
        var parallelRectangle = new FModel();
        parallelRectangle.Nodes.AddRange(rectangle.Nodes.Select(node => node.Copy()));
        parallelRectangle.Bars.AddRange(rectangle.Bars.Select(bar => bar.Copy()));
        var stoppedRectangle = new FModel();
        stoppedRectangle.Nodes.AddRange(rectangle.Nodes.Select(node => node.Copy()));
        stoppedRectangle.Bars.AddRange(rectangle.Bars.Select(bar => bar.Copy()));
        var pairs = AspTrussOptimization.FindCrossedDiagonals(rectangle);
        var optimum = AspExhaustiveTruss.Run(rectangle, settings, null, CancellationToken.None);
        Console.WriteLine(optimum.Summary);
        Check(optimum.SearchCompleted && optimum.Baseline.Converged &&
            optimum.Scenarios.Count == rectangle.Bars.Count(b => !b.Disabled),
            "a rectangular layout is optimized against every surviving bar failure");
        Check(rectangle.Bars.Where(b => !b.Disabled && b.PlanCrossing != 0).GroupBy(b => b.PlanCrossing).Single().Count() == 3,
            "a single plan diagonal retains both chords and exactly one web");
        Check(pairs.Where(p => rectangle.Bars[p.First].PlanCrossing == 0)
            .All(p => rectangle.Bars[p.First].Disabled != rectangle.Bars[p.Second].Disabled),
            "each vertical side retains one diagonal");
        settings.ExhaustiveWorkers = 4;
        var parallel = AspExhaustiveTruss.Run(parallelRectangle, settings, null, CancellationToken.None);
        Check(parallel.SearchCompleted && parallel.Scenarios.Count == optimum.Scenarios.Count,
            "parallel search exhausts partitioned topologies and validates the winner");
        Near(parallelRectangle.GetMassKg(), rectangle.GetMassKg(), 1e-8, "parallel layouts preserve the serial minimum");

        using (var stop = new CancellationTokenSource())
        {
            var stopped = AspExhaustiveTruss.Run(stoppedRectangle, settings, status =>
            {
                if (status.Contains("Проверенная масса фрактального варианта")) stop.Cancel();
            }, stop.Token);
            Check(!stopped.SearchCompleted && stopped.Baseline.Converged &&
                stopped.Summary.Contains("остановлен пользователем") && stopped.Scenarios.Count == optimum.Scenarios.Count,
                "manual stop returns the last fully verified candidate");
            Near(stoppedRectangle.GetMassKg(), rectangle.GetMassKg(), 1e-8, "cancellation cannot lose the verified incumbent");
            CheckMassTrace(stopped, stoppedRectangle);
        }
    }

    private static void FailurePolicies()
    {
        var settings = new AspFractalSettings
        {
            TrussMode = true, TrussUseCatalog = true, IncludeSelfWeight = false,
            ExhaustiveSeconds = 0, ExhaustiveWorkers = 1, ExhaustiveUseFractalSeed = false,
            ExhaustiveRemoveOtherBars = false, MaxLostNodes = 1, MaxLostVerticalLoadPercent = 5, TrussPipeTypesPerLevel = 1
        };
        FModel Build()
        {
            var model = new FModel();
            settings.GetSection(out double area, out double inertia, out _, out _);
            for (int bay = 0; bay < 2; bay++)
            {
                int start = model.Nodes.Count;
                double x = bay * 3000;
                model.AddNode(x - 500, 0, 0).Fixed = true;
                model.AddNode(x + 500, 0, 0).Fixed = true;
                model.AddNode(x, -500, 0).Fixed = true;
                model.AddNode(x, 500, 0).Fixed = true;
                var joint = model.AddNode(x, 0, 500);
                joint.Fz = bay == 0 ? -500 : -20;
                for (int i = 0; i < (bay == 0 ? 4 : 3); i++)
                    settings.SetBarSectionAndStiffness(model.AddBar(start + i, joint.Index, 0), area, inertia);
            }
            return model;
        }

        var strict = AspExhaustiveTruss.Run(Build(), settings, null, CancellationToken.None);
        Check(strict.SearchCompleted && !strict.Baseline.Converged,
            "strict mode rejects a joint that loses equilibrium after one bar is removed");
        settings.NodeLossMode = AspNodeLossMode.AllowLocalLoss;
        var local = AspExhaustiveTruss.Run(Build(), settings, null, CancellationToken.None);
        Check(local.SearchCompleted && local.Baseline.Converged && local.Scenarios.Count == 7 &&
            local.Scenarios.Count(c => c.Solution.RemovedNodes.Length == 1) == 3,
            "local mode reassembles the residual truss and keeps all seven diagnosed scenarios");
        settings.MaxLostVerticalLoadPercent = 3;
        var tooMuchLoss = AspExhaustiveTruss.Run(Build(), settings, null, CancellationToken.None);
        Check(tooMuchLoss.SearchCompleted && !tooMuchLoss.Baseline.Converged,
            "equilibrium after local loss alone does not satisfy the load-loss cap");

        settings.IntactOnly = true;
        var intactExact = AspExhaustiveTruss.Run(Build(), settings, null, CancellationToken.None);
        Check(intactExact.SearchCompleted && intactExact.Baseline.Converged && intactExact.Scenarios.Count == 0,
            "intact-only exact search skips every failure even with a local-loss policy configured");
        var intactFractal = AspTrussOptimization.Run(Build(), settings, 0, false, null, CancellationToken.None);
        Check(intactFractal.Baseline.Converged && intactFractal.Initial.Scenarios.Count == 0 && intactFractal.Scenarios.Count == 0,
            "intact-only fractal sizing ignores the selected member and the configured number of failures");
        var restored = AspFractalSettings.FromText(settings.ToText());
        Check(restored.IntactOnly && restored.AllowLocalLoss && restored.MaxLostNodes == 1 &&
            restored.MaxLostVerticalLoadPercent == 3, "failure criteria and limits survive settings round trip");
    }

    private static void CheckMassTrace(AspTrussRun run, FModel model)
    {
        Check(run.OptimizationSeconds.HasValue && run.MassHistory.Length > 0,
            "A successful optimization keeps elapsed time and mass history.");
        double previousSeconds = 0;
        foreach (var point in run.MassHistory)
        {
            Check(point.Seconds >= previousSeconds && point.Seconds <= run.OptimizationSeconds.Value && point.MassKg > 0,
                "Mass history timestamps are ordered within the optimization.");
            previousSeconds = point.Seconds;
        }
        Near(run.MassHistory.Last().MassKg, model.GetMassKg(), 1e-8, "The final plotted mass matches the saved model.");
    }

    private static void AdaptiveGraph()
    {
        var u = new FVec3(1, 1, 0).Normalized();
        var v = new FVec3(-1, 1, 0).Normalized();
        var w = new FVec3(0, 0, 1);
        var h = new AspNodeStiffness().With(u, 2).With(v, 5).With(w, 7);
        Near(h.Minimum(), 2, 1e-10, "minimum stiffness is independent of orientation");
        Near(h.With(v, -5).Minimum(), 0, 1e-9, "a removed independent direction loses rank");
        Near(h.With(u, 3).With(w, -2).Minimum(), 5, 1e-10, "isotropic node");
        var a = new FVec3(1, 1, 1).Normalized();
        var b = new FVec3(0, 1, 1).Normalized();
        Near(new AspNodeStiffness().With(a, 1).With(b, 2).With(a, 3).Minimum(), 0, 1e-9,
            "nonzero XYZ projections do not imply rank three");

        var s = new AspFractalSettings { TrussMode = true, Solver = AspSolverKind.AdaptiveGraph,
            PerimeterFrameProtection = false, IncludeSelfWeight = false, ExhaustiveUseFractalSeed = false,
            TrussUseCatalog = true, AllowedTrussPipes = "89x2.5 114x3", TrussPipeTypesPerLevel = 1,
            ExhaustiveSeconds = 0, ExhaustiveWorkers = 1, SolveLimit = 2000, SeparateCombinations = true,
            FailureSpanMm = 2000 };
        var method = AspTrussMethods.Get(s.Solver);
        Check(method.SupportsBudget && method.SupportsFractalStart && !method.SupportsManualFailure &&
            AspFractalSettings.FromText(s.ToText()).Solver == s.Solver, "graph registered and persisted");
        FModel Node()
        {
            var m = new FModel();
            m.AddNode(-500, -Math.Sqrt(750000), 0).Fixed = true;
            m.AddNode(1000, 0, 0).Fixed = true;
            m.AddNode(-500, Math.Sqrt(750000), 0).Fixed = true;
            m.AddNode(1000, 200, 500).Fixed = true;
            m.AddNode(0, 0, 500).Fz = -100;
            s.GetSection(out double area, out double inertia, out _, out _);
            for (int i = 0; i < 4; i++) s.SetBarSectionAndStiffness(m.AddBar(i, 4, 0), area, inertia);
            return m;
        }
        AspTrussRun Solve(FModel m) => method.Solve(m, s, -1, false, null, CancellationToken.None);
        var model = Node();
        var run = Solve(model);
        Check(!run.SearchCompleted && run.Scenarios.Count == 4 && !model.Bars[3].Disabled &&
            Math.Abs(run.Baseline.AxialForces[3]) < 1e-7 &&
            run.Scenarios.Any(c => Math.Abs(c.Solution.AxialForces[3]) > 100) &&
            GraphComparison.Recheck(model, s), "dormant link survives all single failures");
        var forbidden = Node();
        forbidden.Bars[3].Disabled = true;
        Check(!Solve(forbidden).Baseline.Converged && forbidden.Bars[3].Disabled, "no resurrection of excluded input");
        s.SolveLimit = 5;
        var partial = Solve(Node());
        Check(partial.Interrupted && !partial.Baseline.Converged && partial.Scenarios.Count == 0,
            "partial failure sweep cannot be published");

        s = new AspFractalSettings { TrussMode = true, Solver = AspSolverKind.AdaptiveGraph, Depth = 1,
            ExhaustiveWorkers = 1, ExhaustiveSeconds = 0, ExhaustiveUseFractalSeed = false,
            TrussUseCatalog = true, TrussCheckSp16 = true, SeparateCombinations = true,
            FailureSpanMm = 10000, TrussPipeTypesPerLevel = 3, SolveLimit = 2000 };
        var p = new[] { new FVec3(0,0,0), new FVec3(10000,0,0), new FVec3(10000,15000,0), new FVec3(0,15000,0) };
        FModel Grid() => FractalGridBuilder.Build(p, p, s).Model;
        model = Grid();
        run = Solve(model);
        Check(run.Interrupted && run.SolverCalls == s.SolveLimit && run.FirstFeasibleCall < run.SolverCalls &&
            run.MassHistory.Length > 1 && !run.Summary.Contains("обновлений весов 0,") &&
            !run.Summary.Contains("с увеличением массы 0.") && GraphComparison.Recheck(model, s),
            "feedback and uphill transitions preserve verified best at budget");
        CheckMassTrace(run, model);
        Check(run.MassHistory.Zip(run.MassHistory.Skip(1), (x,y) => x.MassKg > y.MassKg).All(x => x),
            "annealing never overwrites a lighter verified incumbent");
        Near(-model.Nodes.Sum(n => n.WeightZ), model.GetMassKg() * 9.80665, 1e-6, "self-weight for final sizes");
        var repeat = Grid();
        Solve(repeat);
        Near(repeat.GetMassKg(), model.GetMassKg(), 1e-8, "one worker reproduces the result");
        s.ExhaustiveWorkers = 2;
        s.ExhaustiveUseFractalSeed = true;
        s.FractalStartKind = AspFractalStartKind.Thin;
        var parallel = Grid();
        var result = Solve(parallel);
        Check(result.Baseline.Converged && result.SolverCalls <= s.SolveLimit && GraphComparison.Recheck(parallel, s),
            "parallel thin seed with shared budget");
    }

    private static void NeighborhoodSearch()
    {
        var settings = new AspFractalSettings
        {
            Solver = AspSolverKind.Neighborhood, TrussMode = true, IntactOnly = true, TrussUseCatalog = true,
            IncludeSelfWeight = false, ExhaustiveWorkers = 1, ExhaustiveSeconds = 1, TrussPipeTypesPerLevel = 1
        };
        var method = AspTrussMethods.Get(settings.Solver);
        Check(method.SupportsBudget && !method.SupportsManualFailure && AspTrussMethods.All.Count == Enum.GetValues(typeof(AspSolverKind)).Length &&
            AspFractalSettings.FromText(settings.ToText()).Solver == AspSolverKind.Neighborhood,
            "the neighborhood method is registered and persists in settings");

        var model = new FModel();
        model.AddNode(-500, 0, 0).Fixed = true;
        model.AddNode(500, 0, 0).Fixed = true;
        model.AddNode(0, -500, 0).Fixed = true;
        model.AddNode(0, 500, 0).Fixed = true;
        model.AddNode(0, 0, 500).Fz = -300;
        settings.GetSection(out double area, out double inertia, out _, out _);
        for (int i = 0; i < 4; i++) settings.SetBarSectionAndStiffness(model.AddBar(i, 4, 0), area, inertia);
        var copy = new FModel();
        copy.Nodes.AddRange(model.Nodes.Select(n => n.Copy()));
        copy.Bars.AddRange(model.Bars.Select(b => b.Copy()));
        var warm = AspTrussOptimization.Run(copy, settings, -1, false, null, CancellationToken.None);
        Check(warm.Baseline.Converged, "small neighborhood test has a feasible seed");
        CheckMassTrace(warm, copy);
        var result = method.Solve(model, settings, -1, false, null, CancellationToken.None);
        Check(result.Baseline.Converged && result.Scenarios.Count == 0 && !result.SearchCompleted &&
            result.Summary.IndexOf("глобальный минимум", StringComparison.OrdinalIgnoreCase) >= 0,
            "neighborhood search returns a verified intact candidate without claiming a proof");
        Check(model.GetMassKg() <= copy.GetMassKg() + 1e-8, "neighborhood search retains its feasible warm start or improves it");
        CheckMassTrace(result, model);
        Check(model.Bars.Where(b => !b.Disabled).Select(b => b.A).Distinct().Count() == 1,
            "neighborhood candidates respect the configured number of sections per level");
        using (var stop = new CancellationTokenSource())
        {
            var stopped = method.Solve(copy, settings, -1, false, status =>
            {
                if (status.Contains("Проверенная масса фрактального варианта")) stop.Cancel();
            }, stop.Token);
            Check(stopped.Interrupted && stopped.Baseline.Converged && !stopped.SearchCompleted,
                "manual stop preserves the verified start of the neighborhood method");
        }
        Console.WriteLine($"Neighborhood pyramid: {model.GetMassKg():F3} kg.");
    }

    private static void ContinuousSearch()
    {
        double[] point = { 4, -3 };
        AspLimitedMemoryBfgs.Minimize(point,
            x => 0.5 * (2 * (x[0] - 1) * (x[0] - 1) + 9 * (x[1] + 1) * (x[1] + 1)),
            x => new[] { 2 * (x[0] - 1), 9 * (x[1] + 1) }, 30, CancellationToken.None, null);
        Near(point[0], 1, 1e-5, "L-BFGS solves a quadratic with unequal curvature in its first coordinate");
        Near(point[1], -1, 1e-5, "L-BFGS solves a quadratic with unequal curvature in its second coordinate");

        var settings = new AspFractalSettings
        {
            Solver = AspSolverKind.Continuous, TrussMode = true, IntactOnly = true, TrussUseCatalog = true,
            IncludeSelfWeight = false, ExhaustiveWorkers = 1, ExhaustiveSeconds = 0,
            ExhaustiveRemoveOtherBars = false, ExhaustiveUseFractalSeed = false, Depth = 0, StructuralDepthMm = 700,
            PermanentLoadKPa = 0.25, AreaLoadKPa = 0, TrussPipeTypesPerLevel = 1
        };
        var contour = new[] { new FVec3(0, 0, 3000), new FVec3(3600, 0, 3000),
            new FVec3(3600, 3000, 3000), new FVec3(0, 3000, 3000) };
        var model = FractalGridBuilder.Build(contour, contour, settings).Model;
        var method = AspTrussMethods.Get(settings.Solver);
        Check(method.SupportsBudget && method.SupportsFractalStart &&
            AspFractalSettings.FromText(settings.ToText()).Solver == AspSolverKind.Continuous,
            "the continuous method is registered and supports optional fractal starts");
        var result = method.Solve(model, settings, -1, false, null, CancellationToken.None);
        Check(result.Baseline.Converged && !result.SearchCompleted && result.Scenarios.Count == 0,
            "the continuous method returns a verified discrete intact candidate");
        CheckMassTrace(result, model);
        var active = model.Bars.Where(b => !b.Disabled).ToArray();
        Check(active.Where(b => b.PlanCrossing != 0).Select(b => b.PlanCrossing).Distinct().Count() == 1 &&
            active.Count(b => b.PlanCrossing != 0 && b.Role == FBarRole.Diagonal) == 1,
            "rounding retains one direction and one compatible crossed web");
        var catalog = settings.GetTrussPipes();
        Check(active.All(b => catalog.Contains((b.A, b.Iy))) &&
            active.GroupBy(b => b.Level).All(group => group.Select(b => b.A).Distinct().Count() == 1),
            "only actual catalog tubes and the configured number of choices are saved");
        Check(result.Summary.Contains("Непрерывный этап") && !result.Summary.Contains("масса фрактального варианта"),
            "the continuous method reports its own stage without using a fractal seed");
        Console.WriteLine($"Continuous rectangle: {model.GetMassKg():F3} kg.");
    }

    private static void SharedFractalStart()
    {
        var settings = new AspFractalSettings
        {
            IntactOnly = true, TrussMode = true, TrussUseCatalog = true, IncludeSelfWeight = false,
            ExhaustiveWorkers = 1, ExhaustiveSeconds = 0, ExhaustiveRemoveOtherBars = false,
            ExhaustiveUseFractalSeed = true, FractalStartKind = AspFractalStartKind.Hierarchy, TrussPipeTypesPerLevel = 1
        };
        FModel Build()
        {
            var model = new FModel();
            model.AddNode(-500, 0, 0).Fixed = true;
            model.AddNode(500, 0, 0).Fixed = true;
            model.AddNode(0, -500, 0).Fixed = true;
            model.AddNode(0, 500, 0).Fixed = true;
            model.AddNode(0, 0, 500).Fz = -300;
            settings.GetSection(out double area, out double inertia, out _, out _);
            for (int i = 0; i < 4; i++) settings.SetBarSectionAndStiffness(model.AddBar(i, 4, i % 2), area, inertia);
            return model;
        }

        var source = Build();
        AspTrussOptimization.ApplyHierarchySections(source, settings);
        Check(source.Bars.All(b => !b.Disabled && b.E == settings.E_MPa),
            "hierarchy keeps every input member and the physical modulus");
        Near(source.Bars[1].A / source.Bars[0].A, settings.TrussLevelRatio, 1e-12, "hierarchy scales physical area by level");
        Near(source.Bars[1].Iy / source.Bars[0].Iy, settings.TrussLevelRatio * settings.TrussLevelRatio, 1e-12,
            "moment of inertia follows similar tubes");
        Check(AspFractalSettings.FromText(settings.ToText()).FractalStartKind == AspFractalStartKind.Hierarchy &&
            AspFractalSettings.FromText("ExhaustiveUseFractalSeed=true").FractalStartKind == AspFractalStartKind.Optimized,
            "seed choice persists and old settings keep the optimized start");

        foreach (var method in AspTrussMethods.All.Where(m => m.SupportsFractalStart))
        {
            settings.Solver = method.Kind;
            settings.FractalStartKind = AspFractalStartKind.Hierarchy;
            var model = Build();
            var guided = method.Solve(model, settings, -1, false, null, CancellationToken.None);
            Check(guided.Baseline.Converged && guided.Summary.Contains("иерархия EA без удаления"),
                method.Name + " uses the continuous hierarchy and returns a verified candidate");
            Check(model.Bars.Where(b => !b.Disabled).All(b => settings.GetTrussPipes().Contains((b.A, b.Iy))),
                method.Name + " saves only catalog parts after the hierarchy seed");

            settings.FractalStartKind = AspFractalStartKind.Optimized;
            using (var stop = new CancellationTokenSource())
            {
                var result = method.Solve(Build(), settings, -1, false, status =>
                {
                    if (status.Contains("Проверенная масса фрактального варианта")) stop.Cancel();
                }, stop.Token);
                Check(result.Interrupted && result.Baseline.Converged &&
                    result.Summary.Contains("Проверенная масса фрактального варианта"),
                    method.Name + " checks and preserves the fully optimized start");
            }
        }
    }

    private static void MixedPipeSizes()
    {
        var settings = new AspFractalSettings
        {
            TrussMode = true, IncludeSelfWeight = false, FailureScenarioCount = 0, TrussPipeTypesPerLevel = 1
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

    private static void PullDownAndSp16()
    {
        var token = CancellationToken.None;
        var settings = new AspFractalSettings
        {
            TrussMode = true, FailurePullDown = true, TrussCheckSp16 = true, Sp16GammaC = 0.9,
            FailureScenarioCount = 1, IncludeSelfWeight = false, TrussUseCatalog = true,
            ExhaustiveSeconds = 0, ExhaustiveWorkers = 1, TrussPipeTypesPerLevel = 1
        };
        settings.GetSection(out double area, out double inertia, out _, out _);
        var frame = new FModel();
        frame.AddNode(0, 0, 0).Fixed = true;
        frame.AddNode(3000, 0, 0).Fz = -1000;
        for (int i = 0; i < 2; i++) settings.SetBarSectionAndStiffness(frame.AddBar(0, 1, 0), area, inertia);
        var cg = new FCgSolver();
        var intactFrame = cg.Solve(frame, 1e-9, 500, null);
        var staticFrame = FFractalAnalysis.CheckBarFailures(frame, intactFrame, null, 1, 0, null, token).Single().Solution;
        var pullFrame = FFractalAnalysis.CheckBarFailures(frame, intactFrame, null, 1, 0, null, token, true).Single().Solution;
        Check(intactFrame.Converged && staticFrame.Converged && pullFrame.Converged, "Both frame failure cases converge");
        Near(pullFrame.PullDownLoads[8], -500, 1e-8, "Frame release acts downward at the loaded node");
        Near(pullFrame.PullDownLoads[2], 500, 1e-8, "Frame release acts upward at the support");
        Near(pullFrame.PullDownLoads[4], -1500000, 1e-5, "Frame release includes end moments");
        Near(pullFrame.U[8] / staticFrame.U[8], 1.5, 1e-8, "Frame release is added once");
        using (var lira = new StringWriter(CultureInfo.InvariantCulture))
        {
            AspLiraExport.Write(lira, frame.Nodes, frame.Bars, 0, false, null, pullFrame.PullDownLoads);
            Check(lira.ToString().Contains("1 0 5 ") && lira.ToString().Contains("2 0 3 "), "PullDown export retains forces and moments");
        }

        var truss = new FModel();
        truss.AddNode(0, 0, 0).Fixed = true;
        truss.AddNode(1000, 0, 1000).Fixed = true;
        truss.AddNode(0, 1000, 1000).Fixed = true;
        truss.AddNode(0, 0, 1000).Fz = -1000;
        for (int i = 0; i < 3; i++) settings.SetBarSectionAndStiffness(truss.AddBar(i, 3, 0), area, inertia);
        settings.SetBarSectionAndStiffness(truss.AddBar(0, 3, 0), area, inertia);
        var intact = AspTrussSolver.Solve(truss, -1, null, false, token);
        var ordinary = AspTrussSolver.Solve(truss, 0, intact, false, token);
        var pull = AspTrussSolver.Solve(truss, 0, intact, false, token, pullDown: true);
        Check(intact.Converged && ordinary.Converged && pull.Converged, "Both truss failure cases converge");
        Check(ordinary.PullDownLoads == null && truss.Nodes[3].Fz == -1000, "Shared nodal load is unchanged");
        Near(pull.PullDownLoads[8], -500, 1e-8, "Truss release has the correct sign at the free end");
        Near(ordinary.AxialForces[3], -1000, 1e-8, "Static removal retains the original applied load");
        Near(pull.AxialForces[3], -1500, 1e-8, "PullDown adds the original axial release once");

        Near(AspTrussResistance.Phi(2), 0.877, 0.0006, "SP 16 table D.1 curve a");
        Near(AspTrussResistance.Phi(4), 0.475, 0.000001, "SP 16 formula (8) cap beyond 3.8");
        var primary = new AspTrussResistance(truss, truss.Bars[0], 155 * Math.Sqrt(inertia / area), settings);
        Near(primary.Utilization(-0.4 * primary.Compression), 155.0 / 150, 1e-9, "SP 16 table 32 case 1a");
        var tension = new AspTrussResistance(truss, truss.Bars[0], 401 * Math.Sqrt(inertia / area), settings);
        Near(tension.Utilization(1000), 401.0 / 400, 1e-9, "SP 16 table 33 static tension");
        Check(!AspFractalSettings.FromText("").FailurePullDown && !AspFractalSettings.FromText("").TrussCheckSp16,
            "Older settings use the original checks");
        var read = AspFractalSettings.FromText(settings.ToText());
        Check(read.FailurePullDown && read.TrussCheckSp16 && read.Sp16GammaC == 0.9, "New modes persist in settings");

        foreach (var method in AspTrussMethods.All)
        {
            var model = new FModel();
            model.AddNode(-500, 0, 0).Fixed = true;
            model.AddNode(500, 0, 0).Fixed = true;
            model.AddNode(0, -500, 0).Fixed = true;
            model.AddNode(0, 500, 0).Fixed = true;
            model.AddNode(0, 0, 500).Fz = -1200;
            for (int i = 0; i < 4; i++) settings.SetBarSectionAndStiffness(model.AddBar(i, 4, 0), area, inertia);
            settings.Solver = method.Kind;
            var run = method.Solve(model, settings, 0, false, null, token);
            Check(run.Baseline.Converged && run.Scenarios.Count > 0 && run.MassHistory.Length > 0 &&
                run.Scenarios.All(item => item.Solution.Converged && item.Solution.PullDownLoads?.Length == 12),
                method.Name + " uses PullDown when checking survivors");
            var envelope = new AspTrussEnvelope(model, run.Baseline, run.Scenarios, settings);
            Check(envelope.Importance.All(value => value <= 1) && model.Bars.Where(bar => !bar.Disabled)
                .All(bar => AspTrussResistance.WallExempt(bar.A, bar.Iy, settings)),
                method.Name + " saves a candidate satisfying SP 16");
        }
    }

    private static void DirectedEnumeration()
    {
        var s = new AspFractalSettings { Solver = AspSolverKind.Exhaustive, TrussMode = true, Depth = 0,
            TrussCheckSp16 = true, TrussUseCatalog = true, TrussPipeTypesPerLevel = 1, IntactOnly = true,
            ExhaustiveSeconds = 0, ExhaustiveRemoveOtherBars = false, ExhaustiveWorkers = 1,
            AllowedTrussPipes = "89x3 114×4; 159х5 193,7x4 89x3", FailureScenarioCount = 89 };
        Check(s.GetTrussPipes().Length == 4, "catalog accepts common separators and removes duplicates");
        var p = new[] { new FVec3(0,0,0), new FVec3(3000,0,0), new FVec3(3000,3500,0), new FVec3(0,3500,0) };
        var original = FractalGridBuilder.Build(p,p,s).Model;
        var baseline = AspExhaustiveTruss.Run(original,s,null,CancellationToken.None);
        Check(baseline.SearchCompleted && baseline.Baseline.Converged, "plain catalog minimum");
        s.DirectedExhaustive = true;
        var copy = AspFractalSettings.FromText(s.ToText());
        Check(copy.DirectedExhaustive && copy.FailureScenarioCount == 89 && copy.GetTrussPipes().Length == 4,
            "directed enumeration, failures and restricted catalog round trip");
        foreach (bool seed in new[] { false, true })
        {
            copy.ExhaustiveUseFractalSeed = seed;
            var model = FractalGridBuilder.Build(p,p,copy).Model;
            var result = AspExhaustiveTruss.Run(model,copy,null,CancellationToken.None);
            Check(result.SearchCompleted && result.Baseline.Converged, "directed search completes");
            Near(model.GetMassKg(),original.GetMassKg(),1e-6,"priority preserves exact minimum");
        }
        Check(!copy.MirrorFirstExhaustive && !copy.CoarseExhaustive, "old search priorities unchanged");
        copy.MirrorFirstExhaustive = copy.CoarseExhaustive = true;
        copy = AspFractalSettings.FromText(copy.ToText());
        Check(copy.MirrorFirstExhaustive && copy.CoarseExhaustive, "search priorities persist");
        foreach (bool seed in new[] { false, true })
        {
            copy.ExhaustiveUseFractalSeed = seed;
            copy.ExhaustiveWorkers = seed ? 2 : 1;
            var model = FractalGridBuilder.Build(p,p,copy).Model;
            var result = AspExhaustiveTruss.Run(model,copy,null,CancellationToken.None);
            Check(result.SearchCompleted && result.Baseline.Converged, "coarse and mirror search completes");
            Near(model.GetMassKg(),original.GetMassKg(),1e-6,"mirror priority retains asymmetric optimum");
        }
        var test = AspFractalSettings.FromText(copy.ToText());
        test.ExhaustiveWorkers = 1;
        test.ExhaustiveUseFractalSeed = false;
        test.Depth = 1;
        test.TrussPipeTypesPerLevel = 2;
        test.SolveLimit = 1;
        var symmetric = FractalGridBuilder.Build(p,p,test).Model;
        var mirror = new AspTrussSymmetry(symmetric);
        var prefix = AspExhaustiveTruss.Run(symmetric,test,null,CancellationToken.None);
        Check(prefix.Interrupted && prefix.SolverCalls == 1 && prefix.Baseline.Converged &&
            symmetric.Bars.Any(b => b.Disabled) && symmetric.Bars.All(b => mirror[b.Index].All(i =>
            b.Disabled == symmetric.Bars[i].Disabled && (b.Disabled || b.A == symmetric.Bars[i].A))),
            "paired members share presence and sections during symmetric pass");
        var skew = FractalGridBuilder.Build(p,p,test).Model;
        skew.Nodes.First(n => !n.Fixed && n.X == 0).Fz -= 10;
        var fallback = AspExhaustiveTruss.Run(skew,test,null,CancellationToken.None);
        Check(fallback.Summary.Contains("Зеркальный проход пропущен"), "asymmetric load bypasses paired pass");
        copy.ExhaustiveWorkers = 1;

        copy.SolveLimit = 3;
        var limited = AspExhaustiveTruss.Run(FractalGridBuilder.Build(p,p,copy).Model,copy,null,CancellationToken.None);
        Check(!limited.SearchCompleted && limited.Interrupted && limited.SolverCalls == 3, "no premature proof after budget");
        copy.AllowedTrussPipes = "114x4 999x3";
        Reject(() => copy.GetTrussPipes(), "unknown pipe is not silently dropped");
        copy.AllowedTrussPipes = "159x";
        Reject(() => copy.GetTrussPipes(), "invalid token is rejected");
    }

    private static void RectangularMirrors()
    {
        var settings = new AspFractalSettings { TrussMode = true, TrussCheckSp16 = true,
            TrussUseCatalog = true, MirrorFractal = true, IncludeSelfWeight = false };
        var points = new[] { new FVec3(0,0,0), new FVec3(10000,0,0),
            new FVec3(10000,15000,0), new FVec3(0,15000,0) };
        var rotated = points.Reverse().Select(q => new FVec3(12100 + q.X*Math.Cos(.37) - q.Y*Math.Sin(.37),
            -3100 + q.X*Math.Sin(.37) + q.Y*Math.Cos(.37), 3000)).ToArray();
        foreach (var p in new[] { points, rotated })
        for (int d = 0; d <= 5; d++)
        {
            settings.Depth = d;
            int n = 1 << d;
            var grid = FractalGridBuilder.Build(p, p, settings);
            var m = grid.Model;
            Check(grid.Supports == 4 && m.Nodes.Count == 2*(n+1)*(n+1) && grid.RectangularCells == n*n,
                "10 x 15 m, four corner supports, recursive depth " + d);
            Check(m.Bars.Count == (n+1)*(n+1) + 8*n*(n+1) + 8*n*n &&
                m.Bars.Select(b => (Math.Min(b.NodeA,b.NodeB),Math.Max(b.NodeA,b.NodeB))).Distinct().Count() == m.Bars.Count,
                "unique edges, posts and complete panel alternatives");
            Check(m.PerimeterBars.Count == 12*n, "perimeter follows rotated edges and includes posts");
            Near(-m.Nodes.Sum(q => q.Fz), 375000, 1e-5, "tributary loading is conserved");
            if (d == 2) Check(grid.BarsByLevel.SequenceEqual(new[] { 80, 37, 196 }), "bar hierarchy");
            new AspTrussSymmetry(m);
            m.Nodes[0].Fz += 10;
            Reject(() => new AspTrussSymmetry(m), "unbalanced loads must not be mirrored");
        }

        settings.Depth = 2;
        settings.IncludeSelfWeight = true;
        var original = FractalGridBuilder.Build(points, points, settings).Model;
        var model = FractalGridBuilder.Build(points, points, settings).Model;
        var symmetry = new AspTrussSymmetry(model);
        var run = AspTrussOptimization.Run(model, settings, -1, false, null, CancellationToken.None);
        Check(run.Baseline.Converged && model.Bars.Any(b => b.Disabled), "mirror design converges and removes members");
        foreach (var bar in model.Bars)
            Check(symmetry[bar.Index].All(i => model.Bars[i].Disabled == bar.Disabled &&
                (bar.Disabled || (model.Bars[i].A == bar.A && model.Bars[i].Iy == bar.Iy &&
                Math.Abs(run.Baseline.AxialForces[i] - run.Baseline.AxialForces[bar.Index]) < .001))),
                "mirror topology, sections and axial forces");
        foreach (var q in model.Nodes)
            foreach (var t in model.Nodes.Where(t => t.Z == q.Z && (t.X == q.X || t.X + q.X == 10000)
                && (t.Y == q.Y || t.Y + q.Y == 15000)))
                Near(run.Baseline.U[6*q.Index+2], run.Baseline.U[6*t.Index+2], 1e-7, "mirror deflection");
        var thin = settings.GetTrussPipes().OrderBy(p => p.Area).First();
        var expected = model.Bars.Select(b => b.Disabled ? thin : (b.A,b.Iy)).ToArray();
        AspTrussOptimization.RestoreThinMembers(model, original, settings, thin);
        Check(model.Bars.All(b => !b.Disabled && b.A == expected[b.Index].Item1 && b.Iy == expected[b.Index].Item2),
            "only pruned members are restored at the minimum size");
        settings.Solver = AspSolverKind.Annealing;
        settings.FractalStartKind = AspFractalStartKind.Thin;
        settings.SolveLimit = 4500;
        var restored = AspFractalSettings.FromText(settings.ToText());
        Check(restored.MirrorFractal && restored.SolveLimit == 4500 && restored.Solver == settings.Solver &&
            restored.FractalStartKind == settings.FractalStartKind, "mirror, budget, method and thin start survive round trip");
    }

    private static void SeparateLoadsAndMirrors()
    {
        var s = new AspFractalSettings { TrussMode = true, Solver = AspSolverKind.Exhaustive,
            TrussCheckSp16 = true, TrussUseCatalog = true, Depth = 0, ExhaustiveWorkers = 1, ExhaustiveSeconds = 0,
            ExhaustiveRemoveOtherBars = false, ExhaustiveUseFractalSeed = false, TrussPipeTypesPerLevel = 1,
            SeparateCombinations = true, LongLoadKPa = 0.3, LongDesignFactor = 1.15, ServiceQ = 0.6,
            PermanentLoadKPa = 1, AreaLoadKPa = 1.5, NodeLoadN = 10, AllowedTrussPipes = "159x4 219x5 325x6 426x9" };
        Reject(s.ValidateTruss, "failure span must be explicit");
        s.FailureSpanMm = 6000;
        s.ReduceMirrors = true;
        s = AspFractalSettings.FromText(s.ToText());
        Check(s.Separate && s.ReduceMirrors && s.ServiceQ == 0.6 && s.FailureSpanMm == 6000 &&
            s.LongLoadKPa == 0.3 && s.LongDesignFactor == 1.15, "split settings persist");
        var old = AspFractalSettings.FromText("TrussMode=True");
        Check(!old.Separate && !old.ReduceMirrors, "legacy defaults");
        var pass = new FSolverResult { Converged = true, MaxTranslation = 450, MaxVerticalDisplacement = 200,
            Service = new FSolverResult { Converged = true, MaxVerticalDisplacement = 50 } };
        Check(s.PassMovement(pass,true) && s.PassMovement(pass,false) && !old.PassMovement(pass,false), "vertical thresholds inclusive");
        pass.MaxVerticalDisplacement += 0.001;
        pass.Service.MaxVerticalDisplacement += 0.001;
        Check(!s.PassMovement(pass,true) && !s.PassMovement(pass,false), "distinct limits enforced");
        var p = Square();
        var m = FractalGridBuilder.Build(p,p,s).Model;
        var calls = new AspTrussCalls { Settings = s };
        var token = CancellationToken.None;
        var strength = calls.Solve(m,-1,null,false,token);
        var service = calls.Solve(m,-1,null,false,token,kind:AspLoadCase.Service);
        double w = 9.80665*m.GetMassKg();
        double g = 36000 + 10*m.Nodes.Count(n => !n.Fixed);
        Near(-strength.TotalAppliedLoadZ,1.1*g+1.05*w+1.15*10800+1.3*54000,1e-6,"factored load");
        Near(-service.TotalAppliedLoadZ,g+w+10800+.6*54000,1e-6,"service load");
        var failure = calls.Solve(m,0,strength,false,token,pullDown:true);
        Near(-strength.BeforeFailure.TotalAppliedLoadZ,g+w+10800+.35*54000,1e-6,"pull down reference load");
        Check(failure.PullDownLoads != null && calls.Count == 4, "special combination before release counted");
        calls.Solve(m,1,strength,false,token,pullDown:true);
        Check(calls.Count==5, "special reference reused for same model");
        s.SnowLoad = true;
        Near(-calls.Solve(m,-1,null,false,token,kind:AspLoadCase.Accident).TotalAppliedLoadZ,g+w+10800+.5*54000,1e-6,"snow reduction");
        Near(s.DesignQ,1.4,0,"snow factor");
        s.SnowLoad=false;
        s.AreaLoadKPa=2;
        Near(s.DesignQ,1.2,0,"two kPa boundary");
        s.AreaLoadKPa=1.5;
        var map = new AspTrussSymmetry(m,true).Maps;
        int index = Enumerable.Range(0,m.Bars.Count).First(i=>map[0][i]!=i);
        int twin = map[0][index];
        int mask = AspDiscreteTrussSearch.ReflectionMask(m,map);
        Check(mask==7,"all reflections available");
        m.Bars[Math.Min(index,twin)].A *= 2;
        Check(!AspDiscreteTrussSearch.FirstSections(m,map,mask),"equal layout, mirrored unequal sections");
        m.Bars[Math.Min(index,twin)].Disabled = true;
        Check(AspDiscreteTrussSearch.ReflectionMask(m,map)<0,"mirror duplicate rejected");
        s.IntactOnly=true;
        var asym = FractalGridBuilder.Build(p,p,s).Model;
        asym.Nodes[0].ShortZ += 1;
        Check(AspExhaustiveTruss.Run(asym,s,null,token).Summary.Contains("Обход без исключения"), "load components break symmetry");
        s.IntactOnly=false;
        s.NodeLossMode=AspNodeLossMode.AllowLocalLoss;
        Check(AspExhaustiveTruss.Run(FractalGridBuilder.Build(p,p,s).Model,s,null,token).Summary.Contains("Обход без исключения"),
            "local loss disables reduction");
        s.IntactOnly=true;
        s.NodeLossMode=AspNodeLossMode.PreserveAll;
        s.ReduceMirrors=false;
        var a=FractalGridBuilder.Build(p,p,s).Model;
        var full=AspExhaustiveTruss.Run(a,s,null,token);
        s.ReduceMirrors=true;
        s.ExhaustiveWorkers=2;
        s.MirrorFirstExhaustive=true;
        s.CoarseExhaustive=true;
        var b=FractalGridBuilder.Build(p,p,s).Model;
        var reduced=AspExhaustiveTruss.Run(b,s,null,token);
        Check(full.SearchCompleted && reduced.SearchCompleted && full.Baseline.Service?.Converged==true &&
            reduced.Baseline.Service?.Converged==true && reduced.Summary.Contains("Пропущено зеркальных"), "parallel mirror search");
        Near(a.GetMassKg(),b.GetMassKg(),1e-6,"same minimum with combined priorities");
        s.TrussDisplacementMm=1e-10;
        var none=AspExhaustiveTruss.Run(FractalGridBuilder.Build(p,p,s).Model,s,null,token);
        Check(none.SearchCompleted && !none.Baseline.Converged,"service check actually rejects");
    }

    public static void Main(string[] args)
    {
        LiraExport(args.Length > 0 ? args[0] : null);
        Geometry();
        NtpVerification();
        LoadCases();
        Cantilever();
        RelativeStiffness();
        CatalogSections();
        HingedTruss();
        RectangularTruss();
        ExhaustiveTruss();
        AlternatePaths();
        FailurePolicies();
        AspDiscreteTrussSearch.CheckAdjoint(Check);
        AspDiscreteTrussSearch.CheckHybrid(Check);
        AspDiscreteTrussSearch.CheckMultiscale(Check);
        AdaptiveGraph();
        NeighborhoodSearch();
        ContinuousSearch();
        SharedFractalStart();
        MixedPipeSizes();
        RectangularMirrors();
        DirectedEnumeration();
        SeparateLoadsAndMirrors();
        PullDownAndSp16();
        Console.WriteLine($"Passed {_passed} checks.");
    }
    private static void NtpVerification()
    {
        var random = new Random(4253);
        var areas = new[] {1d, 1.1, 2.5, 3, 5, 6, 10};
        var lengths = Enumerable.Range(0, 24).Select(i => (double)random.Next(1, 20)).ToArray();
        var levels = new[] {Enumerable.Range(0, 12).ToArray(), Enumerable.Range(12, 12).ToArray()};
        for (int k = 1; k <= 4; k++)
        for (int seed = 0; seed < 12; seed++)
        {
            var req = lengths.Select(x => random.Next(-1, areas.Length)).ToArray();
            var projected = AspDiscreteTrussSearch.NtpRound(req, lengths, areas, k, levels);
            foreach (var level in levels)
            {
                var active = level.Where(i => req[i] >= 0).ToArray();
                Check(level.All(i => req[i] < 0 ? projected[i] == -1 : projected[i] >= req[i]) &&
                    active.Select(i => projected[i]).Distinct().Count() <= k, "NTP profile and membership limits");
                double optimum = double.PositiveInfinity;
                for (int mask = 1; mask < 1 << areas.Length; mask++)
                {
                    var subset = Enumerable.Range(0, areas.Length).Where(i => (mask & (1<<i)) != 0).ToArray();
                    if (subset.Length > k || active.Any(i => req[i] > subset.Last())) continue;
                    double cost = active.Sum(i => lengths[i] * areas[subset.First(j => j >= req[i])]);
                    optimum = Math.Min(optimum, cost);
                }
                Near(active.Sum(i => lengths[i] * areas[projected[i]]), optimum, 1e-7, "NTP fixed-index DP vs enumeration");
            }
        }
        foreach (var method in new[] {AspSolverKind.Ntp, AspSolverKind.MultiNtp})
        {
            var s = new AspFractalSettings { Solver = method, TrussMode = true, TrussUseCatalog = true,
                TrussCheckSp16 = true, TrussPipeTypesPerLevel = 3, SeparateCombinations = true, Depth = 2,
                ExhaustiveUseFractalSeed = false, ExhaustiveSeconds = 0, ExhaustiveWorkers = 1, SolveLimit = 4000, FailureSpanMm = 10000 };
            Check(AspFractalSettings.FromText(s.ToText()).Solver == method, "NTP settings round trip");
            var ring = new[] {new FVec3(0,0,0), new FVec3(10000,0,0), new FVec3(10000,15000,0), new FVec3(0,15000,0)};
            foreach (bool intact in new[] {true, false})
            {
                s.IntactOnly = intact;
                var m = FractalGridBuilder.Build(ring,ring,s).Model;
                var r = AspTrussMethods.Get(method).Solve(m,s,-1,false,null,CancellationToken.None);
                Check(r.SolverCalls > 0 && r.SolverCalls <= s.SolveLimit && !r.SearchCompleted &&
                    r.Baseline.Converged && GraphComparison.Recheck(m,s) &&
                    r.Scenarios.Count == (intact ? 0 : m.Bars.Count(b=>!b.Disabled)), "NTP verified and budgeted " + method + " intact="+intact+" "+r.Summary);
                if (method != AspSolverKind.MultiNtp) continue;
                var p = s.BranchCopy();
                p.Solver = AspSolverKind.MultiStart;
                p.SolveLimit = 2800;
                var a = FractalGridBuilder.Build(ring,ring,p).Model;
                var prefix = AspTrussMethods.Get(p.Solver).Solve(a,p,-1,false,null,CancellationToken.None);
                Check(prefix.SolverCalls <= r.SolverCalls && (!prefix.Baseline.Converged || m.GetMassKg() <= a.GetMassKg()+1e-7),
                    "MultiNtp preserves the prefix incumbent");
            }
        }
        var r6 = new AspFractalSettings { Solver = AspSolverKind.Ntp, TrussMode = true, TrussUseCatalog = true,
            TrussCheckSp16 = true, TrussPipeTypesPerLevel = 1, StructuralDepthMm = 1000, Depth = 2, IntactOnly = false,
            ExhaustiveUseFractalSeed = false, SeparateCombinations = true, ExhaustiveSeconds = 0, SolveLimit = 6000,
            FailureSpanMm = 10000, AllowedTrussPipes="83x2.5 89x2.5 102x3 108x3 114x3 133x3 159x4 193.7x4 219x5 244.5x5 273x6 325x6 377x8 426x9" };
        var outline = new[] { new FVec3(0,0,0),new FVec3(10000,0,0),new FVec3(10000,15000,0),new FVec3(0,15000,0) };
        var supports = outline.Concat(new[]{new FVec3(0,7500,0),new FVec3(10000,7500,0)}).ToArray();
        var model6 = FractalGridBuilder.Build(outline,supports,r6).Model;
        var result6 = AspTrussMethods.Get(r6.Solver).Solve(model6,r6,-1,false,null,CancellationToken.None);
        Check(result6.Baseline.Converged && result6.SolverCalls <= r6.SolveLimit && GraphComparison.Recheck(model6,r6)
            && result6.Scenarios.Count == model6.Bars.Count(b => !b.Disabled), "NTP constrained start, six supports");
    }
}


