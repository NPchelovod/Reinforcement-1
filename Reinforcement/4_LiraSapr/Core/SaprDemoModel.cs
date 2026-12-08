using System;
using System.Collections.Generic;

namespace LiraSapr.Core
{
    /// <summary>
    /// Синтетическая модель для кнопки «Проверка шаблона»: позволяет убедиться,
    /// что связка «шаблон -> accoreconsole -> DWG» работает, не открывая проект Revit.
    /// </summary>
    public static class SaprDemoModel
    {
        public static SaprModel Create()
        {
            var model = new SaprModel { DocumentTitle = "Демо-модель" };

            model.Levels.Add(BuildStorey(-2, "-2 этаж", -6.6, 12000, 18000, 250, 120, false));
            model.Levels.Add(BuildStorey(-1, "-1 этаж", -3.3, 12000, 18000, 250, 120, false));
            model.Levels.Add(BuildStorey(1, "1 этаж", 0.0, 12000, 18000, 250, 120, false));
            model.Levels.Add(BuildStorey(2, "2 этаж", 3.3, 12000, 18000, 250, 120, false));
            model.Levels.Add(BuildStorey(3, "3 этаж", 6.6, 12000, 18000, 250, 120, false));
            model.Levels.Add(BuildStorey(10, "Техэтаж", 9.9, 12000, 18000, 400, 0, false));
            model.Levels.Add(BuildStorey(11, "Кровля", 13.2, 12000, 18000, 400, 0, true));

            model.RecalcBounds();
            return model;
        }

        private static SaprLevelData BuildStorey(long id, string name, double elevationM,
            double widthMm, double lengthMm, double exteriorThickness, double partitionThickness, bool isRoof)
        {
            var level = new SaprLevelData
            {
                LevelId = id,
                LevelName = name,
                ElevationM = elevationM,
                MaxWallHeightMm = isRoof ? 1600 : 3300
            };

            double ext = exteriorThickness;
            double half = ext * 0.5;

            // наружные стены (по оси срединной линии контура)
            AddWall(level, SaprLayers.Ext, new Pt2(half, half), new Pt2(widthMm - half, half), ext);
            AddWall(level, SaprLayers.Ext, new Pt2(widthMm - half, half), new Pt2(widthMm - half, lengthMm - half), ext);
            AddWall(level, SaprLayers.Ext, new Pt2(widthMm - half, lengthMm - half), new Pt2(half, lengthMm - half), ext);
            AddWall(level, SaprLayers.Ext, new Pt2(half, lengthMm - half), new Pt2(half, half), ext);

            // внутренняя перегородка (кроме кровали)
            if (!isRoof && partitionThickness > 1)
            {
                AddWall(level, SaprLayers.Wall120, new Pt2(widthMm * 0.5, half), new Pt2(widthMm * 0.5, lengthMm * 0.55), partitionThickness);
                AddWall(level, SaprLayers.Wall120, new Pt2(half, lengthMm * 0.55), new Pt2(widthMm - half, lengthMm * 0.55), partitionThickness);
            }

            // окна по фасаду
            if (!isRoof)
            {
                AddOpening(level, SaprKind.Window, SaprLayers.Window, new Pt2(3000, half), 250, 1800);
                AddOpening(level, SaprKind.Window, SaprLayers.Window, new Pt2(7000, half), 250, 1800);
                AddOpening(level, SaprKind.Window, SaprLayers.Window, new Pt2(3000, lengthMm - half), 250, 1800);
                AddOpening(level, SaprKind.Door, SaprLayers.Door, new Pt2(widthMm * 0.5, 2000), ext, 900);
                AddOpening(level, SaprKind.Opening, SaprLayers.Opening, new Pt2(9000, lengthMm * 0.55), 120, 1000);
            }

            // колонны
            AddColumn(level, new Pt2(widthMm * 0.5, lengthMm * 0.55), 400);
            AddColumn(level, new Pt2(widthMm * 0.5, lengthMm * 0.2), 400);

            // контур плиты перекрытия
            if (!isRoof)
            {
                var contour = new Poly2(new List<Pt2>
                {
                    new Pt2(0, 0),
                    new Pt2(widthMm, 0),
                    new Pt2(widthMm, lengthMm),
                    new Pt2(0, lengthMm)
                }, true);
                var slab = new SaprElement { Kind = SaprKind.Slab, Layer = SaprLayers.SlabContour, SourceName = "Монолитная плита" };
                slab.AddPolyline(contour);
                level.Elements.Add(slab);
            }

            return level;
        }

        private static void AddWall(SaprLevelData level, string layer, Pt2 a, Pt2 b, double thicknessMm)
        {
            Poly2 rect = Geo2.RectFromAxis(a, b, thicknessMm, thicknessMm * 0.5, thicknessMm * 0.5);
            if (rect == null) return;
            var element = new SaprElement
            {
                Kind = SaprKind.Wall,
                Layer = layer,
                SourceName = "Демо-стена",
                ThicknessMm = thicknessMm
            };
            element.AddPolyline(rect);
            level.Elements.Add(element);
        }

        private static void AddOpening(SaprLevelData level, SaprKind kind, string layer, Pt2 center, double wallThickness, double widthMm)
        {
            Pt2 a = new Pt2(center.X - widthMm * 0.5, center.Y);
            Pt2 b = new Pt2(center.X + widthMm * 0.5, center.Y);
            Poly2 rect = Geo2.RectFromAxis(a, b, wallThickness, 0, 0);
            if (rect == null) return;
            var element = new SaprElement { Kind = kind, Layer = layer, SourceName = "Демо-проём" };
            element.AddPolyline(rect);
            level.Elements.Add(element);
        }

        private static void AddColumn(SaprLevelData level, Pt2 center, double sizeMm)
        {
            Poly2 rect = Geo2.RectFromBox(center.X - sizeMm * 0.5, center.Y - sizeMm * 0.5,
                center.X + sizeMm * 0.5, center.Y + sizeMm * 0.5);
            var element = new SaprElement { Kind = SaprKind.Column, Layer = SaprLayers.Column, SourceName = "Демо-колонна" };
            element.AddPolyline(rect);
            level.Elements.Add(element);
        }
    }
}
