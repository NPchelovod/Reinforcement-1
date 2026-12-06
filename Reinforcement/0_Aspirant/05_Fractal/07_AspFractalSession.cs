using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement.Aspirant
{
    /// <summary>Связь стержня расчётной схемы с адаптивной балкой Revit.</summary>
    public sealed class FBeamBinding
    {
        public int BarIndex;
        public ElementId BeamId;
        public ElementId PointA;
        public ElementId PointB;
    }

    public static class AspFractalSession
    {
        private static readonly Dictionary<Document, DocumentScheme> Schemes = new Dictionary<Document, DocumentScheme>();
        private static readonly object FrameLock = new object();
        private static ExternalEvent _externalEvent;
        private static FrameRequest _pendingFrame;

        public static AspFractalWindow Window { get; set; }

        internal static DocumentScheme GetScheme(Document doc)
        {
            DocumentScheme scheme;
            return doc != null && Schemes.TryGetValue(doc, out scheme) ? scheme : null;
        }

        public static void Replace(Document doc, FModel model)
        {
            var symbol = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .Where(item => item.FamilyName == AspBeam.FamilyName)
                .OrderBy(item => item.Id.Value)
                .FirstOrDefault();
            if (symbol == null)
                throw new InvalidOperationException("Загрузите адаптивное семейство «" + AspBeam.FamilyName + "».");

            foreach (var closed in Schemes.Keys.Where(key => !key.IsValidObject).ToArray())
                Schemes.Remove(closed);
            var previous = GetScheme(doc);
            var bindings = new List<FBeamBinding>(model.Bars.Count);
            using (var transaction = new Transaction(doc, "Фрактальная схема: построение"))
            {
                Start(transaction);
                if (previous != null)
                {
                    var ids = previous.Bindings.Select(item => item.BeamId)
                        .Where(id => doc.GetElement(id) != null).ToList();
                    if (ids.Count > 0) doc.Delete(ids);
                }

                for (int i = 0; i < model.Bars.Count; i++)
                {
                    var bar = model.Bars[i];
                    var a = model.Nodes[bar.NodeA].Position;
                    var b = model.Nodes[bar.NodeB].Position;
                    var instance = AdaptiveBeamCreator.CreateAdaptiveBeam(doc, symbol,
                        new XYZ(a.X, a.Y, a.Z), new XYZ(b.X, b.Y, b.Z));
                    if (instance == null)
                        throw new InvalidOperationException("Не удалось создать стержень №" + (i + 1) + ".");

                    var points = AdaptiveComponentInstanceUtils.GetInstancePlacementPointElementRefIds(instance);
                    if (points == null || points.Count != 2 ||
                        !(doc.GetElement(points[0]) is ReferencePoint) ||
                        !(doc.GetElement(points[1]) is ReferencePoint))
                    {
                        throw new InvalidOperationException("Семейство должно иметь две адаптивные точки.");
                    }
                    bindings.Add(new FBeamBinding { BarIndex = i, BeamId = instance.Id,
                        PointA = points[0], PointB = points[1] });
                }
                Commit(transaction);
            }

            Schemes[doc] = new DocumentScheme(model, bindings);
        }

        internal static void EnsureEvent()
        {
            if (_externalEvent == null)
                _externalEvent = ExternalEvent.Create(new AspFrameHandler());
        }

        internal static async Task<int> ApplyFrameAsync(Document document, double[] translations,
                                                         double scale, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (var frameCancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var frame = new FrameRequest(document, translations, scale, frameCancellation.Token);
                lock (FrameLock)
                {
                    _pendingFrame = frame;
                }
                try
                {
                    var status = _externalEvent.Raise();
                    if (status != ExternalEventRequest.Accepted && status != ExternalEventRequest.Pending)
                        throw new InvalidOperationException("Revit отклонил запрос на показ кадра: " + status + ".");

                    var timeout = Task.Delay(TimeSpan.FromSeconds(15), frameCancellation.Token);
                    var completed = await Task.WhenAny(frame.Completed.Task, timeout).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (completed != frame.Completed.Task)
                        throw new TimeoutException("Revit не обработал кадр за 15 секунд.");
                    return await frame.Completed.Task.ConfigureAwait(false);
                }
                finally
                {
                    frameCancellation.Cancel();
                    lock (FrameLock)
                    {
                        if (_pendingFrame == frame) _pendingFrame = null;
                    }
                }
            }
        }

        internal static void ProcessFrame(UIApplication app)
        {
            FrameRequest frame;
            lock (FrameLock)
            {
                frame = _pendingFrame;
                _pendingFrame = null;
            }
            if (frame == null) return;

            try
            {
                frame.Token.ThrowIfCancellationRequested();
                var doc = app.ActiveUIDocument?.Document;
                if (doc == null || !doc.Equals(frame.Document))
                    throw new InvalidOperationException("Активный документ изменился. Откройте документ расчётной схемы.");
                var scheme = GetScheme(doc);
                if (scheme == null)
                    throw new InvalidOperationException("Расчётная схема в документе недоступна.");
                int skipped = MoveBeams(doc, scheme, frame.Translations, frame.Scale, frame.Token);
                frame.Completed.TrySetResult(skipped);
            }
            catch (OperationCanceledException)
            {
                frame.Completed.TrySetCanceled();
            }
            catch (Exception ex)
            {
                frame.Completed.TrySetException(ex);
            }
        }

        public static int ResetGeometry(Document doc)
        {
            var scheme = GetScheme(doc);
            if (scheme == null)
                throw new InvalidOperationException("В активном документе нет расчётной схемы.");
            return MoveBeams(doc, scheme, null, 0, CancellationToken.None);
        }

        private static int MoveBeams(Document doc, DocumentScheme scheme, double[] translations,
                                     double scale, CancellationToken token)
        {
            int skipped = 0;
            using (var transaction = new Transaction(doc, "Фрактальная схема: положение стержней"))
            {
                Start(transaction);
                foreach (var binding in scheme.Bindings)
                {
                    token.ThrowIfCancellationRequested();
                    var bar = scheme.Model.Bars[binding.BarIndex];
                    var a = doc.GetElement(binding.PointA) as ReferencePoint;
                    var b = doc.GetElement(binding.PointB) as ReferencePoint;
                    if (a == null || b == null)
                    {
                        skipped++;
                        continue;
                    }
                    a.Position = ToRevitPosition(scheme.Model, bar.NodeA, translations, scale);
                    b.Position = ToRevitPosition(scheme.Model, bar.NodeB, translations, scale);
                }
                token.ThrowIfCancellationRequested();
                Commit(transaction);
            }
            return skipped;
        }

        private static XYZ ToRevitPosition(FModel model, int nodeIndex, double[] translations, double scale)
        {
            var position = model.Nodes[nodeIndex].Position;
            if (translations != null)
            {
                int d = nodeIndex * 6;
                position += new FVec3(translations[d], translations[d + 1], translations[d + 2]) * scale;
            }
            return new XYZ(
                UnitUtils.ConvertToInternalUnits(position.X, UnitTypeId.Millimeters),
                UnitUtils.ConvertToInternalUnits(position.Y, UnitTypeId.Millimeters),
                UnitUtils.ConvertToInternalUnits(position.Z, UnitTypeId.Millimeters));
        }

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

        public static void CloseWindow()
        {
            var window = Window;
            Window = null;
            if (window != null) window.CloseSafe();
        }

        internal sealed class DocumentScheme
        {
            public readonly FModel Model;
            public readonly IReadOnlyList<FBeamBinding> Bindings;

            public DocumentScheme(FModel model, List<FBeamBinding> bindings)
            {
                Model = model;
                Bindings = bindings.AsReadOnly();
            }
        }

        private sealed class FrameRequest
        {
            public readonly Document Document;
            public readonly double[] Translations;
            public readonly double Scale;
            public readonly CancellationToken Token;
            public readonly TaskCompletionSource<int> Completed =
                new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

            public FrameRequest(Document document, double[] translations, double scale, CancellationToken token)
            {
                Document = document;
                Translations = translations;
                Scale = scale;
                Token = token;
            }
        }
    }

    public sealed class AspFrameHandler : IExternalEventHandler
    {
        public void Execute(UIApplication app)
        {
            AspFractalSession.ProcessFrame(app);
        }

        public string GetName()
        {
            return "Фрактальная схема: деформирование";
        }
    }
}
