using System;
using System.Collections.Generic;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement.Aspirant
{
    /// <summary>Связь стержня фрактальной схемы с адаптивной балкой Revit.</summary>
    public sealed class FBeamBinding
    {
        public int BarIndex;
        public ElementId BeamId;
        public ElementId PointA;
        public ElementId PointB;
        public FVec3 A;
        public FVec3 B;
    }

    /// <summary>Состояние фрактального расчёта: модель, балки, перемещения, событие Revit.</summary>
    public static class AspFractalSession
    {
        public static FModel Model;
        public static FractalBuildResult BuildResult;
        public static readonly List<FBeamBinding> Bindings = new List<FBeamBinding>();

        public static double[] U;
        public static double Scale = 1.0;
        public static double Factor = 0.0;

        public static Document Document;
        public static ExternalEvent Event;
        public static AspFrameHandler Handler;
        public static readonly ManualResetEventSlim Applied = new ManualResetEventSlim(false);

        public static CancellationTokenSource Cancellation;
        public static AspFractalWindow Window;
        public static string LastError;
        public static int ApplyFailures;

        public static bool HasModel
        {
            get { return Model != null && Bindings.Count > 0; }
        }

        public static void EnsureEvent()
        {
            if (Event == null)
            {
                Handler = new AspFrameHandler();
                Event = ExternalEvent.Create(Handler);
            }
        }

        /// <summary>Создаёт адаптивные балки по стержням схемы. Вызывать из потока Revit.</summary>
        public static List<FBeamBinding> CreateBeams(Document doc, FModel model)
        {
            var symbol = HelperSeach.SeachElement(AspBeam.FamilyName, null,
                                                  ElementTypeOrSymbol.Symbol, true) as FamilySymbol;
            if (symbol == null)
            {
                throw new InvalidOperationException(
                    "Не найден типоразмер адаптивного семейства '" + AspBeam.FamilyName + "'. " +
                    "Загрузите семейство в проект или создайте одну балку вручную.");
            }

            var bindings = new List<FBeamBinding>(model.Bars.Count);
            using (var transaction = new Transaction(doc, "Фрактальная схема: создание стержней"))
            {
                transaction.Start();
                for (int i = 0; i < model.Bars.Count; i++)
                {
                    var bar = model.Bars[i];
                    FVec3 a = model.Nodes[bar.NodeA].Position;
                    FVec3 b = model.Nodes[bar.NodeB].Position;

                    FamilyInstance instance = null;
                    try
                    {
                        // AdaptiveBeamCreator принимает координаты в МИЛЛИМЕТРАХ
                        // и сам переводит их в футы, поэтому конвертировать здесь нельзя.
                        instance = AdaptiveBeamCreator.CreateAdaptiveBeam(
                            doc, symbol, ToXyzMm(a), ToXyzMm(b));
                    }
                    catch (Exception ex)
                    {
                        AppErrors.LogError(ex);
                    }
                    if (instance == null) continue;

                    IList<ElementId> points =
                        AdaptiveComponentInstanceUtils.GetInstancePlacementPointElementRefIds(instance);
                    if (points == null || points.Count < 2) continue;

                    bindings.Add(new FBeamBinding
                    {
                        BarIndex = i,
                        BeamId = instance.Id,
                        PointA = points[0],
                        PointB = points[1],
                        A = a,
                        B = b
                    });
                }
                transaction.Commit();
            }
            return bindings;
        }

        /// <summary>Удаляет ранее созданные фрактальные балки.</summary>
        public static void DeleteBeams(Document doc)
        {
            if (Bindings.Count == 0) return;
            var ids = new List<ElementId>();
            for (int i = 0; i < Bindings.Count; i++)
            {
                if (Bindings[i].BeamId != null) ids.Add(Bindings[i].BeamId);
            }
            Bindings.Clear();
            if (ids.Count == 0) return;

            using (var transaction = new Transaction(doc, "Фрактальная схема: удаление стержней"))
            {
                transaction.Start();
                for (int i = 0; i < ids.Count; i++)
                {
                    try { doc.Delete(ids[i]); }
                    catch (Exception ex) { AppErrors.LogError(ex); }
                }
                transaction.Commit();
            }
        }

        /// <summary>Переносит перемещения на адаптивные балки. factor = 0 — исходная геометрия.</summary>
        public static int Apply(Document doc, double factor)
        {
            if (doc == null || Model == null || U == null) return 0;

            double scale = Scale;
            int failed = 0;
            using (var transaction = new Transaction(doc, "Фрактальная схема: деформирование"))
            {
                transaction.Start();
                for (int i = 0; i < Bindings.Count; i++)
                {
                    var binding = Bindings[i];
                    try
                    {
                        var bar = Model.Bars[binding.BarIndex];
                        FVec3 ua = GetDisplacement(bar.NodeA) * (factor * scale);
                        FVec3 ub = GetDisplacement(bar.NodeB) * (factor * scale);

                        XYZ pa = ToXyz(binding.A + ua);
                        XYZ pb = ToXyz(binding.B + ub);

                        var rpA = doc.GetElement(binding.PointA) as ReferencePoint;
                        var rpB = doc.GetElement(binding.PointB) as ReferencePoint;
                        if (rpA == null || rpB == null) { failed++; continue; }

                        rpA.Position = pa;
                        rpB.Position = pb;
                    }
                    catch
                    {
                        failed++;
                    }
                }
                transaction.Commit();
            }
            return failed;
        }

        private static FVec3 GetDisplacement(int nodeIndex)
        {
            int d = nodeIndex * 6;
            return new FVec3(U[d], U[d + 1], U[d + 2]);
        }

        /// <summary>Милليمетры → внутренние единицы Revit (футы).</summary>
        public static XYZ ToXyz(FVec3 mm)
        {
            const double feetPerMm = 1.0 / 304.8;
            return new XYZ(mm.X * feetPerMm, mm.Y * feetPerMm, mm.Z * feetPerMm);
        }

        /// <summary>Милليمетры как есть — для методов, которые сами переводят в футы.</summary>
        public static XYZ ToXyzMm(FVec3 mm)
        {
            return new XYZ(mm.X, mm.Y, mm.Z);
        }

        public static void CloseWindow()
        {
            var window = Window;
            Window = null;
            if (window != null)
            {
                try { window.CloseSafe(); }
                catch { }
            }
        }
    }

    /// <summary>Применяет текущий кадр деформации в потоке Revit.</summary>
    public sealed class AspFrameHandler : IExternalEventHandler
    {
        public void Execute(UIApplication app)
        {
            try
            {
                var uidoc = app == null ? null : app.ActiveUIDocument;
                var doc = uidoc == null ? null : uidoc.Document;
                if (doc != null && AspFractalSession.Model != null && AspFractalSession.U != null &&
                    (AspFractalSession.Document == null || AspFractalSession.Document.Equals(doc)))
                {
                    int failed = AspFractalSession.Apply(doc, AspFractalSession.Factor);
                    AspFractalSession.ApplyFailures = failed;
                }
            }
            catch (Exception ex)
            {
                AspFractalSession.LastError = ex.Message;
                AppErrors.LogError(ex);
            }
            finally
            {
                AspFractalSession.Applied.Set();
            }
        }

        public string GetName()
        {
            return "Фрактальная схема: деформирование";
        }
    }
}
