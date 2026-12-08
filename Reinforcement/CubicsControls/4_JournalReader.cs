using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace RevitApprovalAudit
{
    internal sealed class JournalCommand
    {
        public readonly string Text;
        public readonly DateTimeOffset Time;

        public JournalCommand(string text, DateTimeOffset time)
        {
            Text = text;
            Time = time;
        }
    }

    internal static class JournalReader
    {
        private const int TailBytes = 65536;
        private const int ContextLookBehindBytes = 131072;
        private const int ContextReadLimitBytes = 1048576;
        private const int BeforeLines = 50;
        private const int AfterLines = 50;
        private static readonly TimeSpan HintWindow = TimeSpan.FromSeconds(30);
        private static readonly Regex Stamp = new Regex(@"^\s*'\s*[A-Z]\s+(?<time>\d{1,2}-[A-Za-z]{3}-\d{4}\s+\d\d:\d\d:\d\d\.\d{3})\s*;");
        private static readonly Regex Command = new Regex(@"^\s*Jrn\.Command\s+""(?<kind>[^""]+)""\s*,\s*""(?<name>(?:""""|[^""])*)""");
        private static readonly Regex Ribbon = new Regex(@"^\s*Jrn\.RibbonEvent\s+""(?<name>Execute (?:external )?command:[^""]+)""", RegexOptions.IgnoreCase);

        public static JournalCommand ReadRecent(string path, DateTimeOffset now)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    int prefix;
                    Encoding encoding = ReadEncoding(stream, out prefix);
                    long start = Math.Max(prefix, stream.Length - TailBytes);
                    if (encoding is UnicodeEncoding) start -= (start - prefix) % 2;
                    stream.Position = start;
                    using (var reader = new StreamReader(stream, encoding, false))
                    {
                        if (start > prefix) reader.ReadLine();
                        return ParseRecent(reader, now);
                    }
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        internal static long GetPosition(string path)
        {
            if (string.IsNullOrEmpty(path)) return -1;
            try { return new FileInfo(path).Length; }
            catch (IOException) { return -1; }
            catch (UnauthorizedAccessException) { return -1; }
        }

        internal static JournalWindow ReadWindow(string path, long position, string marker)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                int prefix;
                Encoding encoding = ReadEncoding(stream, out prefix);
                long start = Math.Max(prefix, position - ContextLookBehindBytes);
                if (encoding is UnicodeEncoding) start -= (start - prefix) % 2;
                long available = stream.Length - start;
                if (available <= 0) return null;

                stream.Position = start;
                var bytes = new byte[(int)Math.Min(ContextReadLimitBytes, available)];
                int filled = 0;
                while (filled < bytes.Length)
                {
                    int count = stream.Read(bytes, filled, bytes.Length - filled);
                    if (count == 0) break;
                    filled += count;
                }

                string text = encoding.GetString(bytes, 0, filled);
                int end = text.LastIndexOf('\n');
                if (end < 0) return null;
                using (var reader = new StringReader(text.Substring(0, end + 1)))
                {
                    if (start > prefix) reader.ReadLine();
                    return ExtractWindow(reader, marker);
                }
            }
        }

        internal static JournalWindow ExtractWindow(TextReader reader, string marker)
        {
            var before = new Queue<string>(BeforeLines);
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.TrimEnd().EndsWith(marker, StringComparison.Ordinal))
                {
                    var lines = new List<string>(before);
                    int after = 0;
                    while (after < AfterLines && (line = reader.ReadLine()) != null)
                    {
                        lines.Add(line);
                        after++;
                    }
                    return new JournalWindow(lines, after == AfterLines);
                }
                if (before.Count == BeforeLines) before.Dequeue();
                before.Enqueue(line);
            }
            return null;
        }

        private static readonly string[] CompactKeys = {
            "PartialEdit", "Jrn.Command", "Jrn.RibbonEvent", "Jrn.Data",
            "acquired element", "Transaction Successful", "Transaction Failed",
            "Jrn.PropertiesPalette", "raiseDocumentChangedEvent"
        };

        /// <summary>Оставить только значимые строки контекста (для компактного JSON).</summary>
        internal static List<string> Compact(List<string> lines, int maxLines = 40)
        {
            var result = new List<string>();
            if (lines == null) return result;

            foreach (string line in lines)
            {
                bool keep = false;
                foreach (string key in CompactKeys)
                {
                    if (line.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        keep = true;
                        break;
                    }
                }
                if (!keep) continue;

                result.Add(line);
                if (result.Count >= maxLines) break;
            }

            return result.Count > 0 ? result : new List<string>(lines);
        }

        /// <summary>Последние строки журнала — если маркер ещё не найден.</summary>
        internal static List<string> ReadTailLines(string path, int maxLines)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(path)) return result;

            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    int prefix;
                    Encoding encoding = ReadEncoding(stream, out prefix);
                    long start = Math.Max(prefix, stream.Length - ContextLookBehindBytes);
                    if (encoding is UnicodeEncoding) start -= (start - prefix) % 2;
                    stream.Position = start;

                    using (var reader = new StreamReader(stream, encoding, false))
                    {
                        if (start > prefix) reader.ReadLine();
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (result.Count == maxLines) result.RemoveAt(0);
                            result.Add(line);
                        }
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            return result;
        }

        private static Encoding ReadEncoding(Stream stream, out int prefix)
        {
            var signature = new byte[3];
            int count = stream.Read(signature, 0, signature.Length);
            if (count >= 2 && signature[0] == 255 && signature[1] == 254) { prefix = 2; return Encoding.Unicode; }
            if (count >= 2 && signature[0] == 254 && signature[1] == 255) { prefix = 2; return Encoding.BigEndianUnicode; }
            if (count == 3 && signature[0] == 239 && signature[1] == 187 && signature[2] == 191) { prefix = 3; return Encoding.UTF8; }
            prefix = 0;
            return Encoding.Default;
        }

        internal static JournalCommand ParseRecent(TextReader reader, DateTimeOffset now)
        {
            JournalCommand candidate = null;
            DateTimeOffset? time = null;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                var stamp = Stamp.Match(line);
                if (stamp.Success)
                {
                    DateTime parsed;
                    time = DateTime.TryParseExact(stamp.Groups["time"].Value, "d-MMM-yyyy HH:mm:ss.fff",
                        CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out parsed) ? new DateTimeOffset(parsed) : (DateTimeOffset?)null;
                    continue;
                }
                if (!time.HasValue || now - time.Value > HintWindow || time.Value - now > TimeSpan.FromSeconds(1)) continue;

                var command = Command.Match(line);
                if (command.Success && !string.Equals(command.Groups["kind"].Value, "Internal", StringComparison.OrdinalIgnoreCase))
                {
                    candidate = new JournalCommand(command.Groups["name"].Value.Replace("\"\"", "\""), time.Value);
                    continue;
                }
                var ribbon = Ribbon.Match(line);
                if (ribbon.Success) candidate = new JournalCommand(ribbon.Groups["name"].Value, time.Value);
            }
            return candidate;
        }
    }

    internal sealed class JournalWindow
    {
        public readonly List<string> Lines;
        public readonly bool Complete;

        public JournalWindow(List<string> lines, bool complete)
        {
            Lines = lines;
            Complete = complete;
        }
    }

    internal sealed class JournalContextCapture : IDisposable
    {
        private static readonly TimeSpan WaitForFollowingLines = TimeSpan.FromSeconds(15);
        private readonly ConcurrentQueue<Request> requests = new ConcurrentQueue<Request>();
        private readonly object readLock = new object();
        private readonly Timer timer;

        private sealed class Request
        {
            public readonly string Source;
            public readonly long Position;
            public readonly string Marker;
            public readonly string Destination;
            public readonly DateTimeOffset Deadline = DateTimeOffset.UtcNow + WaitForFollowingLines;
            public long LastLength = -1;

            public Request(string source, long position, string marker, string destination)
            {
                Source = source;
                Position = position;
                Marker = marker;
                Destination = destination;
            }
        }

        public JournalContextCapture()
        {
            timer = new Timer(unused => Drain(false), null, 1000, 1000);
        }

        public void Queue(string source, long position, string marker, string destination)
        {
            requests.Enqueue(new Request(source, position, marker, destination));
        }

        private void Drain(bool final)
        {
            if (requests.IsEmpty) return;
            lock (readLock)
            {
                int count = requests.Count;
                for (int i = 0; i < count; i++)
                {
                    Request request;
                    if (!requests.TryDequeue(out request)) break;
                    bool lastAttempt = final || DateTimeOffset.UtcNow >= request.Deadline;
                    try
                    {
                        long length = JournalReader.GetPosition(request.Source);
                        if (!lastAttempt && length == request.LastLength)
                        {
                            requests.Enqueue(request);
                            continue;
                        }
                        request.LastLength = length;
                        JournalWindow window = JournalReader.ReadWindow(request.Source, request.Position, request.Marker);
                        if (window != null && (window.Complete || lastAttempt))
                        {
                            string temporary = request.Destination + ".tmp";
                            File.WriteAllLines(temporary, window.Lines, new UTF8Encoding(true));
                            File.Move(temporary, request.Destination);
                            continue;
                        }
                    }
                    catch (IOException ex) { if (lastAttempt) Trace.TraceError("ApprovalAudit journal context: {0}", ex.Message); }
                    catch (UnauthorizedAccessException ex) { if (lastAttempt) Trace.TraceError("ApprovalAudit journal context: {0}", ex.Message); }
                    if (!lastAttempt) requests.Enqueue(request);
                }
            }
        }

        public void Dispose()
        {
            timer.Dispose();
            Drain(true);
        }
    }
}
