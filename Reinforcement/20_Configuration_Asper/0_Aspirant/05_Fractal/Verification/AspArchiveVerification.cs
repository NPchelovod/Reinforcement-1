using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Xml;
using Reinforcement.Aspirant;

internal static class AspArchiveVerification
{
    private static int _checks;
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        _checks++;
    }

    private static AspCalculation Calculate(AspArchive archive, AspFractalSettings settings, int number, int excluded)
    {
        var model = archive.CreateModel(settings);
        var solution = new FCgSolver().Solve(model, 1e-8, 20000, null, excluded, CancellationToken.None);
        Check(solution.Converged, "Control model must converge.");
        return new AspCalculation
        {
            Number = number, Settings = settings.ToText(), Summary = "Нагрузка и перемещения",
            Nodes = model.Nodes.ToArray(), Bars = model.Bars.ToArray(),
            Cases = new[] { new AspResultCase("Сценарий", solution, excluded, null) { Scale = 2 } }
        };
    }

    private static void RoundTrip(AspArchive expected, AspArchive actual)
    {
        actual.Validate();
        Check(actual.SchemeId == expected.SchemeId && actual.Settings == expected.Settings, "Scheme identity and settings");
        Check(actual.Beams[0].RevitId == expected.Beams[0].RevitId && actual.Beams[0].UniqueId == expected.Beams[0].UniqueId,
            "Exact 64-bit Revit ID");
        Check(actual.Nodes.Select(node => node.X).SequenceEqual(expected.Nodes.Select(node => node.X)), "Original coordinates");
        Check(actual.LoadFaces.Length == expected.LoadFaces.Length, "Load faces");
        Check(actual.Calculations.Select(run => run.Number).SequenceEqual(new[] { 1, 2 }), "Both calculation tabs");
        var history = actual.Calculations[0];
        Check(history.OptimizationSeconds == 3.75 &&
            history.MassHistory.Select(point => point.Seconds).SequenceEqual(new[] { 0.125, 2.5 }) &&
            history.MassHistory.Select(point => point.MassKg).SequenceEqual(new[] { 110.5, 102.25 }),
            "Mass history and total solve time survive JSON and spreadsheet round trips.");
        Check(actual.Calculations[1].OptimizationSeconds == null && actual.Calculations[1].MassHistory.Length == 0,
            "A calculation without recorded history survives the round trip.");
        Check(actual.Calculations[1].Cases[0].ExcludedBar == 0 && actual.Calculations[1].Cases[0].Scale == 2, "Exclusion and view scale");
        Check(actual.Calculations[1].Cases[1].Solution.Residual == double.PositiveInfinity, "Nonconverged case");
        var actualRelease = actual.Calculations[1].Cases[0].Solution.PullDownLoads;
        Check(actualRelease.SequenceEqual(expected.Calculations[1].Cases[0].Solution.PullDownLoads) &&
            actual.Calculations[0].Cases[0].Solution.PullDownLoads == null, "PullDown endpoint forces and moments survive round trips.");
        var failed = actual.Calculations[1].Cases[1].Solution;
        Check(failed.RemovedNodes.SequenceEqual(new[] { expected.Nodes.Length - 1 }) && failed.RemovedLoadZ == -1200,
            "Lost nodes and loads survive JSON and spreadsheet round trips");
        Check(actual.Calculations[1].Bars[0].Disabled, "Design exclusion survives JSON and spreadsheet round trips");
        Check(actual.Calculations[1].Bars[0].E == expected.Calculations[1].Bars[0].E, "Individual factor");
        var u = actual.Calculations[1].Cases[0].Solution.U;
        var original = expected.Calculations[1].Cases[0].Solution.U;
        Check(u.Length == original.Length && u.Zip(original, (a, b) => Math.Abs(a - b) < 1e-10).All(ok => ok),
            "Six displacement components per node");
        Check(actual.Calculations[0].Cases[0].Solution.BendingMoments.Length == expected.Bars.Length, "Indexed bar forces");
    }

    private static void EditCell(string path, int sheet, string address, string value)
    {
        using (var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite))
        using (var book = new ZipArchive(file, ZipArchiveMode.Update))
        {
            string name = "xl/worksheets/sheet" + sheet + ".xml";
            var entry = book.GetEntry(name);
            var xml = new XmlDocument();
            using (var input = entry.Open()) xml.Load(input);
            var ns = new XmlNamespaceManager(xml.NameTable);
            ns.AddNamespace("x", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
            xml.SelectSingleNode("//x:c[@r='" + address + "']/x:v", ns).InnerText = value;
            entry.Delete();
            using (var output = book.CreateEntry(name).Open()) xml.Save(output);
        }
    }

    public static void Main(string[] args)
    {
        var settings = new AspFractalSettings { Depth = 1, IncludeSelfWeight = false, UsePipeCatalog = false };
        var corners = new[] { new FVec3(0, 0, 3000), new FVec3(6000, 0, 3000),
            new FVec3(6000, 6000, 3000), new FVec3(0, 6000, 3000) };
        var archive = AspArchive.Create(FractalGridBuilder.Build(corners, corners, settings), settings, "Два расчёта");
        for (int i = 0; i < archive.Beams.Length; i++)
            archive.Beams[i] = new AspBeamIdentity { RevitId = 9223372036854775000L + i, UniqueId = "beam-" + i };
        var first = Calculate(archive, settings, 1, -1);
        first.OptimizationSeconds = 3.75;
        first.MassHistory = new[]
        {
            new AspMassPoint { Seconds = 0.125, MassKg = 110.5 },
            new AspMassPoint { Seconds = 2.5, MassKg = 102.25 }
        };
        settings.AreaLoadKPa *= 2;
        archive.Bars[0].MemberFactor = 1.5;
        archive.Nodes[archive.Nodes.Length - 1].Fx = 125;
        var second = Calculate(archive, settings, 2, 0);
        second.Cases = second.Cases.Concat(new[]
        {
            new AspResultCase("Равновесие не найдено", new FSolverResult
            {
                Residual = double.PositiveInfinity, RemovedNodes = new[] { archive.Nodes.Length - 1 }, RemovedLoadZ = -1200
            }, 1, null)
        }).ToArray();
        second.Cases[0].Solution.PullDownLoads = new double[] { 123, 0, -456, 0, 7890, 0, -123, 0, 456, 0, -7890, 0 };
        second.Bars[0].Disabled = true;
        archive.Calculations = new[] { first, second };
        Check(second.Bars[0].E == first.Bars[0].E * 1.5, "Individual factor affects next solve.");
        Check(second.Nodes.Sum(node => node.Fz) < first.Nodes.Sum(node => node.Fz), "New load applied without remeshing.");
        Check(second.Nodes.Sum(node => node.Fx) == 125, "A manually entered nodal load survives a pressure change.");
        Check(second.Nodes.Select(node => node.Z).SequenceEqual(first.Nodes.Select(node => node.Z)), "Coordinate consistency");
        archive.Validate();
        string folder = Path.Combine(args[0], "Автосохранение", "Вложенная папка");
        var chunks = AspArchiveFiles.Pack(archive, out var packed);
        string auto = AspArchiveFiles.AutoSave(folder, archive.SchemeId, second.Number, packed);
        string repeat = AspArchiveFiles.AutoSave(folder, archive.SchemeId, second.Number, packed);
        Check(auto != repeat && Directory.GetFiles(folder, "*.json").Length == 2, "No autosave is overwritten");
        RoundTrip(AspArchiveFiles.Unpack(chunks), AspArchiveFiles.Load(auto, false));
        try
        {
            AspArchiveFiles.AutoSave(folder, archive.SchemeId, second.Number, new byte[128]);
            Check(false, "Broken payload must not be published.");
        }
        catch (InvalidDataException)
        {
            Check(Directory.GetFiles(folder).Length == 2, "Failed save leaves no temporary or corrupt JSON");
        }
        var old = archive.Copy();
        old.Version = 1;
        old.Validate();
        Check(old.Version == AspArchive.CurrentVersion, "Archive version 1 can be upgraded");

        foreach (bool excel in new[] { false, true })
        {
            string path = Path.Combine(args[0], excel ? "archive.xlsx" : "archive.json");
            AspArchiveFiles.Save(path, archive, excel);
            AspArchiveFiles.Save(path, archive, excel);
            RoundTrip(archive, AspArchiveFiles.Load(path, excel));
            if (excel)
            {
                EditCell(path, 2, "B2", "25");
                EditCell(path, 3, "F2", "2");
                var edited = AspArchiveFiles.Load(path, true);
                Check(edited.Nodes[0].X == 25 && edited.Calculations[0].Nodes[0].X == archive.Nodes[0].X,
                    "Edited Excel input coordinates leave historic coordinates intact.");
                var model = edited.CreateModel(AspFractalSettings.FromText(edited.Settings));
                Check(model.Bars[0].E == edited.Bars[0].E * 2, "Edited Excel coefficient affects next solve.");
            }
        }
        RoundTrip(archive, AspArchiveFiles.Unpack(AspArchiveFiles.Pack(archive)));

        var catalogSettings = AspFractalSettings.FromText(archive.Settings);
        catalogSettings.UsePipeCatalog = true;
        catalogSettings.IncludeSelfWeight = true;
        catalogSettings.PermanentLoadKPa = 0;
        catalogSettings.AreaLoadKPa = 0;
        var catalogModel = archive.CreateModel(catalogSettings);
        Check(catalogModel.Bars[0].E == catalogSettings.E_MPa && catalogModel.Bars[0].A != archive.Bars[0].A,
            "Catalog reevaluation changes the pipe instead of the modulus.");
        Check(Math.Abs(catalogModel.Nodes.Sum(node => node.Fz) + catalogModel.GetMassKg() * 9.80665) < 1e-6,
            "Catalog pipe mass sets the new self-weight.");
        Check(catalogModel.Nodes.Sum(node => node.Fx) == 125, "Catalog reevaluation preserves additional loads.");
        var catalogRun = Calculate(archive, catalogSettings, 3, -1);
        archive.Calculations = archive.Calculations.Concat(new[] { catalogRun }).ToArray();
        foreach (bool excel in new[] { false, true })
        {
            string path = Path.Combine(args[0], excel ? "catalog.xlsx" : "catalog.json");
            AspArchiveFiles.Save(path, archive, excel);
            var recovered = AspArchiveFiles.Load(path, excel).Calculations[2];
            var settingsFromArchive = AspFractalSettings.FromText(recovered.Settings);
            var pipe = settingsFromArchive.DisplayPipe(recovered.Bars[0]);
            var expected = catalogSettings.DisplayPipe(catalogRun.Bars[0]);
            Check(settingsFromArchive.UsePipeCatalog && pipe == expected, "Catalog pipe survives archive round trip.");
        }

        var rectangularSettings = new AspFractalSettings { Depth = 0, TrussMode = true, BuildDownward = true,
            IncludeSelfWeight = false, PermanentLoadKPa = 1, AreaLoadKPa = 0 };
        var rectangular = AspArchive.Create(FractalGridBuilder.Build(corners, corners, rectangularSettings),
            rectangularSettings, "Прямоугольная схема");
        for (int i = 0; i < rectangular.Beams.Length; i++)
            rectangular.Beams[i] = new AspBeamIdentity { RevitId = i + 1, UniqueId = "rectangular-" + i };
        foreach (bool excel in new[] { false, true })
        {
            string path = Path.Combine(args[0], excel ? "rectangular.xlsx" : "rectangular.json");
            AspArchiveFiles.Save(path, rectangular, excel);
            var restored = AspArchiveFiles.Load(path, excel);
            Check(restored.Bars.Select(b => (b.CrossesAnother, b.PlanCrossing))
                .SequenceEqual(rectangular.Bars.Select(b => (b.CrossesAnother, b.PlanCrossing))),
                "Crossing flags and signed plan groups survive archive round trip.");
            Check(restored.LoadFaces.Single().D == rectangular.LoadFaces.Single().D && restored.LoadFaces.Single().D >= 0,
                "The fourth load corner survives archive round trip.");
            var restoredSettings = AspFractalSettings.FromText(restored.Settings);
            var restoredModel = restored.CreateModel(restoredSettings);
            Check(restoredSettings.BuildDownward && restoredModel.Nodes.Where(n => n.Fixed).All(n => n.Z == 3000) &&
                Math.Abs(restoredModel.Nodes.Sum(n => n.Fz) + 36000) < 1e-7,
                "Recalculating the archive preserves upper supports and the rectangular pressure.");
        }

        var broken = archive.Copy();
        broken.Bars = (FBar[])archive.Bars.Clone();
        broken.Bars[0] = archive.Bars[0].Copy();
        broken.Bars[0].NodeA = broken.Nodes.Length;
        try { broken.Validate(); }
        catch (InvalidOperationException)
        {
            _checks++;
            Console.WriteLine($"Passed {_checks} archive checks.");
            return;
        }
        throw new InvalidOperationException("Invalid topology must be rejected.");
    }
}
