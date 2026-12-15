using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ExcelDataReader;

namespace Reinforcement
{
    internal readonly struct ExcelContourPoint
    {
        internal ExcelContourPoint(double x, double y, double z, int row)
        {
            X = x;
            Y = y;
            Z = z;
            Row = row;
        }

        internal double X { get; }
        internal double Y { get; }
        internal double Z { get; }
        internal int Row { get; }
    }

    internal static class ExcelContourReader
    {
        internal const double CoordinateToleranceMm = 0.001;

        internal static IReadOnlyList<string> GetSheetNames(string path)
        {
            using (var stream = OpenWorkbook(path))
            using (var reader = ExcelReaderFactory.CreateReader(stream))
            {
                var names = new List<string>();
                do { names.Add(reader.Name); } while (reader.NextResult());
                return names;
            }
        }

        internal static IReadOnlyList<ExcelContourPoint> Read(string path, string sheet)
        {
            using (var stream = OpenWorkbook(path))
            using (var reader = ExcelReaderFactory.CreateReader(stream))
            {
                do
                {
                    if (string.Equals(reader.Name, sheet, StringComparison.Ordinal))
                        return ReadContour(reader);
                }
                while (reader.NextResult());
            }

            throw new InvalidDataException($"Лист «{sheet}» отсутствует в книге.");
        }

        internal static bool TryReadNumber(object value, out double number)
        {
            if (value is double real)
                number = real;
            else if (value is int integer)
                number = integer;
            else if (value is string text &&
                     double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float,
                         CultureInfo.InvariantCulture, out number))
            {
                return !double.IsNaN(number) && !double.IsInfinity(number);
            }
            else
            {
                number = 0;
                return false;
            }

            return !double.IsNaN(number) && !double.IsInfinity(number);
        }

        private static FileStream OpenWorkbook(string path) =>
            File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        private static IReadOnlyList<ExcelContourPoint> ReadContour(IExcelDataReader reader)
        {
            var points = new List<ExcelContourPoint>();
            int[] columns = null;
            string[] axes = { "X", "Y", "Z" };
            while (reader.Read())
            {
                int row = reader.Depth + 1;
                if (columns == null)
                {
                    if (IsBlankRow(reader)) continue;
                    columns = GetColumns(reader, row, out bool hasHeader);
                    if (hasHeader) continue;
                }

                object x = GetCell(reader, columns[0]);
                object y = GetCell(reader, columns[1]);
                object z = GetCell(reader, columns[2]);
                if (IsBlank(x) && IsBlank(y) && IsBlank(z)) continue;

                var point = new ExcelContourPoint(
                    ReadCoordinate(x, axes[0], row), ReadCoordinate(y, axes[1], row),
                    ReadCoordinate(z, axes[2], row), row);
                if (points.Count > 0 && Math.Abs(point.Z - points[0].Z) > CoordinateToleranceMm)
                {
                    throw new InvalidDataException(
                        $"Строка {row}: отметка Z отличается от отметки в строке {points[0].Row}. Для выдавливания нужна одна отметка Z.");
                }

                points.Add(point);
            }

            if (points.Count > 1 && SamePlanPoint(points[0], points[points.Count - 1]))
                points.RemoveAt(points.Count - 1);

            if (points.Count < 3)
                throw new InvalidDataException("На листе должно быть не менее трёх вершин контура.");

            return points;
        }

        private static int[] GetColumns(IExcelDataReader reader, int row, out bool hasHeader)
        {
            int[] columns = { -1, -1, -1 };
            hasHeader = false;
            for (int column = 0; column < reader.FieldCount; column++)
            {
                int axis = GetAxis(reader.GetValue(column) as string);
                if (axis < 0) continue;
                hasHeader = true;
                if (columns[axis] >= 0)
                    throw new InvalidDataException($"Строка {row}: столбец {("XYZ")[axis]} указан дважды.");

                columns[axis] = column;
            }

            if (!hasHeader) return new[] { 0, 1, 2 };
            if (Array.IndexOf(columns, -1) >= 0)
                throw new InvalidDataException($"Строка {row}: в заголовке нужны все три столбца X, Y и Z.");

            return columns;
        }

        private static int GetAxis(string header)
        {
            if (string.IsNullOrWhiteSpace(header)) return -1;

            var label = header.Trim().ToUpperInvariant();
            int end = label.IndexOfAny(new[] { ' ', '\t', ',', '(', '[' });
            if (end >= 0) label = label.Substring(0, end);
            switch (label)
            {
                case "X":
                case "Х":
                    return 0;
                case "Y":
                case "У":
                    return 1;
                case "Z":
                    return 2;
                default:
                    return -1;
            }
        }

        private static bool IsBlankRow(IExcelDataReader reader)
        {
            for (int column = 0; column < reader.FieldCount; column++)
            {
                if (!IsBlank(reader.GetValue(column))) return false;
            }

            return true;
        }

        private static object GetCell(IExcelDataReader reader, int column) =>
            column < reader.FieldCount ? reader.GetValue(column) : null;

        private static bool IsBlank(object value) =>
            value == null || (value is string text && string.IsNullOrWhiteSpace(text));

        private static double ReadCoordinate(object value, string axis, int row)
        {
            if (TryReadNumber(value, out double coordinate)) return coordinate;

            throw new InvalidDataException($"Строка {row}, столбец {axis}: укажите число в миллиметрах.");
        }

        private static bool SamePlanPoint(ExcelContourPoint first, ExcelContourPoint second) =>
            Math.Abs(first.X - second.X) <= CoordinateToleranceMm &&
            Math.Abs(first.Y - second.Y) <= CoordinateToleranceMm;
    }
}
