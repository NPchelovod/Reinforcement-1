using Autodesk.Revit.UI;
using System;
using System.IO;
using System.Linq;

namespace Reinforcement
{
    public static class UpdaterCheck
    {
        //Кэшированный результат для доступа
        public static CheckResult NewVersionData = new CheckResult();
        public static void GetResult(bool forceShow = false, CheckResult? checkedUpdate = null)
        {
            if (existShow) return;//уже быд
            if (!UpdaterPlagina.UpdaterIsStart) return;
            if (App.OnGroupCurrent.InGroop) return;
            
            CheckAndNotify(checkedUpdate, forceShow);
        }

        // Cooldown — не показывать диалог чаще, чем раз в 2 часа
        private static DateTime _lastNotifiedTime = DateTime.MinValue;
        private static readonly TimeSpan NotifyCooldown = TimeSpan.FromHours(3);

        public struct CheckResult
        {
            public DateTime CurrentDateUtc;
            public DateTime NewestSourceDateUtc;
            public DateTime CurrentDateLocal => CurrentDateUtc == DateTime.MinValue ? DateTime.MinValue : CurrentDateUtc.ToLocalTime();
            public DateTime NewestSourceDateLocal => NewestSourceDateUtc == DateTime.MinValue ? DateTime.MinValue : NewestSourceDateUtc.ToLocalTime();
            public string SourceRoot;
            public string NewestSourcePath;
            public bool FromAdminFolder;// обновление из папки админа??
            public bool HasUpdate =>
                CurrentDateUtc != DateTime.MinValue && NewestSourceDateUtc > CurrentDateUtc;
        }

        /// <summary>Только сравнение дат. Без UI.</summary>
        public static CheckResult CheckForUpdates()
        {
            if (!App_Folders.isInitialize)
                App_Folders.Initializator();

            string root = App_Folders.ResolveUpdateRoot(App_Folders.CorporateUpdateRoot,
                App_Folders.AlternativeUpdateRoot, App_Folders.UserIsAvtor);
            var r = new CheckResult
            {
                SourceRoot = root,
                CurrentDateUtc = App_Folders.GetPluginDllTimeUtc(App_Folders.TargetPluginDir),
                FromAdminFolder=false,
                NewestSourcePath = null
            };

            TryEvaluateSource(App_Folders.GetPluginSourceDirectory(root, isAdmin: false), ref r, false);

            if (App_Folders.UserIsAvtor)
            {
                TryEvaluateSource(App_Folders.GetPluginSourceDirectory(root, isAdmin: true), ref r, true);

            }

            NewVersionData = r;

            return r;
        }

        private static void TryEvaluateSource(string sourceDir, ref CheckResult r, bool fromAdminFolder)
        {
            try
            {
                DateTime d = App_Folders.GetPluginDllTimeUtc(sourceDir);
                if (d == DateTime.MinValue) return;
                if (d > r.NewestSourceDateUtc || (fromAdminFolder && d == r.NewestSourceDateUtc))
                {
                    r.NewestSourceDateUtc = d;
                    r.NewestSourcePath = sourceDir;
                    r.FromAdminFolder = fromAdminFolder;
                }
            }
            catch (Exception ex) { AppErrors.LogError(ex); }
        }

        /// <summary>
        /// Сравнить и при наличии обновления показать диалог.
        /// forceShow = true — показать даже если cooldown не истёк (для ручной кнопки).
        /// </summary>
        private static bool CheckAndNotify(CheckResult? checkedUpdate, bool forceShow)
        {
            try
            {
                var r = checkedUpdate ?? CheckForUpdates();
                if (!r.HasUpdate) return false;

                if (!forceShow && (DateTime.Now - _lastNotifiedTime) < NotifyCooldown)
                    return false;

                if(!forceShow && _lastNotifiedTime ==DateTime.MinValue)
                {
                    _lastNotifiedTime = DateTime.Now;
                    return false;
                }

                _lastNotifiedTime = DateTime.Now;
                ShowUpdateDialog(r);
                return true;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                return false;
            }
        }
        
        private static bool existShow = false;
        private static void ShowUpdateDialog(CheckResult r)
        {
            string textNewVersion = App_History.GetUpdate(r);
            //existShow= true;
            var td = new TaskDialog("Обновление плагина");
            td.MainInstruction = "Доступно свежее обновление плагина";
            td.MainContent =
                $"Есть свежее обновление от {r.NewestSourceDateLocal:yyyy-MM-dd HH:mm},\n" +
                $"в то время как ваш плагин от {r.CurrentDateLocal:yyyy-MM-dd HH:mm}.\n\n" +
                textNewVersion + "\n\n" +
                "Закройте Revit для автоматического обновления. (на 30 сек.)";

            // ===== Кнопка автозакрытия Revit временно отключена =====
            //td.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,
            //    "Закрыть Revit сейчас",
            //    "При следующем запуске плагин обновится автоматически");

            // Единственная кнопка — теперь "Ок"
            td.AddCommandLink(TaskDialogCommandLinkId.CommandLink2,
                "Ок",
                "Закрыть окно");
            td.CommonButtons = TaskDialogCommonButtons.None;
            td.DefaultButton = TaskDialogResult.CommandLink2;

            var res = td.Show();

            // ===== Логика закрытия Revit временно отключена =====
            //if (res == TaskDialogResult.CommandLink1)
            //{
            //    try
            //    {
            //        if (!UpdaterPlagina.UpdaterIsStart)
            //            UpdaterPlagina.StartUpdateENS();
            //    }
            //    catch (Exception ex) { AppErrors.LogError(ex); }
            //
            //    try
            //    {
            //        var uiApp = RevitAPI.UiDocument?.Application;
            //        if (uiApp != null)
            //        {
            //            var cmdId = RevitCommandId.LookupPostableCommandId(PostableCommand.ExitRevit);
            //            if (cmdId != null) uiApp.PostCommand(cmdId);
            //        }
            //    }
            //    catch (Exception ex) { AppErrors.LogError(ex); }
            //}
        }
    }
}
