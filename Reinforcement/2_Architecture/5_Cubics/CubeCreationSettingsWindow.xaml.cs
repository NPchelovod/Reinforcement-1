using System.Collections.Generic;
using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace Reinforcement
{
    public partial class CubeCreationSettingsWindow : Window
    {
        /// <summary>Признак того, что пользователь нажал «Продолжить» (а не «Отмена»/крестик).</summary>
        public bool ContinueExecution { get; private set; }

        /// <summary>
        /// Срабатывает после сохранения настроек по кнопке «Продолжить».
        /// Окно немодальное, поэтому обработку запускает подписчик (ExternalEvent).
        /// </summary>
        public event Action ContinueRequested;

        private readonly UIDocument _uidoc;
        private readonly CubeCreationSession _session;
        private string _shaftLinkUid = string.Empty;
        private string _floorLinkUid = string.Empty;
        // Предупреждение, которое нужно показать после выбора связи
        private string _pickWarning;

        // Конструктор без параметров — для дизайнера XAML
        public CubeCreationSettingsWindow() : this(null, null) { }

        internal CubeCreationSettingsWindow(UIDocument uidoc, CubeCreationSession session)
        {
            _uidoc = uidoc;
            _session = session;
            InitializeComponent();
            
            LoadSettings();
        }

        private void LoadSettings()
        {
            CubeFamilyTextBox.Text = CubeSettings.CubeFamilyName;
            ShaftPrefixTextBox.Text = CubeSettings.ShaftPrefix;
            MinWidthTextBox.Text = CubeSettings.MinWidthMm.ToString("F1");
            MinLengthTextBox.Text =CubeSettings.MinLengthMm.ToString("F1");
            SkipSmallShaftsCheckBox.IsChecked =CubeSettings.SkipIfSmallerThanMin;
            RoundStepTextBox.Text =CubeSettings.RoundStepMm.ToString("F1");
            SnapToGridCheckBox.IsChecked =CubeSettings.SnapToGrid;
            GridStepTextBox.Text =CubeSettings.GridStepMm.ToString("F1");
            GridStepTextBox.IsEnabled =CubeSettings.SnapToGrid;
            DeleteOldCubesCheckBox.IsChecked =CubeSettings.DeleteOldOverlappingCubes;
            SkipNewCubesCheckBox.IsChecked =CubeSettings.SkipNewOverlappingCubes;

            // Источники данных (связи): проверяем, что сохранённые связи ещё существуют в документе
            _shaftLinkUid = ResolveStoredLink(CubeSettings.ShaftLinkUniqueId);
            _floorLinkUid = ResolveStoredLink(CubeSettings.FloorLinkUniqueId);
            UpdateLinkUi();


            UseAllowedWidthsCheckBox.IsChecked = CubeSettings.UseAllowedWidths;
            UseAllowedLengthsCheckBox.IsChecked = CubeSettings.UseAllowedLengths;
            AllowedWidthsTextBox.Text = string.Join(", ", CubeSettings.AllowedWidthsMm.Select(v => v.ToString("F0")));
            AllowedLengthsTextBox.Text = string.Join(", ", CubeSettings.AllowedLengthsMm.Select(v => v.ToString("F0")));
            AllowedWidthsTextBox.IsEnabled = CubeSettings.UseAllowedWidths;
            AllowedLengthsTextBox.IsEnabled = CubeSettings.UseAllowedLengths;

            DeleteNonIntersectingCubesCheckBox.IsChecked = CubeSettings.DeleteNonIntersectingCubes;
            MinIntersectionFractionTextBox.Text = CubeSettings.MinIntersectionFractionPct.ToString("F1");
            MinIntersectionFractionTextBox.IsEnabled = CubeSettings.DeleteNonIntersectingCubes;
        }

        private void SnapToGrid_Checked(object sender, RoutedEventArgs e)
        {
            if (GridStepTextBox != null) GridStepTextBox.IsEnabled = true;
        }

        private void SnapToGrid_Unchecked(object sender, RoutedEventArgs e)
        {
            if (GridStepTextBox != null) GridStepTextBox.IsEnabled = false;
        }
        private void UseAllowedWidths_Checked(object sender, RoutedEventArgs e)
        {
            if (AllowedWidthsTextBox != null) AllowedWidthsTextBox.IsEnabled = true;
        }

        private void UseAllowedWidths_Unchecked(object sender, RoutedEventArgs e)
        {
            if (AllowedWidthsTextBox != null) AllowedWidthsTextBox.IsEnabled = false;
        }

        private void UseAllowedLengths_Checked(object sender, RoutedEventArgs e)
        {
            if (AllowedLengthsTextBox != null) AllowedLengthsTextBox.IsEnabled = true;
        }

        private void UseAllowedLengths_Unchecked(object sender, RoutedEventArgs e)
        {
            if (AllowedLengthsTextBox != null) AllowedLengthsTextBox.IsEnabled = false;
        }

        // ===== Связи (источники данных) =====
        // Окно немодальное, поэтому все обращения к Revit API (PickObject, транзакции)
        // выполняются через ExternalEvent сессии, а не прямо из обработчиков кнопок.

        /// <summary>
        /// Проверяет, что сохранённая связь ещё существует в документе.
        /// </summary>
        private string ResolveStoredLink(string uniqueId)
        {
            if (string.IsNullOrWhiteSpace(uniqueId)) return string.Empty;
            return GetLink(uniqueId) != null ? uniqueId : string.Empty;
        }

        private RevitLinkInstance GetLink(string uniqueId)
            => _uidoc == null ? null : CubeLinkSources.GetLinkInstance(_uidoc.Document, uniqueId);

        private void UpdateLinkUi()
        {
            UpdateLinkUi(GetLink(_shaftLinkUid), ShaftLinkTextBlock, ClearShaftLinkButton);
            UpdateLinkUi(GetLink(_floorLinkUid), FloorLinkTextBlock, ClearFloorLinkButton);
            if (CopyShaftsButton != null)
                CopyShaftsButton.IsEnabled = GetLink(_shaftLinkUid) != null;
        }

        private static void UpdateLinkUi(RevitLinkInstance link,
            System.Windows.Controls.TextBlock label,
            System.Windows.Controls.Button clearButton)
        {
            if (label == null) return;

            if (link == null)
            {
                label.Text = "не выбрана (текущий проект)";
                label.Foreground = Brushes.Gray;
            }
            else
            {
                bool loaded = link.GetLinkDocument() != null;
                label.Text = loaded ? link.Name : link.Name + " (не загружена)";
                label.Foreground = loaded ? Brushes.Black : Brushes.OrangeRed;
            }

            if (clearButton != null) clearButton.IsEnabled = link != null;
        }

        private void PickShaftLink_Click(object sender, RoutedEventArgs e) => RunPickLink(true);

        private void PickFloorLink_Click(object sender, RoutedEventArgs e) => RunPickLink(false);

        private void RunPickLink(bool forShafts)
        {
            if (_session == null) return;

            _pickWarning = null;
            _session.Run(
                uidoc => PickLinkInRevit(uidoc, forShafts),
                error =>
                {
                    UpdateLinkUi();

                    string warning = error != null
                        ? "Не удалось выбрать связь: " + error.Message
                        : _pickWarning;

                    if (!string.IsNullOrEmpty(warning))
                        ShowWarning(warning, "Выбор связи");
                });
        }

        /// <summary>
        /// Сообщение с владельцем-окном, если оно ещё открыто (окно немодальное).
        /// </summary>
        private void ShowWarning(string text, string title)
        {
            if (IsVisible)
                MessageBox.Show(this, text, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                MessageBox.Show(text, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>Выполняется в контексте Revit API (через ExternalEvent).</summary>
        private void PickLinkInRevit(UIDocument uidoc, bool forShafts)
        {
            string prompt = forShafts
                ? "Выберите связанную модель, в которой находятся вентшахты"
                : "Выберите связанную модель, в которой находятся перекрытия";

            try { Hide(); }
            catch { /* окно могли закрыть */ }

            try
            {
                var reference = uidoc.Selection.PickObject(
                    ObjectType.Element, new LinkedModelSelectionFilter(), prompt);
                var link = uidoc.Document.GetElement(reference.ElementId) as RevitLinkInstance;

                if (link == null)
                {
                    _pickWarning = "Выбранный элемент не является связанной моделью.";
                    return;
                }

                if (link.GetLinkDocument() == null)
                {
                    _pickWarning = "Связанная модель не загружена. Загрузите её " +
                                   "(Вставить → Загрузить связь) и выберите снова.";
                    return;
                }

                if (forShafts) _shaftLinkUid = link.UniqueId;
                else _floorLinkUid = link.UniqueId;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                // пользователь отменил выбор (исключение Revit API)
            }
            catch (OperationCanceledException)
            {
                // пользователь отменил выбор — ничего не меняем
            }
            finally
            {
                // Окно показываем обратно; если его успели закрыть — просто выходим
                try
                {
                    if (!IsVisible) Show();
                    Activate();
                }
                catch { }
            }
        }

        private void ClearShaftLink_Click(object sender, RoutedEventArgs e)
        {
            _shaftLinkUid = string.Empty;
            UpdateLinkUi();
        }

        private void ClearFloorLink_Click(object sender, RoutedEventArgs e)
        {
            _floorLinkUid = string.Empty;
            UpdateLinkUi();
        }

        /// <summary>
        /// Копирует вентшахты из выбранной связи в текущий проект.
        /// Копии не удаляются автоматически — пользователь может с ними работать.
        /// </summary>
        private void CopyShafts_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null) return;

            string linkUid = _shaftLinkUid;
            int copiedCount = 0;

            _session.Run(
                uidoc => copiedCount = CopyShaftsInRevit(uidoc, linkUid),
                error =>
                {
                    if (error != null)
                    {
                        ShowWarning(error.Message, "Копирование ВШ из связи");
                        return;
                    }

                    if (copiedCount < 0)
                    {
                        MessageBox.Show("Сначала выберите связь с вентшахтами.",
                            "Копирование ВШ из связи", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }

                    MessageBox.Show(
                        $"Скопировано вентшахт: {copiedCount}.\n\n" +
                        "Копии находятся в текущем проекте и выделены на виде.\n" +
                        "Автоматически они не удаляются — при необходимости удалите их вручную.",
                        "Копирование ВШ из связи", MessageBoxButton.OK, MessageBoxImage.Information);
                });
        }

        /// <summary>
        /// Копирование ВШ в контексте Revit API (через ExternalEvent).
        /// Возвращает число скопированных ВШ; -1 — связь не выбрана.
        /// </summary>
        private int CopyShaftsInRevit(UIDocument uidoc, string linkUid)
        {
            var link = CubeLinkSources.GetLinkInstance(uidoc.Document, linkUid);
            if (link == null) return -1;

            var linkDoc = link.GetLinkDocument();
            if (linkDoc == null) throw new InvalidOperationException("Связанная модель не загружена.");

            string prefix = (ShaftPrefixTextBox.Text ?? string.Empty).Trim();
            var shaftIds = CubeLinkSources.FindShaftIds(linkDoc, prefix);
            if (shaftIds.Count == 0)
                throw new InvalidOperationException(
                    $"В связанной модели не найдено вентшахт с семейством '{prefix}...'.");

            Document doc = uidoc.Document;
            List<ElementId> copied;

            using (var tx = new Transaction(doc, "Копирование ВШ из связи"))
            {
                tx.Start();
                copied = ElementTransformUtils.CopyElements(
                    linkDoc, shaftIds, doc, link.GetTotalTransform(),
                    new CopyPasteOptions()).ToList();
                tx.Commit();
            }

            try { uidoc.Selection.SetElementIds(copied); }
            catch { /* вид может не поддерживать выделение */ }

            return copied.Count;
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(CubeFamilyTextBox.Text))
            { MessageBox.Show("Укажите имя семейства кубика."); return; }

            if (string.IsNullOrWhiteSpace(ShaftPrefixTextBox.Text))
            { MessageBox.Show("Укажите префикс типа вентшахты."); return; }

            if (!TryParsePositive(MinWidthTextBox.Text, out double minW))
            { MessageBox.Show("Мин. ширина должна быть положительным числом."); return; }

            if (!TryParsePositive(MinLengthTextBox.Text, out double minL))
            { MessageBox.Show("Мин. длина должна быть положительным числом."); return; }

            if (!TryParsePositive(RoundStepTextBox.Text, out double step))
            { MessageBox.Show("Шаг округления должен быть положительным числом."); return; }

            bool snap = SnapToGridCheckBox.IsChecked ?? false;
            double gridStep = 0;
            if (snap && !TryParsePositive(GridStepTextBox.Text, out gridStep))
            { MessageBox.Show("Шаг сетки должен быть положительным числом."); return; }

            bool delOld = DeleteOldCubesCheckBox.IsChecked ?? false;
            bool skipNew = SkipNewCubesCheckBox.IsChecked ?? false;
            if (delOld && skipNew)
            { MessageBox.Show("'Удалять старые' и 'Не создавать новые' взаимоисключающие. Выберите одну."); return; }


            bool useAllowedW = UseAllowedWidthsCheckBox.IsChecked ?? false;
            bool useAllowedL = UseAllowedLengthsCheckBox.IsChecked ?? false;

            List<double> allowedW = new List<double>(), allowedL = new List<double>();
            if (useAllowedW && !TryParseList(AllowedWidthsTextBox.Text, out allowedW))
            { MessageBox.Show("Список разрешённых ширин: введите положительные числа через запятую (например: 140, 200, 270)."); return; }

            if (useAllowedL && !TryParseList(AllowedLengthsTextBox.Text, out allowedL))
            { MessageBox.Show("Список разрешённых длин: введите положительные числа через запятую (например: 140, 200, 270)."); return; }

            bool deleteBadCubes = DeleteNonIntersectingCubesCheckBox.IsChecked ?? false;
            double minFracPct = 10.0;
            if (deleteBadCubes)
            {
                if (!TryParsePositive(MinIntersectionFractionTextBox.Text, out minFracPct) || minFracPct > 100.0)
                {
                    MessageBox.Show("Минимальная доля пересечения должна быть числом от 0 до 100 %.");
                    return;
                }
            }


            CubeSettings.CubeFamilyName = CubeFamilyTextBox.Text.Trim();
           CubeSettings.ShaftPrefix = ShaftPrefixTextBox.Text.Trim();
           CubeSettings.MinWidthMm = minW;
           CubeSettings.MinLengthMm = minL;
           CubeSettings.SkipIfSmallerThanMin = SkipSmallShaftsCheckBox.IsChecked ?? false;
           CubeSettings.RoundStepMm = step;

            CubeSettings.SnapToGrid = snap;
            if (snap)
            {
                CubeSettings.GridStepMm = gridStep;
            }
            CubeSettings.DeleteOldOverlappingCubes = delOld;
            CubeSettings.SkipNewOverlappingCubes = skipNew;
            CubeSettings.ShaftLinkUniqueId = _shaftLinkUid;
            CubeSettings.FloorLinkUniqueId = _floorLinkUid;
            CubeSettings.ShaftLinkName = GetLink(_shaftLinkUid)?.Name ?? string.Empty;
            CubeSettings.FloorLinkName = GetLink(_floorLinkUid)?.Name ?? string.Empty;
            // ... запись в CubeSettings:
            CubeSettings.UseAllowedWidths = useAllowedW;
            if (useAllowedW)
            {
                CubeSettings.AllowedWidthsMm = allowedW;
            }
            CubeSettings.UseAllowedLengths = useAllowedL;
            if (useAllowedL)
            {
                CubeSettings.AllowedLengthsMm = allowedL;
            }
            CubeSettings.DeleteNonIntersectingCubes = deleteBadCubes;
            if (deleteBadCubes)
            {
                CubeSettings.MinIntersectionFractionPct = minFracPct;
            }

            ContinueExecution = true;

            // Окно немодальное: DialogResult не выставляем, а сообщаем подписчику (сессии),
            // который запускает обработку через ExternalEvent.
            var handler = ContinueRequested;
            ContinueRequested = null;
            Close();
            if (handler != null) handler();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            ContinueExecution = false;
            Close();
        }

        private static bool TryParsePositive(string text, out double value)
        {
            return double.TryParse(text?.Replace(',', '.'),
                NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0;
        }
        private static bool TryParseList(string text, out List<double> values)
        {
            values = new List<double>();
            if (string.IsNullOrWhiteSpace(text)) return false;

            var parts = text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in parts)
            {
                if (!double.TryParse(p.Replace(',', '.'),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v <= 0)
                    return false;
                values.Add(v);
            }
            return values.Count > 0;
        }
    }

    /// <summary>
    /// Фильтр выбора: разрешает выбирать только связанные модели (RevitLinkInstance).
    /// </summary>
    public class LinkedModelSelectionFilter : ISelectionFilter
    {
        public bool AllowElement(Element elem) => elem is RevitLinkInstance;

        public bool AllowReference(Reference reference, XYZ position) => false;
    }
}