using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    public static class CubeSettings
    {
        // 1
        public static string CubeFamilyName { get; set; } = "Кубик_Перекрытие_Прямоугольный";
        // 2
        public static string ShaftPrefix { get; set; } = "ВШ_";
        // 3
        public static double MinWidthMm { get; set; } = 50;
        public static double MinLengthMm { get; set; } = 50;
        public static bool SkipIfSmallerThanMin { get; set; } = true; // true = не создавать, false = округлить вверх до минимума
        // 4
        public static double RoundStepMm { get; set; } = 5;
        // 5–6
        public static bool SnapToGrid { get; set; } = false;
        public static double GridStepMm { get; set; } = 5;//округления шага от сетки центра кубика
        // 7–8
        public static bool DeleteOldOverlappingCubes { get; set; } = false;
        public static bool SkipNewOverlappingCubes { get; set; } = false;
        // 9 — источники данных (связи). Пустая строка = связь не выбрана,
        // тогда данные берутся из текущего документа.
        // Храним UniqueId, а не ElementId: он стабилен и не путается между документами.
        public static string ShaftLinkUniqueId { get; set; } = string.Empty;
        public static string FloorLinkUniqueId { get; set; } = string.Empty;
        // Имена выбранных связей — только для отображения в окне
        public static string ShaftLinkName { get; set; } = string.Empty;
        public static string FloorLinkName { get; set; } = string.Empty;


        // Разрешённые ширины / длины
        public static bool UseAllowedWidths { get; set; } = false;
        public static List<double> AllowedWidthsMm { get; set; } = new List<double> { 140, 270, 400, 530, 660, 790, 920, 1050, 1180 };

        public static bool UseAllowedLengths { get; set; } = false;
        //длина это наоборот ширина кубика???
        public static List<double> AllowedLengthsMm { get; set; } = new List<double> { 140, 270, 400, 530, 660, 790, 920, 1050, 1180 };

        // Страховка: удалять созданные кубики, не пересекающие свою ВШ
        public static bool DeleteNonIntersectingCubes { get; set; } = false;
        // Доля объёма piece (в процентах, 0–100), ниже которой кубик считается «улётом»
        public static double MinIntersectionFractionPct { get; set; } = 10.0;
    }
}