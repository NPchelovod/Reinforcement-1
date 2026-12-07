using System.Collections.Generic;

namespace Reinforcement
{
    /// <summary>
    /// Настройки команды «Округление отверстий в перекрытиях».
    /// Аналог CubeSettings, но только для этой команды.
    /// </summary>
    public static class RoundOpeningsSettings
    {
        // ===== Округление координат =====
        /// <summary>Округлять координаты X/Y/Z. Если false — кубик только доворачивается.</summary>
        public static bool RoundCoordinates = true;
        public static double CoordinateStepMm = 5.0;

        // ===== Округление ширины/длины кубика (как в CreateCubesAtIntersections) =====
        public static bool RoundCubeSizes = false;
        public static double CubeSizeStepMm = 5.0;
        public static double MinWidthMm = 100.0;
        public static double MinLengthMm = 100.0;
        public static bool SkipIfSmallerThanMin = false;

        // ===== Разрешённые размеры (опционально) =====
        public static bool UseAllowedWidths = false;
        public static List<double> AllowedWidthsMm = new List<double> { 140, 270, 400, 530, 660, 790, 920, 1050, 1180 };
        public static bool UseAllowedLengths = false;
        public static List<double> AllowedLengthsMm = new List<double> { 140, 270, 400, 530, 660, 790, 920, 1050, 1180 };


        // ===== Что обрабатываем =====
        public static string FamilyNamePart = "Кубик_Перекрытие_Прямоугольный";
        public static string LengthParamName = "Длина";
        public static string WidthParamName = "Ширина";
    }
}