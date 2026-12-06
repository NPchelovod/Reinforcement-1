using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    /// <summary>
    /// Команда «Спецификация арматуры и ВРС конструкции».
    /// <para>
    /// Открывает <see cref="ArmSpecificationWindow"/>: выбор марки конструкции,
    /// сбор арматуры из проекта, спецификация по 6 группам и ВРС — с разбором
    /// каркасов на внутреннюю арматуру (параметры «ЕС_m…») или без него.
    /// </para>
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class GenerateArmSpecificationCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                RevitAPI.Initialize(commandData);

                Document doc = null;
                if (commandData != null && commandData.Application != null
                    && commandData.Application.ActiveUIDocument != null)
                {
                    doc = commandData.Application.ActiveUIDocument.Document;
                }
                if (doc == null) doc = RevitAPI.Document;

                if (doc == null)
                {
                    message = "Нет открытого документа Revit.";
                    TaskDialog.Show("Спецификация арматуры", message);
                    return Result.Failed;
                }

                ArmSpecificationSession.Show(commandData.Application, doc);

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                message = ex.Message;
                TaskDialog.Show("Спецификация арматуры",
                    "Не удалось построить спецификацию:\n" + ex.Message);
                return Result.Failed;
            }
        }
    }

    internal sealed class ArmSpecificationSession : IExternalEventHandler
    {
        private static readonly List<ArmSpecificationSession> Sessions = new List<ArmSpecificationSession>();
        private static bool _observingDocuments;

        private readonly Document _document;
        private readonly ArmSpecificationWindowState _state = new ArmSpecificationWindowState();
        private ArmSpecificationWindow _window;
        private ExternalEvent _externalEvent;
        private Action _pendingRead;

        private ArmSpecificationSession(Document document)
        {
            _document = document;
        }

        internal static void Show(UIApplication application, Document document)
        {
            if (!_observingDocuments)
            {
                application.Application.DocumentChanged += DocumentChanged;
                application.Application.DocumentClosed += DocumentClosed;
                _observingDocuments = true;
            }

            ArmSpecificationSession session = Sessions.FirstOrDefault(item =>
                item._document.IsValidObject && item._document.Equals(document));
            if (session == null)
            {
                session = new ArmSpecificationSession(document);
                Sessions.Add(session);
            }
            session.OpenWindow(application.MainWindowHandle);
        }

        private void OpenWindow(IntPtr owner)
        {
            if (_window != null)
            {
                if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
                _window.Activate();
                return;
            }

            var window = new ArmSpecificationWindow();
            window.Title += " — " + _document.Title;
            new WindowInteropHelper(window).Owner = owner;
            _externalEvent = ExternalEvent.Create(this);
            _window = window;
            window.Closed += (sender, args) => ReleaseWindow();
            try
            {
                window.Connect(_state, Enqueue,
                    (progress, cancel) => ArmModelReader.LoadFromDocument(_document, progress, cancel),
                    (data, marks) => ArmModelReader.LoadPublishedRows(_document, data, marks));
                window.Show();
            }
            catch
            {
                ReleaseWindow();
                throw;
            }
        }

        private void ReleaseWindow()
        {
            _pendingRead = null;
            _externalEvent?.Dispose();
            _externalEvent = null;
            _window = null;
        }

        private bool Enqueue(Action read)
        {
            if (_externalEvent == null || _pendingRead != null) return false;
            _pendingRead = read;
            try
            {
                ExternalEventRequest result = _externalEvent.Raise();
                if (result == ExternalEventRequest.Accepted || result == ExternalEventRequest.Pending)
                    return true;
            }
            catch
            {
                _pendingRead = null;
                throw;
            }

            _pendingRead = null;
            return false;
        }

        public void Execute(UIApplication application)
        {
            Action read = _pendingRead;
            _pendingRead = null;
            if (_document.IsValidObject) read?.Invoke();
        }

        public string GetName() => "Загрузка данных спецификации арматуры";

        private static void DocumentChanged(object sender, DocumentChangedEventArgs args)
        {
            Document document = args.GetDocument();
            ArmSpecificationSession session = Sessions.FirstOrDefault(item =>
                item._document.IsValidObject && item._document.Equals(document));
            if (session == null || session._state.Data == null || session._state.IsStale) return;

            session._state.IsStale = true;
            ArmSpecificationWindow window = session._window;
            window?.Dispatcher.BeginInvoke(new Action(window.UpdateLoadIndicator));
        }

        private static void DocumentClosed(object sender, DocumentClosedEventArgs args)
        {
            foreach (ArmSpecificationSession session in Sessions.Where(item => !item._document.IsValidObject).ToList())
            {
                Sessions.Remove(session);
                session._pendingRead = null;
                ArmSpecificationWindow window = session._window;
                window?.Dispatcher.BeginInvoke(new Action(window.Close));
            }
        }
    }

    /// <summary>Окно привязано к одной модели. Запросы к Revit выполняются по ExternalEvent.</summary>
    internal sealed class RevitModelessWindow : IExternalEventHandler
    {
        private static readonly List<RevitModelessWindow> OpenWindows = new List<RevitModelessWindow>();
        private static bool _observingDocuments;

        private readonly ExternalEvent _event;
        private Window _window;
        private Action<UIDocument> _work;
        private Action<Exception> _finish;
        private bool _executing;
        private bool _closed;

        internal Document Document { get; }

        private RevitModelessWindow(Document document)
        {
            Document = document;
            _event = ExternalEvent.Create(this);
        }

        internal static TWindow Show<TWindow>(UIApplication application, Func<RevitModelessWindow, TWindow> create)
            where TWindow : Window
        {
            Document document = application.ActiveUIDocument?.Document;
            if (document == null) throw new InvalidOperationException("Нет активного документа Revit.");

            var existing = OpenWindows.FirstOrDefault(item => item._window is TWindow
                && item.Document.IsValidObject && item.Document.Equals(document));
            if (existing != null)
            {
                if (existing._window.WindowState == WindowState.Minimized)
                    existing._window.WindowState = WindowState.Normal;
                existing._window.Activate();
                return (TWindow)existing._window;
            }

            if (!_observingDocuments)
            {
                application.Application.DocumentClosed += DocumentClosed;
                _observingDocuments = true;
            }

            var session = new RevitModelessWindow(document);
            try
            {
                TWindow window = create(session);
                session._window = window;
                window.Title += " — " + document.Title;
                new WindowInteropHelper(window).Owner = application.MainWindowHandle;
                window.Closing += (sender, args) => { if (session._executing) args.Cancel = true; };
                window.Closed += (sender, args) => session.Release();
                OpenWindows.Add(session);
                window.Show();
                return window;
            }
            catch
            {
                session.Release();
                throw;
            }
        }

        internal void Run<T>(Func<UIDocument, T> work, Action<T> completed, Action<bool> setBusy,
            Action<string> showError = null)
        {
            if (_closed || _finish != null) return;

            T result = default(T);
            _work = document => result = work(document);
            _finish = error =>
            {
                try
                {
                    if (error != null) throw error;
                    completed(result);
                }
                catch (Exception ex)
                {
                    AppErrors.LogError(ex);
                    if (showError != null) showError(ex.Message);
                    else MessageBox.Show(_window, ex.Message, "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                finally
                {
                    _finish = null;
                    setBusy(false);
                }
            };

            try
            {
                setBusy(true);
                ExternalEventRequest status = _event.Raise();
                if (status == ExternalEventRequest.Accepted || status == ExternalEventRequest.Pending) return;
                throw new InvalidOperationException("Revit занят. Повторите команду.");
            }
            catch (Exception ex)
            {
                _work = null;
                _finish?.Invoke(ex);
            }
        }

        internal void Run(Action<UIDocument> work, Action completed, Action<bool> setBusy, Action<string> showError = null)
        {
            Run(document =>
            {
                work(document);
                return true;
            }, _ => completed(), setBusy, showError);
        }

        public void Execute(UIApplication application)
        {
            Action<UIDocument> work = _work;
            _work = null;
            if (work == null || _closed) return;

            _executing = true;
            Exception error = null;
            try
            {
                UIDocument active = application.ActiveUIDocument;
                if (active == null || !Document.IsValidObject || !Document.Equals(active.Document))
                    throw new InvalidOperationException("Активируйте проект, из которого открыто это окно, и повторите команду.");
                work(active);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                _executing = false;
            }
            _window.Dispatcher.BeginInvoke(new Action(() => _finish?.Invoke(error)));
        }

        public string GetName() => "Обработка запроса окна Reinforcement";

        private void Release()
        {
            if (_closed) return;
            _closed = true;
            _work = null;
            _finish = null;
            OpenWindows.Remove(this);
            _event.Dispose();
        }

        private static void DocumentClosed(object sender, DocumentClosedEventArgs args)
        {
            foreach (var session in OpenWindows.Where(item => !item.Document.IsValidObject).ToList())
                session._window.Dispatcher.BeginInvoke(new Action(session._window.Close));
        }
    }
}
