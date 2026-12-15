using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reinforcement
{
    // ===================================================================
    //  Файл настроек экспорта плагина FutureBIM (fb.json)
    //
    //  FB умеет импортировать список задач: каждая задача (ExportData) — это
    //  «объект» с набором моделей Revit и папками, куда выгружать RVT/NWC/IFC.
    //  Здесь описан тот же формат, чтобы плагин мог сформировать файл из данных
    //  статистики (пути к моделям мы знаем после «Загрузить статистику»).
    //
    //  Пути выгрузки (SaveRvtFile / SaveNwcFolder / SaveIfcFolder) намеренно
    //  оставляем пустыми: их заполняет человек, потому что из статистики они
    //  не следуют — она знает только откуда модель, но не куда её складывать.
    // ===================================================================

    /// <summary>Корень fb.json.</summary>
    public class FbJsonRoot
    {
        public double Height { get; set; } = 896.0;
        public double Width { get; set; } = 1577.0;

        public bool AppendDateToFileName { get; set; } = false;
        public bool AppendDateToFolderName { get; set; } = false;
        public bool AppendTimeToFileName { get; set; } = false;
        public bool AppendTimeToFolderName { get; set; } = false;

        public bool ShowExportResults { get; set; } = false;
        public bool SaveExportReports { get; set; } = false;
        public string SaveReportsFolder { get; set; } = "";

        public bool EngLang { get; set; } = false;
        public bool RusLang { get; set; } = true;

        /// <summary>
        /// Логин/пароль FutureBIM в base64 (у FB это пара login=…&amp;password=…).
        /// Не переносим: чужие учётные данные в файле нам не нужны, FB спросит свои.
        /// </summary>
        public string UserData { get; set; } = "";
        public string LoginTitle { get; set; } = "";

        public List<FbExportData> ExportDatas { get; set; } = new List<FbExportData>();
    }

    /// <summary>Одна задача FB — «объект» со своим набором моделей.</summary>
    public class FbExportData
    {
        public List<FbModel> Models { get; set; } = new List<FbModel>();

        /// <summary>Имя объекта в окне FB (по нему же его ищут глазами).</summary>
        public string Name { get; set; } = "";

        /// <summary>Галочка объекта в списке FB.</summary>
        public bool IsChecked { get; set; } = true;

        public FbNwcOptions ExportNwcOptions { get; set; } = new FbNwcOptions();

        public bool ForTransmit { get; set; } = true;
        public bool AsCM { get; set; } = false;
        public bool Links { get; set; } = false;
        public bool Futurello { get; set; } = false;

        public FbIfcOptions ExportIfcOptions { get; set; } = new FbIfcOptions();
        public FbClearOptions ClearOptions { get; set; } = new FbClearOptions();

        public FbMatrixOptions MatrixOptions { get; set; } = null;   // в образце тоже null
        public FbTimeSettings TimeSettings { get; set; } = new FbTimeSettings();

        public bool IsParamsExpanded { get; set; } = true;
        public bool IsDatesExpanded { get; set; } = true;

        public Guid JobId { get; set; } = Guid.NewGuid();
        public DateTimeOffset CreationDate { get; set; } = DateTimeOffset.Now;

        /// <summary>Версия Revit, в которой делается выгрузка.</summary>
        public int Version { get; set; } = 2024;

        public bool ToRvt { get; set; } = false;
        public bool ToNwc { get; set; } = true;
        public bool ToIfc { get; set; } = false;
        public bool Report { get; set; } = false;
        public bool Cleaning { get; set; } = false;

        public string SearchWorkSetName { get; set; } = null;
        public int SearchOpt { get; set; } = 0;
    }

    /// <summary>Модель Revit внутри задачи.</summary>
    public class FbModel
    {
        public bool IsExport { get; set; } = true;
        public bool IfcUpload { get; set; } = false;
        public bool IsExpanded { get; set; } = true;

        public List<FbViewModel> Views { get; set; } = new List<FbViewModel>();

        /// <summary>Путь к модели (RSN://… или локальный).</summary>
        public string Path { get; set; } = "";

        /// <summary>Куда сохранить отсоединённую копию RVT. Пусто — заполнит человек.</summary>
        public string SaveRvtFile { get; set; } = "";

        /// <summary>Папка выгрузки NWC. Пусто — заполнит человек.</summary>
        public string SaveNwcFolder { get; set; } = "";

        /// <summary>Папка выгрузки IFC. Пусто — заполнит человек.</summary>
        public string SaveIfcFolder { get; set; } = "";

        public string FuturelloPath { get; set; } = null;

        /// <summary>
        /// Имя NWC-файла для таблицы в окне подготовки. В файл не попадает —
        /// помечено JsonIgnore, иначе в fb.json появился бы лишний ключ.
        /// </summary>
        [JsonIgnore]
        public string DisplayNwcFileName
        {
            get { return Views != null && Views.Count > 0 ? Views[0].NwcFileName : ""; }
        }
    }

    /// <summary>Вид и имена файлов выгрузки внутри модели.</summary>
    public class FbViewModel
    {
        public string ViewName { get; set; } = "Navisworks";
        public string IfcFileName { get; set; } = null;
        public string NwcFileName { get; set; } = "";
        public bool Export { get; set; } = true;
        public string SaveFolder { get; set; } = null;
    }

    public class FbNwcOptions
    {
        public bool ExportRoomAsAttribute { get; set; } = true;
        public bool DivideFileIntoLevels { get; set; } = true;
        public bool FindMissingMaterials { get; set; } = true;
        public bool ExportRoomGeometry { get; set; } = false;
        public double FacetingFactor { get; set; } = 1.0;
        public bool ExportElementIds { get; set; } = true;
        public bool ConvertElementProperties { get; set; } = true;
        public bool ExportUrls { get; set; } = true;
        public bool ExportParts { get; set; } = true;
        public bool ExportLinks { get; set; } = false;
        public bool ConvertLinkedCADFormats { get; set; } = false;
        public bool ConvertLights { get; set; } = false;
        public int ExportScope { get; set; } = 1;
        public int Parameters { get; set; } = 2;
        public int Coordinates { get; set; } = 1;
    }

    public class FbIfcOptions
    {
        public int IFCVer { get; set; } = 21;
        public int IFCFileType { get; set; } = 0;
        public int ActivePhaseId { get; set; } = -1;
        public int SpaceBoundaries { get; set; } = 0;
        public bool SplitWallsAndColumns { get; set; } = false;
        public bool IncludeAllSites { get; set; } = false;
        public bool IncludeSteelElements { get; set; } = true;
        public bool Export2DElements { get; set; } = false;
        public bool ExportLinkedFiles { get; set; } = false;
        public bool VisibleElementsOfCurrentView { get; set; } = true;
        public bool ExportRoomsInView { get; set; } = false;
        public bool ExportInternalRevitPropertySets { get; set; } = false;
        public bool ExportIFCCommonPropertySets { get; set; } = true;
        public bool ExportBaseQuantities { get; set; } = false;
        public bool ExportMaterialPsets { get; set; } = false;
        public bool ExportSchedulesAsPsets { get; set; } = false;
        public bool ExportSpecificSchedules { get; set; } = false;
        public bool ExportUserDefinedPsets { get; set; } = false;
        public string ExportUserDefinedPsetsFileName { get; set; } = "";
        public bool ExportUserDefinedParameterMapping { get; set; } = false;
        public string ExportUserDefinedParameterMappingFileName { get; set; } = "";
        public double TessellationLevelOfDetail { get; set; } = 0.5;
        public bool ExportPartsAsBuildingElements { get; set; } = false;
        public bool ExportSolidModelRep { get; set; } = false;
        public bool UseActiveViewGeometry { get; set; } = false;
        public bool UseFamilyAndTypeNameForReference { get; set; } = false;
        public bool Use2DRoomBoundaryForVolume { get; set; } = false;
        public bool IncludeSiteElevation { get; set; } = false;
        public bool StoreIFCGUID { get; set; } = false;
        public bool ExportBoundingBox { get; set; } = false;
        public bool UseOnlyTriangulation { get; set; } = false;
        public bool UseTypeNameOnlyForIfcType { get; set; } = false;
        public bool UseVisibleRevitNameAsEntityName { get; set; } = false;
        public object SelectedSite { get; set; } = null;
        public int SitePlacement { get; set; } = 0;
        public string ExcludeFilter { get; set; } = "";
        public string COBieCompanyInfo { get; set; } = "";
        public string COBieProjectInfo { get; set; } = "";
        public string Name { get; set; } = "<Default>";
        public int ActiveViewId { get; set; } = -1;
    }

    public class FbClearOptions
    {
        public bool RemoveUnused { get; set; } = false;
        public bool RemoveAllLinks { get; set; } = false;
        public bool RemoveDWGLinks { get; set; } = false;
        public bool RemoveUnplacedRooms { get; set; } = false;
        public int IncludeSheetsOptions { get; set; } = 0;
        public int RemoveSheetOptions { get; set; } = 0;
        public bool IncludeAllSheets { get; set; } = true;
        public bool DelAllSheets { get; set; } = false;
        public object SelViewInds { get; set; } = null;
        public object SelTypeInds { get; set; } = null;
    }

    public class FbMatrixOptions
    {
        public bool CheckUnused { get; set; } = true;
        public bool CheckMatrix { get; set; } = false;
        public bool CheckFamilies { get; set; } = false;
        public bool CheckCoordinates { get; set; } = false;
        public string SavePath { get; set; } = "";
        public string PathTemplate { get; set; } = "";
        public string SheetName { get; set; } = "";
        public int FirstRow { get; set; } = 2;
        public string FirstColumn { get; set; } = "C";
        public double MaxFileSize { get; set; } = 500.0;
        public double MaxFamilySize { get; set; } = 1.0;
    }

    public class FbTimeSettings
    {
        public bool ExportNow { get; set; } = false;
        public bool DelayExport { get; set; } = true;

        /// <summary>
        /// В образце FB дата записана без смещения («2025-11-12T19:00:00»), поэтому
        /// Kind = Unspecified: иначе System.Text.Json добавит «+07:00».
        /// </summary>
        public DateTime ExportDate { get; set; } =
            DateTime.SpecifyKind(DateTime.Now.Date.AddDays(1).AddHours(19), DateTimeKind.Unspecified);

        public int Interval { get; set; } = 0;
        public int Day { get; set; } = 2;
        public int DayOfMonth { get; set; } = DateTime.Now.Day;
        public double DayOfMonthWidth { get; set; } = 0.0;
    }

    /// <summary>Что изменилось по сравнению с прошлым файлом.</summary>
    public class FbCompareResult
    {
        public int OldObjects;
        public int NewObjects;
        public int OldModels;
        public int NewModels;

        /// <summary>«Имя объекта — N моделей».</summary>
        public List<string> AddedObjects = new List<string>();
        public List<string> RemovedObjects = new List<string>();

        /// <summary>Общие объекты, у которых изменился состав моделей.</summary>
        public List<FbObjectChanges> ChangedObjects = new List<FbObjectChanges>();

        public bool IsIdentical
        {
            get
            {
                return AddedObjects.Count == 0 &&
                       RemovedObjects.Count == 0 &&
                       ChangedObjects.Count == 0;
            }
        }
    }

    /// <summary>Изменения внутри одного объекта.</summary>
    public class FbObjectChanges
    {
        public string Name = "";
        public List<string> AddedModels = new List<string>();
        public List<string> RemovedModels = new List<string>();
    }

    /// <summary>
    /// Собирает fb.json из путей к моделям.
    ///
    /// Группировка — по папке проекта (всё до «Моделирование»):
    /// <c>RSN://сервер/2026/Ульяновский/Моделирование/КР/…</c> —&gt; «Ульяновский».
    ///
    /// Исключение — дома: если сразу после «Моделирование» стоит папка «Дом N»,
    /// такой дом становится отдельным объектом («Солнечный ДСК — Дом 4»).
    /// Всё остальное (КР, АР, Секции, Корпус…) остаётся в одном объекте проекта.
    /// </summary>
    public static class FbJsonBuilder
    {
        /// <summary>Имя вида Revit, по которому FB выгружает NWC.</summary>
        public const string DefaultViewName = "Navisworks";

        /// <summary>Версия Revit по умолчанию (плагин собран под неё).</summary>
        public const int DefaultRevitVersion = 2024;

        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            // кириллицу в путях не экранируем в \uXXXX — файл читают глазами
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>Похоже ли это на путь к модели Revit из статистики.</summary>
        public static bool IsModelPath(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            if (string.Equals(key, FileDataLook.NoDocumentKey, StringComparison.OrdinalIgnoreCase)) return false;
            if (key.StartsWith("unsaved:", StringComparison.OrdinalIgnoreCase)) return false;

            return key.IndexOf('/') >= 0 || key.IndexOf('\\') >= 0;
        }

        /// <summary>
        /// Модель лежит в папке «Задания» (встречается и «_Задания») — это служебные
        /// ИОС-модели заданий. В статистике они остаются, но в FB Json их не включаем:
        /// при экспорте в Navisworks они не нужны.
        /// </summary>
        public static bool IsTaskModelPath(string modelPath)
        {
            if (string.IsNullOrWhiteSpace(modelPath)) return false;

            string[] segments = modelPath.Replace('\\', '/').Split('/');
            foreach (string raw in segments)
            {
                string segment = raw.Trim();
                if (segment.Equals("Задания", StringComparison.OrdinalIgnoreCase) ||
                    segment.Equals("_Задания", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Папка проекта для модели: всё до «Моделирование»; если такого сегмента нет —
        /// папка, в которой лежит файл.
        /// </summary>
        public static string GetProjectKey(string modelPath)
        {
            if (string.IsNullOrWhiteSpace(modelPath)) return null;

            // Пути приходят и с «/», и с «\» — для поиска приводим к одному виду.
            // Замена посимвольная, поэтому индекс совпадает с исходной строкой.
            string normalized = modelPath.Replace('\\', '/');

            const string marker = "/моделирование/";
            int idx = normalized.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx > 0) return modelPath.Substring(0, idx);

            int slash = normalized.LastIndexOf('/');
            if (slash > 0) return modelPath.Substring(0, slash);

            return null;
        }

        /// <summary>
        /// Имя объекта — последний сегмент папки проекта.
        /// </summary>
        public static string GetProjectName(string projectKey)
        {
            if (string.IsNullOrWhiteSpace(projectKey)) return "";

            string key = projectKey.TrimEnd('/', '\\');
            int slash = key.LastIndexOfAny(new[] { '/', '\\' });
            string name = slash >= 0 ? key.Substring(slash + 1) : key;

            return string.IsNullOrWhiteSpace(name) ? projectKey : name.Trim();
        }

        /// <summary>
        /// Папка «Дом N» сразу после «Моделирование», если она там есть.
        /// Возвращает null, если следующая папка — не дом (КР, Секции, Корпус…).
        ///
        /// Это и есть правило разделения: дома идут отдельными объектами, всё
        /// остальное складывается в один объект проекта.
        /// </summary>
        public static string GetHouseSegment(string modelPath)
        {
            if (string.IsNullOrWhiteSpace(modelPath)) return null;

            string normalized = modelPath.Replace('\\', '/');

            const string marker = "/моделирование/";
            int idx = normalized.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx <= 0) return null;

            int start = idx + marker.Length;

            // «Моделирование/Файл.rvt» — папки после «Моделирование» нет
            int end = normalized.IndexOf('/', start);
            if (end < 0) return null;

            string segment = normalized.Substring(start, end - start).Trim();

            return LooksLikeHouse(segment) ? segment : null;
        }

        /// <summary>
        /// Похоже ли имя папки на «Дом 4» / «Дом4» / «Дом-4».
        /// «Домик» и «Дом культуры» домом не считаем: после «Дом» должен идти
        /// не буква (цифра, пробел, дефис или конец строки).
        /// </summary>
        public static bool LooksLikeHouse(string segment)
        {
            if (string.IsNullOrWhiteSpace(segment)) return false;
            if (!segment.StartsWith("Дом", StringComparison.OrdinalIgnoreCase)) return false;

            segment = segment.Trim();
            if (segment.Length == 3) return true;

            char next = segment[3];
            return !char.IsLetter(next);
        }

        /// <summary>
        /// Ключ группировки: проект, а для домов — проект + дом.
        /// </summary>
        public static string GetGroupKey(string modelPath)
        {
            string projectKey = GetProjectKey(modelPath);
            if (string.IsNullOrEmpty(projectKey)) return null;

            string house = GetHouseSegment(modelPath);
            return string.IsNullOrEmpty(house) ? projectKey : projectKey + "|" + house;
        }

        /// <summary>Собрать fb.json из путей к моделям.</summary>
        public static FbJsonRoot Build(IEnumerable<string> modelPaths, int revitVersion = DefaultRevitVersion)
        {
            var root = new FbJsonRoot();
            if (modelPaths == null) return root;

            var groups = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);

            foreach (string path in modelPaths.Where(IsModelPath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                // «Задания» — служебные ИОС-модели, в экспорт Navisworks не идут
                if (IsTaskModelPath(path)) continue;

                string projectKey = GetProjectKey(path);
                if (string.IsNullOrEmpty(projectKey)) continue;

                string house = GetHouseSegment(path);
                string groupKey = string.IsNullOrEmpty(house) ? projectKey : projectKey + "|" + house;

                Group group;
                if (!groups.TryGetValue(groupKey, out group))
                {
                    group = new Group { ProjectKey = projectKey, House = house };
                    groups[groupKey] = group;
                }

                group.Paths.Add(path.Trim());
            }

            // Сортируем по имени проекта, а дома — по номеру, чтобы «Дом 4» шёл
            // раньше «Дом 10» (обычная строковая сортировка дала бы наоборот).
            foreach (Group group in groups.Values
                         .OrderBy(g => GetProjectName(g.ProjectKey), StringComparer.OrdinalIgnoreCase)
                         .ThenBy(g => GetHouseNumber(g.House))
                         .ThenBy(g => g.House ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var job = new FbExportData
                {
                    Name = GetJobName(group),
                    IsChecked = true,
                    Version = revitVersion,
                    JobId = Guid.NewGuid(),
                    CreationDate = DateTimeOffset.Now
                };

                foreach (string path in group.Paths
                             .OrderBy(p => FileDataLook.GetDisplayFileName(p), StringComparer.OrdinalIgnoreCase))
                {
                    job.Models.Add(CreateModel(path));
                }

                if (job.Models.Count > 0) root.ExportDatas.Add(job);
            }

            return root;
        }

        /// <summary>Одна группа моделей — будущая вкладка/задача FB.</summary>
        private sealed class Group
        {
            public string ProjectKey;
            public string House;                       // null — объект целиком
            public readonly List<string> Paths = new List<string>();
        }

        private static string GetJobName(Group group)
        {
            string projectName = GetProjectName(group.ProjectKey);

            if (string.IsNullOrEmpty(group.House)) return projectName;
            if (string.IsNullOrEmpty(projectName)) return group.House.Trim();

            return $"{projectName} — {group.House.Trim()}";
        }

        /// <summary>Номер дома для сортировки: «Дом 4» раньше «Дом 10».</summary>
        private static int GetHouseNumber(string house)
        {
            if (string.IsNullOrEmpty(house)) return int.MaxValue;

            string digits = new string(house.Where(char.IsDigit).ToArray());
            int number;
            return int.TryParse(digits, out number) ? number : int.MaxValue;
        }

        /// <summary>Модель с пустыми путями выгрузки.</summary>
        public static FbModel CreateModel(string modelPath)
        {
            string fileName = FileDataLook.GetDisplayFileName(modelPath);

            return new FbModel
            {
                Path = modelPath,
                IsExport = true,
                IfcUpload = false,
                IsExpanded = true,
                SaveRvtFile = "",
                SaveNwcFolder = "",
                SaveIfcFolder = "",
                FuturelloPath = null,
                Views = new List<FbViewModel>
                {
                    new FbViewModel
                    {
                        ViewName = DefaultViewName,
                        NwcFileName = fileName,
                        IfcFileName = null,
                        Export = true,
                        SaveFolder = null
                    }
                }
            };
        }

        /// <summary>Записать файл. UTF-8 без BOM, с отступами.</summary>
        public static void Save(FbJsonRoot root, string filePath)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("Не задан путь файла.", nameof(filePath));

            string json = JsonSerializer.Serialize(root, Options);

            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(filePath, json, new UTF8Encoding(false));
        }

        /// <summary>
        /// Прочитать fb.json — наш файл, сохранённый раньше, или файл самого FB
        /// (формат один и тот же). Возвращает null, если файл пустой.
        /// </summary>
        public static FbJsonRoot Load(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("Не задан путь файла.", nameof(filePath));

            if (!File.Exists(filePath))
                throw new FileNotFoundException("Файл не найден.", filePath);

            string json = File.ReadAllText(filePath);
            if (string.IsNullOrWhiteSpace(json)) return null;

            return JsonSerializer.Deserialize<FbJsonRoot>(json, Options);
        }

        /// <summary>
        /// Перенести пути выгрузки из ранее сохранённого файла в текущий.
        ///
        /// Сопоставление: сначала по пути модели (он же и есть её идентификатор),
        /// а если модель переехала — по паре «имя объекта + имя NWC-файла».
        /// Пустые значения из старого файла ничего не затирают.
        /// Возвращает число моделей, которым что-то заполнили.
        /// </summary>
        public static int ApplyExportPaths(FbJsonRoot target, FbJsonRoot source)
        {
            if (target == null || target.ExportDatas == null) return 0;
            if (source == null || source.ExportDatas == null) return 0;

            var byPath = new Dictionary<string, FbModel>(StringComparer.OrdinalIgnoreCase);
            var byName = new Dictionary<string, FbModel>(StringComparer.OrdinalIgnoreCase);

            foreach (FbExportData job in source.ExportDatas)
            {
                if (job == null || job.Models == null) continue;

                foreach (FbModel model in job.Models)
                {
                    if (model == null) continue;

                    string pathKey = NormalizePathKey(model.Path);
                    if (pathKey.Length > 0 && !byPath.ContainsKey(pathKey))
                        byPath[pathKey] = model;

                    string nameKey = MakeNameKey(job.Name, model);
                    if (nameKey.Length > 0 && !byName.ContainsKey(nameKey))
                        byName[nameKey] = model;
                }
            }

            int applied = 0;

            foreach (FbExportData job in target.ExportDatas)
            {
                if (job == null || job.Models == null) continue;

                foreach (FbModel model in job.Models)
                {
                    if (model == null) continue;

                    FbModel old = null;

                    string pathKey = NormalizePathKey(model.Path);
                    if (pathKey.Length > 0) byPath.TryGetValue(pathKey, out old);

                    if (old == null)
                    {
                        string nameKey = MakeNameKey(job.Name, model);
                        if (nameKey.Length > 0) byName.TryGetValue(nameKey, out old);
                    }

                    if (old == null) continue;
                    if (CopyPaths(old, model)) applied++;
                }
            }

            return applied;
        }

        /// <summary>Копирует непустые пути. true — что-то действительно изменилось.</summary>
        private static bool CopyPaths(FbModel from, FbModel to)
        {
            bool changed = false;

            if (NeedChange(from.SaveNwcFolder, to.SaveNwcFolder))
            {
                to.SaveNwcFolder = from.SaveNwcFolder;
                changed = true;
            }

            if (NeedChange(from.SaveIfcFolder, to.SaveIfcFolder))
            {
                to.SaveIfcFolder = from.SaveIfcFolder;
                changed = true;
            }

            if (NeedChange(from.SaveRvtFile, to.SaveRvtFile))
            {
                to.SaveRvtFile = from.SaveRvtFile;
                changed = true;
            }

            return changed;
        }

        /// <summary>Менять нужно, только если в старом файле что-то есть и оно отличается.</summary>
        private static bool NeedChange(string from, string to)
        {
            if (string.IsNullOrWhiteSpace(from)) return false;
            return !string.Equals(from, to, StringComparison.Ordinal);
        }

        private static string MakeNameKey(string jobName, FbModel model)
        {
            string name = (jobName ?? "").Trim();
            string file = (model.DisplayNwcFileName ?? "").Trim();

            if (name.Length == 0 && file.Length == 0) return "";
            return (name + "|" + file).ToLowerInvariant();
        }

        private static string NormalizePathKey(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            return path.Trim().Replace('\\', '/').ToLowerInvariant();
        }

        // ================================================================
        //  Сравнение с прошлым файлом
        // ================================================================

        /// <summary>
        /// Сравнить текущий набор объектов с ранее сохранённым: какие объекты
        /// добавились, какие ушли и где изменился состав моделей.
        /// Объекты сопоставляются по имени, модели — по пути.
        /// </summary>
        public static FbCompareResult Compare(FbJsonRoot current, FbJsonRoot old)
        {
            var result = new FbCompareResult();

            Dictionary<string, ObjectSnapshot> now = IndexObjects(current);
            Dictionary<string, ObjectSnapshot> before = IndexObjects(old);

            result.NewObjects = now.Count;
            result.OldObjects = before.Count;
            result.NewModels = CountModels(current);
            result.OldModels = CountModels(old);

            foreach (var pair in now)
            {
                ObjectSnapshot oldSnapshot;
                if (!before.TryGetValue(pair.Key, out oldSnapshot))
                {
                    result.AddedObjects.Add(DescribeObject(pair.Value));
                    continue;
                }

                var changes = new FbObjectChanges { Name = pair.Value.Name };

                foreach (string modelKey in pair.Value.Models.Keys)
                {
                    if (!oldSnapshot.Models.ContainsKey(modelKey))
                        changes.AddedModels.Add(GetModelName(pair.Value, modelKey));
                }

                foreach (string modelKey in oldSnapshot.Models.Keys)
                {
                    if (!pair.Value.Models.ContainsKey(modelKey))
                        changes.RemovedModels.Add(GetModelName(oldSnapshot, modelKey));
                }

                if (changes.AddedModels.Count > 0 || changes.RemovedModels.Count > 0)
                    result.ChangedObjects.Add(changes);
            }

            foreach (var pair in before)
            {
                if (!now.ContainsKey(pair.Key))
                    result.RemovedObjects.Add(DescribeObject(pair.Value));
            }

            return result;
        }

        /// <summary>Текст отчёта для окна сравнения.</summary>
        public static string DescribeCompare(FbCompareResult result)
        {
            if (result == null) return "Сравнивать нечего.";

            var sb = new StringBuilder();

            sb.AppendLine("Сравнение с прошлым файлом");
            sb.AppendLine($"Было:  объектов {result.OldObjects}, {ModelsText(result.OldModels)}");
            sb.AppendLine($"Стало: объектов {result.NewObjects}, {ModelsText(result.NewModels)}");
            sb.AppendLine();

            if (result.IsIdentical)
            {
                sb.Append("Ничего не изменилось.");
                return sb.ToString();
            }

            if (result.AddedObjects.Count > 0)
            {
                sb.AppendLine($"Добавились объекты ({result.AddedObjects.Count}):");
                foreach (string name in result.AddedObjects) sb.AppendLine("  + " + name);
                sb.AppendLine();
            }

            if (result.RemovedObjects.Count > 0)
            {
                sb.AppendLine($"Ушли объекты ({result.RemovedObjects.Count}):");
                foreach (string name in result.RemovedObjects) sb.AppendLine("  − " + name);
                sb.AppendLine();
            }

            if (result.ChangedObjects.Count > 0)
            {
                sb.AppendLine($"Изменился состав моделей ({result.ChangedObjects.Count}):");

                foreach (FbObjectChanges changes in result.ChangedObjects)
                {
                    sb.AppendLine("  • " + changes.Name);

                    if (changes.AddedModels.Count > 0)
                        sb.AppendLine("      добавлены: " + string.Join(", ", changes.AddedModels));

                    if (changes.RemovedModels.Count > 0)
                        sb.AppendLine("      ушли:      " + string.Join(", ", changes.RemovedModels));
                }
            }

            return sb.ToString().TrimEnd();
        }

        // ---------- служебное для сравнения ----------

        private sealed class ObjectSnapshot
        {
            public string Name;
            /// <summary>Ключ модели → её отображаемое имя.</summary>
            public readonly Dictionary<string, string> Models =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private static Dictionary<string, ObjectSnapshot> IndexObjects(FbJsonRoot root)
        {
            var map = new Dictionary<string, ObjectSnapshot>(StringComparer.OrdinalIgnoreCase);
            if (root == null || root.ExportDatas == null) return map;

            foreach (FbExportData job in root.ExportDatas)
            {
                if (job == null) continue;

                string name = (job.Name ?? "").Trim();
                if (name.Length == 0) name = "(без имени)";

                ObjectSnapshot snapshot;
                if (!map.TryGetValue(name, out snapshot))
                {
                    snapshot = new ObjectSnapshot { Name = name };
                    map[name] = snapshot;
                }

                if (job.Models == null) continue;

                foreach (FbModel model in job.Models)
                {
                    if (model == null) continue;

                    string key = NormalizePathKey(model.Path);
                    if (key.Length == 0)
                        key = "имя:" + (model.DisplayNwcFileName ?? "").Trim().ToLowerInvariant();

                    if (!snapshot.Models.ContainsKey(key))
                        snapshot.Models[key] = model.DisplayNwcFileName ?? "";
                }
            }

            return map;
        }

        private static int CountModels(FbJsonRoot root)
        {
            if (root == null || root.ExportDatas == null) return 0;
            return root.ExportDatas.Where(j => j != null && j.Models != null).Sum(j => j.Models.Count);
        }

        private static string DescribeObject(ObjectSnapshot snapshot)
            => $"{snapshot.Name} — {ModelsText(snapshot.Models.Count)}";

        private static string GetModelName(ObjectSnapshot snapshot, string key)
        {
            string name;
            return snapshot.Models.TryGetValue(key, out name) && !string.IsNullOrWhiteSpace(name)
                ? name
                : key;
        }

        /// <summary>«1 модель», «2 модели», «5 моделей».</summary>
        public static string ModelsText(int count)
        {
            int mod100 = count % 100;
            int mod10 = count % 10;

            string word;
            if (mod100 >= 11 && mod100 <= 14) word = "моделей";
            else if (mod10 == 1) word = "модель";
            else if (mod10 >= 2 && mod10 <= 4) word = "модели";
            else word = "моделей";

            return $"{count} {word}";
        }

        /// <summary>Короткая сводка для сообщения пользователю.</summary>
        public static string Describe(FbJsonRoot root)
        {
            if (root == null || root.ExportDatas.Count == 0) return "Объектов нет.";

            int models = root.ExportDatas.Sum(j => j.Models.Count);

            var sb = new StringBuilder();
            sb.AppendLine($"Объектов: {root.ExportDatas.Count}, моделей: {models}");
            sb.AppendLine();

            foreach (var job in root.ExportDatas.OrderByDescending(j => j.Models.Count).ThenBy(j => j.Name))
            {
                sb.AppendLine($"  • {job.Name} — моделей {job.Models.Count}");
            }

            return sb.ToString().TrimEnd();
        }
    }
}
