// AUDIT 2026-12-19. Обмен с Revit и архивом. Не выполнять перебор оптимизации через
// перестройку балок. RunAsync ограничен 30 с; для длительных расчётов нужен отдельный
// механизм. См. 05_Fractal/AUDIT.md, P0.3–P0.5.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.Creation;
using Autodesk.Revit.DB;
using Document = Autodesk.Revit.DB.Document;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace Reinforcement.Aspirant
{
    public sealed class FBeamBinding
    {
        public int BarIndex;
        public ElementId BeamId = ElementId.InvalidElementId;
        public ElementId PointA = ElementId.InvalidElementId;
        public ElementId PointB = ElementId.InvalidElementId;
        internal bool IsLinearFraming;
    }

    public static class AspFractalSession
    {
        private const int PlacementBatchSize = 128;
        private const double EndpointToleranceFt = 1e-5 / 304.8;
        private static readonly Dictionary<Document, DocumentScheme> Schemes = new Dictionary<Document, DocumentScheme>();
        private static readonly object RequestLock = new object();
        private static ExternalEvent _externalEvent;
        private static RevitRequest _pending;
        internal static event Action<Document> SchemeChanged;

        internal static void CheckIdle()
        {
            if (AspFractalRunner.IsRunning)
                throw new InvalidOperationException("Дождитесь завершения построения или расчёта либо остановите операцию.");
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

        internal static Task<int> ReplaceAsync(Document document, AspArchive archive,
            Action<int> progress, CancellationToken token) =>
            RunAsync(document, doc => Install(doc, archive, Restore(doc), null, token, progress).MissingSections, token);

        internal static (int Updated, int Created, int Removed, int MissingSections) Import(Document doc, AspArchive archive)
        {
            CheckIdle();
            string id = archive.SchemeId.ToString("D");
            var storage = AspArchiveStorage.Find(doc).Where(item => AspArchiveStorage.Scheme(item) == id)
                .OrderByDescending(AspArchiveStorage.SavedTicks).FirstOrDefault();
            return Install(doc, archive, null, storage);
        }

        private static (int Updated, int Created, int Removed, int MissingSections) Install(Document doc,
            AspArchive input, DocumentScheme previous, DataStorage storage,
            CancellationToken token = default, Action<int> progress = null)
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
            var positions = archive.Nodes.Select(node => ToRevitPosition(node.Position)).ToArray();
            token.ThrowIfCancellationRequested();
            FamilySymbol symbol = null;
            Level beamLevel = null;
            double referenceZ = positions[archive.Nodes.FirstOrDefault(node => node.Fixed)?.Index ?? 0].Z;
            // Архив другой схемы может содержать те же числовые ID. Сопоставляем
            // экземпляры только внутри текущего документа по метке и UniqueId.
            var reuse = new FamilyInstance[archive.Bars.Length];
            var obsolete = new List<ElementId>();
            foreach (var beam in AspArchiveStorage.TaggedBeams(doc))
            {
                token.ThrowIfCancellationRequested();
                if (AspArchiveStorage.TryGetBarIndex(beam, archive.SchemeId, out int index) &&
                    index >= 0 && index < reuse.Length &&
                    string.Equals(beam.Symbol?.FamilyName, settings.BeamFamilyName, StringComparison.OrdinalIgnoreCase))
                {
                    bool localMatch = local?.Beams[index]?.UniqueId == beam.UniqueId;
                    if (localMatch || (reuse[index] == null && input.Beams[index]?.UniqueId == beam.UniqueId))
                    {
                        if (reuse[index] != null) obsolete.Add(reuse[index].Id);
                        reuse[index] = beam;
                        continue;
                    }
                }
                obsolete.Add(beam.Id);
            }
            int removed = obsolete.Count;
            bool batchPlacement = reuse.All(beam => beam == null);
            var reusedVisibility = new List<(FamilyInstance Beam, bool Disabled)>();
            (FamilyInstance Beam, FBeamBinding Binding)[] batch = null;
            int batchStart = 0;
            using (var transaction = new Transaction(doc, "Фрактальная схема: геометрия и архив"))
            {
                Start(transaction);
                // При импорте сохраняем историю других схем в DataStorage. Перестроение
                // по плите, как и раньше, начинает новую историю.
                if (previous != null) obsolete.Add(previous.StorageId);
                if (obsolete.Count > 0) doc.Delete(obsolete);

                for (int i = 0; i < archive.Bars.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var bar = archive.Bars[i];
                    if (batchPlacement && (batch == null || i == batchStart + batch.Length))
                    {
                        if (symbol == null) symbol = ActivateSymbol(doc, settings.BeamFamilyName, referenceZ, out beamLevel);
                        batchStart = i;
                        int count = Math.Min(PlacementBatchSize, archive.Bars.Length - i);
                        batch = TryPlaceBatch(doc, symbol, beamLevel, archive, positions, i, count, token);
                        batchPlacement = batch != null;
                    }

                    FamilyInstance beam;
                    FBeamBinding binding;
                    if (batch != null)
                    {
                        (beam, binding) = batch[i - batchStart];
                        AspArchiveStorage.Bind(beam, archive.SchemeId, i);
                        created++;
                    }
                    else
                    {
                        beam = reuse[i];
                        if (beam != null) reusedVisibility.Add((beam, false));
                        bool newBeam = beam == null;
                        var a = positions[bar.NodeA];
                        var b = positions[bar.NodeB];
                        if (newBeam)
                        {
                            if (symbol == null) symbol = ActivateSymbol(doc, settings.BeamFamilyName, referenceZ, out beamLevel);
                            beam = beamLevel == null
                                ? AdaptiveComponentInstanceUtils.CreateAdaptiveComponentInstance(doc, symbol)
                                : CreateFraming(doc, symbol, beamLevel, bar, a, b);
                            if (beam == null)
                                throw new InvalidOperationException($"Не удалось создать стержень №{i + 1} семейства «{settings.BeamFamilyName}».");
                            AspArchiveStorage.Bind(beam, archive.SchemeId, i);
                            created++;
                        }
                        binding = ReadBinding(doc, beam, i);
                        if (!Position(doc, beam, binding, a, b))
                            throw new InvalidOperationException($"Не удалось привязать концы стержня №{i + 1} семейства «{beam.Symbol.FamilyName}» к узлам сетки.");
                    }
                    if (!AspBeamParameters.Write(beam, archive.SchemeId, bar, settings, null, null))
                        missingSections++;
                    bindings.Add(binding);
                    archive.Beams[i] = new AspBeamIdentity { RevitId = beam.Id.Value, UniqueId = beam.UniqueId };
                    progress?.Invoke(i + 1);
                }

                AspArchiveStorage.ApplyVariantVisibility(doc.ActiveView, reusedVisibility);
                if (storage == null) storage = DataStorage.Create(doc);
                token.ThrowIfCancellationRequested();
                var revision = AspArchiveStorage.Save(storage, archive);
                token.ThrowIfCancellationRequested();
                Commit(transaction);
                Schemes[doc] = new DocumentScheme(archive, bindings, storage.Id, revision);
            }
            SchemeChanged?.Invoke(doc);
            return (bindings.Count - created, created, removed, missingSections);
        }

        private static (FamilyInstance Beam, FBeamBinding Binding)[] TryPlaceBatch(
            Document doc, FamilySymbol symbol, Level beamLevel, AspArchive archive, XYZ[] positions,
            int start, int count, CancellationToken token)
        {
            if (count == 1) return null;

            var requests = new List<FamilyInstanceCreationData>(count);
            for (int i = start; i < start + count; i++)
            {
                var bar = archive.Bars[i];
                var a = positions[bar.NodeA];
                var b = positions[bar.NodeB];
                requests.Add(beamLevel == null
                    ? new FamilyInstanceCreationData(symbol, new[] { a, b })
                    : new FamilyInstanceCreationData(Line.CreateBound(a, b), symbol, beamLevel, FramingType(bar)));
            }

            using (var batch = new SubTransaction(doc))
            {
                if (batch.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit не открыл пакет размещения стержней.");

                ICollection<ElementId> ids;
                try { ids = doc.Create.NewFamilyInstances2(requests); }
                catch (Autodesk.Revit.Exceptions.ArgumentException) { return null; }
                catch (System.ArgumentException) { return null; }
                token.ThrowIfCancellationRequested();
                if (ids == null || ids.Count != count) return null;

                var result = new (FamilyInstance Beam, FBeamBinding Binding)[count];
                foreach (var id in ids)
                {
                    token.ThrowIfCancellationRequested();
                    var beam = doc.GetElement(id) as FamilyInstance;
                    var binding = ReadBinding(doc, beam, -1, out var first, out var last);
                    XYZ a, b;
                    if (beamLevel != null && binding.IsLinearFraming)
                    {
                        DisallowEndJoins(beam);
                        if (!((beam.Location as LocationCurve)?.Curve is Line axis)) return null;
                        a = axis.GetEndPoint(0);
                        b = axis.GetEndPoint(1);
                    }
                    else if (beamLevel == null && first != null && last != null)
                    {
                        a = first.Position;
                        b = last.Position;
                    }
                    else return null;

                    // Порядок идентификаторов API не используется как номер стержня.
                    int offset = 0;
                    for (; offset < count; offset++)
                    {
                        if (result[offset].Beam != null) continue;
                        var expected = archive.Bars[start + offset];
                        var startPoint = positions[expected.NodeA];
                        var endPoint = positions[expected.NodeB];
                        if (!SameEndpoints(a, b, startPoint, endPoint) &&
                            !(binding.IsLinearFraming && SameEndpoints(a, b, endPoint, startPoint))) continue;
                        break;
                    }
                    if (offset == count) return null;
                    binding.BarIndex = start + offset;
                    result[offset] = (beam, binding);
                }

                if (batch.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не подтвердил пакет размещения.");
                return result;
            }
        }

        private static bool SameEndpoints(XYZ a, XYZ b, XYZ start, XYZ end) =>
            a.DistanceTo(start) <= EndpointToleranceFt && b.DistanceTo(end) <= EndpointToleranceFt;

        private static bool IsCurveDrivenFraming(FamilySymbol symbol) =>
            symbol.Category?.Id.Value == (long)BuiltInCategory.OST_StructuralFraming &&
            symbol.Family.FamilyPlacementType == FamilyPlacementType.CurveDrivenStructural;

        private static FamilySymbol ActivateSymbol(Document doc, string familyName, double referenceZ, out Level beamLevel)
        {
            var symbol = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                .Where(item => string.Equals(item.FamilyName, familyName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(item => item.Id.Value).FirstOrDefault();
            if (symbol == null)
                throw new InvalidOperationException($"Загрузите семейство «{familyName}» или укажите имя загруженного семейства.");

            beamLevel = null;
            if (AdaptiveComponentFamilyUtils.IsAdaptiveComponentFamily(symbol.Family))
            {
                if (AdaptiveComponentFamilyUtils.GetNumberOfPlacementPoints(symbol.Family) != 2)
                    throw new InvalidOperationException($"У семейства «{familyName}» должны быть две адаптивные точки размещения.");
            }
            else
            {
                if (!IsCurveDrivenFraming(symbol))
                    throw new InvalidOperationException($"Семейство «{familyName}» должно быть двухточечным адаптивным или линейным семейством категории «Несущий каркас».");
                beamLevel = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
                    .OrderBy(level => Math.Abs(level.ProjectElevation - referenceZ)).ThenBy(level => level.Id.Value).FirstOrDefault();
                if (beamLevel == null)
                    throw new InvalidOperationException("Для размещения стержней несущего каркаса в проекте нужен уровень.");
            }
            if (!symbol.IsActive)
            {
                symbol.Activate();
                doc.Regenerate();
            }
            return symbol;
        }

        private static StructuralType FramingType(FBar bar) =>
            bar.Role == FBarRole.Diagonal || bar.Role == FBarRole.Vertical ? StructuralType.Brace : StructuralType.Beam;

        private static FamilyInstance CreateFraming(Document doc, FamilySymbol symbol, Level level, FBar bar, XYZ a, XYZ b)
        {
            var beam = doc.Create.NewFamilyInstance(Line.CreateBound(a, b), symbol, level, FramingType(bar));
            if (beam != null) DisallowEndJoins(beam);
            return beam;
        }

        private static void DisallowEndJoins(FamilyInstance beam)
        {
            StructuralFramingUtils.DisallowJoinAtEnd(beam, 0);
            StructuralFramingUtils.DisallowJoinAtEnd(beam, 1);
        }

        private static FamilyInstance FindBeam(Document doc, Guid scheme, int bar, AspBeamIdentity identity)
        {
            if (identity == null) return null;
            var beam = doc.GetElement(new ElementId(identity.RevitId)) as FamilyInstance;
            if (beam?.UniqueId != identity.UniqueId)
                beam = doc.GetElement(identity.UniqueId) as FamilyInstance;
            return AspArchiveStorage.Matches(beam, scheme, bar) ? beam : null;
        }

        private static FBeamBinding ReadBinding(Document doc, FamilyInstance beam, int index) =>
            ReadBinding(doc, beam, index, out _, out _);

        private static FBeamBinding ReadBinding(Document doc, FamilyInstance beam, int index,
            out ReferencePoint first, out ReferencePoint last)
        {
            first = null;
            last = null;
            var binding = new FBeamBinding { BarIndex = index };
            if (beam == null) return binding;
            binding.BeamId = beam.Id;
            if (!AdaptiveComponentInstanceUtils.IsAdaptiveComponentInstance(beam))
            {
                binding.IsLinearFraming = IsCurveDrivenFraming(beam.Symbol);
                return binding;
            }
            var points = AdaptiveComponentInstanceUtils.GetInstancePlacementPointElementRefIds(beam);
            if (points?.Count == 2)
            {
                first = doc.GetElement(points[0]) as ReferencePoint;
                last = doc.GetElement(points[1]) as ReferencePoint;
                if (first != null && last != null)
                {
                    binding.PointA = points[0];
                    binding.PointB = points[1];
                }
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
                // AUDIT: 30 с — это таймаут ожидания Revit-события, а не расчёта.
                // Для длительной оптимизации/динамики нужен отдельный механизм
                // прогресса и отмены без этого лимита. См. AUDIT.md, P0.3–P0.5.
                requestCancellation.CancelAfter(TimeSpan.FromSeconds(30));
                var request = new RevitRequest(document, work, token);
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
                        requestCancellation.Token.ThrowIfCancellationRequested();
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

        internal static int ShowGeometry(Document doc, DocumentScheme scheme, AspCalculation run, AspResultCase scenario, bool deformed = true)
        {
            CheckIdle();
            CheckCurrent(doc, scheme);
            if (deformed && run != null && scenario?.Solution.Converged != true)
                throw new InvalidOperationException("Для этого сценария нет сходящихся перемещений.");
            return MoveBeams(doc, scheme, run, scenario, deformed ? scenario?.Scale ?? 0 : 0, true, CancellationToken.None);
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

        internal static HashSet<int> ResolveBarIndices(Document doc, DocumentScheme scheme, ICollection<ElementId> selected)
        {
            CheckCurrent(doc, scheme);
            var indices = new HashSet<int>();
            foreach (var id in selected)
            {
                var beam = doc.GetElement(id) as FamilyInstance;
                if (AspArchiveStorage.TryGetBarIndex(beam, scheme.Archive.SchemeId, out int index) &&
                    index >= 0 && index < scheme.Archive.Beams.Length &&
                    FindBeam(doc, scheme.Archive.SchemeId, index, scheme.Archive.Beams[index])?.Id == id)
                    indices.Add(index);
            }
            return indices;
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
                ? AspViewColors.ByForce(scenario, bars)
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
            var u = scale == 0 ? null : scenario?.Solution.U;
            var positions = new XYZ[nodes.Length];
            for (int i = 0; i < nodes.Length; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                positions[i] = ToRevitPosition(Point(nodes, i, u, scale));
            }
            var settings = publish ? AspFractalSettings.FromText(run?.Settings ?? scheme.Archive.Settings) : null;
            int skipped = 0;
            var visibility = publish ? new List<(FamilyInstance Beam, bool Disabled)>() : null;
            using (var transaction = new Transaction(doc, "Фрактальная схема: положение стержней"))
            {
                Start(transaction);
                foreach (var binding in scheme.Bindings)
                {
                    token.ThrowIfCancellationRequested();
                    var bar = bars[binding.BarIndex];
                    var beam = doc.GetElement(binding.BeamId) as FamilyInstance;
                    var id = scheme.Archive.Beams[binding.BarIndex];
                    if (beam == null || beam.UniqueId != id.UniqueId)
                    {
                        skipped++;
                        continue;
                    }
                    visibility?.Add((beam, bar.Disabled));
                    if (!Position(doc, beam, binding, positions[bar.NodeA], positions[bar.NodeB]))
                    {
                        skipped++;
                        continue;
                    }
                    if (publish)
                        AspBeamParameters.Write(beam, scheme.Archive.SchemeId, bar, settings, run, scenario,
                            scheme.Archive.Bars[bar.Index].MemberFactor);
                }
                token.ThrowIfCancellationRequested();
                if (visibility != null) AspArchiveStorage.ApplyVariantVisibility(doc.ActiveView, visibility);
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

        private static bool Position(Document doc, FamilyInstance beam, FBeamBinding binding, XYZ a, XYZ b)
        {
            if (binding.IsLinearFraming)
            {
                if (!(beam.Location is LocationCurve location) || !(location.Curve is Line axis))
                    return false;
                var start = axis.GetEndPoint(0);
                var end = axis.GetEndPoint(1);
                if (SameEndpoints(start, end, a, b) || SameEndpoints(start, end, b, a))
                    return true;
                if (a.DistanceTo(b) <= doc.Application.ShortCurveTolerance) return false;
                // Сохраняем направление оси, чтобы не менять начало и конец экземпляра.
                bool reversed = start.DistanceTo(b) + end.DistanceTo(a) < start.DistanceTo(a) + end.DistanceTo(b);
                location.Curve = reversed ? Line.CreateBound(b, a) : Line.CreateBound(a, b);
                return true;
            }
            if (binding.PointA == ElementId.InvalidElementId ||
                !(doc.GetElement(binding.PointA) is ReferencePoint first) || !(doc.GetElement(binding.PointB) is ReferencePoint last))
                return false;
            SetPosition(first, a);
            SetPosition(last, b);
            return true;
        }

        private static void SetPosition(ReferencePoint point, XYZ position)
        {
            if (point.Position.DistanceTo(position) > 1e-9) point.Position = position;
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
