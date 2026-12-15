using System;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    public static partial class ParameterHelper
    {
        public static bool TrySetText(Parameter parameter, string value, out string reason)
        {
            reason = null;
            if (parameter == null) reason = "Параметр не найден или имя неоднозначно";
            else if (parameter.IsReadOnly) reason = "Параметр доступен только для чтения";
            else if (parameter.StorageType != StorageType.String) reason = "Параметр должен содержать текст";
            if (reason != null) return false;
            if (parameter.Set(value ?? string.Empty)) return true;
            reason = "Revit не записал значение параметра"; return false;
        }
    }
}
