using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Reinforcement
{
    // Одна форма нагрузки по высоте, одинаковые E и высота консолей.
    // Совместность перемещений в плане задаётся поступательным движением и поворотом диска.
    internal static class DjWind
    {
        internal sealed class Part
        {
            public DjAxis Axis;
            public double X, Y, Kxx, Kxy, Kyy, B, L, Fx, Fy, Mx, My, Low, High;
        }

        internal sealed class Result
        {
            public double Fx, Fy, Mx, My, Torque, X, Y;
            public readonly List<Part> Members = new List<Part>();

            public string Report()
            {
                var lines = new StringBuilder();
                lines.AppendLine($"Центр площади сетки X {X:0.00}, Y {Y:0.00} м.   Tz = {Torque:0.0} кН·м");
                lines.AppendLine($"ΣVx {Fx:0.0}   ΣVy {Fy:0.0} кН    ΣMx {Mx:0.0}   ΣMy {My:0.0} кН·м");
                lines.AppendLine("Силы, кН  ·  моменты в основании, кН·м  ·  σ по брутто, МПа (+ сжатие)");
                lines.AppendLine("Элемент             Vx       Vy        Mx        My      σ min     σ max");
                int i = 0;
                foreach (var p in Members.OrderByDescending(x=>x.Axis.Pylon))
                {
                    string label = p.Axis.Pylon ? "Дж " + (++i) : "опора " + p.Axis.Id;
                    lines.AppendLine($"{label,-15}{p.Fx,8:0.0} {p.Fy,8:0.0} {p.Mx,9:0.0} {p.My,9:0.0}" +
                        (p.Axis.Pylon ? $" {p.Low,9:0.00} {p.High,9:0.00}" : ""));
                }
                return lines.ToString();
            }
        }

        public static Result Evaluate(DjVariant variant, DjOptions options, bool alongY, double force,
            double moment, double eccentricity)
        {
            if (!(force > 0 && moment > 0) || !PlateSection.Finite(force+moment+eccentricity))
                throw new ArgumentException("Введите положительные модули силы и момента.");
            var result = new Result();
            for (int i=0; i<variant.Mesh.Elements.Count; i++)
            {
                var q = PlateSection.Center(variant.Mesh,i);
                double share = variant.Mesh.Area(i) / (variant.Area * 1e6);
                result.X += share * q.X / 1000;
                result.Y += share * q.Y / 1000;
            }
            // K = Σ Bᵀ R diag(Iсильн, Iслаб) Rᵀ B. Для горизонтальной силы
            // локальные перемещения вдоль X и Y равны ux - θ y и uy + θ x.
            double a=0, b=0, c=0, d=0, e=0, f=0;
            foreach (var wall in variant.Layout)
            {
                double l = wall.Length / 1000, w = wall.Width / 1000;
                if (wall.Column) l += w;
                double k1 = w*l*l*l/12, k2 = l*w*w*w/12;
                var p = new Part
                {
                    Axis = wall, X = wall.Center.X / 1000 - result.X, Y = wall.Center.Y / 1000 - result.Y,
                    L = l, B = wall.Pylon ? options.BottomWidth / 1000.0 : w,
                    Kxx = k1*wall.U*wall.U+k2*wall.V*wall.V,
                    Kxy = (k1-k2)*wall.U*wall.V,
                    Kyy = k1*wall.V*wall.V+k2*wall.U*wall.U
                };
                result.Members.Add(p);
                a+=p.Kxx; b+=p.Kxy; d+=p.Kyy;
                double cx = -p.Kxx*p.Y + p.Kxy*p.X, cy = -p.Kxy*p.Y + p.Kyy*p.X;
                c+=cx; e+=cy; f+=-p.Y*cx+p.X*cy;
            }
            double fx=alongY?0:force, fy=alongY?force:0;
            // e — смещение линии силы по +Y для X, по +X для Y.
            double tz = eccentricity * (fy-fx);
            double det = a*d-b*b;
            if (!(det > 1e-12*a*d)) throw new InvalidOperationException("Недостаточна жёсткость по одной из осей.");
            double x0=(d*fx-b*fy)/det, y0=(a*fy-b*fx)/det;
            double xc=(d*c-b*e)/det, yc=(a*e-b*c)/det;
            double kt=f-c*xc-e*yc;
            if (!(kt > 1e-10*f)) throw new InvalidOperationException("Для кручения нужны разнесённые опоры.");
            double rotation=(tz-c*x0-e*y0)/kt;
            double ux=x0-xc*rotation, uy=y0-yc*rotation;
            double h=moment/force;
            foreach (var p in result.Members)
            {
                double dx=ux-p.Y*rotation, dy=uy+p.X*rotation;
                p.Fx=p.Kxx*dx+p.Kxy*dy; p.Fy=p.Kxy*dx+p.Kyy*dy;
                p.Mx=-h*p.Fy; p.My=h*p.Fx;
                result.Fx+=p.Fx; result.Fy+=p.Fy;
                result.Mx+=p.Mx; result.My+=p.My; result.Torque+=p.X*p.Fy-p.Y*p.Fx;
                // Экстремумы на углах прямоугольника. Никаких проверок несущей способности.
                var q=p.Axis;
                double mean=q.N/(p.B*p.L*1000);
                double bend=6*h/1000*(Math.Abs(q.U*p.Fx+q.V*p.Fy)/(p.B*p.L*p.L)
                    + Math.Abs(-q.V*p.Fx+q.U*p.Fy)/(p.L*p.B*p.B));
                p.Low=mean-bend; p.High=mean+bend;
            }
            if (!(Math.Abs(fx-result.Fx)+Math.Abs(fy-result.Fy) < force*1e-6 &&
                Math.Abs(result.Torque-tz) < 1e-6*(force+Math.Abs(tz))))
                throw new InvalidOperationException("Не сошёлся баланс сил или крутящих моментов.");
            return result;
        }
    }
}
