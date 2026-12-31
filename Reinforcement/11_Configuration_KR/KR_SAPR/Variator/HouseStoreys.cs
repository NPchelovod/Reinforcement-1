using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Globalization;
using System.Collections.Generic;
using DB=Autodesk.Revit.DB;

namespace Reinforcement
{
    internal static class HouseStoreys
    {
        internal static SlabWallLoads Choose(Window owner,DB.Document host,SlabWallSource source)
        {
            if(source==null)throw new InvalidOperationException("Выберите источник АР.");
            var types=SlabWallLoads.Types(host,source);
            var dlg=new Window{Title="Нагрузка стен · "+source,Owner=owner,Width=680,Height=550,WindowStartupLocation=WindowStartupLocation.CenterOwner};
            var root=new DockPanel{Margin=new Thickness(14)};
            var top=new StackPanel();
            top.Children.Add(new TextBlock{Text="Выберите только ненесущие стены над плитой. Исключите их из q.\nПлотность в кг/м³. Общий множитель веса стен",TextWrapping=TextWrapping.Wrap});
            var factor=new TextBox{Text="1",Margin=new Thickness(0,5,0,8)};
            top.Children.Add(factor);DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            var done=new Button{Content="Принять для расчёта дома 3D",Padding=new Thickness(8),Margin=new Thickness(0,8,0,0)};
            DockPanel.SetDock(done,Dock.Bottom);root.Children.Add(done);
            var fields=new StackPanel();
            var rows=types.Select(t=>{
                var line=new DockPanel{Margin=new Thickness(0,4,0,4)};
                var box=new CheckBox{Content=new TextBlock{Text=t.Name+" · "+t.Origin,TextWrapping=TextWrapping.Wrap},IsChecked=t.Selected&&t.Density>0};
                var rho=new TextBox{Width=80,Text=t.Density.ToString("0.##")};
                DockPanel.SetDock(rho,Dock.Left);line.Children.Add(rho);line.Children.Add(box);fields.Children.Add(line);
                return new{box,rho,t};
            }).ToArray();
            root.Children.Add(new ScrollViewer{Content=fields});dlg.Content=root;
            double Read(TextBox b,double hi){
                if(!double.TryParse(b.Text.Replace(',','.'),NumberStyles.Number & ~NumberStyles.AllowThousands,CultureInfo.InvariantCulture,out double x)||!(x>0 && x<=hi))
                    throw new ArgumentException("Проверьте поле «"+b.Text+"». Допустимо больше 0 до "+hi+".");
                return x;
            }
            SlabWallLoads result=null;
            done.Click+=(s,e)=>{
                try{
                    result=new SlabWallLoads{Source=source,Factor=Read(factor,10)};
                    foreach(var row in rows.Where(x=>x.box.IsChecked==true))result.Densities[row.t.Uid]=Read(row.rho,10000);
                    if(result.Densities.Count==0)throw new ArgumentException("Выберите типы стен.");
                    dlg.DialogResult=true;
                }catch(ArgumentException ex){MessageBox.Show(dlg,ex.Message);}
            };
            if(dlg.ShowDialog()!=true)throw new InvalidOperationException("Выбор стен отменён.");
            return result;
        }

        internal static HouseGrids Snapshot(DB.Document host,DjInput data,DjVariant item,DjSpaceInput cfg,
            SlabWallLoads loads,bool compare,bool widths)
        {
            var g=new HouseGrids();
            var slab=(SlabSlabInfo)data.Plate;
            if(loads!=null&&!cfg.WindOnly){
                SlabGridLoads Read(SlabFeMesh mesh){
                    var v=loads.Build(host,new[]{slab},mesh);
                    if(v.MissingKn>.001 || v.Forces.Sum()<=0)throw new InvalidOperationException("Проверьте нагрузку стен или шаг. "+v.Summary);
                    return v;
                }
                g.Main=HousePreview.Grid(data,item,cfg);g.Loads=Read(g.Main);
                if(compare){g.Fine=HousePreview.Grid(data,item,cfg,HousePreview.FineStep(data));g.FineLoads=Read(g.Fine);}
                g.Audit+="Нагрузки стен выбранной плиты повторены по высоте. ";
            }
            if(!widths)return g;
            if(!item.Baseline)throw new InvalidOperationException("Сверка сечений предусмотрена для исходной схемы. Снимите флажок для подбора.");
            double top=slab.TopZmm-Enumerable.Range(1,cfg.Level).Sum(z=>cfg.Height(z));
            var walls=new DB.FilteredElementCollector(host).OfClass(typeof(DB.Wall)).Cast<DB.Wall>()
                .Where(w=>w.StructuralUsage!=DB.Structure.StructuralWallUsage.NonBearing || DjRevit.IsDj(w) || DjRevit.IsConcrete(w))
                .Select(w=>new{w,line=(w.Location as DB.LocationCurve)?.Curve as DB.Line,b=w.get_BoundingBox(null)})
                .Where(r=>r.line!=null&&r.b!=null)
                .Select(r=>new {p=r.line.GetEndPoint(0)*304.8,q=r.line.GetEndPoint(1)*304.8,low=r.b.Min.Z*304.8,high=r.b.Max.Z*304.8,
                    width=r.w.Width*304.8,holes=r.w.FindInserts(true,false,false,true).Count>0}).ToArray();
            var issues=new List<string>();int ok=0,changed=0;
            var rows=new double[cfg.Floors][];
            for(int z=1;z<=cfg.Floors;z++){
                var row=rows[z-1]=new double[item.Layout.Count];
                double mid=top+cfg.Height(z)*.5;top+=cfg.Height(z);
                foreach(var pair in item.Layout.Select((a,i)=>new{a,i}).Where(t=>t.a.Pylon&&!t.a.Column)){
                    var a=pair.a;double l=a.Length;
                    var found=walls.Where(w=>mid>w.low && mid<w.high).Where(w=>{
                        var p=new SlabPoint(w.p.X,w.p.Y);var q=new SlabPoint(w.q.X,w.q.Y);
                        double x=a.Along(p),y=a.Along(q);
                        return Math.Abs(a.Across(p))<=75&&Math.Abs(a.Across(q))<=75 &&
                            Math.Min(x,y)<=-.45*l&&Math.Max(x,y)>=.45*l&&Math.Abs(x-y)<=1.12*l;
                    }).ToArray();
                    if(found.Length!=1||found[0].holes||found[0].width<=0){
                        issues.Add(z+"/"+a.Id);continue;
                    }
                    double width=found[0].width;
                    if(Math.Abs(width-cfg.Width(a,pair.i,z))>1)changed++;
                    row[pair.i]=width;ok++;
                }
            }
            cfg.PylonWidths=rows;
            g.Audit+=$"Дж по вертикали (текущий файл) · совпало {ok}, изменены толщины {changed}. "+
                $"Без подтверждения {issues.Count}, сохранены типовые сечения. "+
                (issues.Any()?"Проверьте разрывы, проёмы и стены подвала, ярус/ID "+string.Join(", ",issues.Take(15))+". ":"")+
                "Продолжение опор условное. Сваи и плита фундамента не моделируются.";
            return g;
        }
    }
}