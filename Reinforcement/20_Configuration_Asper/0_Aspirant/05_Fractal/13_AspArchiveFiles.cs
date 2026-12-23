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

        private static void SaveAtomic(string path, Action<Stream> write)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    write(file);
                if (File.Exists(path)) File.Replace(temporary, path, null);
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

        internal static IList<string> Pack(AspArchive archive)
        {
            using (var buffer = new MemoryStream())
            {
                using (var compressed = new GZipStream(buffer, CompressionLevel.Fastest, true))
                    WriteJson(compressed, archive, Formatting.None);
                string encoded = Convert.ToBase64String(buffer.ToArray());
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
