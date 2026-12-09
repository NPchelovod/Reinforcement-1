using System;
using System.Collections.Generic;
using System.Linq;

using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI.Events;
using Autodesk.Revit.UI;
using System.Threading;
using System.IO;
using System.Windows.Controls;
namespace Reinforcement
{

    /// <summary>Что именно произошло в документе — по данным DocumentChangedEventArgs.</summary>
    public enum EDocStatsOptions
    {
        None = 0,
        Invoker = 1, // от событий апдейтера (DocumentChanged)

        //завершиласось сохранение/синхронизация обычно важнее
        OnDocumentSaved = 2,
        OnDocumentSynchronized = 3,
        //началась синхронизация или сохранение
        OnDocumentSaving,
        OnDocumentSynchronizing,

        //
        OnDocumentChanged,

        //открытие и закрытие документа
        OpenDoc,
        CloseDoc,
        //
        OnViewActivated,//смена вида

        CloseRevit,
        InitializedInvoker
    }

    public class ChangeDocElement
    {
        public DocumentInfo DocumentInfo { get; set; }
        public DateTime DateTime { get; set; }
        public EDocStatsOptions EDocStatsOptions { get; set; }
    }

    /// <summary>
    /// Для слежки за процессами синхронизации и тп
    /// </summary>
    public static class InvokersHistory
    {
        public static double SecondSaveModel = 0;//секунд сохранялась модель
        public static double SecondSinhronModel = 0;//секунд сохранялась модель

        public static bool ProcessSaving=false;
        public static bool ProcessSynchronizing=false;

        private static Dictionary<DocumentInfo, ChangeDocElement> DocAndChange = new Dictionary<DocumentInfo, ChangeDocElement>();

        private static Dictionary<EDocStatsOptions, ChangeDocElement> EDocStatAndChange = new Dictionary<EDocStatsOptions, ChangeDocElement>();
        private static readonly object _lock = new object();

        /// <summary>
        /// Добавить изменение какое пришло к нам
        /// </summary>
        /// <param name="docInfo"></param>
        /// <param name="eDocStatsOptions"></param>
        public static DocumentInfo Add(DocumentInfo docInfo, EDocStatsOptions eDocStatsOptions)
        {
            try
            {
                if (docInfo == null)
                { return docInfo; ; }
                DateTime now = DateTime.Now;
                var add = new ChangeDocElement() { DateTime = now, DocumentInfo = docInfo, EDocStatsOptions = eDocStatsOptions };
                lock (_lock)
                {
                    DocAndChange[docInfo] = add;
                    EDocStatAndChange[eDocStatsOptions] = add;

                    CalculationOther(docInfo, eDocStatsOptions, now);
                }
                
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
            return docInfo;

        }
        public static DocumentInfo Add(Document doc, EDocStatsOptions eDocStatsOptions)
        {
            var docInfo = RevitAPIDoc.GetDocumentInfo(doc);
            Add(docInfo, eDocStatsOptions );
            return docInfo;
        }

        /// <summary>
        /// Расчет времени сохранения модели и синхронизации
        /// </summary>
        /// <param name="docInfo"></param>
        /// <param name="eDocStatsOptions"></param>
        /// <param name="dateTime"></param>
        private static void CalculationOther(DocumentInfo docInfo, EDocStatsOptions eDocStatsOptions, DateTime dateTime)
        {
            switch (eDocStatsOptions)
            {
                case EDocStatsOptions.None:
                    return;
                    case EDocStatsOptions.OnDocumentSaving:
                    ProcessSaving =true;
                    break;
                case EDocStatsOptions.OnDocumentSynchronizing:
                    ProcessSynchronizing = true;
                    break;
                case EDocStatsOptions.OnDocumentSaved:

                    ProcessSaving=false;
                    if (EDocStatAndChange.TryGetValue(EDocStatsOptions.OnDocumentSaving, out var infoPast) && docInfo== infoPast.DocumentInfo)
                    {
                        SecondSaveModel=(dateTime- infoPast.DateTime).TotalSeconds;
                    }
                    else
                    {
                        SecondSaveModel = 0;
                    }
                    break;
                case EDocStatsOptions.OnDocumentSynchronized:

                    ProcessSynchronizing=false;

                    if (EDocStatAndChange.TryGetValue(EDocStatsOptions.OnDocumentSynchronizing, out var infoPast2) && docInfo == infoPast2.DocumentInfo)
                    {
                        SecondSinhronModel = (dateTime - infoPast2.DateTime).TotalSeconds;
                    }
                    else
                    {
                        SecondSinhronModel = 0;
                    }
                    break;
            }

        }
        public static bool ChangeFromSyncronization(DateTime now, double TimeOutMilliseconds = 400)
        {
            lock (_lock)
            {
                //сейчас мы в процессе синхронизации
                if (EDocStatAndChange.TryGetValue(EDocStatsOptions.OnDocumentSynchronized, out var info))
                {
                    if (ProcessSynchronizing || (now - info.DateTime).TotalMilliseconds < TimeOutMilliseconds)
                    {
                        return true;
                    }
                }

                //если только вышли из процесса синхрона
                if (EDocStatAndChange.TryGetValue(EDocStatsOptions.OnDocumentSynchronizing, out var info2) && Math.Abs((now - info2.DateTime).TotalMilliseconds) < TimeOutMilliseconds)
                {
                    return true;
                }
               
            }
            return false;
        }
        /// <summary>
        /// чистка истории
        /// </summary>
        public static void Clear()
        {
            lock (_lock)
            {
                EDocStatAndChange.Clear();
                DocAndChange.Clear();
                SecondSaveModel = 0;
                SecondSinhronModel = 0;
            }
        }
        

    }


    public partial class App
    {

        


        public static volatile bool IsOnApplicationInitialized = false;
        private void OnApplicationInitialized(object sender, Autodesk.Revit.DB.Events.ApplicationInitializedEventArgs e)
        {
            // Здесь sender — это Autodesk.Revit.ApplicationServices.Application
            var app = sender as Autodesk.Revit.ApplicationServices.Application;
            if (app == null) { return; }
            // Получаем UIApplication
            UIApplication uiApp = new UIApplication(app);
            if (uiApp == null) { return; }
            IsOnApplicationInitialized=true;
            InitializedInvoker(uiApp);
            
        }


        public static void InitializedInvoker(UIApplication uiApp)
        {
            try
            {
                if (uiApp == null) { return; }
                // Теперь можно работать с uiApp
                // Например, сохранить в статическое свойство
                RevitAPI.Initialize(uiApp);
                RegisterAutoFillUpdater.addInId = uiApp.ActiveAddInId;

                RegisterAutoFillUpdater.Register();

                //UpdaterSubscriber.Initialize(uiApp);
                //uiApp.Idling += OnIdling;
                //uiApp.Application.GroupEditModeChanged += OnGroupEditModeChanged;

                //RegisterAutoFillUpdater.addInId = uiApp.ActiveAddInId;
                //RegisterAutoFillUpdater.Register();


                //UpdaterSubscriber.Initialize(uiApp);
                //uiApp.Idling += OnIdling;
                //uiApp.Application.GroupEditModeChanged += OnGroupEditModeChanged;
            }
            catch (Exception ex)
            {
                ErrorException(ex, "OnApplicationInitialized");
            }

        }

        private static void OnIdling(object sender, IdlingEventArgs e)
        {
            // Здесь будет ваша логика
            //запуск после каждого освобожения ревита
            //В обработчике OnIdling вы проверяете, есть ли необработанные изменения, и если да — инициируете их обработку через ExternalEvent
            int c = 0;
            return;
            // 1. Если изменений нет, или уже идет обработка — ничего не делаем
            //if (!AnyChange.IsExistElementsChange) return;
            //if (PeriodicHandler.IsProcessingOwnChange) return;

            //// 2. (Опционально, но рекомендуется) Проверяем, не истек ли "кулдаун"
            ////    после нашей последней обработки, чтобы не ловить "хвосты" от самих себя
            //if (PeriodicHandler.IsRecentlyExecuted(CooldownAfterProcessing)) return;

            //// 3. Если все условия выполнены — инициируем внешнее событие
            //try
            //{
            //    // ExternalEventRef - это ваш статический ExternalEvent из AnyChange
            //    AnyChange.ExternalEventRef?.Raise();
            //}
            //catch
            //{
            //    // Revit может быть занят, но в контексте Idling это маловероятно.
            //    // Если Raise() не сработал, следующее событие Idling попробует снова.
            //}
        }
        /// <summary>
        /// Переход на другой активный вид
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void OnViewActivated(object sender, ViewActivatedEventArgs e)
        {
            if (e == null) return;
            InvokersHistory.Add(e.Document, EDocStatsOptions.OnViewActivated);
            StatUsers.OnViewActivated(e.Document, e.CurrentActiveView);
        }
        private void OnRevitClosing(object sender, ApplicationClosingEventArgs e)
        {
            
            //статистику записываем при закрытии 
            // Здесь сохраняем статистику
            //закрытие приложения
            //аналогично  Result OnShutdown
            //RevitAPI.LookUsers.ForceFlush(true);
            //LookUsers.Instance.ForceFlush();
        }



        private void OnDocumentSaving(object sender, DocumentSavingEventArgs args)
        {
            // Срабатывает, когда Revit собирается сохранить существующий документ
            Document doc = args.Document;
            if (doc == null) return;
            
            // Запоминаем время начала синхронизации
            DocumentInfo docInfo=InvokersHistory.Add(doc, EDocStatsOptions.OnDocumentSaving);
            
            
            
        }

        private void OnDocumentSynchronizing(object sender, DocumentSynchronizingWithCentralEventArgs args)
        {
            // Срабатывает, когда Revit собирается синхронизировать документ с центральной моделью
            Document doc = args.Document;
            if (doc == null) return;
            InvokersHistory.Add(doc, EDocStatsOptions.OnDocumentSynchronizing);
            string docPath = doc.PathName;
            // Запоминаем время начала синхронизации
            
            //if (args.Status != RevitAPIEventStatus.Succeeded)
            //{
            //    // Фиксируем ошибку. Деталей нет, но есть факт сбоя и документ.
            //    // Сюда можно добавить запись в ваш FailureBuffer или отдельный лог.
            //    // Например:
            //    FailureBuffer.Add(new FailureRecord
            //    {
            //        Time = DateTime.Now,
            //        DocPath = e.Document?.PathName,
            //        Description = $"Синхронизация с центральным файлом завершилась со статусом: {e.Status}",
            //        Severity = "SyncError"
            //    });
            //}
        }
        private void OnDocumentSaved(object sender, DocumentSavedEventArgs e)
        {
            Document doc = e.Document;
            if (doc == null) return;
            // Этот код выполнится после сохранения.
            
            InvokersHistory.Add(doc, EDocStatsOptions.OnDocumentSaved);
            StatUsers.Update("OnDocumentSaved", EDocStatsOptions.OnDocumentSaved);
        }
        private void OnDocumentSynchronized(object sender, DocumentSynchronizedWithCentralEventArgs e)
        {
            // Этот код выполнится после синхронизации.
            Document doc = e.Document;
            if (doc == null) return;
            InvokersHistory.Add(doc, EDocStatsOptions.OnDocumentSynchronized);
            // Пытаемся получить время старта
           
            if (e.Status != RevitAPIEventStatus.Succeeded)
            {
                // Фиксируем ошибку. Деталей нет, но есть факт сбоя и документ.
                // Сюда можно добавить запись в ваш FailureBuffer или отдельный лог.
                // Например:
                FailureBuffer.Add(new FailureRecord
                {
                    Time = DateTime.Now,
                    DocPath = e.Document?.PathName,
                    Description = $"Синхронизация с центральным файлом завершилась со статусом: {e.Status}",
                    Severity = "SyncError"
                });
            }
            StatUsers.Update("OnDocumentSynchronized", EDocStatsOptions.OnDocumentSynchronized);
        }

        private void OnWorksharedProgress(object sender, WorksharedOperationProgressChangedEventArgs e)
        {
            // e.Location — путь к центральной модели (может быть полезен для лога)

            // Нас интересует этап "Save to central" (отправка данных на сервер)
            if (e is DocumentSaveToCentralProgressChangedEventArgs saveArgs)
            {
                // Если сбой вызван конфликтом (кто-то другой синхронизировался первым)
                if (saveArgs.FailureDueToConflicts)
                {
                    // Фиксируем факт конфликта. Это очень ценная информация!
                    FailureBuffer.Add(new FailureRecord
                    {
                        Time = DateTime.Now,
                        DocPath = e.Location,
                        Description = "Синхронизация не удалась из-за конфликта: другой пользователь сохранил изменения раньше.",
                        Severity = "SyncConflict"
                    });
                }

                // Также можно отслеживать прогресс передачи данных
                // saveArgs.FinishedSize — размер переданных данных в байтах
            }

            // Можно также отслеживать и другие этапы, например, ReloadLatest
            // if (e is DocumentReloadLatestProgressChangedEventArgs reloadArgs) { ... }
        }
        /// <summary>
        /// Срабатывает ДО закрытия — Document ещё валиден, можно читать PathName/Title/CreationGUID.
        /// </summary>
        private void OnDocumentClosing(object sender, DocumentClosingEventArgs e)
        {
            try
            {

                // Document ещё жив
               RevitAPIDoc.Remove(e.Document);

                // сброс состояния IUpdater (если есть метод)
                // AnyChangeClass.ResetDocumentState();
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
        }
        private void OnDocumentClosed(object sender, Autodesk.Revit.DB.Events.DocumentClosedEventArgs e)
        {
            try
            {
                // e.DocumentId — int, единственное, что осталось от документа
                // Например, лог: "документ с внутренним id {e.DocumentId} закрыт"
                // Никаких обращений к Document здесь быть не может
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
        }



        private void OnFailuresProcessing(object sender, FailuresProcessingEventArgs e)
        {
            FailuresAccessor fa = e.GetFailuresAccessor();
            IList<FailureMessageAccessor> failList = fa.GetFailureMessages();

            if (failList.Count == 0)
            {
                e.SetProcessingResult(FailureProcessingResult.Continue);
                return;
            }

            // Путь документа — один раз на событие
            string docPath = null;
            try
            {
                Document doc = fa.GetDocument();

                if (doc == null) return;

                var central = doc.GetWorksharingCentralModelPath();
                docPath = central != null
                    ? ModelPathUtils.ConvertModelPathToUserVisiblePath(central)
                    : doc.PathName;
                if (string.IsNullOrEmpty(docPath))
                {
                    docPath = doc.Title;
                }
            }
            catch { /* не критично */ }

            
            string user = App_Folders.UserName;
            DateTime now = DateTime.Now;

            foreach (FailureMessageAccessor failure in failList)
            {
                try
                {
                    var rec = new FailureRecord
                    {
                        Time = now,
                        UserName = user,
                        DocPath = docPath,
                        Description = failure.GetDescriptionText(),
                        Severity = failure.GetSeverity().ToString(),
                        DefinitionId = failure.GetFailureDefinitionId()?.Guid ?? Guid.Empty
                    };

                    ICollection<ElementId> ids = failure.GetFailingElementIds();
                    if (ids != null)
                    {
                        foreach (var id in ids)
                            rec.FailingElementIds.Add(id.IntegerValue);
                    }

                    FailureBuffer.Add(rec);
                }
                catch
                {
                    // ошибка статистики не должна ломать транзакцию
                }
            }

            e.SetProcessingResult(FailureProcessingResult.Continue);
        }
       
        
    }

    

}
