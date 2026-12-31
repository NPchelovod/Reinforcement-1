using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Panel=System.Windows.Controls.StackPanel;
namespace Reinforcement {
 internal static class RealLinks {
    internal static void Include(Window owner,Document host,RealHouse model){
        var links=new FilteredElementCollector(host).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
            .Where(x=>x.GetLinkDocument()!=null).ToArray();
        if(links.Length==0)throw new InvalidOperationException("Нет загруженных связей. Подключите модель фундамента в Revit или снимите флажок.");
        var dlg=new Window{Title="Связи КР · отдельные части того же дома",Owner=owner,Height=420,Width=640,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var root=new DockPanel{Margin=new Thickness(14)};
        var list=new Panel();
        list.Children.Add(new TextBlock{Text="Выберите только КР подземной части или фундамента. Совпадающие участки геометрии могут дублироваться. Оси соседних корпусов не добавляйте.",TextWrapping=TextWrapping.Wrap});
        var choices=links.Select(l=>new {link=l,check=new CheckBox{Content=l.Name,Margin=new Thickness(5),IsChecked=false}}).ToArray();
        foreach(var row in choices)list.Children.Add(row.check);
        var ok=new Button{Content="Присоединить геометрию",Padding=new Thickness(8)};
        ok.Click+=(s,e)=>dlg.DialogResult=true;DockPanel.SetDock(ok,Dock.Bottom);
        root.Children.Add(ok);root.Children.Add(new ScrollViewer{Content=list});dlg.Content=root;
        if(dlg.ShowDialog()!=true||!choices.Any(r=>r.check.IsChecked==true))throw new InvalidOperationException("Присоединение отменено.");
        long id=-1000000;
        foreach(var row in choices.Where(r=>r.check.IsChecked==true)){
            var link=row.link;var m=RealHouse.Read(link.GetLinkDocument());var tr=link.GetTotalTransform();
            if(Math.Abs(tr.BasisZ.Z-1)>1e-6)throw new InvalidOperationException("Наклонённая система координат связи.");
            double[] World(double[] data){
                var result=new double[data.Length];
                for(int j=0;j<data.Length;j+=3){
                    var p=tr.OfPoint(new XYZ(data[j],data[j+1],data[j+2])/.3048);
                    result[j]=Math.Round(p.X*.3048,5);result[j+1]=Math.Round(p.Y*.3048,5);result[j+2]=Math.Round(p.Z*.3048,5);
                }return result;
            }
            foreach(var p in m.parts){
                var b=p.box;var pts=Enumerable.Range(0,8).Select(i=>World(new[]{b[(i&1)*3],b[1+((i>>1)&1)*3],b[2+((i>>2)&1)*3]})).ToArray();
                p.box=Enumerable.Range(0,6).Select(j=>j<3?pts.Min(t=>t[j]):pts.Max(t=>t[j-3])).ToArray();
                if(p.line!=null)p.line=World(p.line);
                p.faces=p.faces.Select(World).ToList();p.holes=p.holes.Select(t=>t.Select(World).ToArray()).ToList();
                p.name=link.Name+" / ID "+p.id+" · "+p.name;p.uid=link.UniqueId+"|"+p.uid;
                p.id=id--;model.parts.Add(p);
            }
            model.warnings.Add("Связь "+link.Name+" · "+m.parts.Count+" элементов, внутренние ID отрицательные.");
            model.warnings.AddRange(m.warnings.Select(x=>link.Name+" "+x));
        }
    }
 }
}