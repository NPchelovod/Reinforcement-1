using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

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
                    var signature = new byte[3];
                    int count = stream.Read(signature, 0, signature.Length);
                    Encoding encoding = Encoding.Default;
                    int prefix = 0;
                    if (count >= 2 && signature[0] == 255 && signature[1] == 254) { encoding = Encoding.Unicode; prefix = 2; }
                    else if (count >= 2 && signature[0] == 254 && signature[1] == 255) { encoding = Encoding.BigEndianUnicode; prefix = 2; }
                    else if (count == 3 && signature[0] == 239 && signature[1] == 187 && signature[2] == 191) { encoding = Encoding.UTF8; prefix = 3; }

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
}
