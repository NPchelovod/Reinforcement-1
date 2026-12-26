using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;

namespace LiraSapr.Core
{
    /// <summary>Переопределение слоя для конкретного типоразмера стены Revit.</summary>
    public class LayerOverride
    {
        public string TypeName = string.Empty;
        public string Layer = string.Empty;

        public LayerOverride() { }

        public LayerOverride(string typeName, string layer)
        {
            TypeName = typeName;
            Layer = layer;
        }

        public override string ToString()
        {
            return (TypeName ?? string.Empty) + " -> " + (Layer ?? string.Empty);
        }
    }

    /// <summary>Настройки команды «Создать расчётный DWG». Хранятся в %APPDATA%\LiraSaprExport\settings.xml.</summary>
    public class SaprSettings
    {
        // ---------- пути ----------
        public string TemplateDwgPath = string.Empty;
        public string OutputDwgPath = string.Empty;
        public string AccoreConsolePath = string.Empty;

        // ---------- что читать ----------
        public bool OnlyActiveView = false;
        public bool IncludeWindowsDoors = true;
        public bool IncludeSlabs = true;
        public bool IncludeColumns = true;
        public bool IncludeBeams = true;
        public bool IncludePiles = true;
        public bool IncludeCurtainWalls = false;

        // ---------- как писать ----------
        public double TypicalToleranceMm = 1.0;
        public bool CombineTypical = true;
        public bool ExtendWallEnds = true;
        public bool ExteriorWallsToExtLayer = true;
        public double FrameWidthMm = 150000.0;
        // высота рамки шаблона: 112924.2260447844 - (-57107.14433237054)
        public double FrameHeightMm = 170031.37037715494;
        public double FrameMarginMm = 15000.0;
        public double StoreyTitleHeightMm = 5000.0;
        public bool KeepWorkFiles = true;

        public int TimeoutSeconds = 300;

        public List<LayerOverride> WallLayerOverrides = new List<LayerOverride>();

        // ==================== сохранение ====================

        public static string SettingsFolder
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "LiraSaprExport");
            }
        }

        public static string SettingsFile
        {
            get { return Path.Combine(SettingsFolder, "settings.xml"); }
        }

        public static SaprSettings Load()
        {
            SaprSettings result = null;
            try
            {
                if (File.Exists(SettingsFile))
                {
                    var serializer = new XmlSerializer(typeof(SaprSettings));
                    using (var stream = File.OpenRead(SettingsFile))
                    {
                        result = serializer.Deserialize(stream) as SaprSettings;
                    }
                }
            }
            catch
            {
                result = null;
            }

            if (result == null) result = new SaprSettings();
            result.Normalize();
            return result;
        }

        public void Save()
        {
            try
            {
                if (!Directory.Exists(SettingsFolder)) Directory.CreateDirectory(SettingsFolder);
                var serializer = new XmlSerializer(typeof(SaprSettings));
                using (var stream = File.Create(SettingsFile))
                {
                    serializer.Serialize(stream, this);
                }
            }
            catch
            {
                // настройки не критичны для работы команды
            }
        }

        public void Normalize()
        {
            if (WallLayerOverrides == null) WallLayerOverrides = new List<LayerOverride>();
            if (string.IsNullOrWhiteSpace(TemplateDwgPath)) TemplateDwgPath = DefaultTemplatePath();
            if (string.IsNullOrWhiteSpace(AccoreConsolePath) || !File.Exists(AccoreConsolePath))
                AccoreConsolePath = FindAccoreConsole() ?? string.Empty;

            if (TypicalToleranceMm < 1) TypicalToleranceMm = 1;
            if (TypicalToleranceMm > 2000) TypicalToleranceMm = 2000;
            if (FrameWidthMm < 10000) FrameWidthMm = 10000;
            if (FrameHeightMm < 10000) FrameHeightMm = 10000;
            if (FrameMarginMm < 1000) FrameMarginMm = 1000;
            if (StoreyTitleHeightMm < 100) StoreyTitleHeightMm = 100;
            if (TimeoutSeconds < 30) TimeoutSeconds = 30;
            if (TimeoutSeconds > 3600) TimeoutSeconds = 3600;
        }

        // ==================== пути по умолчанию ====================

        /// <summary>Ищет Шаблон_нодов.dwg рядом с плагином и в известных папках проекта.</summary>
        public static string DefaultTemplatePath()
        {
            var candidates = new List<string>();
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                candidates.Add(Path.Combine(baseDir, "Шаблон_нодов.dwg"));
                var parent = Directory.GetParent(baseDir);
                while (parent != null && candidates.Count < 8)
                {
                    candidates.Add(Path.Combine(parent.FullName, "Шаблон_нодов.dwg"));
                    parent = parent.Parent;
                }
            }
            catch
            {
                // ignore
            }

            candidates.Add(@"D:\ИИ_Создатель\LiraSapr_Sapfir\Шаблон_нодов.dwg");

            for (int i = 0; i < candidates.Count; i++)
            {
                try
                {
                    if (File.Exists(candidates[i])) return candidates[i];
                }
                catch
                {
                    // ignore
                }
            }
            return candidates[candidates.Count - 1];
        }

        /// <summary>Ищет accoreconsole.exe (ядро AutoCAD) — им наполняется шаблон DWG.</summary>
        public static string FindAccoreConsole()
        {
            try
            {
                var roots = new List<string>
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                };

                var found = new List<string>();
                foreach (var root in roots)
                {
                    string autodesk = Path.Combine(root, "Autodesk");
                    if (!Directory.Exists(autodesk)) continue;
                    foreach (string dir in Directory.GetDirectories(autodesk, "AutoCAD *"))
                    {
                        string exe = Path.Combine(dir, "accoreconsole.exe");
                        if (File.Exists(exe)) found.Add(exe);
                    }
                }
                if (found.Count == 0) return null;

                // берём самый свежий AutoCAD (по имени папки — там год)
                found.Sort((a, b) => string.CompareOrdinal(b, a));
                return found[0];
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Имя выходного файла по названию модели.</summary>
        public static string SuggestOutputFileName(string documentTitle)
        {
            string title = string.IsNullOrWhiteSpace(documentTitle) ? "Модель" : documentTitle.Trim();
            foreach (char c in Path.GetInvalidFileNameChars()) title = title.Replace(c, '_');
            if (title.Length > 120) title = title.Substring(0, 120);
            return title + "_Расчёт.dwg";
        }
    }
}
