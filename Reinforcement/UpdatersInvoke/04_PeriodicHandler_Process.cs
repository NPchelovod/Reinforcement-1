using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using static System.Windows.Forms.VisualStyles.VisualStyleElement.StartPanel;
namespace Reinforcement
{
    public enum ETypeChangeEl
    {
        None = 0,
        AddedElements,
        ModifiedElements,
        GeomModifiedElements,
        DeleteModifiedElements,
    }
    public static class UpdaterSubscriber
    {
        private static ExternalEvent _externalEvent;
        private static Timer _fallbackTimer;

        public static void Initialize(UIApplication app)
        {


            //_externalEvent = ExternalEvent.Create(new PeriodicHandler());
            //AnyChangeClass.ExternalEventRef = _externalEvent;

            //// Страховка: если Raise() из AnyChange был отклонён,
            //// а новых изменений нет — таймер добьёт обработку.
            //_fallbackTimer = new Timer(_ =>
            //{
            //    if (!AnyChangeClass.IsExistElementsChange) return;
            //    try { _externalEvent?.Raise(); } catch { }
            //}, null, dueTime: 10000, period: 10000);//столько времени до следующей попытки 
        }

        public static void Shutdown()
        {
            //_fallbackTimer?.Dispose(); _fallbackTimer = null;
            //_externalEvent?.Dispose(); _externalEvent = null;
            //AnyChangeClass.ExternalEventRef = null;
            //RegisterAutoFillUpdater.Unregister();
        }
    }
    public partial class PeriodicHandler : IExternalEventHandler
    {
        public string GetName() => "PeriodicHandler";
        public static readonly string TransactionName =
            RevitAPI.GetTranzactionName("Отложенное действие");

        public static volatile bool IsProcessingOwnChange = false;

        // Монотонная метка через Stopwatch — надёжнее DateTime
        private static long _lastExecuteTimestamp = 0;

        public static bool IsRecentlyExecuted(TimeSpan window)
        {
            long last = Interlocked.Read(ref _lastExecuteTimestamp);
            if (last == 0) return false;

            // Сколько тиков Stopwatch прошло с момента last
            long elapsedTicks = Stopwatch.GetTimestamp() - last;

            // Переводим тики в секунды: ticks / Frequency
            double elapsedSeconds = elapsedTicks / (double)Stopwatch.Frequency;

            return elapsedSeconds < window.TotalSeconds;
        }

        public void Execute(UIApplication app)
        {
            return;// может когда-то пригодится
            //if (IsProcessingOwnChange)
            //{
            //    return;
            //}
            //if (!AnyChangeClass.IsExistElementsChange)
            //{
            //    return;
            //}

            //UIDocument uidoc = app.ActiveUIDocument;
            //if (uidoc == null) return;

            //Document doc = uidoc.Document;
            //if (doc == null || doc.IsReadOnly) return;

            //// Revit занят другой транзакцией — выйдем, таймер-страховка повторит Raise()
            //if (doc.IsModifiable) return;

            //SnapShotElements snap = AnyChangeClass.GetSnapShotElements(doc);
            //if (snap == null) return;

            //IsProcessingOwnChange = true;
            //try
            //{
            //    using (var t = new Transaction(doc, TransactionName))
            //    {
            //        t.Start();
            //        try
            //        {
            //            ProcessSnapshot(snap.DateTimeCreate, snap, doc);
            //            t.Commit();
            //        }
            //        catch
            //        {
            //            if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
            //            throw;
            //        }
            //    }
            //}
            //catch (Exception ex)
            //{
            //    AppErrors.LogError(ex);
            //}
            //finally
            //{
            //    IsProcessingOwnChange = false;
            //    // Фиксируем момент ЗАВЕРШЕНИЯ — от него отсчитывается cooldown в AnyChange
            //    Interlocked.Exchange(ref _lastExecuteTimestamp, Stopwatch.GetTimestamp());
            //}
        }



        private static string _userName = Environment.UserName.ToString();
        private static string _nowDate; // dd.MM.yy.HH
        //необходим для анализа истинно нами созданных = созданные и в будущем геом измененные то верно наши
        private static HashSet<ElementId> elementIdsPastAdd = new HashSet<ElementId>();
        private static HashSet<ElementId> elementIdsPastGeom=new HashSet<ElementId> { };
        private static DocumentInfo _pastDocInfo=null;
        private static void ProcessSnapshot(DateTime dateTime, SnapShotElements snapshot, Document doc)
        {
            //чистка кэша
            ResetParameterCache();

            var docInfo = RevitAPIDoc.GetDocumentInfo(doc);
            // сменили документ — сбрасываем кэш
            if (_pastDocInfo != docInfo)
            {
                elementIdsPastAdd = new HashSet<ElementId>();
                elementIdsPastGeom = new HashSet<ElementId>();
            }
            

            //прежде записи для автора нужно записать дату
            _nowDate = dateTime.ToString("dd.MM.yy.HH");

            //захват в рабочие наборы - отключен
            ProcessNabor(dateTime, snapshot, doc);
            //наверно надо ограничение на количество элементов, представь у тебя 10000 будет элементов


            //попали ли в промежуток синхронизации - вероятно изменения от внешнего пользователя!!!
            //возможно пригодится в будущем для игнорирования
            bool sinhronizationTime = InvokersHistory.ChangeFromSyncronization(dateTime);
            if (sinhronizationTime && PluginSettings.SkipDuringSynchronization) return;

            // Вся разветвлённая логика здесь.
            // snapshot.AddedIds / GeomModificationIds / ModifiedIdsProp уже разделены.
            foreach (var addIds in snapshot.AddedIds)//тут добавленные элементы, включают изм геометрию и изм параметры
            {
                Element element = doc.GetElement(addIds);
                ProcessElement(dateTime, doc, addIds, element, ETypeChangeEl.AddedElements, sinhronizationTime);
            }
            foreach (var geomIds in snapshot.GeomModificationIds)//тут измененная геометрия, но не добавленные элементы
            {
                Element element = doc.GetElement(geomIds);
                ProcessElement(dateTime, doc, geomIds, element, ETypeChangeEl.GeomModifiedElements, sinhronizationTime);
            }
            foreach (var propIds in snapshot.ModifiedIdsProp) // теоретически тут с измененным параметром, но не добавленные элементы
            {
                Element element = doc.GetElement(propIds);
                ProcessElement(dateTime, doc, propIds, element, ETypeChangeEl.ModifiedElements, sinhronizationTime);
            }

            //возможно стоит чистить elementIdsPastAdd не каждый раз иначе возможно что мы скопировали, затем чтото другое подвинули
            elementIdsPastAdd = snapshot.AddedIds;//присваиваем чтобы если затем будем менять геометрию поменялось
                                                  // копия, а не ссылка
            elementIdsPastGeom = snapshot.GeomModificationIds;
           _pastDocInfo = docInfo;
        }
        private static void ProcessNabor(DateTime dateTime, SnapShotElements snapshot, Document doc)
        {
            //захват в рабочие наборы
        }

      
        private static void ProcessElement(DateTime dateTime, Document doc, ElementId elementId, Element element, ETypeChangeEl eTypeChangeEl, bool isSinhronization)
        {
            if (element == null || !element.IsValidObject || !element.IsModifiable) return;

            /*В IUpdater.Execute IsModifiable обычно возвращает true, но в некоторых состояниях(например, при вложенных транзакциях или при работе с элементами внутри редактируемой группы) может *///вернуть false.Это не ошибка — просто вы отсекаете лишние срабатывания.Вреда от этого нет.

            
            // НОВАЯ ПРОВЕРКА: можем ли мы вообще редактировать этот элемент?
            if (!CanEditElement(doc, element))
            {
                // Элемент в чужом рабочем наборе или занят другим пользователем —
                // пропускаем, чтобы не вызвать конфликт и не заблокировать сохранение.
                return;
            }
            try
            {
                ElementId groupId = element.GroupId; // ← NRE, если element == null
                if (groupId != ElementId.InvalidElementId)
                {
                    if (!AnyChangeClass.CorrectGroop) { return; }
                    //пытаемся определить группу
                    // Получаем экземпляр группы по GroupId элемента
                    Group instanceGroup = doc.GetElement(groupId) as Group;
                    if (instanceGroup == null)
                    {
                        // Странная ситуация — GroupId есть, а Group нет. Пропускаем.
                        { return; }
                    }
                    ElementId groupTypeId = instanceGroup.GetTypeId();
                    // Сравниваем по значению, а не по ссылке
                    bool sameGroupType =
                        groupTypeId != null
                        && App.OnGroupCurrent.Id != null
                        && groupTypeId.Equals(App.OnGroupCurrent.Id);
                    if (!sameGroupType)
                    { return; }
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }


            bool istNewElement = false;
            if (eTypeChangeEl == ETypeChangeEl.GeomModifiedElements && elementIdsPastAdd.Contains(elementId))
            {
                //если мы геометрию меняем у элемента которого мы до этого создали то вероятнее реально мы создали а не ошибка синъронизации
                istNewElement = true;
            }

            //второй раз перетаскиваем/меняем геометрию кубика, признак ручного 
            bool twoGeomChange = false;
            if (eTypeChangeEl == ETypeChangeEl.GeomModifiedElements && elementIdsPastGeom.Contains(elementId))
            {
                twoGeomChange = true;
            }

           

            //записываем автора
            try
            {
                AuthorWriter(dateTime, doc, istNewElement, element, eTypeChangeEl);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }

            BuiltInCategory bic=BuiltInCategory.INVALID;
            if (element.Category != null)
            {
                bic = element.Category.BuiltInCategory;
            }

            try
            {
                //сбрасываем кубики
                CubicWriter(dateTime,bic, doc, element, eTypeChangeEl);

                //меняем длину выноски
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
            try
            {
                CubicWriterLevel(dateTime,bic, doc, element, eTypeChangeEl);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }

            try
            {
                AnnotationWriter(dateTime,bic, doc, element, eTypeChangeEl);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }

        }
        private static bool CanEditElement(Document doc, Element element)
        {
            // Если документ не использует worksharing, ограничений нет
            if (!doc.IsWorkshared)
                return true;

            // 1. Проверяем, редактируется ли рабочий набор элемента
            //WorksetId worksetId = element.WorksetId;
            //if (worksetId != WorksetId.InvalidWorksetId)
            //{
            //    WorksetTable worksetTable = doc.GetWorksetTable();
            //    Workset workset = worksetTable.GetWorkset(worksetId);
            //    if (workset != null && !workset.IsEditable)
            //    {
            //        // Рабочий набор не принадлежит текущему пользователю
            //        return false;
            //    }
            //}

            // 2. Проверяем, не занят ли элемент другим пользователем
            //CheckoutStatus checkoutStatus = WorksharingUtils.GetCheckoutStatus(doc, element.Id);
            //if (checkoutStatus == CheckoutStatus.OwnedByOtherUser)
            //{
            //    return false;
            //}
            // 1. Быстрая предварительная проверка (может быть неточной из-за кэша)
            CheckoutStatus status = WorksharingUtils.GetCheckoutStatus(doc, element.Id);
            if (status == CheckoutStatus.OwnedByOtherUser)
                return false; // Точно занят другим — пропускаем
            // В остальных случаях (OwnedByCurrentUser или NotOwned) можно пытаться редактировать
            return true;
        }

        private static bool TryBecomeBorrower(Document doc, Element element)
        {
            if (!doc.IsWorkshared)
                return true; // Не worksharing-модель, ограничений нет

            // 1. Пытаемся явно стать заемщиком элемента.
            // Это самый надежный способ получить актуальный статус.
            ICollection<ElementId> checkedOutIds;
            try
            {
                checkedOutIds = WorksharingUtils.CheckoutElements(doc, new[] { element.Id });
            }
            catch (Exception ex)
            {
                // Обработка исключений: CentralModelException и др.
                // Например, если центральная модель недоступна.
                return false;
            }

            // 2. Проверяем, удалось ли захватить именно наш элемент.
            if (checkedOutIds == null || !checkedOutIds.Contains(element.Id))
            {
                // Элемент занят другим пользователем или захватить не удалось.
                return false;
            }

            // 3. (Опционально, но рекомендуется) Проверяем, что элемент не устарел.
            // Захват мог произойти, но элемент в центральной модели был обновлен.
            ModelUpdatesStatus updatesStatus = WorksharingUtils.GetModelUpdatesStatus(doc, element.Id);
            if (updatesStatus == ModelUpdatesStatus.DeletedInCentral ||
                updatesStatus == ModelUpdatesStatus.UpdatedInCentral)
            {
                // Элемент захвачен, но неактуален. Его нужно обновить перед изменением.
                return false;
            }

            return true;
        }



    }



}
    


