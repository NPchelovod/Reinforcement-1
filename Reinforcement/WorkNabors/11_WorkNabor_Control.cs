using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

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
    /// Контроль рабочих наборов (workset) при создании элементов.
    ///
    /// <para>
    /// Правило простое: <b>в своём файле</b> (файл КР, а я из КР) можно работать в любом
    /// рабочем наборе. <b>В чужом файле</b> — только в наборе своего отдела. Общие наборы
    /// («Общие уровни», «Рабочий набор 1») разрешены всем, на них не ругаемся.
    /// </para>
    ///
    /// <para>
    /// Вызывается из апдейтера (<see cref="AnyChangeClass.Execute"/>), то есть <b>внутри
    /// транзакции Revit</b>. Показывать UI оттуда нельзя, поэтому метод только ставит
    /// запрос в очередь, а окна показывает обработчик <c>Idling</c> — это уже нормальный
    /// контекст, где TaskDialog и WPF-окно работают.
    /// </para>
    ///
    /// <para>
    /// Предупреждение показывается <b>один раз на документ</b>: после первого показа ключ
    /// документа запоминается до конца сессии Revit, и больше по нему не ругаемся,
    /// даже если человек так и остался в чужом наборе.
    /// </para>
    /// </summary>
    public static class WorkNabor_Control
    {
        /// <summary>К чему свелась проверка одного «захода».</summary>
        private enum EVerdict
        {
            /// <summary>Нарушения нет (или проверить нечем) — ничего не показываем.</summary>
            Ok,
            /// <summary>Отдел пользователя неизвестен — надо спросить «Начальной конфигурацией».</summary>
            NeedOtdel,
            /// <summary>Чужой файл + чужой рабочий набор — надо предупредить.</summary>
            WrongWorkNabor,
        }

        // ================= состояние (живёт в пределах сессии Revit) =================
        private static readonly object _sync = new object();

        /// <summary>Документы, по которым предупреждение уже показано — второй раз не показываем.</summary>
        private static readonly HashSet<string> _warnedDocuments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Документы, которые уже стоят в очереди на показ (чтобы не дублировать).</summary>
        private static readonly HashSet<string> _queuedDocuments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Очередь на показ: наполняется из апдейтера, разбирается в Idling.</summary>
        private static readonly Queue<Document> _pending = new Queue<Document>();

        /// <summary>Человек отказался выбирать отдел — больше не спрашиваем до перезапуска Revit.</summary>
        private static bool _askOtdelRefused;

        private static bool _idlingSubscribed;

        // ============================== публичное API ==============================

        /// <summary>
        /// Подписка на Idling. Вызывать один раз при старте Revit (в App.Startup/Podpiska).
        /// Обработчик нужен потому, что из апдейтера показывать окна нельзя.
        /// </summary>
        public static void SubscribeIdling(UIControlledApplication app)
        {
            try
            {
                lock (_sync)
                {
                    if (_idlingSubscribed || app == null) return;

                    app.Idling += OnIdling;
                    _idlingSubscribed = true;
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
        }

        /// <summary>
        /// Вызывается из апдейтера, когда в документе появились новые элементы.
        /// Ничего не показывает и не бросает исключений: только ставит запрос в очередь.
        /// </summary>
        public static void ControlWorkNabor(Document doc)
        {
            try
            {
                if (!ExistPossibleViewsAndPastControl(doc)) { return; }

                var key = GetDocumentKey(doc);
                if (string.IsNullOrEmpty(key)) { return; }

                // дешёвая проверка: по этому документу уже всё сказано или он уже в очереди —
                // не тратим время на чтение рабочего набора
                lock (_sync)
                {
                    if (_warnedDocuments.Contains(key)) { return; }
                    if (_queuedDocuments.Contains(key)) { return; }
                }

                var verdict = Evaluate(doc, out _, out _);
                if (verdict == EVerdict.Ok) { return; }
                if (_askOtdelRefused && verdict == EVerdict.NeedOtdel) { return; }

                lock (_sync)
                {
                    // перепроверяем под блокировкой: между проверкой и постановкой могла
                    // прийти такая же заявка от другого вызова
                    if (_warnedDocuments.Contains(key)) { return; }
                    if (_queuedDocuments.Contains(key)) { return; }

                    _queuedDocuments.Add(key);
                    _pending.Enqueue(doc);
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
        }

        /// <summary>
        /// Ставит ли что-то сказать по этому документу (для логов и отладки).
        /// UI не показывает.
        /// </summary>
        public static bool HasPendingFor(Document doc)
        {
            if (!ExistPossibleViewsAndPastControl(doc)) return false;

            var key = GetDocumentKey(doc);
            if (string.IsNullOrEmpty(key)) return false;

            lock (_sync)
            {
                return _queuedDocuments.Contains(key);
            }
        }

        /// <summary>
        /// Сбрасывает память о показанных предупреждениях и отказах.
        /// Нужно только для отладки: в обычной работе состояние живёт до конца сессии.
        /// </summary>
        public static void ResetSessionState()
        {
            lock (_sync)
            {
                _warnedDocuments.Clear();
                _queuedDocuments.Clear();
                _pending.Clear();
                _askOtdelRefused = false;
            }
        }

        // ============================ показ окон (Idling) ============================

        private static void OnIdling(object sender, IdlingEventArgs args)
        {
            Document doc;

            lock (_sync)
            {
                if (_pending.Count == 0) return;
                doc = _pending.Dequeue();
            }

            var key = GetDocumentKey(doc);
            try
            {
                ShowPending(doc, key);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
            finally
            {
                if (!string.IsNullOrEmpty(key))
                {
                    lock (_sync) { _queuedDocuments.Remove(key); }
                }
            }
        }

        /// <summary>
        /// Здесь уже можно показывать окна: Idling вызывается вне транзакции.
        /// Порядок как просили: сначала (если нужно) «Начальная конфигурация»,
        /// и только потом — предупреждение о чужом рабочем наборе.
        /// </summary>
        private static void ShowPending(Document doc, string key)
        {
            if (!ExistPossibleViewsAndPastControl(doc)) { return; }
            if (string.IsNullOrEmpty(key)) { return; }

            var verdict = Evaluate(doc, out var activeWorkNabor, out _);

            if (verdict == EVerdict.NeedOtdel)
            {
                if (_askOtdelRefused) { return; }

                if (!InitialOtdelWindow.TryAsk(out var pickedOtdel))
                {
                    // отказался — больше не пристаём до перезапуска Revit
                    lock (_sync) { _askOtdelRefused = true; }
                    return;
                }

                App.EUserOtdel = pickedOtdel;
                PluginSettings.UserOtdel = pickedOtdel;
                PluginSettings.Save();

                // отдел стал известен — пересчитываем по тем же правилам
                verdict = Evaluate(doc, out activeWorkNabor, out _);
            }

            if (verdict != EVerdict.WrongWorkNabor) { return; }

            lock (_sync)
            {
                if (_warnedDocuments.Contains(key)) { return; }
                _warnedDocuments.Add(key);
            }

            ShowErrorWorkNabor(activeWorkNabor.Name);
        }

        /// <summary>
        /// Само правило. Ничего не показывает — только классифицирует ситуацию.
        /// </summary>
        private static EVerdict Evaluate(Document doc, out ElementWorkNabor activeWorkNabor, out bool needOtdel)
        {
            activeWorkNabor = GetOtdelWorkNabor(doc);
            needOtdel = false;

            // нет рабочих наборов / активный набор не прочитался
            if (string.IsNullOrEmpty(activeWorkNabor.Name)) { return EVerdict.Ok; }

            // общий набор («Общие уровни», «Рабочий набор 1») — можно всем
            if (activeWorkNabor.ETypeWorkNabor != ETypeWorkNabor.Otdel) { return EVerdict.Ok; }

            // набор не опознан по префиксу — не ограничиваем
            if (activeWorkNabor.OtdelWorkNabor == EUserOtdel.None) { return EVerdict.Ok; }

            var otdelFile = GetOtdelFileName(doc);
            // файл не наш или не опознан — правило не применяем
            if (otdelFile == EUserOtdel.None) { return EVerdict.Ok; }

            var otdelUser = App.EUserOtdel;
            if (UserOtdelInfo.IsUndefined(otdelUser))
            {
                // отдел неизвестен (None или Engineer) — сначала надо спросить
                needOtdel = true;
                return EVerdict.NeedOtdel;
            }

            // свой файл — можно работать в любом наборе
            if (otdelFile == otdelUser) { return EVerdict.Ok; }

            // чужой файл — только в наборе своего отдела
            if (activeWorkNabor.OtdelWorkNabor == otdelUser) { return EVerdict.Ok; }

            return EVerdict.WrongWorkNabor;
        }

        // ================================ окна ================================

        /// <summary>
        /// Предупреждение о чужом рабочем наборе. Показывать только из Idling.
        /// </summary>
        public static void ShowErrorWorkNabor(string activeName)
        {
            string ownOtdel = UserOtdelInfo.GetName(App.EUserOtdel);

            var dialog = new TaskDialog("Внимание: не тот рабочий набор");
            dialog.MainInstruction = "Вы работаете не в своём рабочем наборе";

            dialog.MainContent =
                $"Файл принадлежит не вашему отделу, поэтому работа в нём разрешена только в рабочем наборе своего отдела.\n\n" +
                $"Ваш отдел: {ownOtdel}\n" +
                $"Текущий рабочий набор: «{activeName}»\n\n" +
                "Переключитесь на рабочий набор своего отдела. Это предупреждение показывается " +
                "один раз на файл и больше не появится.";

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
            var fileInfo = RevitAPIDoc.GetDocumentInfo(doc);
            if (fileInfo == null) return EUserOtdel.None;

            string fileName = fileInfo.FileName;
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
        {
            var answer = new ElementWorkNabor()
            {
                Name = GetActiveWorksetNameSafe(doc),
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
        private static string GetDocumentKey(Document doc)
        {
            try
            {
                var info = RevitAPIDoc.GetDocumentInfo(doc);
                if (info == null) return null;

                if (!string.IsNullOrEmpty(info.CreationGuid))
                    return "g:" + info.CreationGuid;

                return info.Key;
            }
            catch
            {
                return null;
            }
        }
    }
}
