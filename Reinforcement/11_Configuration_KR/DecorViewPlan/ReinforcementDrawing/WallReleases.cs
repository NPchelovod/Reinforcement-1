using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    // Храним только идентификаторы. Перед каждой проверкой перечитываем точки плана.
    internal sealed class WallReleases
    {
        internal sealed class Plan
        {
            internal string Id;
            public string Name { get; set; }
        }
        private string _plan;
        private HashSet<string> _selection;
        internal string Description;
        internal bool IsSelection=>_selection!=null;

        internal static List<Plan> Plans(UIDocument ui)
        {
            var result=new FilteredElementCollector(ui.Document).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .Where(v=>!v.IsTemplate && (v.ViewType==ViewType.FloorPlan || v.ViewType==ViewType.EngineeringPlan))
                .OrderByDescending(v=>v.Id==ui.ActiveView.Id).ThenByDescending(v=>v.Name.IndexOf("выпуск",StringComparison.OrdinalIgnoreCase)>=0)
                .ThenBy(v=>v.Name).Select(v=>new Plan{Id=v.UniqueId,Name=v.Name}).ToList();
            return result;
        }

        private static IEnumerable<FamilyInstance> Points(ViewPlan plan) =>
            new FilteredElementCollector(plan.Document,plan.Id).OfClass(typeof(FamilyInstance))
                .OfCategory(BuiltInCategory.OST_DetailComponents).Cast<FamilyInstance>()
                .Where(f=>f.SuperComponent==null && f.Symbol.FamilyName=="ЕС_А-01_Точка" && f.Location is LocationPoint);
        internal static double Diameter(FamilyInstance f)
        {
            var p=f.LookupParameter("• Диаметр");
            return p?.StorageType==StorageType.Double?p.AsDouble()*304.8:0;
        }
        internal static WallReleases Load(UIDocument ui,string planId,bool onlySelected)
        {
            var doc=ui.Document;
            var plan=(string.IsNullOrEmpty(planId)?ui.ActiveView:doc.GetElement(planId)) as ViewPlan;
            if(plan==null || plan.IsTemplate)throw new InvalidOperationException("Откройте план выпусков или выберите его из списка.");
            var selected=new HashSet<ElementId>(ui.Selection.GetElementIds());
            if(onlySelected && (plan.Id!=ui.ActiveView.Id || selected.Count==0))
                throw new InvalidOperationException("Сначала выделите выпуски на выбранном плане.");
            var points=Points(plan).Where(f=>!onlySelected || selected.Contains(f.Id)).ToList();
            if(points.Count==0)throw new InvalidOperationException("Не найдены видимые экземпляры ЕС_А-01_Точка. Проверьте план и выделение.");
            var groups=points.GroupBy(f=>Math.Round(Diameter(f),2)).OrderBy(g=>g.Key).Select(g=>$"Ø{g.Key} × {g.Count()}");
            return new WallReleases{_plan=plan.UniqueId,_selection=onlySelected?new HashSet<string>(points.Select(f=>f.UniqueId)):null,
                Description=$"{plan.Name} · "+(onlySelected?"выбрано ":"весь вид ")+points.Count+" · "+string.Join(", ",groups)};
        }

        internal List<(double Along,double Depth,double D)> Read(View section)
        {
            if(!(section.Document.GetElement(_plan) is ViewPlan plan))throw new InvalidOperationException("Загрузите план выпусков заново в этом проекте.");
            var points=Points(plan).Where(f=>_selection==null || _selection.Contains(f.UniqueId)).ToList();
            if(points.Count==0 || (_selection!=null && points.Count!=_selection.Count))
                throw new InvalidOperationException("Точки удалены или скрыты. Проверьте исходный план и повторите загрузку.");
            return points.Select(f=>{
                var p=((LocationPoint)f.Location).Point;
                return (p.DotProduct(section.RightDirection)*304.8,p.DotProduct(section.ViewDirection)*304.8,Diameter(f));
            }).ToList();
        }
    }
}
