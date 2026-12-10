using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    public enum ETypeWorkNabor
    {
        None = 0,
        Otdel,//конкретного отдела набор
        GeneralLevels,
        GeneralWorkNabor,
    }

    public struct ElementWorkNabor
    {
        public string Name;
        public EUserOtdel OtdelWorkNabor;
        public ETypeWorkNabor ETypeWorkNabor;

    }


    /// <summary>
    /// Контроль рабочих наборов при создании элементов в совместных моделях.
    /// Апдейтер собирает заявки, а ExternalEvent показывает окна после транзакции.
    /// </summary>
    public static class WorkNabor_Control
    {
        private sealed class PendingCheck
        {
            public Document Document { get; }
            public EUserOtdel FileDepartment { get; }
            public Dictionary<ElementId, string> CreatedElements { get; } = new Dictionary<ElementId, string>();

            public PendingCheck(Document document, EUserOtdel fileDepartment)
            {
                Document = document;
                FileDepartment = fileDepartment;
            }
        }

        // Апдейтер и ExternalEvent выполняются в UI-потоке Revit.
        private static readonly HashSet<string> _warnedDocuments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, PendingCheck> _pending =
            new Dictionary<string, PendingCheck>(StringComparer.OrdinalIgnoreCase);

        private static ExternalEvent _notificationEvent;
        private static bool _askOtdelRefused;

        public static void InitializeExternalEvent()
        {
            if (_notificationEvent == null)
                _notificationEvent = ExternalEvent.Create(new NotificationHandler());
        }

        public static void Shutdown()
        {
            var notificationEvent = _notificationEvent;
            _notificationEvent = null;
            ResetSessionState();
            notificationEvent?.Dispose();
        }

        public static void ControlWorkNabor(Document doc, ICollection<ElementId> addedIds)
        {
            try
            {
                if (_notificationEvent == null || addedIds.Count == 0 || !ExistPossibleViewsAndPastControl(doc))
                    return;

                EUserOtdel userDepartment = App.EUserOtdel;
                bool needsDepartment = UserOtdelInfo.IsUndefined(userDepartment);
                if (needsDepartment && _askOtdelRefused) return;

                var info = RevitAPIDoc.GetDocumentInfo(doc);
                string key = GetDocumentKey(info);
                if (string.IsNullOrEmpty(key) || _warnedDocuments.Contains(key)) return;

                EUserOtdel fileDepartment = GetFileDepartment(info.FileName);
                if (fileDepartment == EUserOtdel.None || fileDepartment == userDepartment) return;

                var table = doc.GetWorksetTable();
                if (table == null) return;

                _pending.TryGetValue(key, out var pending);
                if (pending != null && !doc.Equals(pending.Document)) pending = null;

                var worksets = new Dictionary<WorksetId, Workset>();
                foreach (ElementId id in addedIds)
                {
                    var element = doc.GetElement(id);
                    var workset = GetUserWorkset(table, worksets, element);
                    if (workset == null || (!needsDepartment && !IsForeignWorkset(workset.Name, userDepartment)))
                        continue;

                    if (pending == null)
                    {
                        pending = new PendingCheck(doc, fileDepartment);
                        _pending[key] = pending;
                    }

                    pending.CreatedElements[id] = element.UniqueId;
                }

                if (pending == null || _notificationEvent.IsPending) return;

                ExternalEventRequest result = _notificationEvent.Raise();
                if (result != ExternalEventRequest.Accepted && result != ExternalEventRequest.Pending)
                    _pending.Clear();
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
        }

        public static bool HasPendingFor(Document doc)
        {
            if (!ExistPossibleViewsAndPastControl(doc)) return false;
            string key = GetDocumentKey(RevitAPIDoc.GetDocumentInfo(doc));
            return key != null && _pending.ContainsKey(key);
        }

        public static void ResetSessionState()
        {
            _warnedDocuments.Clear();
            _pending.Clear();
            _askOtdelRefused = false;
        }

        private sealed class NotificationHandler : IExternalEventHandler
        {
            public string GetName() => "Контроль рабочих наборов ENS";

            public void Execute(UIApplication app)
            {
                var requests = new List<KeyValuePair<string, PendingCheck>>(_pending);
                _pending.Clear();
                foreach (var request in requests)
                {
                    try { ShowPending(request.Key, request.Value); }
                    catch (Exception ex) { AppErrors.LogError(ex); }
                }
            }
        }

        private static void ShowPending(string key, PendingCheck request)
        {
            var doc = request.Document;
            if (!ExistPossibleViewsAndPastControl(doc) || _warnedDocuments.Contains(key))
                return;

            EUserOtdel userDepartment = App.EUserOtdel;
            if (userDepartment == request.FileDepartment) return;

            var table = doc.GetWorksetTable();
            if (table == null) return;

            var worksets = new Dictionary<WorksetId, Workset>();
            foreach (var candidate in request.CreatedElements)
            {
                var element = doc.GetElement(candidate.Key);
                // После отката или удаления элемента предупреждение не требуется.
                if (element == null || element.UniqueId != candidate.Value) continue;

                var workset = GetUserWorkset(table, worksets, element);
                if (workset == null) continue;

                if (UserOtdelInfo.IsUndefined(userDepartment))
                {
                    if (_askOtdelRefused) return;
                    if (!InitialOtdelWindow.TryAsk(out userDepartment))
                    {
                        _askOtdelRefused = true;
                        return;
                    }

                    App.EUserOtdel = userDepartment;
                    PluginSettings.UserOtdel = userDepartment;
                    PluginSettings.Save();
                    if (userDepartment == request.FileDepartment) return;
                }

                if (!IsForeignWorkset(workset.Name, userDepartment)) continue;

                ShowErrorWorkNabor(workset.Name, doc.Title);
                _warnedDocuments.Add(key);
                return;
            }
        }

        private static Workset GetUserWorkset(WorksetTable table, Dictionary<WorksetId, Workset> cache, Element element)
        {
            if (element == null || element is ElementType) return null;

            WorksetId id = element.WorksetId;
            if (id == null || id.Equals(WorksetId.InvalidWorksetId)) return null;
            if (!cache.TryGetValue(id, out var workset))
            {
                workset = table.GetWorkset(id);
                cache[id] = workset;
            }

            return workset?.Kind == WorksetKind.UserWorkset ? workset : null;
        }

        private static bool IsForeignWorkset(string name, EUserOtdel userDepartment)
        {
            ElementWorkNabor workset = ClassifyWorkset(name);
            return workset.ETypeWorkNabor == ETypeWorkNabor.Otdel && workset.OtdelWorkNabor != userDepartment;
        }

        public static void ShowErrorWorkNabor(string worksetName, string documentTitle = null)
        {
            string ownOtdel = UserOtdelInfo.GetName(App.EUserOtdel);
            string model = string.IsNullOrEmpty(documentTitle) ? "" : $"Модель: «{documentTitle}»\n";

            var dialog = new TaskDialog("Внимание: не тот рабочий набор");
            dialog.MainInstruction = "Элемент создан в рабочем наборе другого отдела";
            dialog.MainContent =
                "В чужой модели используйте рабочий набор своего отдела.\n\n" +
                model +
                $"Ваш отдел: {ownOtdel}\n" +
                $"Рабочий набор элемента: «{worksetName}»\n\n" +
                "Предупреждение показывается один раз на модель за сеанс Revit.";
            dialog.CommonButtons = TaskDialogCommonButtons.Ok;
            dialog.DefaultButton = TaskDialogResult.Ok;
            dialog.Show();
        }

        // ============================== чтение данных ==============================

        /// <summary>
        /// Можно ли вообще проверять этот документ: он валиден и в нём включена
        /// совместная работа (иначе рабочих наборов нет и проверять нечего).
        /// </summary>
        public static bool ExistPossibleViewsAndPastControl(Document doc)
        {
            try
            {
                if (doc == null || !doc.IsValidObject) return false;
                if (!doc.IsWorkshared) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Неизвестная конфигурация пользователя: отдел не выбран или «инженер, но какой — непонятно».
        /// </summary>
        public static bool UndefinedUser()
        {
            return UserOtdelInfo.IsUndefined(App.EUserOtdel);
        }

        /// <summary>
        /// Возвращает специализацию самого файла: КР, АР и т.д. — по префиксу имени файла.
        /// </summary>
        public static EUserOtdel GetOtdelFileName(Document doc)
        {
            return GetFileDepartment(RevitAPIDoc.GetDocumentInfo(doc)?.FileName);
        }

        private static EUserOtdel GetFileDepartment(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return EUserOtdel.None;

            foreach (var fpd in App.DictOtdelAndPrefixNameFile)
            {
                foreach (var prefix in fpd.Value)
                {
                    if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return fpd.Key;
                    }
                }
            }

            return EUserOtdel.None;
        }

        /// <summary>
        /// Разбирает имя активного рабочего набора: чей он и общий он или отдела.
        /// </summary>
        public static ElementWorkNabor GetOtdelWorkNabor(Document doc)
            => ClassifyWorkset(GetActiveWorksetNameSafe(doc));

        private static ElementWorkNabor ClassifyWorkset(string name)
        {
            var answer = new ElementWorkNabor()
            {
                Name = name,
                OtdelWorkNabor = EUserOtdel.None,
                ETypeWorkNabor = ETypeWorkNabor.None,
            };

            if (string.IsNullOrEmpty(answer.Name)) return answer;

            // это общий рабочий набор — на него не ругаемся
            foreach (var general in App.GeneralWorkNaborsPrefix)
            {
                if (answer.Name.IndexOf(general.Value, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    answer.ETypeWorkNabor = general.Key;
                    return answer;
                }
            }

            // набор конкретного отдела
            foreach (var fpd in App.DictOtdelAndPrefixWorkNabor)
            {
                foreach (var prefix in fpd.Value)
                {
                    if (answer.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        answer.ETypeWorkNabor = ETypeWorkNabor.Otdel;
                        answer.OtdelWorkNabor = fpd.Key;
                        return answer;
                    }
                }
            }

            return answer;
        }

        /// <summary>
        /// Безопасно возвращает имя активного рабочего набора.
        /// Возвращает null, если документ невалиден, доступ запрещён
        /// или произошла любая другая ошибка.
        /// </summary>
        public static string GetActiveWorksetNameSafe(Document doc)
        {
            // 1. Проверка входного документа
            if (doc == null || !doc.IsValidObject)
                return null;

            try
            {
                // 2. Получаем таблицу рабочих наборов
                WorksetTable table = doc.GetWorksetTable();
                if (table == null)
                    return null; // крайне маловероятно, но защищаемся

                // 3. Получаем Id активного набора
                WorksetId activeId = table.GetActiveWorksetId();

                // 4. Ищем сам набор по Id
                Workset activeWorkset = table.GetWorkset(activeId);

                // 5. Возвращаем имя или null, если набор не найден
                return activeWorkset?.Name;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Ключ документа для «ругаемся один раз». CreationGUID живёт вместе с файлом,
        /// поэтому переоткрытие файла в той же сессии повторно не ругается.
        /// Для несохранённого документа остаётся ключ из <see cref="RevitAPIDoc"/> (по объекту).
        /// </summary>
        private static string GetDocumentKey(DocumentInfo info)
        {
            if (info == null) return null;
            return string.IsNullOrEmpty(info.CreationGuid) ? info.Key : "g:" + info.CreationGuid;
        }
    }
}
