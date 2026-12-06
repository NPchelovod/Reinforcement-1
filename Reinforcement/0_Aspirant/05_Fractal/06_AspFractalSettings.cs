using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Reinforcement.Aspirant
{
    /// <summary>
    /// Параметры фрактальной схемы. Файл: %APPDATA%\Reinforcement\AspFractalSettings.txt
    /// </summary>
    public sealed class AspFractalSettings
    {
        /// <summary>Глубина дробления от 0 до 5. На каждом уровне треугольник делится на четыре.</summary>
        public int Depth = 2;

        /// <summary>Стрела подъёма купола, мм; 0 — автоматически (~10 % размера).</summary>
        public double RiseMm = 0;

        public double E_MPa = 206000;
        public double PoissonRatio = 0.3;
        public double DensityKgM3 = 7850;
        public double DiameterMm = 114;
        public double WallMm = 4;

        public double AreaLoadKPa = 1.5;
        public double NodeLoadN = 0;

        // 0 отключает автоматические сценарии. Выбранный в Revit стержень проверяется отдельно.
        public int FailureScenarioCount = 3;

        public double IntervalSeconds = 10;
        public int Frames = 10;
        public bool AutoScale = true;
        public double MaxScale = 500;

        public static string SettingsPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Reinforcement");
                return Path.Combine(dir, "AspFractalSettings.txt");
            }
        }

        public static AspFractalSettings Load()
        {
            var settings = new AspFractalSettings();
            try
            {
                if (!File.Exists(SettingsPath))
                {
                    settings.Save();
                    return settings;
                }
                foreach (var line in File.ReadAllLines(SettingsPath, Encoding.UTF8))
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed.StartsWith("#")) continue;
                    int eq = trimmed.IndexOf('=');
                    if (eq <= 0) continue;
                    settings.Apply(trimmed.Substring(0, eq).Trim(),
                                   trimmed.Substring(eq + 1).Trim());
                }
            }
            catch
            {
            }
            return settings;
        }

        private void Apply(string key, string value)
        {
            double d;
            int i;
            bool b;
            switch (key.ToLowerInvariant())
            {
                case "depth":
                    if (int.TryParse(value, out i) && i >= 0 && i <= 5) Depth = i;
                    break;
                case "risemm":
                    if (TryReadDouble(value, out d) && d >= 0) RiseMm = d;
                    break;
                case "e_mpa":
                    if (TryReadDouble(value, out d) && d > 1) E_MPa = d;
                    break;
                case "densitykgm3":
                    if (TryReadDouble(value, out d) && d > 0) DensityKgM3 = d;
                    break;
                case "diametermm":
                    if (TryReadDouble(value, out d) && d > 1) DiameterMm = d;
                    break;
                case "wallmm":
                    if (TryReadDouble(value, out d) && d > 0.5) WallMm = d;
                    break;
                case "arealoadkpa":
                    if (TryReadDouble(value, out d) && d >= 0) AreaLoadKPa = d;
                    break;
                case "nodeloadn":
                    if (TryReadDouble(value, out d) && d >= 0) NodeLoadN = d;
                    break;
                case "failurescenariocount":
                    if (int.TryParse(value, out i) && i >= 0 && i <= 12) FailureScenarioCount = i;
                    break;
                case "intervalseconds":
                    if (TryReadDouble(value, out d) && d >= 0.2) IntervalSeconds = d;
                    break;
                case "frames":
                    if (int.TryParse(value, out i) && i >= 1 && i <= 200) Frames = i;
                    break;
                case "autoscale":
                    if (bool.TryParse(value, out b)) AutoScale = b;
                    break;
                case "maxscale":
                    if (TryReadDouble(value, out d) && d > 0) MaxScale = d;
                    break;
            }
        }

        private static bool TryReadDouble(string value, out double number)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                && !double.IsNaN(number) && !double.IsInfinity(number);
        }

        public void Save()
        {
            try
            {
                string dir = Path.GetDirectoryName(SettingsPath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                sb.AppendLine("# Фрактальная схема: параметры расчёта");
                sb.AppendLine("Depth=" + Depth);
                sb.AppendLine("RiseMm=" + RiseMm.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("E_MPa=" + E_MPa.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("DensityKgM3=" + DensityKgM3.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("DiameterMm=" + DiameterMm.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("WallMm=" + WallMm.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("AreaLoadKPa=" + AreaLoadKPa.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("NodeLoadN=" + NodeLoadN.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("FailureScenarioCount=" + FailureScenarioCount);
                sb.AppendLine("IntervalSeconds=" + IntervalSeconds.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("Frames=" + Frames);
                sb.AppendLine("AutoScale=" + (AutoScale ? "true" : "false"));
                sb.AppendLine("MaxScale=" + MaxScale.ToString(CultureInfo.InvariantCulture));
                File.WriteAllText(SettingsPath, sb.ToString(), Encoding.UTF8);
            }
            catch
            {
            }
        }

        /// <summary>Труба: площадь и моменты инерции, мм² и мм⁴.</summary>
        public void GetSection(out double area, out double iy, out double iz, out double j)
        {
            double d = DiameterMm;
            double t = WallMm;
            if (!(d > 0 && t > 0 && 2 * t < d) || double.IsInfinity(d))
                throw new InvalidOperationException("Диаметр и стенка трубы должны удовлетворять условию 0 < 2·WallMm < DiameterMm.");
            double inner = d - 2 * t;
            area = Math.PI / 4.0 * (d * d - inner * inner);
            double inertia = Math.PI / 64.0 * (Math.Pow(d, 4) - Math.Pow(inner, 4));
            iy = inertia;
            iz = inertia;
            j = 2.0 * inertia;
        }
    }
}
