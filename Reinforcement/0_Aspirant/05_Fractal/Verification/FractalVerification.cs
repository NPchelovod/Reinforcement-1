using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    public static void Main()
    {
        Geometry();
        LoadCases();
        Cantilever();
        RelativeStiffness();
        Console.WriteLine($"Passed {_passed} checks.");
    }
}
