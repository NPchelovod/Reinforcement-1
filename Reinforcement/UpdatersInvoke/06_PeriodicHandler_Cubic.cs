using System;

using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using static System.Windows.Forms.VisualStyles.VisualStyleElement.Rebar;
using static System.Windows.Forms.VisualStyles.VisualStyleElement.StartPanel;

namespace Reinforcement
{
    public partial class PeriodicHandler
    {
        //"Сброс согласования при перемещении закладных";
        //"При перемещении элемента семейства, содержащего 'Закладная', сбрасывает параметр 'Согласовано'.";
        private static void CubicWriter(DateTime dateTime, BuiltInCategory bic, Document doc, Element element, ETypeChangeEl eTypeChangeEl)
        {
            // «Заполнять согласование кубиков» из окна настроек (по умолчанию выключено)
            if (!PluginSettings.FillCubicApproval) { return; }

            if (bic != _builtInCategoryCubic) { return; }

            //if (eTypeChangeEl != ETypeChangeEl.GeomModifiedElements && eTypeChangeEl != ETypeChangeEl.AddedElements) { return; }
            if (eTypeChangeEl != ETypeChangeEl.GeomModifiedElements) { return; }//пусть будет так

            // Проверяем, является ли элемент экземпляром семейства
            if (!(element is FamilyInstance fi)) { return; }
            // Получаем имя семейства
            ElementType type = doc.GetElement(fi.GetTypeId()) as ElementType;
            if (type == null) { return; }
            string familyName = type.FamilyName;

            //Только для электриков
            if (string.IsNullOrEmpty(familyName)|| !familyName.Contains("Закладная ЭЛ в плит"))
            { return; }

            
            foreach (string soglasSeach in Soglass)
            {
                Parameter soglas = fi.LookupParameter(soglasSeach);
                if (soglas == null) { continue;}//можно return
                if (soglas.StorageType == StorageType.Integer)
                {
                    // Для Yes/No: 0 = false, 1 = true
                    if (soglas.AsInteger() != 0)
                    {
                        soglas.Set(0);
                    }
                }
            }

        }
        static readonly BuiltInCategory _builtInCategoryCubic = BuiltInCategory.OST_GenericModel;

        static readonly BuiltInCategory builtInCategoryCubicAnnotation = BuiltInCategory.OST_GenericAnnotation;

        public ChangePriority GetChangePriority() => ChangePriority.FloorsRoofsStructuralWalls; // приоритет не принципиален
        static readonly List<string> Soglass = new List<string>() { "Согласовано АР", "Согласовано ИОС", "Согласовано КР" };

        static readonly List<string> _familyCubicNames=new List<string>() { "кубик", "отвер", "перфорац" };

        public static bool ExistName(ICollection<string> names, string name)
        {
            foreach (string s in names)
            {
                if (name.Contains(s))
                {
                  return true;
                }
            }
            return false;
        }

        private static void CubicWriterLevel(DateTime dateTime, BuiltInCategory bic, Document doc, Element element, ETypeChangeEl eTypeChangeEl)
        {
            if (bic != _builtInCategoryCubic) { return; }
            if (eTypeChangeEl != ETypeChangeEl.GeomModifiedElements && eTypeChangeEl != ETypeChangeEl.AddedElements) { return; }

            //var cat = element.Category?.BuiltInCategory;
            //if (cat != builtInCategoryCubicAnnotation) { return; }
            string name = element.Name;
            if (string.IsNullOrEmpty(name)) { return; }
            name =name.ToLower();
           
            if (!ExistName(_familyCubicNames, name))
            { return; }

            //var check = element.get_Parameter(new Guid("467142a7-677d-439a-9bfc-4cadb8761797"));
            //if (check == null)
            //{
            //    return;
            //}
            if (!(element is FamilyInstance fi))
            {
                return; // это не экземпляр семейства, пропускаем
            }

            var level = doc.GetElement(element.LevelId) as Level;
            if( level ==null) { return; }
            var levelElevation = level.ProjectElevation;

            // 1) Отметка экземпляра относительно уровня
            var elevationParam = element.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM);
            if (elevationParam == null || elevationParam.StorageType != StorageType.Double) { return; }
            var elementElevationLevel = elevationParam.AsDouble(); // относительная высота от отметки уровня (для стен и др HEIGHT_PARAM) 


            //наверно это element.LookupParameter("Высота");
            //var elementHeight = element.get_Parameter(new Guid("60bf9b18-17f9-4b8f-b214-fc13bc7b357f")).AsDouble(); // ищем по гуиду
            // 2) "Высота" — пользовательский параметр, может отсутствовать
            var heightParam = element.LookupParameter("Высота");
            if (heightParam == null || heightParam.StorageType != StorageType.Double) { return; }
            var elementHeight = heightParam.AsDouble();


            var elementLowerElevation = levelElevation + elementElevationLevel;
            var elementUpperElevation = elementLowerElevation + elementHeight;
            Parameter levelElevationP = element.LookupParameter("Отметка пола");
            Parameter elementLowerElevationP = element.LookupParameter("Низ проема");
            Parameter elementUpperElevationP = element.LookupParameter("Верх проема");

            //как проверить старый параметр был таким же как сейчас??
            SetIfChanged(levelElevationP, levelElevation);
            SetIfChanged(elementLowerElevationP, elementLowerElevation);
            SetIfChanged(elementUpperElevationP, elementUpperElevation);

        }

        public static bool SetIfChanged(Parameter param, double newValue, double tolerance = 1e-9)
        {
            if (param == null || param.IsReadOnly)
                return false;

            // Для параметров типа Double сравниваем с допуском
            if (param.StorageType == StorageType.Double)
            {
                double oldValue = param.AsDouble();
                // Сравниваем с допуском, чтобы избежать ложных срабатываний из-за плавающей точки
                if (Math.Abs(oldValue - newValue) < tolerance)
                    return false; // Значение практически не изменилось
            }
            else
            {
                // Для других типов можно использовать строковое представление
                // (подходит для String, Integer, ElementId и т.д.)
                if (param.AsValueString() == newValue.ToString())
                    return false;
            }

            // Если дошли до сюда, значит, значение отличается — обновляем
            param.Set(newValue);
            return true;
        }
    }
}