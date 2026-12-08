using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace RevitApprovalAudit
{
    // Keep an on-disk copy on each workstation. A disconnected share must never wait on Revit's event thread.
    internal sealed class LogPublisher : IDisposable
    {
        // Период автопубликации локальных журналов в общую папку (секунды).
        private const int PublishIntervalSeconds = 30;

        private readonly string localFolder;
        private readonly string sharedFolder;
        private readonly Timer timer;
        private readonly Dictionary<string, long> publishedLengths = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private int busy;

        public LogPublisher(string localFolder, string sharedFolder)
        {
            this.localFolder = localFolder;
            this.sharedFolder = sharedFolder;
            // Первый тик — сразу (TimeSpan.Zero), далее — каждые 30 секунд.
            timer = new Timer(Publish, null, TimeSpan.Zero, TimeSpan.FromSeconds(PublishIntervalSeconds));
        }

        public void Dispose()
        {
            timer.Dispose();
            ThreadPool.QueueUserWorkItem(Publish);
        }

        /// <summary>
        /// Немедленная публикация (для команды «Выгрузить статистику»).
        /// Если таймер уже публикует — просто пропускаем, следующий тик догонит.
        /// </summary>
        public void PublishNow()
        {
            Publish(null);
        }

        private void Publish(object unused)
        {
            if (Interlocked.Exchange(ref busy, 1) != 0) return;
            try
            {
                foreach (string source in Directory.EnumerateFiles(localFolder, "*", SearchOption.AllDirectories))
                {
                    if (!source.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase) &&
                        !source.EndsWith(".journal.txt", StringComparison.OrdinalIgnoreCase)) continue;

                    var info = new FileInfo(source);
                    long published;
                    if (publishedLengths.TryGetValue(source, out published) && published == info.Length) continue;

                    // Сохраняем структуру папок: локально <сеанс>\<файл> — и в общей папке так же.
                    string relative = source.Substring(localFolder.Length).TrimStart('\\', '/');
                    string destination = Path.Combine(sharedFolder, relative);

                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(destination));
                        publishedLengths[source] = Append(source, destination);
                    }
                    catch (IOException) { /* The next timer tick retries from the length already published. */ }
                    catch (UnauthorizedAccessException) { /* The local file remains available. */ }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally { Interlocked.Exchange(ref busy, 0); }
        }

        internal static long Append(string source, string destination)
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = new FileStream(destination, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
            {
                long end = input.Length;
                long start = output.Length;
                if (start > end) throw new IOException("The published audit file is longer than its local source.");
                input.Position = start;
                output.Position = start;
                var buffer = new byte[16384];
                while (input.Position < end)
                {
                    int count = input.Read(buffer, 0, (int)Math.Min(end - input.Position, buffer.Length));
                    if (count == 0) break;
                    output.Write(buffer, 0, count);
                }
                output.Flush();
                return output.Position;
            }
        }
    }
}
