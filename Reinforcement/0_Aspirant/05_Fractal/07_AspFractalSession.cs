using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;

namespace Reinforcement.Aspirant
{
    public sealed class FBeamBinding
    {
        public int BarIndex;
        public ElementId BeamId = ElementId.InvalidElementId;
        public ElementId PointA = ElementId.InvalidElementId;
        public ElementId PointB = ElementId.InvalidElementId;
    }

    public static class AspFractalSession
    {
        private static readonly Dictionary<Document, DocumentScheme> Schemes = new Dictionary<Document, DocumentScheme>();
        private static readonly object RequestLock = new object();
        private static ExternalEvent _externalEvent;
        private static RevitRequest _pending;
        internal static event Action<Document> SchemeChanged;

        internal static void CheckIdle()
        {
            if (AspFractalRunner.IsRunning)
                throw new InvalidOperationException("Дождитесь завершения расчёта или остановите его.");
        }

        internal static DocumentScheme GetScheme(Document doc) =>
            doc != null && Schemes.TryGetValue(doc, out var scheme) ? scheme : null;

        internal static DocumentScheme Restore(Document doc)
        {
            if (doc == null) return null;
            var cached = GetScheme(doc);
            if (cached != null && AspArchiveStorage.Revision(doc.GetElement(cached.StorageId) as DataStorage) == cached.Revision)
                return cached;

            foreach (var closed in Schemes.Keys.Where(key => !key.IsValidObject).ToArray()) Schemes.Remove(closed);
            var storage = AspArchiveStorage.Find(doc).OrderByDescending(AspArchiveStorage.SavedTicks).FirstOrDefault();
            if (storage == null)
            {
                Schemes.Remove(doc);
                return null;
            }
            var archive = AspArchiveStorage.Load(storage);
            var bindings = archive.Beams.Select((id, index) => ReadBinding(doc, FindBeam(doc, archive.SchemeId, index, id), index)).ToList();
            return Schemes[doc] = new DocumentScheme(archive, bindings, storage.Id, AspArchiveStorage.Revision(storage));
        }

        internal static DocumentScheme RequireScheme(Document doc)
        {
            var scheme = Restore(doc);
            if (scheme == null)
                throw new InvalidOperationException("В активном документе нет расчётной схемы.");
            return scheme;
        }

        internal static int Replace(Document doc, FractalBuildResult built, AspFractalSettings settings, string summary)
        {
            CheckIdle();
            return Install(doc, AspArchive.Create(built, settings, summary), Restore(doc), null).MissingSections;
        }

        internal static (int Updated, int Created, int MissingSections) Import(Document doc, AspArchive archive)
        {
            CheckIdle();
            string id = archive.SchemeId.ToString("D");
            var storage = AspArchiveStorage.Find(doc).FirstOrDefault(item => AspArchiveStorage.Scheme(item) == id);
            return Install(doc, archive, null, storage);
        }

        private static (int Updated, int Created, int MissingSections) Install(Document doc, AspArchive input, DocumentScheme previous, DataStorage storage)
        {
            var archive = input.Copy();
            var local = storage == null ? null : AspArchiveStorage.Load(storage);
            if (local != null && local.Bars.Length != archive.Bars.Length)
                throw new InvalidOperationException("Для этой схемы изменилось число стержней. Для новой сетки нужен другой идентификатор схемы.");
            if (local != null)
            {
                var imported = new HashSet<int>(archive.Calculations.Select(run => run.Number));
                archive.Calculations = archive.Calculations.Concat(local.Calculations.Where(run => !imported.Contains(run.Number)))
                    .OrderBy(run => run.Number).ToArray();
                archive.Validate();
            }

            archive.Beams = new AspBeamIdentity[archive.Bars.Length];
            var bindings = new List<FBeamBinding>(archive.Bars.Length);
            int created = 0;
            int missingSections = 0;
            var settings = AspFractalSettings.FromText(archive.Settings);
            FamilySymbol symbol = null;
            using (var transaction = new Transaction(doc, "Фрактальная схема: геометрия и архив"))
            {
                Start(transaction);
                if (previous != null)
                {
                    var ids = previous.Archive.Beams.Select((identity, index) =>
                            FindBeam(doc, previous.Archive.SchemeId, index, identity)?.Id)
                        .Where(id => id != null).ToList();
                    ids.Add(previous.StorageId);
                    doc.Delete(ids);
                }

                for (int i = 0; i < archive.Bars.Length; i++)
                {
                    var bar = archive.Bars[i];
                    var a = archive.Nodes[bar.NodeA].Position;
                    var b = archive.Nodes[bar.NodeB].Position;
                    var beam = FindBeam(doc, archive.SchemeId, i, local?.Beams[i]) ??
                        FindBeam(doc, archive.SchemeId, i, input.Beams[i]);
                    if (beam == null)
                    {
                        if (symbol == null) symbol = FindSymbol(doc);
                        beam = AdaptiveBeamCreator.CreateAdaptiveBeam(doc, symbol, new XYZ(a.X, a.Y, a.Z), new XYZ(b.X, b.Y, b.Z));
                        if (beam == null) throw new InvalidOperationException("Не удалось создать стержень №" + (i + 1) + ".");
                        AspArchiveStorage.Bind(beam, archive.SchemeId, i);
                        created++;
                    }
                    var binding = ReadBinding(doc, beam, i);
                    if (binding.PointA == ElementId.InvalidElementId)
                        throw new InvalidOperationException("Стержень №" + (i + 1) + " должен иметь две адаптивные точки.");
                    Position(doc, binding, a, b);
                    if (!AspBeamParameters.Write(beam, archive.SchemeId, bar, settings, null, null))
                        missingSections++;
                    bindings.Add(binding);
                    archive.Beams[i] = new AspBeamIdentity { RevitId = beam.Id.Value, UniqueId = beam.UniqueId };
                }

                if (storage == null) storage = DataStorage.Create(doc);
                var revision = AspArchiveStorage.Save(storage, archive);
                Commit(transaction);
                Schemes[doc] = new DocumentScheme(archive, bindings, storage.Id, revision);
            }
            SchemeChanged?.Invoke(doc);
            return (bindings.Count - created, created, missingSections);
        }

        private static FamilySymbol FindSymbol(Document doc) =>
            new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                .Where(item => item.FamilyName == AspBeam.FamilyName).OrderBy(item => item.Id.Value).FirstOrDefault()
                ?? throw new InvalidOperationException("Загрузите адаптивное семейство «" + AspBeam.FamilyName + "».");

        private static FamilyInstance FindBeam(Document doc, Guid scheme, int bar, AspBeamIdentity identity)
        {
            if (identity == null) return null;
            var beam = doc.GetElement(new ElementId(identity.RevitId)) as FamilyInstance;
            if (beam?.UniqueId != identity.UniqueId)
                beam = doc.GetElement(identity.UniqueId) as FamilyInstance;
            return AspArchiveStorage.Matches(beam, scheme, bar) ? beam : null;
        }

        private static FBeamBinding ReadBinding(Document doc, FamilyInstance beam, int index)
        {
            var binding = new FBeamBinding { BarIndex = index };
            if (beam == null) return binding;
            binding.BeamId = beam.Id;
            var points = AdaptiveComponentInstanceUtils.GetInstancePlacementPointElementRefIds(beam);
            if (points?.Count == 2 && doc.GetElement(points[0]) is ReferencePoint && doc.GetElement(points[1]) is ReferencePoint)
            {
                binding.PointA = points[0];
                binding.PointB = points[1];
            }
            return binding;
        }

        internal static void EnsureEvent()
        {
            if (_externalEvent == null) _externalEvent = ExternalEvent.Create(new AspFrameHandler());
        }

        internal static Task<int> ApplyFrameAsync(Document document, DocumentScheme expected, AspCalculation run, AspResultCase scenario,
            double scale, bool final, CancellationToken token) =>
            RunAsync(document, doc =>
            {
                CheckCurrent(doc, expected);
                return MoveBeams(doc, expected, run, scenario, scale, final, token);
            }, token);

        internal static Task<int> StoreCalculationAsync(Document document, DocumentScheme expected, AspArchive updated,
            IList<string> payload, CancellationToken token) =>
            RunAsync(document, doc =>
            {
                CheckCurrent(doc, expected);
                using (var transaction = new Transaction(doc, "Фрактальная схема: запись расчёта"))
                {
                    Start(transaction);
                    Save(doc, expected, updated, transaction, payload);
                }
                return 0;
            }, token);

        private static async Task<int> RunAsync(Document document, Func<Document, int> work, CancellationToken token)
        {
            using (var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                requestCancellation.CancelAfter(TimeSpan.FromSeconds(30));
                var request = new RevitRequest(document, work, requestCancellation.Token);
                using (requestCancellation.Token.Register(() =>
                {
                    lock (RequestLock)
                    {
                        if (_pending == request)
                        {
                            _pending = null;
                            request.Completed.TrySetCanceled();
                        }
                    }
                }))
                {
                    lock (RequestLock)
                    {
                        token.ThrowIfCancellationRequested();
                        request.Token.ThrowIfCancellationRequested();
                        _pending = request;
                    }
                    try
                    {
                        var status = _externalEvent.Raise();
                        if (status != ExternalEventRequest.Accepted && status != ExternalEventRequest.Pending)
                            throw new InvalidOperationException("Revit отклонил запрос: " + status + ".");
                        return await request.Completed.Task.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        throw new TimeoutException("Revit не обработал запрос за 30 секунд.");
                    }
                    finally
                    {
                        lock (RequestLock)
                            if (_pending == request) _pending = null;
                    }
                }
            }
        }

        internal static void ProcessFrame(UIApplication app)
        {
            RevitRequest request;
            lock (RequestLock)
            {
                request = _pending;
                _pending = null;
            }
            if (request == null) return;
            try
            {
                request.Token.ThrowIfCancellationRequested();
                var doc = app.ActiveUIDocument?.Document;
                if (doc == null || !doc.Equals(request.Document))
                    throw new InvalidOperationException("Активируйте проект расчётной схемы.");
                request.Completed.TrySetResult(request.Work(doc));
            }
            catch (OperationCanceledException) { request.Completed.TrySetCanceled(); }
            catch (Exception ex) { request.Completed.TrySetException(ex); }
        }

        private static void CheckCurrent(Document doc, DocumentScheme scheme)
        {
            if (RequireScheme(doc) != scheme)
            {
                SchemeChanged?.Invoke(doc);
                throw new InvalidOperationException("Состояние схемы изменилось. Повторите команду.");
            }
        }

        public static int ResetGeometry(Document doc) => ShowGeometry(doc, RequireScheme(doc), null, null);

        internal static int ShowGeometry(Document doc, DocumentScheme scheme, AspCalculation run, AspResultCase scenario)
        {
            CheckIdle();
            CheckCurrent(doc, scheme);
            if (run != null && scenario?.Solution.Converged != true)
                throw new InvalidOperationException("Для этого сценария нет сходящихся перемещений.");
            return MoveBeams(doc, scheme, run, scenario, scenario?.Scale ?? 0, true, CancellationToken.None);
        }

        internal static void SetMemberFactors(Document doc, DocumentScheme scheme, int[] indices, double factor)
        {
            CheckIdle();
            CheckCurrent(doc, scheme);
            var changed = scheme.Archive.Copy();
            changed.Bars = (FBar[])changed.Bars.Clone();
            foreach (int index in indices)
            {
                var bar = changed.Bars[index].Copy();
                bar.MemberFactor = factor;
                changed.Bars[index] = bar;
            }
            changed.Validate();
            using (var transaction = new Transaction(doc, "Фрактальная схема: жёсткость стержней"))
            {
                Start(transaction);
                foreach (int index in indices)
                {
                    var beam = FindBeam(doc, changed.SchemeId, index, changed.Beams[index]);
                    if (beam == null) continue;
                    var bar = changed.Bars[index];
                    AspBeamParameters.WriteMemberFactor(beam, bar.MemberFactor);
                }
                Save(doc, scheme, changed, transaction);
            }
        }

        internal static List<ElementId> ResolveSelection(Document doc, DocumentScheme scheme, int[] indices)
        {
            CheckCurrent(doc, scheme);
            return indices.Select(index => FindBeam(doc, scheme.Archive.SchemeId, index, scheme.Archive.Beams[index])?.Id)
                .Where(id => id != null).ToList();
        }

        internal static (int Count, string ViewName, AspViewColors Colors) ColorizeView(Document doc, View view,
            DocumentScheme scheme, AspCalculation run, AspResultCase scenario, bool byForce)
        {
            CheckIdle();
            CheckCurrent(doc, scheme);
            if (view == null || !view.AreGraphicsOverridesAllowed() ||
                !FilteredElementCollector.IsViewValidForElementIteration(doc, view.Id))
                throw new InvalidOperationException("Откройте графический вид со стержнями схемы.");

            var bars = run?.Bars ?? scheme.Archive.Bars;
            var colors = byForce
                ? AspViewColors.ByForce(scenario, bars.Length)
                : AspViewColors.BySection(bars, AspFractalSettings.FromText(run?.Settings ?? scheme.Archive.Settings));

            var visible = new HashSet<ElementId>(new FilteredElementCollector(doc, view.Id)
                .OfClass(typeof(FamilyInstance)).ToElementIds());
            var targets = scheme.Archive.Beams.Select((identity, index) => new
            {
                Index = index,
                Beam = FindBeam(doc, scheme.Archive.SchemeId, index, identity)
            }).Where(item => item.Beam != null && visible.Contains(item.Beam.Id)).ToList();
            if (targets.Count == 0)
                throw new InvalidOperationException("На активном виде нет доступных стержней схемы.");

            ElementId solidFill = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement))
                .Cast<FillPatternElement>()
                .FirstOrDefault(element =>
                {
                    var pattern = element.GetFillPattern();
                    return pattern.Target == FillPatternTarget.Drafting && pattern.IsSolidFill;
                })?.Id;

            using (var transaction = new Transaction(doc, byForce ? "Стержни: цвет по усилиям" : "Стержни: цвет по сечениям"))
            {
                Start(transaction);
                foreach (var item in targets)
                {
                    Color color = colors.Bars[item.Index];
                    using (var overrides = view.GetElementOverrides(item.Beam.Id))
                    {
                        overrides.SetProjectionLineColor(color);
                        overrides.SetCutLineColor(color);
                        if (solidFill != null)
                        {
                            overrides.SetSurfaceForegroundPatternId(solidFill);
                            overrides.SetSurfaceForegroundPatternColor(color);
                            overrides.SetSurfaceForegroundPatternVisible(true);
                            overrides.SetCutForegroundPatternId(solidFill);
                            overrides.SetCutForegroundPatternColor(color);
                            overrides.SetCutForegroundPatternVisible(true);
                        }
                        view.SetElementOverrides(item.Beam.Id, overrides);
                    }
                }
                Commit(transaction);
            }
            return (targets.Count, view.Name, colors);
        }

        private static void Save(Document doc, DocumentScheme scheme, AspArchive updated, Transaction transaction, IList<string> payload = null)
        {
            var storage = doc.GetElement(scheme.StorageId) as DataStorage;
            if (storage == null) throw new InvalidOperationException("В проекте отсутствует хранилище расчёта.");
            string revision = AspArchiveStorage.Save(storage, updated, payload);
            Commit(transaction);
            scheme.Archive = updated;
            scheme.Revision = revision;
        }

        private static int MoveBeams(Document doc, DocumentScheme scheme, AspCalculation run, AspResultCase scenario,
            double scale, bool publish, CancellationToken token)
        {
            var nodes = run?.Nodes ?? scheme.Archive.Nodes;
            var bars = run?.Bars ?? scheme.Archive.Bars;
            var u = scenario?.Solution.U;
            var settings = publish ? AspFractalSettings.FromText(run?.Settings ?? scheme.Archive.Settings) : null;
            int skipped = 0;
            using (var transaction = new Transaction(doc, "Фрактальная схема: положение стержней"))
            {
                Start(transaction);
                foreach (var binding in scheme.Bindings)
                {
                    token.ThrowIfCancellationRequested();
                    var bar = bars[binding.BarIndex];
                    var beam = doc.GetElement(binding.BeamId) as FamilyInstance;
                    var id = scheme.Archive.Beams[binding.BarIndex];
                    if (beam?.UniqueId != id.UniqueId ||
                        !Position(doc, binding, Point(nodes, bar.NodeA, u, scale), Point(nodes, bar.NodeB, u, scale)))
                    {
                        skipped++;
                        continue;
                    }
                    if (publish)
                        AspBeamParameters.Write(beam, scheme.Archive.SchemeId, bar, settings, run, scenario,
                            scheme.Archive.Bars[bar.Index].MemberFactor);
                }
                token.ThrowIfCancellationRequested();
                Commit(transaction);
            }
            return skipped;
        }

        private static FVec3 Point(FNode[] nodes, int node, double[] u, double scale)
        {
            var position = nodes[node].Position;
            int d = node * 6;
            return u == null ? position : position + new FVec3(u[d], u[d + 1], u[d + 2]) * scale;
        }

        private static bool Position(Document doc, FBeamBinding binding, FVec3 a, FVec3 b)
        {
            if (!(doc.GetElement(binding.PointA) is ReferencePoint first) || !(doc.GetElement(binding.PointB) is ReferencePoint last))
                return false;
            first.Position = ToRevitPosition(a);
            last.Position = ToRevitPosition(b);
            return true;
        }

        private static XYZ ToRevitPosition(FVec3 position) => new XYZ(
            UnitUtils.ConvertToInternalUnits(position.X, UnitTypeId.Millimeters),
            UnitUtils.ConvertToInternalUnits(position.Y, UnitTypeId.Millimeters),
            UnitUtils.ConvertToInternalUnits(position.Z, UnitTypeId.Millimeters));

        private static void Start(Transaction transaction)
        {
            if (transaction.Start() != TransactionStatus.Started)
                throw new InvalidOperationException("Revit не открыл транзакцию.");
        }

        private static void Commit(Transaction transaction)
        {
            if (transaction.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit не подтвердил транзакцию.");
        }

        internal sealed class DocumentScheme
        {
            internal AspArchive Archive;
            internal string Revision;
            internal readonly ElementId StorageId;
            internal readonly IReadOnlyList<FBeamBinding> Bindings;
            internal AspFractalSettings LastSettings;

            internal DocumentScheme(AspArchive archive, List<FBeamBinding> bindings, ElementId storageId, string revision)
            {
                Archive = archive;
                Bindings = bindings.AsReadOnly();
                StorageId = storageId;
                Revision = revision;
                LastSettings = AspFractalSettings.FromText(archive.Calculations.OrderByDescending(run => run.Number)
                    .Select(run => run.Settings).FirstOrDefault() ?? archive.Settings, defaultPipeCatalog: true);
            }
        }

        private sealed class RevitRequest
        {
            internal readonly Document Document;
            internal readonly Func<Document, int> Work;
            internal readonly CancellationToken Token;
            internal readonly TaskCompletionSource<int> Completed =
                new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

            internal RevitRequest(Document document, Func<Document, int> work, CancellationToken token)
            {
                Document = document;
                Work = work;
                Token = token;
            }
        }
    }

    public sealed class AspFrameHandler : IExternalEventHandler
    {
        public void Execute(UIApplication app) => AspFractalSession.ProcessFrame(app);
        public string GetName() => "Фрактальная схема: запись и деформирование";
    }
}
