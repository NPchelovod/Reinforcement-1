using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Reinforcement
{
    /// <summary>Итоговый профиль пользователя — то, по чему строятся номинации.</summary>
    public sealed class UserActivityProfile
    {
        public string UserName { get; set; }

        // ===== объём =====
        public long Ops { get; set; }
        public int Days { get; set; }
        /// <summary>Заходов в проекты (документ-день).</summary>
        public int Docs { get; set; }
        /// <summary>Разных файлов (проектов) за период.</summary>
        public int DistinctDocs { get; set; }
        public int Sessions { get; set; }
        public int EmptySessions { get; set; }
        public int ViewVisits { get; set; }
        public int Views { get; set; }
        public int ActiveHours { get; set; }

        public double WorkSeconds { get; set; }
        public double ProstoiSeconds { get; set; }
        public long Saves { get; set; }
        public long Syncs { get; set; }
        public int MaxWarnings { get; set; }

        // ===== точные изменения модели (есть только в новых файлах) =====
        public long ElementAdded { get; set; }
        public long ElementDeleted { get; set; }
        public long ElementModified { get; set; }
        public bool HasElementCounters { get; set; }

        /// <summary>Действия по классам; индекс — (int)EStatActivity.</summary>
        public readonly int[] Activity = new int[11];
        /// <summary>Действия по часам суток.</summary>
        public readonly int[] HourOps = new int[24];

        // ===== производные =====
        public int Create { get { return Activity[(int)EStatActivity.Create]; } }
        public int Copy { get { return Activity[(int)EStatActivity.Copy]; } }
        public int Delete { get { return Activity[(int)EStatActivity.Delete]; } }
        public int Dimension { get { return Activity[(int)EStatActivity.Dimension]; } }
        public int Annotate { get { return Activity[(int)EStatActivity.Annotate]; } }

        public int ProfileTotal
        {
            get
            {
                int sum = 0;
                for (int i = 0; i < Activity.Length; i++)
                {
                    if (StatTaxonomy.IsProfiled((EStatActivity)i)) sum += Activity[i];
                }
                return sum;
            }
        }

        public double Share(EStatActivity a)
        {
            int total = ProfileTotal;
            return total <= 0 ? 0 : (double)Activity[(int)a] / total;
        }

        public double AnnotateShare
        {
            get { return Share(EStatActivity.Annotate) + Share(EStatActivity.Dimension); }
        }

        /// <summary>
        /// Сколько «создано» по мнению счётчика: точные элементы, если они есть,
        /// иначе — число транзакций-созданий (старые файлы).
        /// </summary>
        public long CreateValue { get { return HasElementCounters ? ElementAdded : Create; } }
        public long CopyValue { get { return Copy; } }
        public long DeleteValue { get { return HasElementCounters ? ElementDeleted : Delete; } }
        public bool CreateIsPrecise { get { return HasElementCounters; } }

        public double OpsPerActiveHour
        {
            get { return ActiveHours <= 0 ? 0 : (double)Ops / ActiveHours; }
        }

        public double OpsPerDay
        {
            get { return Days <= 0 ? 0 : (double)Ops / Days; }
        }

        public double ActiveHoursPerDay
        {
            get { return Days <= 0 ? 0 : (double)ActiveHours / Days; }
        }

        public double SwitchesPer100Ops
        {
            get { return Ops <= 0 ? 0 : 100.0 * ViewVisits / Ops; }
        }

        public double OpsPerSwitch
        {
            get { return ViewVisits <= 0 ? 0 : (double)Ops / ViewVisits; }
        }

        public double EmptySessionShare
        {
            get { return Sessions <= 0 ? 0 : (double)EmptySessions / Sessions; }
        }

        public double SyncPerDay
        {
            get { return Days <= 0 ? 0 : (double)(Syncs + Saves / 4) / Days; }
        }

        /// <summary>Есть ли в файле счётчики сеансов (появляются только с новой версии плагина).</summary>
        public bool HasSessionStats { get { return Sessions > 0; } }

        /// <summary>
        /// Балл «наблюдателя»: 0 — работает плотно, 100 — заходит и почти ничего не делает.
        /// Если сеансы ещё не считались (старые файлы), используется грубая оценка
        /// по плотности действий в час присутствия.
        /// </summary>
        public double ObserverScore
        {
            get
            {
                if (Sessions > 0) return EmptySessionShare * 100.0;

                double perHour = OpsPerActiveHour;
                if (perHour <= 0) return 0;
                return 100.0 * (1.0 - Math.Min(1.0, perHour / 250.0));
            }
        }

        public double NightShare
        {
            get
            {
                int total = HourOps.Sum();
                if (total <= 0) return 0;
                int night = 0;
                for (int h = 22; h < 24; h++) night += HourOps[h];
                for (int h = 0; h < 6; h++) night += HourOps[h];
                return (double)night / total;
            }
        }

        /// <summary>Три самых «сильных» класса в профиле — для текстового объяснения.</summary>
        public string TopActivities(int take = 2)
        {
            var list = new List<KeyValuePair<EStatActivity, double>>();
            for (int i = 0; i < Activity.Length; i++)
            {
                var a = (EStatActivity)i;
                if (!StatTaxonomy.IsProfiled(a)) continue;
                double share = Share(a);
                if (share <= 0) continue;
                list.Add(new KeyValuePair<EStatActivity, double>(a, share));
            }
            list.Sort((x, y) => y.Value.CompareTo(x.Value));
            var sb = new StringBuilder();
            for (int i = 0; i < list.Count && i < take; i++)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(StatTaxonomy.Title(list[i].Key)).Append(' ')
                  .Append((list[i].Value * 100).ToString("0")).Append('%');
            }
            return sb.ToString();
        }
    }

    public enum ENomination
    {
        Creator = 0,
        Copier = 1,
        Deleter = 2,
        Scattered = 3,
        Observer = 4,
        Annotator = 5,
        Synchronizer = 6,
        Marathoner = 7,
        Traveler = 8,
        NightOwl = 9
    }

    public sealed class NominationPlace
    {
        public string UserName { get; set; }
        public double Value { get; set; }
        /// <summary>Во сколько раз больше медианы (для «наоборот»-номинаций не считается).</summary>
        public double RatioToMedian { get; set; }
        public double ZScore { get; set; }
        public string Reason { get; set; }
    }

    public sealed class NominationResult
    {
        public ENomination Kind { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public string Unit { get; set; }
        public double Median { get; set; }
        public bool HigherIsBetter { get; set; }
        public List<NominationPlace> Places { get; set; } = new List<NominationPlace>();
        public string Note { get; set; }
    }

    /// <summary>
    /// Номинации по статистике плагина: кто больше всех создаёт, копирует, удаляет,
    /// кто «рассеянно» скачет по видам, а кто заходит в проект и почти ничего не делает.
    ///
    /// Методика:
    ///  • сравниваем не «сырые» числа, а отклонение от медианы по популяции
    ///    (медиана и MAD устойчивы к выбросам);
    ///  • у каждой номинации есть порог экспозиции (MinOps/MinDays), иначе
    ///    победителем станет тот, кто один раз зашёл и нажал одну кнопку;
    ///  • для скорости/доли используем показатели, не зависящие от объёма
    ///    (на 100 действий, на час присутствия).
    /// </summary>
    public static class StatNominations
    {
        public const int MinOps = 2000;
        public const int MinDays = 10;

        // ============================================================================
        //  ПОСТРОЕНИЕ ПРОФИЛЕЙ
        // ============================================================================

        public static List<UserActivityProfile> BuildProfiles(IEnumerable<StatElement> stats,
            DateTime? from = null, DateTime? to = null)
        {
            var result = new List<UserActivityProfile>();
            if (stats == null) return result;

            // Один пользователь может иметь несколько файлов (User_MACHINE1.json, User_CALC.json),
            // поэтому сначала группируем, а потом считаем.
            var groups = new Dictionary<string, List<StatElement>>(StringComparer.OrdinalIgnoreCase);
            foreach (StatElement element in stats)
            {
                if (element == null) continue;
                string name = string.IsNullOrEmpty(element.UserName) ? "?" : element.UserName;
                List<StatElement> list;
                if (!groups.TryGetValue(name, out list))
                {
                    list = new List<StatElement>();
                    groups[name] = list;
                }
                list.Add(element);
            }

            foreach (var group in groups)
            {
                var profile = new UserActivityProfile { UserName = group.Key };
                var hoursByDay = new Dictionary<DateTime, HashSet<int>>();
                var views = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var docs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (StatElement element in group.Value)
                {
                    foreach (var dayKv in element.DictDateDocStats)
                    {
                        DateTime day = dayKv.Key.Date;
                        if (from.HasValue && day < from.Value.Date) continue;
                        if (to.HasValue && day > to.Value.Date) continue;

                        foreach (var docKv in dayKv.Value)
                        {
                            DocStats ds = docKv.Value;
                            if (ds == null || ds.TotalOps <= 0) continue;

                            HashSet<int> dayHours;
                            if (!hoursByDay.TryGetValue(day, out dayHours))
                            {
                                dayHours = new HashSet<int>();
                                hoursByDay[day] = dayHours;
                            }

                            docs.Add(docKv.Key);
                            profile.Docs++;   // заходов в проект (документ-день)
                            profile.Ops += ds.TotalOps;

                            profile.Sessions += ds.SessionCount;
                            profile.EmptySessions += ds.EmptySessionCount;
                            profile.WorkSeconds += ds.TotalWorkSeconds;
                            profile.ProstoiSeconds += ds.TotalProstoiSeconds;
                            profile.Saves += ds.SaveCount;
                            profile.Syncs += ds.SyncCount;
                            if (ds.Warnings > profile.MaxWarnings) profile.MaxWarnings = ds.Warnings;

                            profile.ElementAdded += ds.ElementAdded;
                            profile.ElementDeleted += ds.ElementDeleted;
                            profile.ElementModified += ds.ElementModified;

                            if (ds.ActivityHits != null && ds.ActivityHits.Count > 0)
                            {
                                foreach (var act in ds.ActivityHits)
                                {
                                    var a = DocStats.ParseActivity(act.Key);
                                    profile.Activity[(int)a] += act.Value;
                                }
                            }
                            else if (ds.CommandHits != null)
                            {
                                // старые файлы: считаем классы «на лету»
                                foreach (var cmd in ds.CommandHits)
                                {
                                    var a = StatTaxonomy.Classify(cmd.Key);
                                    profile.Activity[(int)a] += cmd.Value;
                                }
                            }

                            if (ds.CommandHitsHours != null)
                            {
                                foreach (var hourKv in ds.CommandHitsHours)
                                {
                                    int hour = hourKv.Key;
                                    if (hour < 0 || hour > 23) continue;
                                    dayHours.Add(hour);
                                    profile.HourOps[hour] += hourKv.Value.cliks;
                                }
                            }

                            if (ds.ActiveViews != null)
                            {
                                foreach (var viewKv in ds.ActiveViews)
                                {
                                    views.Add(viewKv.Key);
                                    profile.ViewVisits += viewKv.Value.CountActiveView;
                                }
                            }
                        }
                    }
                }

                profile.Days = hoursByDay.Count;
                profile.ActiveHours = hoursByDay.Values.Sum(h => h.Count);
                profile.Views = views.Count;
                profile.DistinctDocs = docs.Count;
                profile.HasElementCounters = profile.ElementAdded > 0 || profile.ElementDeleted > 0;

                if (profile.Ops <= 0) continue;
                result.Add(profile);
            }

            result.Sort((a, b) => b.Ops.CompareTo(a.Ops));
            return result;
        }

        // ============================================================================
        //  СТАТИСТИКА ПОПУЛЯЦИИ
        // ============================================================================

        private static double Median(IEnumerable<double> values)
        {
            var arr = values.Where(v => !double.IsNaN(v)).OrderBy(v => v).ToArray();
            if (arr.Length == 0) return 0;
            int mid = arr.Length / 2;
            return arr.Length % 2 == 1 ? arr[mid] : (arr[mid - 1] + arr[mid]) / 2.0;
        }

        private static double Median(IEnumerable<int> values)
        {
            return Median(values.Select(v => (double)v));
        }

        /// <summary>Стандартизованное отклонение (медиана/MAD).</summary>
        private static double ZScore(List<double> population, double value)
        {
            if (population.Count < 3) return 0;
            double med = Median(population);
            var dev = population.Select(v => Math.Abs(v - med)).ToList();
            double mad = Median(dev);
            if (mad < 1e-9) mad = 1e-9;
            return (value - med) / (1.4826 * mad);
        }

        // ============================================================================
        //  НОМИНАЦИИ
        // ============================================================================

        public static List<NominationResult> Build(IList<UserActivityProfile> all)
        {
            var result = new List<NominationResult>();
            if (all == null || all.Count < 3) return result;

            // «база» — те, у кого хватает данных для сравнения
            var basePool = all.Where(p => p.Ops >= MinOps && p.Days >= MinDays).ToList();
            if (basePool.Count < 3) basePool = all.ToList();

            AddNomination(result, basePool, ENomination.Creator, "Создатель",
                "Больше всех создаёт новых элементов",
                "элементов", p => (double)p.CreateValue, p => p.CreateValue > 0,
                p => p.CreateIsPrecise
                    ? string.Format("создано {0:N0} элементов, {1:N0} действий, профиль: {2}",
                        p.ElementAdded, p.Ops, p.TopActivities())
                    : string.Format("{0:N0} транзакций-созданий (точных счётчиков элементов в файле ещё нет), профиль: {1}",
                        p.Create, p.TopActivities()));

            AddNomination(result, basePool, ENomination.Copier, "Копирователь",
                "Больше всех копирует: «Копировать», симметрия, массив, копирование вида/листа",
                "копирующих действий", p => p.CopyValue, p => p.Copy > 0,
                p => string.Format("копирований {0:N0} ({1:0.0}% действий), {2}",
                    p.Copy, p.Share(EStatActivity.Copy) * 100, p.TopActivities()));

            AddNomination(result, basePool, ENomination.Deleter, "Разрушитель",
                "Больше всех удаляет",
                "удалённых элементов", p => (double)p.DeleteValue, p => p.DeleteValue > 0,
                p => p.CreateIsPrecise
                    ? string.Format("удалено {0:N0} элементов, {1:N0} действий", p.ElementDeleted, p.Ops)
                    : string.Format("{0:N0} удаляющих транзакций ({1:0.0}% действий)",
                        p.Delete, p.Share(EStatActivity.Delete) * 100));

            AddNomination(result, basePool, ENomination.Scattered, "Рассеянный",
                "Чаще всех переключается между видами и мало задерживается на каждом",
                "переключений на 100 действий", p => p.SwitchesPer100Ops, p => p.ViewVisits > 0,
                p => string.Format("{0:N0} заходов на виды, {1:0.0} на 100 действий; "
                    + "{2:0.0} действий на заход, {3:0.0} ч присутствия/день",
                    p.ViewVisits, p.SwitchesPer100Ops, p.OpsPerSwitch, p.ActiveHoursPerDay));

            AddNomination(result, basePool, ENomination.Observer, "Наблюдатель",
                "Заходит в проекты, но почти ничего не делает: доля заходов, где сделано меньше 10 действий "
                + "(для файлов без счётчиков сеансов — оценка по плотности действий в час)",
                "балл «наблюдателя», 0–100", p => p.ObserverScore,
                p => p.HasSessionStats
                    ? (p.Sessions >= 20 && p.EmptySessions > 0)
                    : (p.Docs >= 20 && p.Ops > 0),
                p => p.HasSessionStats
                    ? string.Format("{0:N0} заходов в проекты, из них {1:N0} пустых ({2:0}%); "
                        + "{3:0} действий за заход в среднем",
                        p.Sessions, p.EmptySessions, p.EmptySessionShare * 100,
                        p.Sessions > 0 ? (double)p.Ops / p.Sessions : 0)
                    : string.Format("сеансы ещё не считались: {0:N0} заходов в проекты, "
                        + "{1:0} действий в час присутствия",
                        p.Docs, p.OpsPerActiveHour));

            AddNomination(result, basePool, ENomination.Annotator, "Оформитель",
                "Больше всех сил тратит на размеры, марки, выноски и спецификации",
                "% действий на оформление", p => p.AnnotateShare * 100, p => p.AnnotateShare > 0,
                p => string.Format("размеры {0:0.0}% + марки/оформление {1:0.0}% действий",
                    p.Share(EStatActivity.Dimension) * 100, p.Share(EStatActivity.Annotate) * 100));

            AddNomination(result, basePool, ENomination.Synchronizer, "Синхронизатор",
                "Чаще всех сохраняется и синхронизируется с центральной моделью",
                "синхронизаций/сохранений в день", p => p.SyncPerDay, p => p.Syncs + p.Saves > 0,
                p => string.Format("{0:N0} синхронизаций + {1:N0} сохранений за {2} дн.",
                    p.Syncs, p.Saves, p.Days));

            AddNomination(result, basePool, ENomination.Marathoner, "Марафонец",
                "Больше всех часов присутствия в Revit",
                "часов присутствия", p => p.ActiveHours, p => p.ActiveHours > 0,
                p => string.Format("{0:N0} ч за {1} дн. ({2:0.0} ч/день), {3:N0} действий",
                    p.ActiveHours, p.Days, p.ActiveHoursPerDay, p.Ops));

            AddNomination(result, basePool, ENomination.Traveler, "Путешественник",
                "Больше всех разных проектов (файлов) в статистике",
                "разных файлов", p => p.DistinctDocs, p => p.DistinctDocs > 0,
                p => string.Format("{0} разных файлов, {1} заходов в проекты, {2} разных видов",
                    p.DistinctDocs, p.Docs, p.Views));

            AddNomination(result, basePool, ENomination.NightOwl, "Ночной сторож",
                "Наибольшая доля действий ночью (22:00–06:00)",
                "% действий ночью", p => p.NightShare * 100, p => p.NightShare > 0.02,
                p => string.Format("{0:0.0}% действий ночью при {1:N0} действиях всего",
                    p.NightShare * 100, p.Ops));

            return result;
        }

        private delegate double MetricSelector(UserActivityProfile p);
        private delegate bool PoolFilter(UserActivityProfile p);
        private delegate string ReasonSelector(UserActivityProfile p);

        private static void AddNomination(List<NominationResult> sink, List<UserActivityProfile> pool,
            ENomination kind, string title, string description, string unit,
            MetricSelector metric, PoolFilter filter, ReasonSelector reason)
        {
            var candidates = pool.Where(p => filter(p)).ToList();
            if (candidates.Count == 0) return;

            var population = pool.Select(p => metric(p)).ToList();
            double median = Median(population);

            candidates.Sort((a, b) => metric(b).CompareTo(metric(a)));

            var nom = new NominationResult
            {
                Kind = kind,
                Title = title,
                Description = description,
                Unit = unit,
                Median = median,
                HigherIsBetter = true,
            };

            int take = Math.Min(5, candidates.Count);
            for (int i = 0; i < take; i++)
            {
                var p = candidates[i];
                double value = metric(p);
                nom.Places.Add(new NominationPlace
                {
                    UserName = p.UserName,
                    Value = value,
                    RatioToMedian = median > 0 ? value / median : 0,
                    ZScore = Math.Round(ZScore(population, value), 2),
                    Reason = reason(p),
                });
            }
            sink.Add(nom);
        }

        // ============================================================================
        //  ОТЧЁТ
        // ============================================================================

        public static string ToText(IList<NominationResult> nominations)
        {
            var sb = new StringBuilder();
            if (nominations == null || nominations.Count == 0)
                return "Нет данных для номинаций (нужно минимум 3 пользователя).";

            sb.AppendLine("НОМИНАЦИИ ПО СТАТИСТИКЕ ПЛАГИНА");
            sb.AppendLine(new string('=', 60));

            foreach (var nom in nominations)
            {
                sb.AppendLine();
                sb.AppendLine(string.Format("«{0}» — {1}", nom.Title, nom.Description));
                if (nom.Median > 0)
                    sb.AppendLine(string.Format("   медиана по популяции: {0:0.##} {1}", nom.Median, nom.Unit));

                for (int i = 0; i < nom.Places.Count; i++)
                {
                    var place = nom.Places[i];
                    string ratio = place.RatioToMedian > 0
                        ? string.Format(" ×{0:0.0}", place.RatioToMedian)
                        : string.Empty;
                    sb.AppendLine(string.Format("   {0}. {1,-18} {2,12:0.##}{3}",
                        i + 1, place.UserName, place.Value, ratio));
                    if (!string.IsNullOrEmpty(place.Reason))
                        sb.AppendLine("      " + place.Reason);
                }
            }
            return sb.ToString();
        }
    }
}
