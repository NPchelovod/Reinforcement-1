using System.Collections.Generic;

namespace Reinforcement
{
    /// <summary>Где искать кубики для обработки.</summary>
    public enum RoundOpeningsScope
    {
        /// <summary>Из выделенного (если ничего не выделено — рамкой).</summary>
        Selection = 0,
        /// <summary>На активном виде.</summary>
        CurrentView = 1,
        /// <summary>Во всём проекте.</summary>
        WholeProject = 2
    }

    /// <summary>
    /// Настройки команды «Округление отверстий в перекрытиях».
    /// Аналог CubeSettings, но только для этой команды.
    /// </summary>
    public static class RoundOpeningsSettings
    {
        // ===== Округление координат =====
        /// <summary>Округлять координаты X/Y/Z. По умолчанию выключено.</summary>
        public static bool RoundCoordinates = false;
        public static double CoordinateStepMm = 5.0;

        // ===== Поворот кубиков =====
        /// <summary>
        /// Доворачивать кубики: длина — вверх по плану (Y), ширина — по X (ось K).
        /// При повороте на 90° длина и ширина меняются местами, чтобы габариты по X/Y не менялись.
        /// </summary>
        public static bool RotateCubes = true;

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

        /// <summary>
        /// Имя семейства (фильтр) брать у выделенного экземпляра, а не из <see cref="FamilyNamePart"/>.
        /// Удобно, когда в выделении есть лишние элементы: по взятому семейству они отфильтруются.
        /// </summary>
        public static bool TakeFamilyFromSelection = false;

        /// <summary>Где искать кубики: выделение / активный вид / весь проект.</summary>
        public static RoundOpeningsScope Scope = RoundOpeningsScope.Selection;
    }
}