using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Reinforcement
{
    public static partial class InsulationsWalls
    {
        public static EValuesExportData ToExportData(this ELineElement line)
        {
            int i = (int)line;
            if (i < 0 || i >= ToExport.Length)
                throw new ArgumentOutOfRangeException(nameof(line), line, null);
            return ToExport[i];
        }
            private static readonly EValuesExportData[] ToExport =
        {
            /* 0  None */ EValuesExportData.None,
            /* 1  Line1 */ EValuesExportData.Wall_Insulation_Line1,
            /* 2  Line2 */ EValuesExportData.Wall_Insulation_Line2,
            /* 3  Line3 */ EValuesExportData.Wall_Insulation_Line3,
            /* 4  Line4 */ EValuesExportData.Wall_Insulation_Line4,
            /* 5  Line5 */ EValuesExportData.Wall_Insulation_Line5,
            /* 6  Line6 */ EValuesExportData.Wall_Insulation_Line6,
            /* 7  Line7 */ EValuesExportData.Wall_Insulation_Line7,
            /* 8  Line8 */ EValuesExportData.Wall_Insulation_Line8,
            /* 9  Line9 */ EValuesExportData.Wall_Insulation_Line9,
            /*10 Line10*/ EValuesExportData.Wall_Insulation_Line10,
            /*11 Line11*/ EValuesExportData.Wall_Insulation_Line11,
            /*12 Line12*/ EValuesExportData.Wall_Insulation_Line12,
        };
        /// <summary>
        /// Признак что стена наружная
        /// </summary>
        private static HashSet<string> NameInsulationWalls = new HashSet<string>() { "Наруж", "фасад" };
        /// <summary>
        /// Признак что стена внутренняя
        /// </summary>
        private static HashSet<string> NameInWalls = new HashSet<string>() { "Внутрен" };
        public static bool InsulationNameWall(ECWall wall)
        {
           
            string nameWall = wall.WallType.Name;
            if(string.IsNullOrEmpty(nameWall) ) {return false;}

            foreach (var name in NameInsulationWalls)
            {
                if(nameWall.Contains(name))
                {
                    return true;
                }
            }
            return false;
        }
        /// <summary>
        /// Значит стена наверняка не наружная - увеличивает вероятность
        /// </summary>
        /// <param name="wall"></param>
        /// <returns></returns>
        public static bool InNameWall(ECWall wall)
        {

            string nameWall = wall.WallType.Name;
            if (string.IsNullOrEmpty(nameWall)) { return false; }

            foreach (var name in NameInWalls)
            {
                if (nameWall.Contains(name))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
