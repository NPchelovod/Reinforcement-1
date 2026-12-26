using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;

namespace Reinforcement.Aspirant
{
    internal static class AspArchiveFiles
    {
        internal static void Save(string path, AspArchive archive, bool excel) =>
            SaveAtomic(path, file =>
            {
                if (excel) AspArchiveExcel.Write(file, archive);
                else WriteJson(file, archive, Formatting.Indented);
            });

        internal static void SaveLira(string path, IReadOnlyList<FNode> nodes, IReadOnlyList<FBar> bars, int excludedBar,
            bool truss = false, ISet<int> lost = null, double[] pullDownLoads = null) =>
            SaveAtomic(path, file =>
            {
                // Запись ASCII совместима с Windows-1251 и UTF-8 без BOM.
                using (var writer = new StreamWriter(file, Encoding.ASCII, 32768, true) { NewLine = "\r\n" })
                    AspLiraExport.Write(writer, nodes, bars, excludedBar, truss, lost, pullDownLoads);
            });

        private static void SaveAtomic(string path, Action<Stream> write, bool overwrite = true)
        {
            string temporary = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    write(file);
                if (overwrite && File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        internal static AspArchive Load(string path, bool excel)
        {
            using (var file = File.OpenRead(path))
            {
                var archive = excel ? AspArchiveExcel.Read(file) : ReadJson(file);
                archive.Validate();
                archive.SyncBarIdentities();
                return archive;
            }
        }

        internal static string AutoSaveDirectory
        {
            get
            {
                string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (string.IsNullOrWhiteSpace(documents))
                    throw new DirectoryNotFoundException("Не найдена папка «Документы».");
                return Path.Combine(documents, "Reinforcement", "AspFractal");
            }
        }

        // Распаковываем тот же JSON, который подготовлен для DataStorage.
        // Полный граф сценариев сериализуется только один раз за запуск.
        internal static string AutoSave(string directory, Guid schemeId, int number, byte[] packed)
        {
            Directory.CreateDirectory(directory);
            string name = $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}_{schemeId.ToString("N").Substring(0, 8)}_Расчёт-{number:D4}";
            string path = Path.Combine(directory, name + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".json");
            SaveAtomic(path, file =>
            {
                using (var buffer = new MemoryStream(packed, false))
                using (var compressed = new GZipStream(buffer, CompressionMode.Decompress))
                    compressed.CopyTo(file);
            }, overwrite: false);
            return path;
        }

        internal static IList<string> Pack(AspArchive archive) => Pack(archive, out _);

        internal static IList<string> Pack(AspArchive archive, out byte[] packed)
        {
            using (var buffer = new MemoryStream())
            {
                using (var compressed = new GZipStream(buffer, CompressionLevel.Fastest, true))
                    WriteJson(compressed, archive, Formatting.None);
                packed = buffer.ToArray();
                string encoded = Convert.ToBase64String(packed);
                const int chunkSize = 48000;
                var chunks = new List<string>((encoded.Length + chunkSize - 1) / chunkSize);
                for (int i = 0; i < encoded.Length; i += chunkSize)
                    chunks.Add(encoded.Substring(i, Math.Min(chunkSize, encoded.Length - i)));
                return chunks;
            }
        }

        internal static AspArchive Unpack(IList<string> chunks)
        {
            using (var buffer = new MemoryStream(Convert.FromBase64String(string.Concat(chunks))))
            using (var compressed = new GZipStream(buffer, CompressionMode.Decompress))
            {
                var archive = ReadJson(compressed);
                archive.SyncBarIdentities();
                return archive;
            }
        }

        private static void WriteJson(Stream output, AspArchive archive, Formatting formatting)
        {
            archive.SyncBarIdentities();
            using (var text = new StreamWriter(output, new UTF8Encoding(false), 32768, true))
            using (var writer = new JsonTextWriter(text) { Formatting = formatting })
                AspArchive.CreateSerializer().Serialize(writer, archive);
        }

        private static AspArchive ReadJson(Stream input)
        {
            using (var text = new StreamReader(input, Encoding.UTF8, true, 32768, true))
            using (var reader = new JsonTextReader(text) { MaxDepth = 32, DateParseHandling = DateParseHandling.None })
            {
                var archive = AspArchive.CreateSerializer().Deserialize<AspArchive>(reader);
                AspArchive.Require(archive != null && !reader.Read(), "Файл не содержит целого архива схемы.");
                return archive;
            }
        }
    }
}
