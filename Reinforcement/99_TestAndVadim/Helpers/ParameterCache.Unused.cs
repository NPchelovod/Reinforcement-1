using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    public sealed partial class ParameterCache
    {
        /// <summary>Сбросить общий кэш (например, после массового изменения параметров).</summary>
        public static void ResetShared()
        {
            lock (_sharedLock)
            {
                _shared = null;
            }
        }

        /// <summary>Значение параметра строкой; null — параметра нет или он пуст.</summary>
        public string GetValue(Element el, string name) => ReadValueOrNull(Find(el, name));

        /// <summary>Значение «да/нет»; null — параметра нет или значение не распознано.</summary>
        public bool? GetYesNo(Element el, string name)
        {
            Parameter p = Find(el, name);
            if (p == null) return null;

            try
            {
                if (p.StorageType == StorageType.Integer)
                    return p.AsInteger() != 0;
            }
            catch { }

            return ParseYesNo(ReadValueOrNull(p));
        }

        /// <summary>«да/нет» из строки. null — не распознано.</summary>
        public static bool? ParseYesNo(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;

            switch (text.Trim().ToLowerInvariant())
            {
                case "да":
                case "yes":
                case "true":
                case "1":
                case "y":
                    return true;
                case "нет":
                case "no":
                case "false":
                case "0":
                case "n":
                    return false;
                default:
                    return null;
            }
        }
    }
}
