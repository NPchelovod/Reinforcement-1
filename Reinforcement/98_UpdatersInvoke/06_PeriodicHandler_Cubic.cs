using System;
using System.Collections.Generic;
using System.Globalization;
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

            if (AnyChangeClass.IsCentralUpdateInProgress) { return; }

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

        // «№ кубика» — общий параметр: тот же GUID читает CubeReader в CubicsControls.
        static readonly Guid CubicNumberGuid = new Guid("20d4179b-f499-4be2-a100-21d861636cab");
        const string CubicNumberParamName = "№ кубика";

        /// <summary>
        /// Для новых кубиков записывает «№ кубика» = Id элемента.
        ///
        /// Включается галочкой «Заполнять «№ кубика» = Id» на вкладке «Заполнения»
        /// (по умолчанию выключена, в файл настроек не сохраняется).
        /// Настройка своя у каждого документа: переключение документов её не сбрасывает,
        /// но в модели, где галочку не ставили, нумерация не срабатывает.
        /// Срабатывает только на добавление (<see cref="ETypeChangeEl.AddedElements"/>):
        /// у существующих кубиков номер не трогаем — его могли проставить вручную.
        /// </summary>
        private static void CubicNumberWriter(DateTime dateTime, BuiltInCategory bic, Document doc, Element element, ETypeChangeEl eTypeChangeEl)
        {
            // Нумерация включается отдельно для каждого документа: в модели,
            // где галочку не ставили, Id кубиков не проставляем.
            if (!PluginSettings.IsCubicNumberEnabled(element.Document)) { return; }

            if (eTypeChangeEl != ETypeChangeEl.AddedElements) { return; }
            if (bic != _builtInCategoryCubic) { return; }
            if (!(element is FamilyInstance)) { return; }
            if (AnyChangeClass.IsCentralUpdateInProgress) { return; }

            Parameter number = FindCubicNumberParameter(element);
            if (number == null || number.IsReadOnly) { return; }

            // Параметр должен принадлежать самому экземпляру, а не его типу:
            // у типа одно значение на все кубики, и Id одного «размножился» бы по всем.
            if (number.Element != null && number.Element.Id != element.Id) { return; }

            long id = element.Id.Value;
            if (number.StorageType == StorageType.String)
            {
                SetStringIfChanged(number, id.ToString(CultureInfo.InvariantCulture));
            }
            else if (number.StorageType == StorageType.Integer &&
                     id >= int.MinValue && id <= int.MaxValue)
            {
                SetIntegerIfChanged(number, (int)id);
            }
        }

        /// <summary>«№ кубика»: сначала по GUID общего параметра, потом по имени.</summary>
        private static Parameter FindCubicNumberParameter(Element element)
        {
            Parameter parameter = element.get_Parameter(CubicNumberGuid);
            if (parameter != null) { return parameter; }

            return element.LookupParameter(CubicNumberParamName);
        }

        private static bool SetStringIfChanged(Parameter parameter, string value)
        {
            if (parameter == null || parameter.IsReadOnly || parameter.StorageType != StorageType.String)
            { return false; }
            if (parameter.HasValue && string.Equals(parameter.AsString(), value, StringComparison.Ordinal))
            { return false; }

            return parameter.Set(value);
        }

        private static bool SetIntegerIfChanged(Parameter parameter, int value)
        {
            if (parameter == null || parameter.IsReadOnly || parameter.StorageType != StorageType.Integer)
            { return false; }
            if (parameter.HasValue && parameter.AsInteger() == value) { return false; }

            return parameter.Set(value);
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