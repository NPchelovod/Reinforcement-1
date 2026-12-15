using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using System.Threading;

namespace Reinforcement.Worksets
{
    public sealed class WorksetProfile
    {
        public string Name { get; set; }
        public ObservableCollection<WorksetRule> Rules { get; set; } = new ObservableCollection<WorksetRule>();
    }

    internal static class WorksetProfileStore
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
            Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
        };
        private static readonly string CatalogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Reinforcement", "workset-profiles.json");

        public sealed class Catalog
        {
            public int Version { get; set; }
            public List<WorksetProfile> Profiles { get; set; }
        }

        internal static List<WorksetProfile> Load(out string revision)
        {
            revision = ReadCatalog();
            return revision == null ? WorksetDefaults.Create() : Parse(revision);
        }

        internal static List<WorksetProfile> Import(string path) => Parse(File.ReadAllText(path));

        internal static void Export(string path, WorksetProfile profile)
        {
            if (string.Equals(Path.GetFullPath(path), CatalogPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Для экспорта выберите отдельный файл.");
            Write(path, Serialize(new[] { profile }));
        }

        internal static string Save(IEnumerable<WorksetProfile> profiles, string revision)
        {
            string text = Serialize(profiles);
            using (var catalogLock = new Mutex(false, @"Local\Reinforcement.WorksetProfiles"))
            {
                bool locked;
                try { locked = catalogLock.WaitOne(TimeSpan.FromSeconds(2)); }
                catch (AbandonedMutexException) { locked = true; }
                if (!locked)
                    throw new InvalidOperationException("Другой сеанс Revit сохраняет профили. Повторите попытку.");

                try
                {
                    if (!string.Equals(ReadCatalog(), revision, StringComparison.Ordinal))
                        throw new InvalidOperationException("Профили уже изменены в другом окне. Экспортируйте нужные правки, затем заново откройте диспетчер.");
                    Write(CatalogPath, text);
                }
                finally { catalogLock.ReleaseMutex(); }
            }
            return text;
        }

        private static string ReadCatalog() => File.Exists(CatalogPath) ? File.ReadAllText(CatalogPath) : null;

        private static List<WorksetProfile> Parse(string text)
        {
            var catalog = JsonSerializer.Deserialize<Catalog>(text, Options);
            if (catalog?.Version != 1 || catalog.Profiles == null)
                throw new InvalidOperationException("Поддерживается файл профилей рабочих наборов версии 1.");
            Validate(catalog.Profiles);
            return catalog.Profiles;
        }

        private static string Serialize(IEnumerable<WorksetProfile> profiles)
        {
            var list = profiles.ToList();
            Validate(list);
            return JsonSerializer.Serialize(new Catalog { Version = 1, Profiles = list }, Options);
        }

        private static void Validate(List<WorksetProfile> profiles)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var profile in profiles)
            {
                if (profile == null || profile.Rules == null || string.IsNullOrWhiteSpace(profile.Name) ||
                    !names.Add(profile.Name.Trim()))
                    throw new InvalidOperationException("У каждого профиля должно быть уникальное непустое имя.");
                profile.Name = profile.Name.Trim();

                for (int index = 0; index < profile.Rules.Count; index++)
                {
                    try
                    {
                        var rule = profile.Rules[index] ?? throw new InvalidOperationException("Пустое правило.");
                        rule.Validate();
                    }
                    catch (InvalidOperationException ex)
                    {
                        throw new InvalidOperationException($"Профиль «{profile.Name}», правило {index + 1}. {ex.Message}", ex);
                    }
                }
            }
        }

        private static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, text);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
