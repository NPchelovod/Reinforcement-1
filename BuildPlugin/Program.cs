// =====================================================================================
//  BuildPlugin — сборка MSI-установщика плагина ENS BIM для Revit.
//
//  Что делает:
//    * находит корень репозитория (папку, где лежат Reinforcement\Reinforcement.csproj
//      и BuildPlugin\BuildPlugin.csproj) независимо от того, откуда запущен exe;
//    * берёт свежую сборку плагина из Reinforcement\bin\Release или Reinforcement\bin\Debug;
//    * проверяет входные файлы (манифест .addin, Reinforcement.dll, иконку);
//    * находит инструменты WiX (candle.exe / light.exe) в NuGet-пакете WixSharp.wix.bin
//      или в установленном WiX Toolset 3.14;
//    * собирает MSI в BuildPlugin\output и проверяет, что пакет реально создан и читается.
//
//  Примеры:
//    BuildPlugin.exe
//    BuildPlugin.exe --version 26.1.1.1 --source "D:\build\Release" --wait
//
//  Ключевое требование к MSI: все строки в базе MSI должны помещаться в кодовую
//  страницу 1252 (Windows-1252). Поэтому ProductName/Manufacturer/сообщения —
//  ТОЛЬКО ASCII. Иначе light.exe завершается с ошибкой LGHT0311 и .msi не создаётся.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

using WixSharp;

// WixSharp.File конфликтует с System.IO.File — обращаемся к файловой системе явно.
using IOFile = System.IO.File;

namespace BuildPlugin
{
    internal static class Program
    {
        // ---------------------------------------------------------------------------
        //  Идентичность пакета.
        //  UpgradeCode должен оставаться неизменным, иначе старые версии не будут
        //  заменяться новыми при установке.
        // ---------------------------------------------------------------------------
        private const string UpgradeCode = "{003886B5-89F1-480E-86A2-F93C2D8B07DB}";

        // Производитель попадает в MSI-строку -> только ASCII (см. шапку файла).
        private const string ManufacturerName = "EniseyStroy";

        private const string DefaultPluginFolder = "ENSPlugin";
        private const string DefaultAddInFileName = "Reinforcement.addin";
        private const string DefaultMainDllName = "Reinforcement.dll";
        private const string DefaultRevitYear = "2024";

        private const int ExitOk = 0;
        private const int ExitBuildError = 1;
        private const int ExitUsage = 2;

        private static readonly StringBuilder BuildLog = new StringBuilder();
        private static string _buildLogPath;

        // ===========================================================================
        //  Точка входа
        // ===========================================================================

        private static int Main(string[] args)
        {
            TrySetUtf8Console();

            Options options;
            try
            {
                options = Options.Parse(args);
            }
            catch (UsageException ex)
            {
                WriteLineToConsole("Ошибка в параметрах: " + ex.Message);
                WriteLineToConsole(string.Empty);
                WriteLineToConsole(Options.HelpText);
                return ExitUsage;
            }

            if (options.ShowHelp)
            {
                WriteLineToConsole(Options.HelpText);
                return ExitOk;
            }

            int exitCode;
            try
            {
                exitCode = Build(options);
            }
            catch (BuildException ex)
            {
                WriteError(ex.Message);
                exitCode = ExitBuildError;
            }
            catch (Exception ex)
            {
                WriteError("Непредвиденная ошибка: " + ex);
                exitCode = ExitBuildError;
            }

            // Если exe запустили двойным щелчком, окно консоли иначе закроется сразу
            // и сообщение об ошибке никто не увидит.
            if (exitCode != ExitOk || options.Wait)
            {
                Pause();
            }

            return exitCode;
        }

        // ===========================================================================
        //  Сборка MSI
        // ===========================================================================

        private static int Build(Options options)
        {
            WriteLineToConsole("=== BuildPlugin: сборка MSI установщика ENS BIM ===");

            // --- 1. Корень репозитория -------------------------------------------------
            string repoRoot = FindRepoRoot();
            if (repoRoot != null)
                WriteInfo("Репозиторий: " + repoRoot);
            else
                WriteInfo("Репозиторий не найден автоматически — используются пути по умолчанию от exe.");

            // Относительные пути из параметров считаем от текущей папки процесса.
            string currentDir = Environment.CurrentDirectory;

            // --- 2. Манифест .addin ---------------------------------------------------
            string addinPath = ResolveAddInPath(options, repoRoot, currentDir);
            if (!IOFile.Exists(addinPath))
                throw new BuildException(
                    "Не найден манифест Revit: " + addinPath + Environment.NewLine +
                    "Он должен лежать в папке проекта Reinforcement.");

            string pluginFolderName;
            string mainDllName;
            ReadAddInManifest(addinPath, out pluginFolderName, out mainDllName);
            bool usePluginSubfolder = !string.IsNullOrWhiteSpace(pluginFolderName);

            // --- 3. Папка с собранным плагином ---------------------------------------
            string sourceDir = ResolveSourceDir(options, repoRoot, currentDir, mainDllName);
            WriteInfo("Файлы плагина: " + sourceDir);

            // --- 4. Версия MSI --------------------------------------------------------
            Version msiVersion = ResolveVersion(options);
            string versionText = msiVersion.ToString();
            WriteInfo("Версия MSI: " + versionText);

            // --- 5. Папка вывода ------------------------------------------------------
            string outDir = ResolveOutDir(options, repoRoot, currentDir);
            Directory.CreateDirectory(outDir);
            _buildLogPath = Path.Combine(outDir, "build.log");
            WriteInfo("Папка вывода: " + outDir);

            // --- 6. Год Revit ---------------------------------------------------------
            string revitYear = string.IsNullOrWhiteSpace(options.RevitYear)
                ? DefaultRevitYear
                : options.RevitYear.Trim();

            // --- 7. Иконка для «Программы и компоненты» ------------------------------
            string iconPath = null;
            if (!options.NoIcon)
            {
                iconPath = ResolveIconPath(options, repoRoot, currentDir);
                if (iconPath == null)
                    WriteInfo("Иконка не найдена — установщик будет без иконки в списке программ.");
            }

            // --- 8. Контроль входных файлов -------------------------------------------
            ValidateInputs(sourceDir, addinPath, mainDllName);

            // --- 9. Инструменты WiX ---------------------------------------------------
            EnsureWixTools(repoRoot);

            // Абсолютные пути в WiX-источнике: результат не зависит от того, из какой
            // папки запущен exe (относительные пути считаются от рабочей папки процесса).
            Compiler.EmitRelativePaths = false;

            // --- 10. Проект WixSharp --------------------------------------------------
            string productName = "ENS BIM plugin for Revit " + revitYear;
            string outFileName = "ENS plugin v." + versionText;

            var installDirItems = new List<WixEntity>();
            installDirItems.Add(new WixSharp.File(addinPath));

            // Files (а не DirFiles) — рекурсивно, вместе с подпапками
            // (x64/x86 с нативными библиотеками).
            var pluginFiles = new WixSharp.Files(
                Path.Combine(sourceDir, "*.*"),
                path => ShouldIncludeFile(path, options));

            if (usePluginSubfolder)
                installDirItems.Add(new Dir(pluginFolderName, pluginFiles));
            else
                installDirItems.Add(pluginFiles);

            var project = new Project
            {
                Name = productName,
                OutFileName = outFileName,
                OutDir = outDir,

                // UpgradeCode фиксирован, ProductCode — новый на каждую сборку:
                // именно так работает Major Upgrade (старая версия заменяется новой).
                GUID = new Guid(UpgradeCode),
                ProductId = Guid.NewGuid(),
                Version = msiVersion,

                UI = WUI.WixUI_ProgressOnly,

                // Плагин ставится в профиль пользователя -> повышение прав не нужно.
                InstallScope = InstallScope.perUser,
                InstallPrivileges = InstallPrivileges.limited,

                MajorUpgrade = new MajorUpgrade
                {
                    Schedule = UpgradeSchedule.afterInstallInitialize,
                    AllowDowngrades = false,
                    AllowSameVersionUpgrades = true, // пересборка в ту же минуту не блокируется
                    DowngradeErrorMessage =
                        "A newer version of [ProductName] is already installed. " +
                        "Uninstall it first."
                },

                ControlPanelInfo =
                {
                    Manufacturer = ManufacturerName,
                },

                Dirs = new Dir[]
                {
                    new InstallDir(@"%AppDataFolder%\Autodesk\Revit\Addins\" + revitYear,
                        installDirItems.ToArray())
                },
            };

            if (iconPath != null)
            {
                // WixSharp сам добавит <Icon Id="app_icon.ico" SourceFile="..."/>
                // и ARPPRODUCTICON. Сюда нужно передавать именно ПУТЬ к .ico.
                project.ControlPanelInfo.ProductIcon = iconPath;
            }

            if (options.KeepWxs)
                project.PreserveTempFiles = true;

            int expectedFiles = CountIncludedFiles(sourceDir, options);
            WriteInfo("Файлов к установке: " + expectedFiles + " (+ манифест)");

            // --- 11. Сборка MSI -------------------------------------------------------
            string generatedWxs = Path.Combine(outDir, outFileName + ".wxs");
            string msiPath;

            Action<string> previousOutput = Compiler.OutputWriteLine;
            Compiler.OutputWriteLine = line =>
            {
                LogRaw(line);
                WriteLineToConsole(line);
            };

            try
            {
                WriteInfo("Запуск candle.exe / light.exe ...");
                msiPath = Compiler.BuildMsi(project);
            }
            finally
            {
                Compiler.OutputWriteLine = previousOutput;
            }

            if (string.IsNullOrWhiteSpace(msiPath))
            {
                // WixSharp возвращает null, если candle.exe/light.exe завершились с ошибкой.
                throw new BuildException(
                    "MSI не создан: light.exe завершился с ошибкой." + Environment.NewLine +
                    "Журнал сборки: " + (_buildLogPath ?? "(не сохранён)") + Environment.NewLine +
                    BuildLogTail(8));
            }

            msiPath = Path.GetFullPath(msiPath);

            if (!IOFile.Exists(msiPath))
            {
                string hint = IOFile.Exists(generatedWxs)
                    ? "WiX-источник сгенерирован (" + generatedWxs + "), но .msi не появился. " +
                      "Обычно это ошибка light.exe — она выше в журнале."
                    : "Не сгенерирован даже WiX-источник.";
                throw new BuildException("MSI не создан: " + msiPath + Environment.NewLine + hint);
            }

            // --- 12. Проверка результата ---------------------------------------------
            VerifyMsi(msiPath);

            WriteInfo(string.Empty);
            WriteInfo("ГОТОВО.");
            WriteInfo("MSI: " + msiPath);
            WriteInfo("Размер: " + FormatSize(new FileInfo(msiPath).Length));

            WriteBuildLogFile();
            return ExitOk;
        }

        // ===========================================================================
        //  Состав пакета
        // ===========================================================================

        /// <summary>Отбирает файлы плагина, которые нужно положить в MSI.</summary>
        private static bool ShouldIncludeFile(string path, Options options)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            string fileName = Path.GetFileName(path);
            if (string.IsNullOrWhiteSpace(fileName))
                return false;

            string extension = Path.GetExtension(fileName);

            // Отладочные символы и XML-документация в установщике не нужны.
            if (!options.IncludePdb && extension.Equals(".pdb", StringComparison.OrdinalIgnoreCase))
                return false;

            if (!options.IncludeXml && extension.Equals(".xml", StringComparison.OrdinalIgnoreCase))
                return false;

            return true;
        }

        private static int CountIncludedFiles(string sourceDir, Options options)
        {
            try
            {
                return Directory
                    .GetFiles(sourceDir, "*.*", SearchOption.AllDirectories)
                    .Count(path => ShouldIncludeFile(path, options));
            }
            catch (Exception ex)
            {
                throw new BuildException("Не удалось прочитать папку плагина " + sourceDir + ": " + ex.Message);
            }
        }

        // ===========================================================================
        //  Поиск и проверка входных данных
        // ===========================================================================

        private static string FindRepoRoot()
        {
            var candidates = new List<string>();

            try { candidates.Add(AppDomain.CurrentDomain.BaseDirectory); } catch { }
            try { candidates.Add(Environment.CurrentDirectory); } catch { }

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string start in candidates)
            {
                string dir = SafeGetFullPath(start);
                for (int depth = 0; dir != null && depth < 8; depth++)
                {
                    if (!visited.Add(dir))
                        break;

                    string csproj = Path.Combine(dir, "Reinforcement", "Reinforcement.csproj");
                    if (IOFile.Exists(csproj) && Directory.Exists(Path.Combine(dir, "BuildPlugin")))
                        return dir;

                    dir = Path.GetDirectoryName(dir);
                }
            }

            return null;
        }

        private static string ResolveAddInPath(Options options, string repoRoot, string currentDir)
        {
            if (!string.IsNullOrWhiteSpace(options.AddInPath))
                return SafeGetFullPath(options.AddInPath, currentDir);

            if (repoRoot != null)
                return Path.Combine(repoRoot, "Reinforcement", DefaultAddInFileName);

            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, DefaultAddInFileName);
        }

        /// <summary>
        /// Папка с файлами плагина. По умолчанию Release (то, что раздаётся), если его нет — Debug.
        /// Значение --config auto выбирает самую свежую сборку из двух.
        /// </summary>
        private static string ResolveSourceDir(Options options, string repoRoot, string currentDir, string mainDllName)
        {
            if (!string.IsNullOrWhiteSpace(options.SourceDir))
            {
                string explicitDir = SafeGetFullPath(options.SourceDir, currentDir);
                if (!Directory.Exists(explicitDir))
                    throw new BuildException("Папка с файлами плагина не найдена: " + explicitDir);
                return explicitDir;
            }

            if (repoRoot == null)
                throw new BuildException(
                    "Не удалось определить корень репозитория. Запустите BuildPlugin.exe из папки проекта " +
                    "или укажите папку с собранным плагином: --source \"...\\Reinforcement\\bin\\Release\".");

            string configuration = (options.Configuration ?? string.Empty).Trim();
            bool chooseNewest = configuration.Equals("auto", StringComparison.OrdinalIgnoreCase);

            var candidates = new List<string>();
            if (!chooseNewest && configuration.Length > 0)
            {
                candidates.Add(Path.Combine(repoRoot, "Reinforcement", "bin", configuration));
            }
            else
            {
                // Release — первым: если он собран, по умолчанию ставим в MSI именно его.
                candidates.Add(Path.Combine(repoRoot, "Reinforcement", "bin", "Release"));
                candidates.Add(Path.Combine(repoRoot, "Reinforcement", "bin", "Debug"));
            }

            var existing = candidates
                .Where(dir => Directory.Exists(dir) && IOFile.Exists(Path.Combine(dir, mainDllName)))
                .ToList();

            if (existing.Count == 0)
            {
                throw new BuildException(
                    "Не найдена собранная сборка плагина (" + mainDllName + ")." + Environment.NewLine +
                    "Соберите проект Reinforcement (Release) и повторите, например:" + Environment.NewLine +
                    "  PowerShell: .\\Reinforcement\\Build.ps1" + Environment.NewLine +
                    "  или:        msbuild .\\Reinforcement\\Reinforcement.csproj /p:Configuration=Release /p:Platform=x64");
            }

            string best = chooseNewest
                ? existing.OrderByDescending(dir => IOFile.GetLastWriteTimeUtc(Path.Combine(dir, mainDllName))).First()
                : existing[0];

            WriteInfo("Выбрана сборка " + Path.GetFileName(best) +
                      " (Reinforcement.dll от " +
                      IOFile.GetLastWriteTime(Path.Combine(best, mainDllName)).ToString("dd.MM.yyyy HH:mm") + ")");

            if (Path.GetFileName(best).Equals("Debug", StringComparison.OrdinalIgnoreCase))
            {
                WriteInfo("Внимание: используется Debug-сборка. Для раздачи соберите Release " +
                          "(Reinforcement\\Build.ps1) и запустите установщик ещё раз.");
            }

            return best;
        }

        private static string ResolveOutDir(Options options, string repoRoot, string currentDir)
        {
            if (!string.IsNullOrWhiteSpace(options.OutDir))
                return SafeGetFullPath(options.OutDir, currentDir);

            if (repoRoot != null)
                return Path.Combine(repoRoot, "BuildPlugin", "output");

            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "output");
        }

        private static string ResolveIconPath(Options options, string repoRoot, string currentDir)
        {
            var candidates = new List<string>();

            if (!string.IsNullOrWhiteSpace(options.IconPath))
            {
                string explicitIcon = SafeGetFullPath(options.IconPath, currentDir);
                if (!IOFile.Exists(explicitIcon))
                    throw new BuildException("Указанная иконка не найдена: " + explicitIcon);
                return explicitIcon;
            }

            if (repoRoot != null)
                candidates.Add(Path.Combine(repoRoot, "BuildPlugin", "Resources", "ens_icon.ico"));

            candidates.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "ens_icon.ico"));
            candidates.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ens_icon.ico"));

            return candidates.FirstOrDefault(IOFile.Exists);
        }

        /// <summary>
        /// Проверяет манифест .addin и достаёт из него папку плагина и имя DLL.
        /// Папка возвращается как null, если манифест ссылается на DLL в корне Addins.
        /// </summary>
        private static void ReadAddInManifest(string addinPath, out string pluginFolderName, out string mainDllName)
        {
            pluginFolderName = DefaultPluginFolder;
            mainDllName = DefaultMainDllName;

            XDocument doc;
            try
            {
                doc = XDocument.Load(addinPath);
            }
            catch (Exception ex)
            {
                throw new BuildException("Манифест .addin не читается (" + addinPath + "): " + ex.Message);
            }

            if (doc.Root == null || !doc.Descendants().Any(e => e.Name.LocalName == "AddIn"))
                throw new BuildException("В манифесте " + addinPath + " нет элемента <AddIn>.");

            XElement assemblyElement = doc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "Assembly");

            if (assemblyElement == null || string.IsNullOrWhiteSpace(assemblyElement.Value))
            {
                WriteInfo("В манифесте нет <Assembly> — используется папка " + DefaultPluginFolder + ".");
                return;
            }

            string assemblyPath = assemblyElement.Value.Trim().Replace('/', '\\');
            string[] parts = assemblyPath
                .Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(part => part != ".")
                .ToArray();

            if (parts.Length == 0 || parts.Any(part => part == ".."))
            {
                WriteInfo("Нестандартный путь сборки в манифесте (" + assemblyPath + ") — папка " +
                          DefaultPluginFolder + ".");
                return;
            }

            mainDllName = parts[parts.Length - 1];

            if (parts.Length >= 2)
            {
                pluginFolderName = parts[parts.Length - 2];
                WriteInfo("Манифест: " + Path.GetFileName(addinPath) +
                          " -> папка " + pluginFolderName + ", DLL " + mainDllName);
            }
            else
            {
                // DLL лежит прямо в Addins\<год> — подпапку не создаём.
                pluginFolderName = null;
                WriteInfo("Манифест: " + Path.GetFileName(addinPath) +
                          " -> DLL " + mainDllName + " в корне папки Addins");
            }
        }

        private static void ValidateInputs(string sourceDir, string addinPath, string mainDllName)
        {
            string mainDll = Path.Combine(sourceDir, mainDllName);
            if (!IOFile.Exists(mainDll))
                throw new BuildException("В папке плагина нет " + mainDllName + ": " + sourceDir);

            var verySmall = Directory
                .GetFiles(sourceDir, "*.*", SearchOption.AllDirectories)
                .Where(path => new FileInfo(path).Length == 0)
                .Take(5)
                .ToList();

            if (verySmall.Count > 0)
            {
                WriteInfo("Внимание: есть пустые файлы (в MSI попадут как есть):");
                foreach (string file in verySmall)
                    WriteInfo("  " + file);
            }

            // Манифест должен ссылаться на ту же DLL, которую мы кладём в ENSPlugin.
            if (!IOFile.Exists(addinPath))
                throw new BuildException("Не найден манифест: " + addinPath);
        }

        // ===========================================================================
        //  Версия MSI
        // ===========================================================================

        private static Version ResolveVersion(Options options)
        {
            if (!string.IsNullOrWhiteSpace(options.Version))
                return NormalizeMsiVersion(options.Version);

            // Дата и время сборки: ГГ.ММ.ДД.ЧЧмм, например 26.12.12.2057.
            // Такая версия всегда растёт от сборки к сборке.
            DateTime now = DateTime.Now;
            string versionText = string.Format(
                CultureInfo.InvariantCulture,
                "{0:00}.{1:00}.{2:00}.{3:00}{4:00}",
                now.Year % 100, now.Month, now.Day, now.Hour, now.Minute);

            return NormalizeMsiVersion(versionText);
        }

        /// <summary>
        /// Приводит версию к формату MSI (4 числа) и проверяет ограничения Windows Installer:
        /// major/minor <= 255, build/revision <= 65535.
        /// </summary>
        private static Version NormalizeMsiVersion(string text)
        {
            string cleaned = (text ?? string.Empty).Trim().TrimStart('v', 'V').Trim();
            if (cleaned.Length == 0)
                throw new BuildException("Пустая версия MSI.");

            string[] parts = cleaned.Split('.');
            if (parts.Length < 1 || parts.Length > 4)
                throw new BuildException(
                    "Версия MSI должна состоять из 1-4 чисел (например 1.2.3.4), получено: \"" + text + "\".");

            var numbers = new int[4];
            for (int i = 0; i < 4; i++)
            {
                if (i >= parts.Length)
                {
                    numbers[i] = 0;
                    continue;
                }

                if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out numbers[i]))
                    throw new BuildException(
                        "Версия MSI содержит не число: \"" + parts[i] + "\" (вся строка: \"" + text + "\").");
            }

            if (numbers[0] < 1 || numbers[0] > 255 || numbers[1] > 255)
                throw new BuildException(
                    "Первые два числа версии MSI должны быть в диапазоне 1-255, получено: \"" + text + "\".");

            if (numbers[2] > 65535 || numbers[3] > 65535)
                throw new BuildException(
                    "Третье и четвёртое числа версии MSI должны быть не больше 65535, получено: \"" + text + "\".");

            return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
        }

        // ===========================================================================
        //  WiX
        // ===========================================================================

        private static void EnsureWixTools(string repoRoot)
        {
            string current = null;
            try { current = Compiler.WixLocation; } catch { }

            if (IsWixBin(current))
            {
                WriteInfo("WiX: " + current);
                return;
            }

            foreach (string candidate in GetWixBinCandidates(repoRoot))
            {
                if (!IsWixBin(candidate))
                    continue;

                Compiler.WixLocation = candidate;

                string sdk = Path.GetFullPath(Path.Combine(candidate, "..", "sdk"));
                if (Directory.Exists(Path.Combine(sdk, "wixui")))
                {
                    try { Compiler.WixSdkLocation = sdk; } catch { }
                }

                WriteInfo("WiX: " + candidate + " (найдено автоматически)");
                return;
            }

            throw new BuildException(
                "Не найдены инструменты WiX (candle.exe/light.exe)." + Environment.NewLine +
                "Варианты решения:" + Environment.NewLine +
                "  1) убедитесь, что восстановлен NuGet-пакет WixSharp.wix.bin (папка packages\\WixSharp.wix.bin.*\\tools\\bin);" + Environment.NewLine +
                "  2) или установите WiX Toolset v3.14;" + Environment.NewLine +
                "  3) или задайте переменную среды WIXSHARP_WIXDIR на папку ...\\WiX Toolset v3.14\\bin.");
        }

        private static IEnumerable<string> GetWixBinCandidates(string repoRoot)
        {
            string envDir = Environment.GetEnvironmentVariable("WIXSHARP_WIXDIR");
            if (!string.IsNullOrWhiteSpace(envDir))
                yield return envDir.Trim().TrimEnd('\\');

            foreach (string programFiles in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            })
            {
                if (string.IsNullOrWhiteSpace(programFiles))
                    continue;

                yield return Path.Combine(programFiles, "WiX Toolset v3.14", "bin");
                yield return Path.Combine(programFiles, "WiX Toolset v3.11", "bin");
            }

            // NuGet-пакеты рядом с репозиторием, exe и их родительскими папками.
            var searchRoots = new List<string>();
            if (!string.IsNullOrWhiteSpace(repoRoot))
                searchRoots.Add(repoRoot);

            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; dir != null && i < 6; i++)
            {
                searchRoots.Add(dir);
                dir = Path.GetDirectoryName(dir.TrimEnd('\\'));
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string root in searchRoots)
            {
                if (!seen.Add(root))
                    continue;

                string packagesDir = Path.Combine(root, "packages");
                if (!Directory.Exists(packagesDir))
                    continue;

                foreach (string packageDir in Directory
                    .GetDirectories(packagesDir, "WixSharp.wix.bin.*")
                    .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    yield return Path.Combine(packageDir, "tools", "bin");
                }
            }
        }

        private static bool IsWixBin(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return false;

            return IOFile.Exists(Path.Combine(dir, "candle.exe"))
                && IOFile.Exists(Path.Combine(dir, "light.exe"));
        }

        // ===========================================================================
        //  Проверка готового MSI
        // ===========================================================================

        private static void VerifyMsi(string msiPath)
        {
            var file = new FileInfo(msiPath);
            if (file.Length < 64 * 1024)
                throw new BuildException("MSI подозрительно мал (" + FormatSize(file.Length) + "): " + msiPath);

            try
            {
                using (var database = new Microsoft.Deployment.WindowsInstaller.Database(
                    msiPath,
                    Microsoft.Deployment.WindowsInstaller.DatabaseOpenMode.ReadOnly))
                {
                    string product = ReadMsiProperty(database, "ProductName");
                    string version = ReadMsiProperty(database, "ProductVersion");
                    string manufacturer = ReadMsiProperty(database, "Manufacturer");

                    int fileCount;
                    try
                    {
                        fileCount = database.ExecuteIntegerQuery("SELECT `File` FROM `File`").Count;
                    }
                    catch
                    {
                        fileCount = -1;
                    }

                    WriteInfo(string.Empty);
                    WriteInfo("Проверка MSI:");
                    WriteInfo("  ProductName:  " + product);
                    WriteInfo("  ProductVersion: " + version);
                    WriteInfo("  Manufacturer: " + manufacturer);

                    if (fileCount >= 0)
                        WriteInfo("  Файлов в пакете: " + fileCount);
                }
            }
            catch (Exception ex) when (IsMissingAssembly(ex))
            {
                // Если рядом с exe нет DTF-сборки — это не повод считать MSI плохим.
                WriteInfo("Проверка MSI пропущена: рядом с BuildPlugin.exe нет " +
                          "Microsoft.Deployment.WindowsInstaller.dll.");
            }
            catch (Exception ex)
            {
                throw new BuildException(
                    "MSI создан, но не читается как пакет Windows Installer: " + ex.Message);
            }
        }

        private static bool IsMissingAssembly(Exception exception)
        {
            for (Exception current = exception; current != null; current = current.InnerException)
            {
                if (current is FileNotFoundException ||
                    current is FileLoadException ||
                    current is TypeLoadException ||
                    current is BadImageFormatException)
                    return true;
            }

            return false;
        }

        private static string ReadMsiProperty(
            Microsoft.Deployment.WindowsInstaller.Database database,
            string propertyName)
        {
            try
            {
                using (var view = database.OpenView(
                    "SELECT `Value` FROM `Property` WHERE `Property` = '" +
                    propertyName.Replace("'", "''") + "'"))
                {
                    view.Execute();
                    using (var record = view.Fetch())
                    {
                        return record == null ? "(нет)" : record.GetString(1);
                    }
                }
            }
            catch
            {
                return "(нет)";
            }
        }

        // ===========================================================================
        //  Вывод и журнал
        // ===========================================================================

        private static void WriteInfo(string message)
        {
            LogRaw(message);
            WriteLineToConsole(message);
        }

        private static void WriteError(string message)
        {
            LogRaw("[ОШИБКА] " + message);
            WriteLineToConsole("[ОШИБКА] " + message);

            if (!string.IsNullOrEmpty(_buildLogPath))
                WriteLineToConsole("Журнал сборки: " + _buildLogPath);

            WriteBuildLogFile();
        }

        private static void LogRaw(string message)
        {
            BuildLog.AppendLine(message);
        }

        /// <summary>Последние строки журнала — чтобы ошибка была видна сразу в консоли.</summary>
        private static string BuildLogTail(int lineCount)
        {
            try
            {
                string[] lines = BuildLog.ToString()
                    .Split(new[] { Environment.NewLine }, StringSplitOptions.None);

                var tail = lines
                    .Where(line => !string.IsNullOrWhiteSpace(line))
                    .Reverse()
                    .Take(Math.Max(1, lineCount))
                    .Reverse();

                return string.Join(Environment.NewLine, tail);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void WriteLineToConsole(string message)
        {
            try { Console.WriteLine(message ?? string.Empty); } catch { }
        }

        private static void WriteBuildLogFile()
        {
            if (string.IsNullOrWhiteSpace(_buildLogPath))
                return;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_buildLogPath));

                var text = new StringBuilder();
                text.AppendLine("=== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===");
                text.Append(BuildLog);
                IOFile.WriteAllText(_buildLogPath, text.ToString(), new UTF8Encoding(false));
            }
            catch
            {
                // журнал — вспомогательный, его недоступность не должна ломать сборку
            }
        }

        private static void Pause()
        {
            try
            {
                // Пауза нужна только при запуске двойным щелчком (есть консоль).
                // В скриптах/CI ввод перенаправлен — ждать нечего.
                if (!Environment.UserInteractive || Console.IsInputRedirected)
                    return;

                Console.WriteLine();
                Console.WriteLine("Нажмите Enter для выхода...");
                Console.ReadLine();
            }
            catch
            {
            }
        }

        private static void TrySetUtf8Console()
        {
            try
            {
                Console.OutputEncoding = new UTF8Encoding(false);
            }
            catch
            {
                // консоль может не поддерживать смену кодировки — не критично
            }
        }

        private static string FormatSize(long bytes)
        {
            if (bytes <= 0)
                return "0 байт";

            double megabytes = bytes / (1024.0 * 1024.0);
            if (megabytes >= 1.0)
                return megabytes.ToString("0.##", CultureInfo.InvariantCulture) + " МБ";

            return (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " КБ";
        }

        private static string SafeGetFullPath(string path, string baseDir = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new BuildException("Пустой путь.");

            string value = path.Trim().Trim('"');

            try
            {
                if (Path.IsPathRooted(value))
                    return Path.GetFullPath(value);

                if (!string.IsNullOrWhiteSpace(baseDir))
                    return Path.GetFullPath(Path.Combine(baseDir, value));

                return Path.GetFullPath(value);
            }
            catch (Exception ex)
            {
                throw new BuildException("Некорректный путь \"" + path + "\": " + ex.Message);
            }
        }

        // ===========================================================================
        //  Параметры командной строки
        // ===========================================================================

        private sealed class Options
        {
            public string SourceDir;
            public string AddInPath;
            public string OutDir;
            public string Version;
            public string IconPath;
            public string Configuration;
            public string RevitYear = DefaultRevitYear;

            public bool IncludePdb;
            public bool IncludeXml;
            public bool NoIcon;
            public bool KeepWxs;
            public bool Wait;
            public bool ShowHelp;

            public const string HelpText =
@"BuildPlugin — собирает MSI-установщик плагина ENS BIM для Revit.

Использование:
  BuildPlugin.exe [параметры]

Параметры:
  --source <папка>     папка с собранным плагином (по умолчанию
                       Reinforcement\bin\Release, если его нет — bin\Debug)
  --config <имя>       Release | Debug | auto (auto — самая свежая из двух)
  --addin <файл>       манифест Reinforcement.addin
  --out <папка>        папка для .msi (по умолчанию BuildPlugin\output)
  --version <x.y.z.w>  версия MSI (по умолчанию ГГ.ММ.ДД.ЧЧмм)
  --revit <год>        папка Revit в Addins (по умолчанию 2024)
  --icon <файл>        иконка для списка программ (по умолчанию Resources\ens_icon.ico)
  --no-icon            не добавлять иконку
  --include-pdb        включить в MSI файлы *.pdb
  --include-xml        включить в MSI файлы *.xml (документация)
  --keep-wxs           сохранить сгенерированный .wxs рядом с .msi (для диагностики)
  --wait               ждать нажатия Enter после завершения
  -h, --help           эта справка

Коды возврата:
  0 — MSI собран, 1 — ошибка сборки, 2 — ошибка в параметрах.";

            public static Options Parse(string[] args)
            {
                var options = new Options();
                if (args == null)
                    return options;

                for (int i = 0; i < args.Length; i++)
                {
                    string arg = (args[i] ?? string.Empty).Trim();
                    if (arg.Length == 0)
                        continue;

                    if (arg == "-h" || arg == "--help" || arg == "/?" || arg == "/help")
                    {
                        options.ShowHelp = true;
                        continue;
                    }

                    if (!arg.StartsWith("-", StringComparison.Ordinal))
                        throw new UsageException("неожиданный параметр \"" + arg + "\"");

                    string name = arg.TrimStart('-');
                    string value = null;

                    int equalsIndex = name.IndexOf('=');
                    if (equalsIndex >= 0)
                    {
                        value = name.Substring(equalsIndex + 1).Trim();
                        name = name.Substring(0, equalsIndex);
                    }

                    name = name.ToLowerInvariant();

                    switch (name)
                    {
                        case "source":
                        case "out":
                        case "addin":
                        case "version":
                        case "icon":
                        case "config":
                        case "revit":
                            if (value == null)
                            {
                                if (i + 1 >= args.Length)
                                    throw new UsageException("у параметра --" + name + " нет значения");

                                value = (args[++i] ?? string.Empty).Trim();
                            }

                            if (value.Length == 0)
                                throw new UsageException("у параметра --" + name + " пустое значение");

                            switch (name)
                            {
                                case "source": options.SourceDir = value; break;
                                case "out": options.OutDir = value; break;
                                case "addin": options.AddInPath = value; break;
                                case "version": options.Version = value; break;
                                case "icon": options.IconPath = value; break;
                                case "config": options.Configuration = value; break;
                                case "revit": options.RevitYear = value; break;
                            }

                            break;

                        case "wait":
                            options.Wait = true;
                            break;

                        case "include-pdb":
                            options.IncludePdb = true;
                            break;

                        case "include-xml":
                            options.IncludeXml = true;
                            break;

                        case "no-icon":
                            options.NoIcon = true;
                            break;

                        case "keep-wxs":
                            options.KeepWxs = true;
                            break;

                        default:
                            throw new UsageException("неизвестный параметр --" + name);
                    }
                }

                if (!string.IsNullOrWhiteSpace(options.Configuration))
                {
                    string configuration = options.Configuration.ToLowerInvariant();
                    if (configuration != "auto")
                    {
                        if (configuration != "debug" && configuration != "release")
                            throw new UsageException("--config принимает Release, Debug или auto");
                    }
                }

                if (!string.IsNullOrWhiteSpace(options.RevitYear))
                {
                    int year;
                    if (!int.TryParse(options.RevitYear, out year) || year < 2015 || year > 2100)
                        throw new UsageException("--revit должен быть годом в диапазоне 2015-2100");
                }

                return options;
            }
        }

        private sealed class UsageException : Exception
        {
            public UsageException(string message) : base(message)
            {
            }
        }

        private sealed class BuildException : Exception
        {
            public BuildException(string message) : base(message)
            {
            }
        }
    }
}
