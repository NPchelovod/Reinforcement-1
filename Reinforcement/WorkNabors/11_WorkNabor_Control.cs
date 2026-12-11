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
        // Ключ — документ + имя рабочего набора: на каждый чужой набор ругаемся
        // один раз за сеанс, смена набора на другой чужой снова показывает окно.
        private static readonly HashSet<string> _warnedWorksets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
                if (string.IsNullOrEmpty(key)) return;

                // В своей модели не ругаемся. Если отдел файла не определён
                // (например, «ИОС_Солнечный.rvt»), проверяем по рабочему набору:
                // КР в наборе «Отверстие_ОВ» — это чужой набор, предупреждение нужно.
                EUserOtdel fileDepartment = GetFileDepartment(info.FileName);
                if (fileDepartment != EUserOtdel.None && fileDepartment == userDepartment) return;

                var table = doc.GetWorksetTable();
                if (table == null) return;

                _pending.TryGetValue(key, out var pending);
                if (pending != null && !doc.Equals(pending.Document)) pending = null;

                var worksets = new Dictionary<WorksetId, Workset>();

                foreach (ElementId id in addedIds)
                {
                    var element = doc.GetElement(id);
                    var workset = GetUserWorkset(table, worksets, element);
                    if (workset == null) continue;

                    // Новые элементы одной транзакции практически всегда попадают
                    // в один рабочий набор, поэтому проверяем только первый элемент,
                    // у которого набор вообще есть, и дальше список не читаем.
                    if (!needsDepartment)
                    {
                        if (!IsForeignWorkset(workset.Name, userDepartment, fileDepartment)) break;
                        // за этот рабочий набор уже предупреждали в этой сессии
                        if (IsWarnedWorkset(key, workset.Name)) break;
                    }

                    if (pending == null)
                    {
                        pending = new PendingCheck(doc, fileDepartment);
                        _pending[key] = pending;
                    }

                    pending.CreatedElements[id] = element.UniqueId;
                    break;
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
            _warnedWorksets.Clear();
            _pending.Clear();
            _askOtdelRefused = false;
        }

        /// <summary>
        /// Забыть, по каким рабочим наборам уже предупреждали. Вызывается из окна
        /// настроек при смене своего отдела: предупреждения снова работают как в первый раз.
        /// </summary>
        public static void ResetWarningMemory()
        {
            _warnedWorksets.Clear();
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
            if (!ExistPossibleViewsAndPastControl(doc))
                return;

            EUserOtdel userDepartment = App.EUserOtdel;
            // Своя модель — не ругаемся. Неопределённый файл проверяем по набору.
            if (request.FileDepartment != EUserOtdel.None && userDepartment == request.FileDepartment)
                return;

            var table = doc.GetWorksetTable();
            if (table == null) return;

            var worksets = new Dictionary<WorksetId, Workset>();
            var foreignWorksets = new List<string>();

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

                if (!IsForeignWorkset(workset.Name, userDepartment, request.FileDepartment)) continue;
                if (IsWarnedWorkset(key, workset.Name)) continue;

                bool alreadyListed = false;
                foreach (string name in foreignWorksets)
                {
                    if (!string.Equals(name, workset.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    alreadyListed = true;
                    break;
                }

                if (!alreadyListed) foreignWorksets.Add(workset.Name);
            }

            if (foreignWorksets.Count == 0) return;

            foreach (string name in foreignWorksets) MarkWarnedWorkset(key, name);
            ShowErrorWorkNabor(foreignWorksets, doc.Title);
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

        private static bool IsForeignWorkset(string name, EUserOtdel userDepartment, EUserOtdel fileDepartment)
        {
            ElementWorkNabor workset = ClassifyWorkset(name);

            if (workset.ETypeWorkNabor == ETypeWorkNabor.Otdel)
                return workset.OtdelWorkNabor != userDepartment;

            // «Общие уровни…» и «Рабочий набор 1» в своей модели нормальны для всех.
            // Но в чужой модели это тоже не набор своего отдела: ОВ в КР-файле должен
            // работать в наборах ОВ, а не в общем «Рабочий набор 1».
            if (workset.ETypeWorkNabor == ETypeWorkNabor.GeneralLevels ||
                workset.ETypeWorkNabor == ETypeWorkNabor.GeneralWorkNabor)
            {
                return fileDepartment != EUserOtdel.None &&
                       fileDepartment != userDepartment;
            }

            return false;
        }

        public static void ShowErrorWorkNabor(IReadOnlyList<string> worksetNames, string documentTitle = null)
        {
            if (worksetNames == null || worksetNames.Count == 0) return;

            string ownOtdel = UserOtdelInfo.GetName(App.EUserOtdel);
            string model = string.IsNullOrEmpty(documentTitle) ? "" : $"Модель: «{documentTitle}»\n";

            string list = "";
            for (int i = 0; i < worksetNames.Count; i++)
            {
                if (i > 0) list += ", ";
                list += "«" + worksetNames[i] + "»";
            }

            string worksetsLine = worksetNames.Count == 1
                ? $"Рабочий набор элемента: {list}\n"
                : $"Рабочие наборы элементов: {list}\n";

            var dialog = new TaskDialog("Внимание: не тот рабочий набор");
            dialog.MainInstruction = "Элемент создан в рабочем наборе другого отдела";
            dialog.MainContent =
                "В чужой модели используйте рабочий набор своего отдела.\n\n" +
                model +
                $"Ваш отдел: {ownOtdel}\n" +
                worksetsLine + "\n" +
                "Предупреждение показывается один раз для каждого рабочего набора за сеанс Revit.";
            dialog.CommonButtons = TaskDialogCommonButtons.Ok;
            dialog.DefaultButton = TaskDialogResult.Ok;

            // Закрыть можно только кнопкой «Ок»: Esc и крестик не должны
            // проглатывать предупреждение случайно.
            dialog.AllowCancellation = false;

            dialog.Show();
        }

        public static void ShowErrorWorkNabor(string worksetName, string documentTitle = null)
            => ShowErrorWorkNabor(new[] { worksetName }, documentTitle);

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

            // общий набор: в своей модели на него не ругаемся,
            // в чужой — считаем чужим (см. IsForeignWorkset)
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
                    if (HasOtdelMark(answer.Name, prefix))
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
        /// Есть ли в имени рабочего набора метка отдела отдельным словом.
        /// Метка может стоять в начале, в конце или в середине: «КР_Армирование»,
        /// «Отверстие_ОВ», «ЭОМ-1». Начало произвольного слова меткой не считается:
        /// «Армирование» — это не АР, а «Кровля» — не КР.
        /// </summary>
        private static bool HasOtdelMark(string name, string prefix)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(prefix)) return false;

            int index = 0;
            while (index < name.Length)
            {
                if (!char.IsLetterOrDigit(name[index]))
                {
                    index++;
                    continue;
                }

                int start = index;
                while (index < name.Length && char.IsLetterOrDigit(name[index])) index++;

                int length = index - start;
                string token = name.Substring(start, length);

                if (string.Equals(token, prefix, StringComparison.OrdinalIgnoreCase)) return true;

                // «КР2», «ОВ1»: метка с цифровым хвостом
                if (token.Length > prefix.Length &&
                    token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    char.IsDigit(token[prefix.Length]))
                    return true;
            }

            return false;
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

        /// <summary>Ключ «документ + рабочий набор» для памяти предупреждений.</summary>
        private static string GetWorksetWarningKey(string documentKey, string worksetName)
            => (documentKey ?? "") + "\u0001" + (worksetName ?? "");

        private static bool IsWarnedWorkset(string documentKey, string worksetName)
            => _warnedWorksets.Contains(GetWorksetWarningKey(documentKey, worksetName));

        private static void MarkWarnedWorkset(string documentKey, string worksetName)
            => _warnedWorksets.Add(GetWorksetWarningKey(documentKey, worksetName));
    }
}
