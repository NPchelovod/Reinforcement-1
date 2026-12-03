using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Autodesk.Revit.UI;
using System.Text.Json;
using Autodesk.Revit.DB;
namespace Reinforcement
{
    public partial class StatLoad
    {
        public List<StatElement> LookUsersList { get; set; } = new List<StatElement>();
        public bool ServerOnly { get; set; } = true;
        public int DaysBack { get; set; } = 100;
        public int DaysFreshBack { get; set; } = 0;
        //public StatLoad(string folderPath = null) 
        //{
        //    //загрузка файлов статистики всех пользователей
        //    LoadFiles(folderPath);
        //    GetFilesProgress();
        //    GetStatistics();
        //}
        public StatLoad(bool serverOnly = true, int daysBack = 100, int daysFreshBack = 0, string folderPath = null)
        {
            ServerOnly = serverOnly;
            DaysBack = daysBack;
            DaysFreshBack = daysFreshBack;

            LoadFiles(folderPath);
            GetFilesProgress();
            GetStatistics();
            BuildAnalytics();
        }

        /// <summary>Профили пользователей (сводные метрики) — по ним строятся номинации.</summary>
        public List<UserActivityProfile> Profiles { get; private set; } = new List<UserActivityProfile>();
        /// <summary>Готовые номинации («создатель», «копирователь», «рассеянный» …).</summary>
        public List<NominationResult> Nominations { get; private set; } = new List<NominationResult>();

        /// <summary>
        /// Считает профили и номинации по уже загруженным файлам.
        /// Отдельный метод: окно может пересчитать, не перечитывая диск.
        /// </summary>
        public void BuildAnalytics()
        {
            DateTime? from = null;
            DateTime? to = null;
            if (DaysBack > 0)
                from = DateTimeNow.AddDays(-DaysBack);
            if (DaysFreshBack > 0)
                to = DateTimeNow.AddDays(-DaysFreshBack);

            Profiles = StatNominations.BuildProfiles(LookUsersList, from, to);
            Nominations = StatNominations.Build(Profiles);
        }

        /// <summary>Текстовый отчёт по номинациям — то, что видно в окне статистики.</summary>
        public string GetNominationsReport()
        {
            if (Nominations == null || Nominations.Count == 0)
                return "Нет данных для номинаций.";
            return StatNominations.ToText(Nominations);
        }
        public string FolderPathStatistics;

        /// <summary>Сколько JSON-файлов реально прочитано (для статуса в окне).</summary>
        public int LoadedFilesCount { get; private set; }
        /// <summary>Сколько файлов не удалось прочитать / они пустые.</summary>
        public int SkippedFilesCount { get; private set; }
        /// <summary>Последняя причина пропуска файла — чтобы было видно, почему данных нет.</summary>
        public string LastLoadError { get; private set; }
        /// <summary>Есть ли что показывать.</summary>
        public bool HasData
        {
            get { return LookUsersList != null && LookUsersList.Count > 0 && DictFileDataLook != null && DictFileDataLook.Count > 0; }
        }

        public bool LoadFiles(string folderPath = null)
        {
            LookUsersList = new List<StatElement>();
            LoadedFilesCount = 0;
            SkippedFilesCount = 0;
            LastLoadError = null;
            FolderPathStatistics = null;

            // Явно заданная папка (например, из теста или с другого диска).
            if (!string.IsNullOrEmpty(folderPath))
            {
                LoadFromFolder(folderPath);
                return LookUsersList.Count > 0;
            }

            // Основная папка — сетевая (Y:). Если диск недоступен,
            // статистика копится в локальной временной папке.
            string primary = App_Folders.FolderStatistics;
            string temp = App_Folders.FolderStatisticsTemp;

            string primaryError = null;
            if (!string.IsNullOrEmpty(primary))
            {
                LoadFromFolder(primary);
                if (LookUsersList.Count > 0) return true;
                primaryError = LastLoadError;
            }

            if (!string.IsNullOrEmpty(temp) &&
                !string.Equals(temp.TrimEnd('\\'), (primary ?? string.Empty).TrimEnd('\\'),
                               StringComparison.OrdinalIgnoreCase))
            {
                LoadFromFolder(temp);
                if (LookUsersList.Count > 0)
                {
                    LastLoadError = null;
                    return true;
                }
            }

            LastLoadError = primaryError
                ?? "Нет пригодных файлов статистики ни в основной папке, ни во временной.";
            return false;
        }

        /// <summary>Читает все *.json из одной папки; ошибки не пробрасывает.</summary>
        private void LoadFromFolder(string folderPath)
        {
            if (string.IsNullOrEmpty(folderPath)) return;

            if (!Directory.Exists(folderPath))
            {
                LastLoadError = "Папка статистики недоступна: " + folderPath;
                return;
            }

            int loadedHere = 0;
            var options = RevitAPI.Options;

            // Перечисление папки тоже может упасть (нет прав, отключился диск) —
            // окно не должно падать из-за этого.
            List<string> files;
            try
            {
                files = Directory.EnumerateFiles(folderPath, "*.json", SearchOption.TopDirectoryOnly).ToList();
            }
            catch (Exception ex)
            {
                LastLoadError = "Не удалось прочитать папку " + folderPath + ": " + ex.Message;
                return;
            }

            foreach (var file in files)
            {
                try
                {
                    string json = File.ReadAllText(file);
                    if (string.IsNullOrWhiteSpace(json))
                    {
                        SkippedFilesCount++;
                        LastLoadError = "Пустой файл: " + Path.GetFileName(file);
                        continue;
                    }

                    var data = JsonSerializer.Deserialize<StatElement>(json, options);

                    // Файлы старого формата (без DictDateDocStats) и «пустышки» не считаем
                    // пользователями: иначе в списке появляются люди с нулём действий.
                    if (data == null || data.DictDateDocStats == null || data.DictDateDocStats.Count == 0)
                    {
                        SkippedFilesCount++;
                        LastLoadError = "Нет данных DictDateDocStats: " + Path.GetFileName(file);
                        continue;
                    }

                    if (string.IsNullOrEmpty(data.UserName))
                    {
                        string name = Path.GetFileNameWithoutExtension(file);
                        int idx = name.IndexOf('_');
                        data.UserName = idx > 0 ? name.Substring(0, idx) : name;
                    }

                    LookUsersList.Add(data);
                    LoadedFilesCount++;
                    loadedHere++;
                }
                catch (Exception ex)
                {
                    // битый файл — пропускаем, не роняем всю операцию
                    SkippedFilesCount++;
                    LastLoadError = Path.GetFileName(file) + ": " + ex.GetType().Name + " — " + ex.Message;
                }
            }

            if (loadedHere > 0) FolderPathStatistics = folderPath;
        }

        private static string PrefixServer = "RSN";

        public DateTime DateTimeNow = DateTime.Now;
        public void GetFilesProgress()
        {
            DictFileDataLook = new Dictionary<string, FileDataLook>();
            int anuser = 0;
            foreach (var lj in LookUsersList)
            {
                if (lj == null || lj.DictDateDocStats == null) continue;

                string userName = lj.UserName;
                if (string.IsNullOrEmpty(userName))
                {
                    userName = "Unidentified" + anuser; anuser++;
                }
                //мы должны собрать статистику
                foreach (var fileDatas in lj.DictDateDocStats)
                {
                    if (fileDatas.Value == null) continue;
                    //DateTime dateTime = fileDatas.Key;
                    DateTime dateTime = fileDatas.Key.Date; // ← приводим к дате без времени и Kind-зависимости
                    double dayPast = (DateTimeNow - dateTime).TotalDays;
                    if (dayPast > DaysBack || DaysFreshBack > 0.1 && DaysFreshBack > dayPast)
                    {
                        continue;
                    }

                    foreach (var fileData in fileDatas.Value)
                    {
                        if (fileData.Value == null) continue;
                        string folderProject = fileData.Key;

                        if (ServerOnly && !folderProject.StartsWith(PrefixServer))
                        {
                            continue;
                        }
                        int useInt = fileData.Value.TotalOps;

                        if (!DictFileDataLook.TryGetValue(folderProject, out var data))
                        {
                            data = new FileDataLook(folderProject);
                            DictFileDataLook[folderProject] = data;

                        }
                        data.AddData(userName, dateTime, useInt);

                    }
                }
            }

        }


        public Dictionary<string, FileDataLook> DictFileDataLook = new Dictionary<string, FileDataLook>();

        public void GetStatistics()
        {
            if (string.IsNullOrEmpty(FolderPathStatistics))
            {
                return;
            }

            //иначе тут собираем статистику с одной стороны по проектам, с другой - по пользователям
            // (сводные профили и номинации считаются в BuildAnalytics)
        }

    }

    public class FileDataLook
    {
        public string FolderProject;
        public string FileName;
        //даты когда пользователи пользовались проектом
        public Dictionary<DateTime, int> DatesProjectCountUsers = new Dictionary<DateTime, int>();
        public Dictionary<DateTime, int> DatesProjectCountClick = new Dictionary<DateTime, int>();

        //даты и пользователи которые пользовались проектом
        public Dictionary<DateTime, HashSet<string>> DatesUsers = new Dictionary<DateTime, HashSet<string>>();

        public HashSet<string> UserNames = new HashSet<string>();

        public FileDataLook(string folderProject)
        {
            FolderProject = folderProject;
            FileName = Path.GetFileNameWithoutExtension(FolderProject);//Path.GetFileName(FolderProject);
        }

        public void AddData(string userName, DateTime dateTime, int useInt)
        {
            DatesProjectCountUsers.TryGetValue(dateTime, out var value);
            DatesProjectCountUsers[dateTime] = value + 1;
            DatesProjectCountClick.TryGetValue(dateTime, out value);
            DatesProjectCountClick[dateTime] = value + useInt;

            UserNames.Add(userName);
            if (!DatesUsers.TryGetValue(dateTime, out var hu))
            {
                hu = new HashSet<string>();
                DatesUsers[dateTime] = hu;
            }
            hu.Add(userName);
        }
    }
}
