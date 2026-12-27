using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using Reinforcement.Heat;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class HeatCommand : RevitCommandBase
    {
        internal static System.Windows.Media.ImageSource Icon()
        {
            var drawing = new System.Windows.Media.DrawingGroup();
            using (var dc = drawing.Open())
            {
                var red = System.Windows.Media.Brushes.OrangeRed;
                var blue = System.Windows.Media.Brushes.SteelBlue;
                dc.DrawRoundedRectangle(blue, null, new System.Windows.Rect(1, 3, 12, 26), 2, 2);
                for (int i = 0; i < 3; i++)
                    dc.DrawRectangle(System.Windows.Media.Brushes.LightBlue, null, new System.Windows.Rect(3, 5 + 8 * i, 8, 6));
                dc.DrawRoundedRectangle(System.Windows.Media.Brushes.White, new System.Windows.Media.Pen(blue, 2),
                    new System.Windows.Rect(19, 2, 8, 23), 4, 4);
                dc.DrawEllipse(red, null, new System.Windows.Point(23, 24), 7, 7);
                dc.DrawRoundedRectangle(red, null, new System.Windows.Rect(21, 8, 4, 17), 2, 2);
            }
            drawing.Freeze();
            return new System.Windows.Media.DrawingImage(drawing);
        }

        protected override Result ExecuteCore(UIDocument document)
        {
            RevitModelessWindow.Show(document.Application, session =>
            {
                var window = new HeatWindow();
                Action<bool> setBusy = busy =>
                {
                    window.IsEnabled = !busy;
                    if (busy) window.Hide();
                    else if (!window.IsVisible) { window.Show(); window.Activate(); }
                };
                Action<string> error = message => TaskDialog.Show("Тепло", message);
                window.PickRoom = () => session.Run(HeatRoomReader.Pick, window.LoadRoom, setBusy, error);
                window.Import = (slab, multiple) => session.Run(
                    ui => HeatSelection.Read(ui, slab, multiple),
                    selection =>
                    {
                        if (selection != null) window.LoadLayers(slab, selection.Layers, selection.Note);
                    },
                    setBusy, error);
                return window;
            });
            return Result.Succeeded;
        }
    }

    internal sealed class HeatSelection : ISelectionFilter
    {
        private readonly bool _slab;
        internal readonly List<Layer> Layers = new List<Layer>();
        internal string Note;
        private HeatSelection(bool slab) { _slab = slab; }
        public bool AllowElement(Element e) => _slab ? e is Floor : e is Wall;
        public bool AllowReference(Reference r, XYZ x) => false;

        internal static HeatSelection Read(UIDocument ui, bool slab, bool multiple)
        {
            var selection = new HeatSelection(slab);
            IList<Reference> picked;
            try
            {
                string prompt = slab ? "Выберите перекрытие" : "Выберите стену";
                picked = multiple
                    ? ui.Selection.PickObjects(ObjectType.Element, selection,
                        prompt + " и остальные части от комнаты наружу. Нажмите «Готово».")
                    : new[] { ui.Selection.PickObject(ObjectType.Element, selection, prompt) };
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return null; }

            XYZ first = null;
            var notes = new List<string>();
            foreach (var reference in picked)
            {
                var host = (HostObject)ui.Document.GetElement(reference);

                var wall = host as Wall;
                bool reverse = !slab;
                if (wall != null)
                {
                    if (wall.WallType.Kind != WallKind.Basic)
                        throw new InvalidOperationException("Для витража или составной стены выберите базовые стены по отдельности.");
                    if (first == null) first = wall.Orientation;
                    double dot = first.DotProduct(wall.Orientation);
                    if (Math.Abs(dot) < .98) throw new InvalidOperationException("Для общего пирога выберите параллельные стены.");
                    reverse = dot > 0;
                }
                ReadLayers(host, reverse, selection.Layers, notes);
            }
            if (selection.Layers.Count == 0) return null;
            if (selection.Layers.Count > 100) throw new InvalidOperationException("Выбрано больше 100 слоёв. Разделите расчёт на участки.");
            selection.Note = "Revit · " + picked.Count + " эл. Проверьте порядок, толщины типа и подстановки μ, ρ и λ. Для воздушных зазоров задайте эквивалентную λ. " +
                string.Join(". ", notes.Distinct());
            return selection;
        }
        internal static void ReadLayers(HostObject host, bool reverse, List<Layer> layers, List<string> notes)
        {
            var type = (HostObjAttributes)host.Document.GetElement(host.GetTypeId());
            // Revit orders walls exterior → interior and floors top → bottom.
            var structure = type.GetCompoundStructure();
            if (structure == null || structure.IsVerticallyCompound)
                throw new InvalidOperationException("Нет единого послойного сечения у «" + type.Name + "». Задайте слои вручную.");
            var parts = structure.GetLayers().ToList();
            if (reverse) parts.Reverse();
            string id = host.Id.ToString();
            int count = layers.Count;
            foreach (var part in parts)
            {
                if (part.Width <= 0) { notes.Add("Пропущена мембрана без толщины #" + id); continue; }
                var material = host.Document.GetElement(part.MaterialId) as Material;
                var layer = Materials.Guess(material?.Name ?? type.Name);
                layer.Mm = UnitUtils.ConvertFromInternalUnits(part.Width, UnitTypeId.Millimeters);
                var asset = material == null ? null : host.Document.GetElement(material.ThermalAssetId) as PropertySetElement;
                double lambda = 0, density = 0;
                if (asset != null)
                {
                    try
                    {
                        using (var thermal = asset.GetThermalAsset())
                        {
                            lambda = UnitUtils.ConvertFromInternalUnits(thermal.ThermalConductivity, UnitTypeId.WattsPerMeterKelvin);
                            density = UnitUtils.ConvertFromInternalUnits(thermal.Density, UnitTypeId.KilogramsPerCubicMeter);
                        }
                    }
                    catch (Autodesk.Revit.Exceptions.ApplicationException) { notes.Add("Недоступен теплофизический актив #" + id); }
                }
                var imported = new List<string>();
                if (lambda >= .0001 && lambda <= 1000)
                {
                    layer.Lambda = lambda;
                    imported.Add("λ");
                }
                if (density >= .01 && density <= 30000)
                {
                    layer.Density = density;
                    imported.Add("ρ");
                }
                if (imported.Count > 0)
                    layer.Source = string.Join(", ", imported) + " Revit, прочее ≈ " + layer.Source;
                layer.Source = "#" + id + " · " + layer.Source;
                layers.Add(layer);
            }
            if (layers.Count == count) throw new InvalidOperationException("Нет слоёв с толщиной у «" + type.Name + "».");
        }
    }
}
