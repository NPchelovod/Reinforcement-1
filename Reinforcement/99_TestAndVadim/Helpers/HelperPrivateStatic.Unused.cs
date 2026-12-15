using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Reinforcement
{
    internal partial class HelperPrivateStatic
    {
        //класс для помощи помощникам

        // Метод для вычисления схожести строк
        public static double CalculateSimilarity(string s1, string s2) => StringSimilarity.Calculate(s1, s2);

        // Метод нормализации строки
        public static string NormalizeString(string input) => StringSimilarity.Normalize(input);

        // Ваш метод поиска наибольшей общей подстроки
        public static int LongestCommonSubstring(string s1, string s2) => StringSimilarity.LongestCommonSubstring(s1, s2);
    }
}
