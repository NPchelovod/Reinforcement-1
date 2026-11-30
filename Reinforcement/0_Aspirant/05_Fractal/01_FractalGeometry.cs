using System;

namespace Reinforcement.Aspirant
{
    /// <summary>Вектор в миллиметрах (расчётное ядро не зависит от Revit).</summary>
    public struct FVec3
    {
        public double X;
        public double Y;
        public double Z;

        public FVec3(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static FVec3 Zero { get { return new FVec3(0, 0, 0); } }

        public static FVec3 operator +(FVec3 a, FVec3 b)
        {
            return new FVec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        }

        public static FVec3 operator -(FVec3 a, FVec3 b)
        {
            return new FVec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        }

        public static FVec3 operator *(FVec3 a, double k)
        {
            return new FVec3(a.X * k, a.Y * k, a.Z * k);
        }

        public static FVec3 operator *(double k, FVec3 a)
        {
            return new FVec3(a.X * k, a.Y * k, a.Z * k);
        }

        public double Dot(FVec3 b)
        {
            return X * b.X + Y * b.Y + Z * b.Z;
        }

        public FVec3 Cross(FVec3 b)
        {
            return new FVec3(
                Y * b.Z - Z * b.Y,
                Z * b.X - X * b.Z,
                X * b.Y - Y * b.X);
        }

        public double Length
        {
            get { return Math.Sqrt(X * X + Y * Y + Z * Z); }
        }

        public FVec3 Normalized()
        {
            double len = Length;
            if (len < 1e-12) return Zero;
            return new FVec3(X / len, Y / len, Z / len);
        }
    }
}
