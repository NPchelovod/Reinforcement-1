using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace LiraSapr.Core
{
    /// <summary>
    /// Имена слоёв расчётного файла SAPFIR (шаблон Шаблон_нодов.dwg) и правила
    /// сопоставления стен Revit этим слоям.
    ///
    /// Слои взяты из шаблона; соответствие проверено по легенде шаблона:
    ///   SAPR walls 80 / 100 / 120 / 250 — перегородки соответствующей толщины
    ///   SAPR bearing                  — несущие стены (монолит/бетон), «стены контур сечения»
    ///   SAPR EXT                      — наружные стены
    ///   SAPR fasad ext                — отделка фасадов / утеплитель
    ///   SAPR KoJlOHHA                 — колонна
    ///   SAPR window / door            — окна / двери
    ///   SAPR oTBePCTu9I               — отверстия (проёмы-отверстия)
    ///   SAPR kontur nJIuTbI           — контур плиты (перекрытия)
    ///   SAPR balkony                  — контур балконов
    ///   SAPR lestnicy / lest promezh  — контур площадок ЛК / лестничные марши
    ///   SAPR beams                    — балки
    ///   SAPR cBau                     — сваи (точки)
    ///   SAPR roofs wall               — стены ВШ / кровля
    ///   BASE POINT                    — точка вставки плана внутри рамки типового этажа
    /// </summary>
    public static class SaprLayers
    {
        public const string BasePoint = "BASE POINT";

        public const string WallPrefix = "SAPR walls ";
        public const string Wall80 = "SAPR walls 80";
        public const string Wall100 = "SAPR walls 100";
        public const string Wall120 = "SAPR walls 120";
        public const string Wall250 = "SAPR walls 250";

        public const string Bearing = "SAPR bearing";
        public const string BearingLow = "SAPR bearing_low";
        public const string Ext = "SAPR EXT";
        public const string FasadExt = "SAPR fasad ext";
        public const string Column = "SAPR KoJlOHHA";
        public const string Window = "SAPR window";
        public const string Door = "SAPR door";
        public const string Opening = "SAPR oTBePCTu9I";
        public const string SlabContour = "SAPR kontur nJIuTbI";
        public const string Balcony = "SAPR balkony";
        public const string Stairs = "SAPR lestnicy";
        public const string StairsLanding = "SAPR lest promezh";
        public const string Beams = "SAPR beams";
        public const string Raft = "SAPR POCTBEPK";
        public const string Piles = "SAPR cBau";
        public const string RoofWall = "SAPR roofs wall";
        public const string Proezd = "SAPR Proezd";

        /// <summary>Толщины, под которые в шаблоне заведены слои стен.</summary>
        public static readonly int[] MasonryThicknesses = new int[] { 80, 100, 120, 250 };

        /// <summary>Все слои, которые мы чистим/заполняем при генерации (кроме STOREY*, у них свой префикс).</summary>
        public static readonly string[] AllSaprLayers = new string[]
        {
            Bearing, BearingLow, Ext, FasadExt, Column, Window, Door, Opening,
            SlabContour, Balcony, Stairs, StairsLanding, Beams, Piles, Raft, RoofWall, Proezd,
            Wall80, Wall100, Wall120, Wall250
        };

        /// <summary>Префикс слоя рамки типового этажа.</summary>
        // Варианты слоёв «Шаблон_нодов». Не позволяем назначать точкам слои контуров и наоборот.
        public static string[] CompatibleLayers(string layer)
        {
            switch (layer)
            {
                case Bearing:
                    return new[] { Bearing, Bearing + "_2", Bearing + "_3", BearingLow, BearingLow + "_2", Column };
                case Wall80: case Wall100: case Wall120: case Wall250: case Ext: case FasadExt:
                    return new[] { Wall80, Wall100, Wall120, Wall250, Ext, FasadExt, RoofWall };
                case SlabContour: case Raft: case Balcony: case StairsLanding: case Stairs:
                    return new[] { SlabContour, SlabContour + "_2", Raft, Raft + "_2", Balcony, Stairs, StairsLanding };
                case Door: case Window: return new[] { layer, layer + "_2", layer + "_3" };
                case Opening: return new[] { Opening, Opening + "_2" };
                default: return new[] { layer };
            }
        }

        public const string StoreyPrefix = "STOREY";

        /// <summary>Цвет нового слоя (индекс цвета AutoCAD).</summary>
        public static int ColorForLayer(string layer)
        {
            if (string.IsNullOrEmpty(layer)) return 7;
            if (layer.StartsWith(StoreyPrefix, StringComparison.OrdinalIgnoreCase)) return 4;
            if (layer.StartsWith(WallPrefix, StringComparison.OrdinalIgnoreCase)) return 3;
            if (layer == Bearing) return 1;
            if (layer == Ext) return 5;
            if (layer == FasadExt) return 8;
            if (layer == Window) return 4;
            if (layer == Door) return 6;
            if (layer == Opening) return 2;
            if (layer == SlabContour) return 2;
            if (layer == Column) return 1;
            if (layer == Beams) return 30;
            if (layer == Raft) return 59;
            if (layer == Piles) return 32;
            return 7;
        }

        /// <summary>Ближайшая «типовая» толщина перегородки из шаблона (80/100/120/250).</summary>
        public static int SnapMasonryThickness(double thicknessMm)
        {
            int best = MasonryThicknesses[0];
            double bestDelta = double.MaxValue;
            for (int i = 0; i < MasonryThicknesses.Length; i++)
            {
                double delta = Math.Abs(MasonryThicknesses[i] - thicknessMm);
                if (delta < bestDelta)
                {
                    bestDelta = delta;
                    best = MasonryThicknesses[i];
                }
            }
            return best;
        }

        /// <summary>Слой перегородки по толщине.</summary>
        public static string WallLayerByThickness(double thicknessMm)
        {
            return WallPrefix + SnapMasonryThickness(thicknessMm).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Главное правило: тип стены Revit -> слой SAPFIR.
        /// Возвращает слой и (через out) текст причины — чтобы показать в протоколе.
        /// </summary>
        public static string ResolveWallLayer(string typeName, double thicknessMm, bool isExterior,
            SaprSettings settings, out string reason)
        {
            reason = string.Empty;
            string layer = ResolveWallLayerCore(typeName, thicknessMm, isExterior, settings, ref reason);

            if (settings != null && settings.WallLayerOverrides != null)
            {
                for (int i = 0; i < settings.WallLayerOverrides.Count; i++)
                {
                    var ov = settings.WallLayerOverrides[i];
                    if (ov == null || string.IsNullOrEmpty(ov.TypeName) || string.IsNullOrEmpty(ov.Layer)) continue;
                    if (string.Equals(ov.TypeName, typeName, StringComparison.OrdinalIgnoreCase))
                    {
                        reason = "переопределение пользователя";
                        return ov.Layer;
                    }
                }
            }
            return layer;
        }

        private static string ResolveWallLayerCore(string typeName, double thicknessMm, bool isExterior,
            SaprSettings settings, ref string reason)
        {
            string name = (typeName ?? string.Empty).ToLowerInvariant();

            bool isMonolith = ContainsAny(name, "монолит", "бетон", "ж/б", "жб", "железобетон");
            bool isInsulation = ContainsAny(name, "утеплит", "вентфас", "венфас", "отделк", "штукатур")
                                || name.StartsWith("сш", StringComparison.Ordinal);
            bool isMasonry = ContainsAny(name, "кирпич", "газобетон", "пенобетон", "пгп", "гкл", "перегород", "керамзит", "блок");

            if (isInsulation)
            {
                reason = "утеплитель/отделка фасада";
                return FasadExt;
            }

            if (isMonolith && !isMasonry)
            {
                // Несущие монолитные стены — «SAPR bearing» (контур сечения).
                if (thicknessMm > 0 && thicknessMm < 120 && !isExterior)
                {
                    reason = "тонкая бетонная стена -> перегородка";
                    return WallLayerByThickness(thicknessMm);
                }
                reason = "монолит/бетон";
                return Bearing;
            }

            // Кладка и перегородки.
            if (isExterior && thicknessMm >= 200 && settings != null && settings.ExteriorWallsToExtLayer)
            {
                reason = "наружная стена";
                return Ext;
            }

            reason = isMasonry ? "перегородка по толщине" : "тип не распознан — перегородка по толщине";
            return WallLayerByThickness(thicknessMm);
        }

        private static bool ContainsAny(string text, params string[] fragments)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < fragments.Length; i++)
                if (text.IndexOf(fragments[i], StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        /// <summary>
        /// Имя слоя-рамки типового этажа:
        /// STOREY(N-'3 этаж' L-7.250_10.250)  /  STOREY(N-'Кровля' L-43.100 H-1600)
        /// </summary>
        public static string StoreyLayerName(string storeyName, IEnumerable<double> elevationsM, double parapetMm = 0)
        {
            string safeName = SanitizeStoreyName(storeyName);
            var elevations = (elevationsM ?? Enumerable.Empty<double>())
                .Where(e => !double.IsNaN(e) && !double.IsInfinity(e))
                .OrderBy(e => e)
                .ToList();

            var sb = new StringBuilder();
            sb.Append("STOREY(N-'").Append(safeName).Append("' L-");
            if (elevations.Count == 0)
            {
                sb.Append("0.000");
            }
            else
            {
                for (int i = 0; i < elevations.Count; i++)
                {
                    string part = elevations[i].ToString("0.000", CultureInfo.InvariantCulture);
                    if (i > 0) sb.Append('_');
                    sb.Append(part);
                }
            }

            if (parapetMm > 1.0)
                sb.Append(" H-").Append(Math.Round(parapetMm).ToString("0", CultureInfo.InvariantCulture));

            sb.Append(')');
            return sb.ToString();
        }

        /// <summary>Имя этажа не должно ломать синтаксис STOREY(N-'...' L-...).</summary>
        public static string SanitizeStoreyName(string storeyName)
        {
            if (string.IsNullOrEmpty(storeyName)) return "этаж";
            var sb = new StringBuilder(storeyName.Length);
            foreach (char c in storeyName)
            {
                if (c == '\'' || c == '"') sb.Append(' ');
                else if (c == '_') sb.Append(' ');
                else if (c == '(' || c == ')') sb.Append(' ');
                else if ("<>/\\:;?*|,=".IndexOf(c) >= 0 || char.IsControl(c)) sb.Append(' ');
                else sb.Append(c);
            }
            string result = sb.ToString();
            while (result.Contains("  ")) result = result.Replace("  ", " ");
            result = result.Trim();
            return result.Length == 0 ? "этаж" : result;
        }
    }
}
