using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Diagnostics;
using System.Collections.Generic;
using Newtonsoft.Json;
namespace Reinforcement {
 internal sealed partial class VariatorWindow {
    private readonly TextBox realStep=Box("400"),realQ=Box("4,5"),realSpring=Box("0"),realEP=Box("9000"),realEW=Box("14400"),realLog=Report();
    private readonly CheckBox realLinks=Check("Подключить выбранные загруженные связи КР",false);
    private readonly CheckBox realDrops=Check("Монолитные утолщения под плитами · только при полном совпадении нижнего участка",false);
    private readonly CheckBox realFix=Check("Условно закрепить головы свай или нижнюю плиту",false);
    readonly TextBox realId=Box(""),realDx=Box("0"),realDy=Box("400");
    readonly CheckBox realLearn=Check("Дообучение на этом ПК · экспериментальная оценка, без изменения проекта",true);
    readonly TextBox realDir=Box(RealLearning.Home);
    readonly StackPanel realButtons=new StackPanel();
    DockPanel ActualTab(){
        realLog.TextWrapping=TextWrapping.Wrap;realLog.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        var root=new DockPanel();DockPanel.SetDock(realButtons,Dock.Top);root.Children.Add(realButtons);
        realButtons.Children.Add(Note("Поэтажная схема активного КР. Без копирования типового плана. Открытые связи АР, лестницы, балки и геология не включаются. Одна вертикальная нагрузка."));
        var fields=new WrapPanel();
        void Field(string label,TextBox box){fields.Children.Add(Note(" "+label+" "));box.Width=68;fields.Children.Add(box);}
        Field("Шаг, мм",realStep);Field("q сверх веса, кПа",realQ);Field("K сваи, кН/мм",realSpring);
        Field("E плиты, МПа",realEP);Field("E стен, МПа",realEW);
        realButtons.Children.Add(fields);realButtons.Children.Add(realFix);realButtons.Children.Add(realLinks);realButtons.Children.Add(realDrops);
        realButtons.Children.Add(Note("Без основания доступна геометрия. Для сравнения выберите вариант на вкладке «План». Изменяются только опоры непосредственно под выбранной плитой. Исходный RVT не редактируется."));
        realButtons.Children.Add(realLearn);
        var pick=new DockPanel();var browse=Btn("Папка…");DockPanel.SetDock(browse,Dock.Right);
        browse.Click+=(s,e)=>{using(var dlg=new System.Windows.Forms.FolderBrowserDialog{Description="Папка расчётов",SelectedPath=realDir.Text})
            if(dlg.ShowDialog()==System.Windows.Forms.DialogResult.OK)realDir.Text=dlg.SelectedPath;};
        pick.Children.Add(browse);pick.Children.Add(realDir);realButtons.Children.Add(pick);
        var row=new WrapPanel();realButtons.Children.Add(row);
        void Add(string label,Action act){var b=Btn(label);row.Children.Add(b);b.Click+=(s,e)=>act();}
        Add("Собрать · HTML и TXT",()=>Actual(0));
        Add("Рассчитать в ЛИРА",()=>Actual(1));
        Add("Проверить вариант",()=>Actual(2));
        Add("Прочитать усилия",()=>ActualRead(false));
        Add("Прочитать подбор As",()=>ActualRead(true));
        var shiftRow=new WrapPanel();realButtons.Children.Add(shiftRow);
        void ShiftField(string label,TextBox t){shiftRow.Children.Add(Note(" "+label+" "));t.Width=94;shiftRow.Children.Add(t);}
        ShiftField("Проба по ID стены",realId);ShiftField("ΔX, мм",realDx);ShiftField("ΔY, мм",realDy);
        var probe=Btn("Сравнить сдвиг в ЛИРА");probe.Click+=(s,e)=>Actual(3);shiftRow.Children.Add(probe);
        realLog.Text="Сдвиг выполняется только в копии схемы. Проверьте проёмы, АР и непрерывность по этажам. Банк аналогов хранится локально в профиле ENSBIM.";
        var pre=Btn("Прогноз без ЛИРА");pre.Click+=(s,e)=>Actual(4);shiftRow.Children.Add(pre);
        root.Children.Add(realLog);return root;
    }
    void ActualRead(bool design){
        if(busy)return;
        var dlg=new Microsoft.Win32.OpenFileDialog{Title="Выберите карту КЭ исходного экспорта",Filter="Связь Revit и ЛИРА|*.ens.json"};
        if(dlg.ShowDialog(this)!=true)return;
        string file=dlg.FileName;bool learn=realLearn.IsChecked==true;
        Post(doc=>{
            var map=RealMesh.Read<RealMesh>(file);
            if(map==null||!string.Equals(System.IO.Path.GetFileName(file),map.job+".ens.json",StringComparison.OrdinalIgnoreCase)||map.project!=Host.Title||map.ids.Where(p=>p.Key>0).Any(p=>Host.GetElement(new Autodesk.Revit.DB.ElementId(p.Key))?.UniqueId!=p.Value))
                throw new InvalidOperationException("Файл относится к другой версии модели. Пересоберите КР.");
            Dispatcher.BeginInvoke(new Action(async ()=>{
                try{
                    string dir=System.IO.Path.GetDirectoryName(file);
                    status.Text="Чтение результатов ЛИРА…";
                    var t=await Task.Run(()=>RealReview.Receive(map,dir,design,learn));
                    realLog.Text=t+"\n"+dir;
                    ShowReal(System.IO.Path.Combine(dir,map.job+(design?"-подбор":"-расчёт")+".html"));
                    status.Text=t;
                }catch(Exception ex){status.Text=realLog.Text=ex.GetBaseException().Message;}
                finally{if(!closed)SetBusy(false);}
            }));
        });
    }
    static void ShowReal(string file){Process.Start(new ProcessStartInfo(file){UseShellExecute=true});}
    void Actual(int mode){
        if(busy)return;
        var outDir=realDir.Text.Trim();
        if(!System.IO.Path.IsPathRooted(outDir)){realLog.Text="Укажите полный путь к папке.";return;}
        Post(doc=>{
            double ReadField(TextBox t){
                if(!double.TryParse(t.Text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out double x)||!PlateSection.Finite(x))
                    throw new ArgumentException("Проверьте ввод "+t.Text);
                return x;
            }
            var opt=new RealConfig{step=ReadField(realStep)/1000,q=ReadField(realQ),fixedBase=realFix.IsChecked==true,mergeDrops=realDrops.IsChecked==true,
                kPile=ReadField(realSpring),Ep=ReadField(realEP),Ew=ReadField(realEW),note="Поэтажная сетка КР. Стены по оси, вертикали между плитами, сваи представлены головами."};
            var item=variants.SelectedItem as DjVariant;
            bool byId=mode==3||mode==4&&!string.IsNullOrWhiteSpace(realId.Text);
            if(mode==4&&realLearn.IsChecked!=true)throw new ArgumentException("Включите локальное обучение для предварительной проверки.");
            if((mode==2||mode==4&&!byId)&&(input==null||item==null||item.Baseline||item.Failed||Host.GetElement(floorUid)?.VersionGuid!=slabVersion))
                throw new InvalidOperationException("Нужен актуальный вариант подбора с изменённой расстановкой.");
            status.Text="Чтение перекрытий, стен и фундамента…";
            if(preview!=null&&Host.GetElement(floorUid)?.VersionGuid!=slabVersion)throw new InvalidOperationException("Изменена выбранная плита. Обновите прогноз.");
            var model=RealHouse.Read(Host);if(realLinks.IsChecked==true)RealLinks.Include(this,Host,model);
            var trial=mode==2||mode==4&&!byId?Trial(model,opt,item):null;
            if(byId){
                if(!long.TryParse(realId.Text.Trim(),out long id)||id<=0)throw new ArgumentException("Введите ID опоры текущего КР.");
                trial=RealLearning.Shift(model,opt,id,ReadField(realDx)/1000,ReadField(realDy)/1000);
            }
            Dispatcher.BeginInvoke(new Action(()=>ActualAsync(model,opt,trial,outDir,mode)));
        });
    }
    RealConfig Trial(RealHouse house,RealConfig opt,DjVariant item){
        var trial=JsonConvert.DeserializeObject<RealConfig>(JsonConvert.SerializeObject(opt));
        var dif=new DjChanges(input,item);
        var floor=house.parts.Single(p=>p.id==input.FloorId);
        double top=floor.box[5];
        var lower=house.parts.Where(p=>RealMesh.Plate(p)&&p.box[5]<top-1.5&&p.box[3]>floor.box[0]&&p.box[4]>floor.box[1]&&p.box[0]<floor.box[3]&&p.box[1]<floor.box[4])
            .Where(p=>p.faces.Sum(t=>Math.Abs((t[3]-t[0])*(t[7]-t[1])-(t[6]-t[0])*(t[4]-t[1]))/2)>Math.Min(30,Math.Max(5,(floor.box[3]-floor.box[0])*(floor.box[4]-floor.box[1])*.1)))
            .OrderByDescending(p=>p.box[5]).FirstOrDefault();
        if(lower==null)throw new InvalidOperationException("Нет нижней плиты для пробы.");
        double bottom=lower.box[5];
        foreach(var a in dif.Removed){
            var wall=house.parts.FirstOrDefault(p=>p.id==a.Id);
            if(wall==null||!RealMesh.Wall(wall)||Math.Abs(wall.box[2]-bottom)>.6||Math.Abs(wall.box[5]-top)>.6)
                throw new InvalidOperationException("Неоднозначная опора или сквозная стена "+a.Id+". Проверьте этаж.");
            trial.removed.Add(a.Id);
        }
        foreach(var a in dif.Proposed){
            long id=-1-trial.additions.Count;
            double x=a.Center.X/1000,y=a.Center.Y/1000,u=a.U*a.Length/2000,v=a.V*a.Length/2000;
            trial.additions.Add(new RealPart{kind="wall",dj=true,id=id,uid="trial"+id,name="Проба Дж "+(-id),
                box=new[]{x-Math.Abs(u),y-Math.Abs(v),bottom,x+Math.Abs(u),y+Math.Abs(v),top-floor.width},
                width=a.Width/1000,line=new[]{x-u,y-v,bottom,x+u,y+v,bottom}});
        }
        if(trial.removed.Count+trial.additions.Count==0)throw new ArgumentException("План пилонов не изменён.");
        trial.note+=$" Изменение только яруса {bottom:0.###}…{top:0.###} м, минус {trial.removed.Count}, плюс {trial.additions.Count}. Толщина плиты исходная.";
        return trial;
    }
    async void ActualAsync(RealHouse house,RealConfig opt,RealConfig trial,string dir,int mode){
        if(closed)return;
        var ct=cancellation=new CancellationTokenSource();stop.IsEnabled=true;
        try{
            string key="ENS"+DateTime.Now.ToString("yyMMddHHmmssfff");
            dir=System.IO.Path.Combine(dir,key);Directory.CreateDirectory(dir);
            realLog.Text=dir+"\n";
            void Say(string t){status.Text=t;}
            Say("Сборка узлов и контроль опирания…");
            await Task.Run(()=>RealMesh.Save(System.IO.Path.Combine(dir,key+".rvt.json"),house));
            RealMesh current=null,original=null;
            bool learn=realLearn.IsChecked==true;
            var forecast=mode<3&&preview?.Item==variants.SelectedItem?preview?.Field:null;long sourceId=input?.FloorId??0;bool baseline=preview?.Item.Baseline==true;
            foreach(var config in trial==null?new[]{opt}:new[]{opt,trial}){
                bool test=config==trial;
                var name=key+(test?"B":"A");
                string prior="";var mesh=await Task.Run(()=>{
                    var m=RealMesh.Build(house,config,name);
                    if(m.cells.Count==0)throw new InvalidOperationException("Нет связной модели.");
                    if(test&&config.additions.Any(p=>!m.cells.Any(c=>c.id==p.id)))throw new InvalidOperationException("Пробный пилон исчез из сетки. Уменьшите шаг.");
                    if(forecast!=null&&baseline!=test)RealForecast.Attach(m,sourceId,forecast);
                    if(learn){
                        prior=RealLearning.Predict(m,dir,RealLearning.Home,false,original)+RealLearning.Predict(m,dir,RealLearning.Home,true,original);
                        if(test)prior+=" "+RealLearning.Pylons(original,m,dir,RealLearning.Home,false);
                    }
                    m.Write(dir);RealView.Write(m,System.IO.Path.Combine(dir,name+".html"));return m;
                },ct.Token);
                current=mesh;ct.Token.ThrowIfCancellationRequested();
                realLog.Text+=prior+"\n"+name+" · "+mesh.status+"\n"+string.Join("\n",mesh.warnings.Take(5))+"\n";
                if(mode>0&&mode<4){
                    if(!mesh.Ready)throw new InvalidOperationException("Не задано основание. Сохранена геометрия.");
                    if(mesh.unsupported>0||mesh.missing>0||mesh.overlap>0||mesh.warnings.Any(x=>x.StartsWith("Свая вне")||x.StartsWith("Фундаментная"))){
                        if(MessageBox.Show(this,mesh.status+"\nЕсть исключения. Продолжить только как диагностический расчёт?","Неполная схема",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                    }
                    string stats=await RealReview.Calculate(mesh,dir,Say,ct.Token,learn);
                    realLog.Text+=stats+"\n";
                    if(test){
                        realLog.Text+=await Task.Run(()=>RealReview.Compare(original,mesh,dir))+"\n";
                        if(learn)realLog.Text+=await Task.Run(()=>RealLearning.Pylons(original,mesh,dir,RealLearning.Home,true))+"\n";
                    }
                }
                if(!test)original=mesh;
            }
            realLog.ScrollToEnd();
            Say("Результаты · "+dir);ShowReal(System.IO.Path.Combine(dir,current.job+(mode==0||mode==4?"":mode>=2?"-разница":"-расчёт")+".html"));
        }catch(OperationCanceledException){status.Text="Ожидание остановлено. Запущенный расчёт ЛИРА продолжается отдельно.";}
        catch(Exception ex){status.Text=ex.GetBaseException().Message;realLog.Text+="\n"+status.Text;}
        finally{cancellation=null;ct.Dispose();if(!closed)SetBusy(false);}
    }
 }
}