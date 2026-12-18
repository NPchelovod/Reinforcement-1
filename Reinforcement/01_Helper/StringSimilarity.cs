using System;
using System.Linq;
namespace Reinforcement
{
    internal static class StringSimilarity
    {
        public static string Normalize(string value)
        {
            return string.IsNullOrEmpty(value) ? string.Empty :
                string.Concat(value.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();
        }
        public static double Calculate(string left, string right)
        {
            left = Normalize(left); right = Normalize(right);
            int length = Math.Max(left.Length, right.Length);
            return length == 0 ? 0 : (double)LongestCommonSubstring(left, right) / length;
        }
        // Расстояние до ближайшего фрагмента: символы перед ним и после него бесплатны.
        internal static int SubstringLevenshteinDistance(string text, string query, int[] distances)
        {
            for (int j = 0; j <= query.Length; j++) distances[j] = j;
            int best = query.Length;
            foreach (char c in text)
            {
                int diagonal = distances[0];
                for (int j = 1; j <= query.Length; j++)
                {
                    int above = distances[j];
                    int substitution = diagonal + (c == query[j - 1] ? 0 : 1);
                    distances[j] = Math.Min(substitution, Math.Min(above, distances[j - 1]) + 1);
                    diagonal = above;
                }

                best = Math.Min(best, distances[query.Length]);
                if (best == 0) break;
            }
            return best;
        }

        // Same substring metric as the original, O(min(m,n)) auxiliary memory.
        public static int LongestCommonSubstring(string left, string right)
        {
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right)) return 0;
            if (left.Length < right.Length) { string swap = left; left = right; right = swap; }
            var row = new int[right.Length + 1];
            int maximum = 0;
            for (int i = 0; i < left.Length; i++)
                for (int j = right.Length; j > 0; j--)
                {
                    row[j] = left[i] == right[j - 1] ? row[j - 1] + 1 : 0;
                    maximum = Math.Max(maximum, row[j]);
                }
            return maximum;
        }
    }
}
