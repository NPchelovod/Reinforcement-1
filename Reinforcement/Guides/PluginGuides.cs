using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;

namespace Reinforcement
{
    // Страницы ссылаются друг на друга по имени. При любом входе готовим обе.
    internal static class PluginGuides
    {
        internal const string Commands = "Возможности ENS BIM.html";
        internal const string Update = "Прочти меня перед установкой.html";
        private const string Resource = "Reinforcement.Guides.zip";

        internal static bool TryOpen(bool update, out string error, string topic = null)
        {
            error = null;
            try
            {
                var directory = PrepareLocal();
                Process.Start(new ProcessStartInfo
                {
                    FileName = topic == null ? Path.Combine(directory, update ? Update : Commands)
                                             : PrepareTopic(directory, topic),
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                error = "Не удалось открыть встроенную инструкцию. " + ex.Message +
                    Environment.NewLine + "Проверьте доступ к %LOCALAPPDATA% и приложение для файлов HTML.";
                return false;
            }
        }

        internal static string PrepareLocal()
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(root))
                throw new IOException("Не найдена локальная папка пользователя.");
            return Prepare(Path.Combine(root, "ENS BIM", "Guides"));
        }

        // Revit может принять # за часть локального имени файла. Добавляем якорь уже в браузере.
        internal static string PrepareTopic(string directory, string topic)
        {
            if (string.IsNullOrEmpty(topic) || topic.Any(c => !char.IsLetterOrDigit(c) && c != '-'))
                throw new ArgumentException("Недопустимый идентификатор раздела.", nameof(topic));

            string path = Path.Combine(directory, "f1-" + topic + ".html");
            string target = Uri.EscapeDataString(Commands) + "#" + topic;
            string html = "<!doctype html><html lang=\"ru\"><meta charset=\"utf-8\">" +
                "<meta http-equiv=\"refresh\" content=\"0;url=" + target + "\">" +
                "<title>Справка ЕС BIM</title><a href=\"" + target + "\">Открыть справку ЕС BIM</a></html>";
            WriteIfChanged(path, System.Text.Encoding.UTF8.GetBytes(html));
            return path;
        }

        internal static string Prepare(string root)
        {
            using (var stream = typeof(PluginGuides).Assembly.GetManifestResourceStream(Resource))
            {
                if (stream == null)
                    throw new InvalidDataException("В сборке отсутствует ресурс " + Resource + ".");
                // Разные версии справки не перезаписывают открытые вкладки друг друга.
                string version;
                using (var hash = SHA256.Create())
                    version = BitConverter.ToString(hash.ComputeHash(stream), 0, 12).Replace("-", "");
                stream.Position = 0;
                string directory = Path.Combine(root, version);
                Directory.CreateDirectory(directory);
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    Restore(archive, directory, Commands);
                    Restore(archive, directory, Update);
                }
                return directory;
            }
        }

        private static void Restore(ZipArchive archive, string directory, string name)
        {
            var entry = archive.GetEntry(name);
            if (entry == null || entry.Length == 0)
                throw new InvalidDataException("В справке отсутствует «" + name + "».");
            string path = Path.Combine(directory, name);
            byte[] content;
            using (var input = entry.Open())
            using (var buffer = new MemoryStream((int)entry.Length))
            {
                input.CopyTo(buffer);
                content = buffer.ToArray();
            }
            WriteIfChanged(path, content);
        }

        private static void WriteIfChanged(string path, byte[] content)
        {
            if (File.Exists(path) && new FileInfo(path).Length == content.Length &&
                File.ReadAllBytes(path).SequenceEqual(content)) return;

            // Не отдаём браузеру недописанный HTML, даже если открыты два сеанса Revit.
            string temp = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temp, content);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else
                {
                    try { File.Move(temp, path); }
                    catch (IOException) when (File.Exists(path))
                    {
                        if (!File.ReadAllBytes(path).SequenceEqual(content)) throw;
                    }
                }
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
