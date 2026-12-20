// AUDIT 2026-12-19. Элемент линейно-упругий: нет геометрической/физической нелинейности
// и матрицы масс. GetLocalEndForces уже даёт 12 компонентов для проверок СП 16.
// Для P0.4 нужны нелинейная формулировка и динамика. См. 05_Fractal/AUDIT.md.
using System;

namespace Reinforcement.Aspirant
{
    /// <summary>
    /// Пространственный стержневой элемент с жёсткими узлами: 12 степеней свободы,
    /// изгиб по Эйлеру–Бернулли, кручение Сен-Венана. Размерности: мм, Н, МПа.
    /// </summary>
    public sealed class FFrameElement
    {
        public int NodeA;
        public int NodeB;
        public int[] Dofs = new int[12];
        public double Length;

        public double E, G, A, Iy, Iz, J;

        public readonly double[,] Kg = new double[12, 12];
        public readonly double[,] Kl = new double[12, 12];

        private readonly double[,] _t = new double[12, 12];
        private readonly double[,] _r = new double[3, 3];

        public void Build(FModel model, int nodeA, int nodeB,
                          double e, double g, double area, double iy, double iz, double j)
        {
            NodeA = nodeA;
            NodeB = nodeB;
            E = e; G = g; A = area; Iy = iy; Iz = iz; J = j;

            FVec3 pa = model.Nodes[nodeA].Position;
            FVec3 pb = model.Nodes[nodeB].Position;
            FVec3 d = pb - pa;
            Length = d.Length;
            if (Length < 1e-9)
                throw new InvalidOperationException("Стержень нулевой длины (совпадающие узлы).");

            FVec3 ex = d.Normalized();
            FVec3 reference = Math.Abs(ex.Z) < 0.99
                ? new FVec3(0, 0, 1)
                : new FVec3(0, 1, 0);
            FVec3 ey = reference.Cross(ex).Normalized();
            if (ey.Length < 1e-9) ey = new FVec3(1, 0, 0);
            FVec3 ez = ex.Cross(ey).Normalized();

            // строки матрицы поворота — местные оси в глобальной системе
            SetRow(0, ex);
            SetRow(1, ey);
            SetRow(2, ez);

            BuildLocalStiffness();
            BuildTransformation();
            MultiplyMatrices();

            int a = nodeA * 6;
            int b = nodeB * 6;
            for (int i = 0; i < 6; i++)
            {
                Dofs[i] = a + i;
                Dofs[6 + i] = b + i;
            }
        }

        private void SetRow(int row, FVec3 v)
        {
            _r[row, 0] = v.X;
            _r[row, 1] = v.Y;
            _r[row, 2] = v.Z;
        }

        private void BuildLocalStiffness()
        {
            for (int i = 0; i < 12; i++)
                for (int j = 0; j < 12; j++)
                    Kl[i, j] = 0;

            double L = Length;
            double L2 = L * L;
            double L3 = L2 * L;

            double ea = E * A / L;
            double gj = G * J / L;
            double eiz = E * Iz;
            double eiy = E * Iy;

            Kl[0, 0] = ea; Kl[0, 6] = -ea;
            Kl[6, 0] = -ea; Kl[6, 6] = ea;

            Kl[3, 3] = gj; Kl[3, 9] = -gj;
            Kl[9, 3] = -gj; Kl[9, 9] = gj;

            // изгиб в плоскости x–y (v, θz), EIz
            double a1 = 12 * eiz / L3;
            double a2 = 6 * eiz / L2;
            double a3 = 4 * eiz / L;
            double a4 = 2 * eiz / L;
            Kl[1, 1] = a1; Kl[1, 5] = a2; Kl[1, 7] = -a1; Kl[1, 11] = a2;
            Kl[5, 1] = a2; Kl[5, 5] = a3; Kl[5, 7] = -a2; Kl[5, 11] = a4;
            Kl[7, 1] = -a1; Kl[7, 5] = -a2; Kl[7, 7] = a1; Kl[7, 11] = -a2;
            Kl[11, 1] = a2; Kl[11, 5] = a4; Kl[11, 7] = -a2; Kl[11, 11] = a3;

            // изгиб в плоскости x–z (w, θy), EIy
            double b1 = 12 * eiy / L3;
            double b2 = 6 * eiy / L2;
            double b3 = 4 * eiy / L;
            double b4 = 2 * eiy / L;
            Kl[2, 2] = b1; Kl[2, 4] = -b2; Kl[2, 8] = -b1; Kl[2, 10] = -b2;
            Kl[4, 2] = -b2; Kl[4, 4] = b3; Kl[4, 8] = b2; Kl[4, 10] = b4;
            Kl[8, 2] = -b1; Kl[8, 4] = b2; Kl[8, 8] = b1; Kl[8, 10] = b2;
            Kl[10, 2] = -b2; Kl[10, 4] = b4; Kl[10, 8] = b2; Kl[10, 10] = b3;
        }

        private void BuildTransformation()
        {
            for (int i = 0; i < 12; i++)
                for (int j = 0; j < 12; j++)
                    _t[i, j] = 0;

            for (int block = 0; block < 4; block++)
            {
                int o = block * 3;
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                        _t[o + i, o + j] = _r[i, j];
            }
        }

        private void MultiplyMatrices()
        {
            var temp = new double[12, 12];
            for (int i = 0; i < 12; i++)
                for (int j = 0; j < 12; j++)
                {
                    double s = 0;
                    for (int k = 0; k < 12; k++) s += Kl[i, k] * _t[k, j];
                    temp[i, j] = s;
                }
            for (int i = 0; i < 12; i++)
                for (int j = 0; j < 12; j++)
                {
                    double s = 0;
                    for (int k = 0; k < 12; k++) s += _t[k, i] * temp[k, j];
                    Kg[i, j] = s;
                }
        }

        public void Multiply(double[] u12, double[] result12)
        {
            for (int i = 0; i < 12; i++)
            {
                double s = 0;
                for (int j = 0; j < 12; j++) s += Kg[i, j] * u12[j];
                result12[i] = s;
            }
        }

        /// <summary>Усилия по концам стержня в местных осях (Н, Н·мм).</summary>
        public double[] GetLocalEndForces(double[] uGlobal)
        {
            var uLocal = new double[12];
            for (int i = 0; i < 12; i++)
            {
                double s = 0;
                for (int j = 0; j < 12; j++) s += _t[i, j] * uGlobal[Dofs[j]];
                uLocal[i] = s;
            }
            var f = new double[12];
            for (int i = 0; i < 12; i++)
            {
                double s = 0;
                for (int j = 0; j < 12; j++) s += Kl[i, j] * uLocal[j];
                f[i] = s;
            }
            return f;
        }
    }
}
