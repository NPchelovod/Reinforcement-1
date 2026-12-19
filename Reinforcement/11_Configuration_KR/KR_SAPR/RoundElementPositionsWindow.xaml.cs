using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using RevitCancelled = Autodesk.Revit.Exceptions.OperationCanceledException;

namespace Reinforcement
{
    public partial class RoundElementPositionsWindow : System.Windows.Window
    {
        private readonly RevitModelessWindow _session;
        private ElementId[] _selection;
        private ElementId _xAxis;
        private ElementId _yAxis;

        internal RoundElementPositionsWindow(RevitModelessWindow session, ICollection<ElementId> selection)
        {
            _session = session;
            _selection = selection.ToArray();
            InitializeComponent();
            UpdateSelection();
        }

        private void CurrentSelection_Click(object sender, RoutedEventArgs e)
        {
            _session.Run(uiDoc => uiDoc.Selection.GetElementIds().ToArray(), ids =>
            {
                _selection = ids;
                UpdateSelection();
                StatusText.Text = string.Empty;
            }, SetBusy, ShowError);
        }

        private void PickElements_Click(object sender, RoutedEventArgs e)
        {
            RunPick(uiDoc =>
            {
                ElementId[] ids = uiDoc.Selection.PickObjects(ObjectType.Element,
                    "Выберите элементы для округления и нажмите «Готово»")
                    .Select(reference => reference.ElementId).Distinct().ToArray();
                uiDoc.Selection.SetElementIds(ids);
                return ids;
            }, ids =>
            {
                _selection = ids;
                UpdateSelection();
            });
        }

        private void PickXAxis_Click(object sender, RoutedEventArgs e)
        {
            RunPick(uiDoc => ElementPositionRounder.PickAxis(uiDoc, true), axis =>
            {
                _xAxis = axis.Id;
                XAxisText.Text = axis.Name;
                UpdateSelection();
            });
        }

        private void PickYAxis_Click(object sender, RoutedEventArgs e)
        {
            RunPick(uiDoc => ElementPositionRounder.PickAxis(uiDoc, false), axis =>
            {
                _yAxis = axis.Id;
                YAxisText.Text = axis.Name;
                UpdateSelection();
            });
        }

        private void RunPick<T>(Func<UIDocument, T> pick, Action<T> completed)
        {
            _session.Run(uiDoc =>
            {
                Hide();
                try
                {
                    return (Selected: true, Value: pick(uiDoc));
                }
                catch (RevitCancelled)
                {
                    return (Selected: false, Value: default(T));
                }
                finally
                {
                    Show();
                    Activate();
                }
            }, result =>
            {
                if (result.Selected) completed(result.Value);
                StatusText.Text = result.Selected ? string.Empty : "Выбор отменён.";
            }, SetBusy, ShowError);
        }

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            if (!TryReadStep(StepBox.Text, out double stepMm))
            {
                ShowError("Введите положительный шаг округления в миллиметрах.");
                StepBox.Focus();
                StepBox.SelectAll();
                return;
            }

            ElementId[] ids = _selection;
            bool roundZ = RoundZBox.IsChecked == true;
            bool useAxes = UseAxesBox.IsChecked == true;
            ElementId xAxis = useAxes ? _xAxis : null;
            ElementId yAxis = useAxes ? _yAxis : null;
            _session.Run(uiDoc => ElementPositionRounder.Apply(uiDoc.Document, ids, stepMm, roundZ, xAxis, yAxis),
                result => StatusText.Text = result, SetBusy, ShowError);
        }

        internal static bool TryReadStep(string text, out double step)
        {
            return double.TryParse(text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out step)
                && step > 0 && !double.IsInfinity(step);
        }

        private void UseAxes_Changed(object sender, RoutedEventArgs e) => UpdateSelection();

        private void UpdateSelection()
        {
            if (ApplyButton == null) return;
            SelectionText.Text = $"Элементов выбрано: {_selection.Length}";
            bool hasAxes = UseAxesBox.IsChecked != true || (_xAxis != null && _yAxis != null);
            ApplyButton.IsEnabled = _selection.Length > 0 && hasAxes;
        }

        private void SetBusy(bool busy)
        {
            ControlsPanel.IsEnabled = !busy;
            if (busy) StatusText.Text = "Запрос к Revit…";
        }

        private void ShowError(string message) => StatusText.Text = message;
    }
}
