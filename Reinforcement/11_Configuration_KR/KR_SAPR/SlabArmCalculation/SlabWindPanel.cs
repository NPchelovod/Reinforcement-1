using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Reinforcement
{
    internal sealed class SlabWindPanel : StackPanel
    {
        private readonly ComboBox model = Choice("По модели", "Все стены шарнирные", "По модели + сравнение с шарнирами");
        private readonly ComboBox method = Choice("Без ветра", "Средний ветер по высоте", "Заданные силы этажа");
        private readonly ComboBox terrain = Choice("A","B","C");
        private readonly ComboBox direction = Choice("±X и ±Y","±X","±Y");
        private readonly TextBox ground = Input("0"), height = Input(""), strip = Input("3"),
            w0 = Input("0,30"), front = Input("0,8"), back = Input("0,5"), factor = Input("1"),
            fx = Input(""), fy = Input("");
        private readonly StackPanel body = new StackPanel(), auto = new StackPanel();
        private readonly WrapPanel manual = new WrapPanel();
        private readonly TextBlock preview = Hint("");
        private double top;

        internal void LockHinged() { model.SelectedIndex=1; model.IsEnabled=false; }

        public int SupportModel => model.SelectedIndex;
        private static TextBox Input(string value) => new TextBox { Text=value,Width=69,Height=25,VerticalContentAlignment=VerticalAlignment.Center };
        private static ComboBox Choice(params string[] choices) => new ComboBox { ItemsSource=choices, SelectedIndex=0, Height=26 };
        private static TextBlock Hint(string text) => new TextBlock { Text=text, TextWrapping=TextWrapping.Wrap,
            Foreground=Brushes.DarkSlateGray, Margin=new Thickness(0,3,0,4), FontSize=12 };
        private static void Field(Panel row, string label, Control input)
        {
            row.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,3,6,3)});
            input.Margin=new Thickness(0,3,14,3);
            row.Children.Add(input);
        }

        public SlabWindPanel(Action invalidate)
        {
            Margin=new Thickness(0,4,0,4);
            var row=new WrapPanel();
            Field(row,"Повороты на стенах",model); Field(row,"Ветер",method);
            model.ToolTip="Сравнение оставляет в изополях основную схему. Для карт второго расчёта выберите «Все стены шарнирные».";
            Children.Add(row);
            Children.Add(body);
            terrain.SelectedIndex=1;
            var level=new WrapPanel();
            Field(level,"Земля, м",ground);Field(level,"H здания, м",height);Field(level,"Полоса фасада, м",strip);
            auto.Children.Add(level);
            auto.Children.Add(preview);
            var pressure=new WrapPanel();
            Field(pressure,"Местность",terrain);Field(pressure,"w₀, кПа",w0);Field(pressure,"Множитель",factor);
            auto.Children.Add(pressure);
            auto.Children.Add(Hint("Средняя составляющая по СП 20, разд. 11. Проверьте исходные значения. Высоты от земли, отметка земли от внутреннего нуля Revit. Полоса — половины высот смежных этажей, на кровле обычно половина нижнего. Пульсация и коэффициенты сочетаний автоматически не добавляются."));
            body.Children.Add(auto);
            Field(manual,"|Fx|, кН",fx);Field(manual,"|Fy|, кН",fy);
            manual.Children.Add(Hint("Равнодействующая на этот этаж в каждом направлении с вашими коэффициентами."));
            body.Children.Add(manual);
            var forces=new WrapPanel();
            Field(forces,"Направления",direction);Field(forces,"Напор c₁",front);Field(forces,"Отсос |c₂|",back);
            body.Children.Add(forces);
            body.Children.Add(Hint("Коэффициенты фасадов заданы для примера. При ручном вводе используется только их пропорция. Берётся силуэт выбранной плиты. Опоры диска неподвижны в плане. Оценка As не учитывает перекос каркаса и не заменяет пространственный расчёт."));
            foreach(var control in new[]{model,method,terrain,direction})
                control.SelectionChanged+=(s,e)=>{ Refresh(); invalidate(); };
            foreach(var field in new[]{ground,height,strip,w0,factor,front,back,fx,fy})
                field.TextChanged+=(s,e)=>{ Refresh(); invalidate(); };
            Refresh();
        }

        public void SetPlate(double elevation)
        {
            top=elevation;
            Refresh();
        }

        private void Refresh()
        {
            body.Visibility=method.SelectedIndex==0?Visibility.Collapsed:Visibility.Visible;
            auto.Visibility=method.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
            manual.Visibility=method.SelectedIndex==2?Visibility.Visible:Visibility.Collapsed;
            fx.IsEnabled=direction.SelectedIndex!=2;
            fy.IsEnabled=direction.SelectedIndex!=1;
            preview.Text=PlateSection.Finite(top) && Read(ground,out double g)
                ? $"Верх плиты ≈ {top:0.###} м от внутреннего нуля. Высота z ≈ {top-g:0.###} м. При расчёте используется отметка верхней грани."
                : "Высота z определяется по верхней грани выбранной плиты при расчёте.";
        }

        private static bool Read(TextBox box,out double v) =>
            double.TryParse(box.Text.Trim().Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out v)
            && PlateSection.Finite(v);

        public SlabWindInput ReadOptions(SlabSupportMode supports)
        {
            if (supports!=SlabSupportMode.Walls && (method.SelectedIndex!=0 || SupportModel!=0))
                throw new ArgumentException("Для ветра и изменения поворотов выберите опоры «Стены и колонны».");
            if (method.SelectedIndex==0)return null;
            double Value(TextBox box, string name, double min, double max)
            {
                if(!Read(box,out double v) || v<min || v>max)
                    throw new ArgumentException($"Проверьте поле «{name}». Допустимо {min}…{max}.");
                return v;
            }
            var opt=new SlabWindInput
            {
                Manual=method.SelectedIndex==2, Direction=direction.SelectedIndex,
                Front=Value(front,"напор",0,10),Back=Value(back,"отсос",0,10)
            };
            if(opt.Front+opt.Back<=0)throw new ArgumentException("Оба коэффициента фасадов не могут быть нулевыми.");
            if(opt.Manual)
            {
                if(fx.IsEnabled)opt.Fx=Value(fx,"Fx",.001,1e6);
                if(fy.IsEnabled)opt.Fy=Value(fy,"Fy",.001,1e6);
            }
            else
            {
                opt.Ground=Value(ground,"земля",-10000,10000);
                opt.Height=Value(height,"H здания от земли, м",.1,300);
                opt.Strip=Value(strip,"полоса фасада",.01,opt.Height);
                opt.W0=Value(w0,"w₀",.001,10);
                opt.Factor=Value(factor,"множитель",.001,10);
                opt.Terrain=terrain.SelectedIndex;
            }
            return opt;
        }
    }

    // Параметры одного повторяющегося плана. Ветер вводится на весь дом.
    internal sealed class SlabSpacePanel : StackPanel
    {
        private readonly CheckBox enabled=Flag("Дом 3D · совместный расчёт плиты и опор");
        private readonly CheckBox joint=Flag("Упругий стык"), join=Flag("Связи стен ядра"),
            weight=Flag("Вес опор"), wide=Flag("Низ Дж 300 мм");
        private readonly ComboBox profile=Choice("Общий","Шахтёров 3","Солнечный 5.1","Без снижения E");
        private readonly ComboBox mesh=Choice("Без сгущения","Торцы Дж","Все торцы · проверка");
        private readonly ComboBox wind=Choice("Только вертикаль","Пять случаев · V, V±X, V±Y");
        private readonly TextBox count=Box(""),level=Box(""),height=Box("3000"),heights=Box("",207),
            modulus=Box("30"),slab=Box("0,30"),vertical=Box("0,48"),foundation=Box("0",82),
            fx=Box("",84),fy=Box("",84),ex=Box("0"),ey=Box("0"),zx=Box("59%"),zy=Box("59%"),factor=Box("1");
        private readonly StackPanel body=new StackPanel(),forces=new StackPanel();
        private readonly DjSpaceInput inherited;
        private readonly Action invalidate;
        private static TextBox Box(string value,int width=62)=>new TextBox{Text=value,Width=width,Height=25,VerticalContentAlignment=VerticalAlignment.Center};
        private static CheckBox Flag(string name)=>new CheckBox{Content=name,IsChecked=true,Margin=new Thickness(0,4,14,4)};
        private static ComboBox Choice(params string[] names)=>new ComboBox{ItemsSource=names,SelectedIndex=0,Height=26,MinWidth=120};
        private static TextBlock Note(string s)=>new TextBlock{Text=s,TextWrapping=TextWrapping.Wrap,Foreground=Brushes.DarkSlateGray,FontSize=12,Margin=new Thickness(0,3,0,5)};
        private void Row(Panel panel,params object[] fields)
        {
            var row=new WrapPanel();
            foreach(var item in fields)
            {
                if(item is string s)row.Children.Add(new TextBlock{Text=s,Margin=new Thickness(0,5,6,4)});
                else
                {
                    var control=(Control)item;
                    control.Margin=new Thickness(0,3,12,3);
                    row.Children.Add(control);
                    if(control is TextBox t)t.TextChanged+=(sender,e)=>invalidate();
                    if(control is ComboBox b)b.SelectionChanged+=(sender,e)=>invalidate();
                    if(control is CheckBox c)c.Click+=(sender,e)=>invalidate();
                }
            }
            panel.Children.Add(row);
        }
        internal bool Active=>enabled.IsChecked==true;
        internal SlabSpacePanel(string title,DjSpaceInput source,DjOptions variant,Action changed)
        {
            inherited=source;
            invalidate=changed;
            enabled.IsChecked=source!=null;
            enabled.IsEnabled=source==null;
            Children.Add(enabled);Children.Add(body);
            Row(body,"Профиль",profile,"k плиты",slab,"k вертикалей",vertical,"KΣ основания, кН/мм",foundation);
            Row(body,"Ярусов",count,"Плита №",level,"Высота, мм",height,"E опор, ГПа",modulus);
            Row(body,"Высоты снизу, мм",heights,"Сетка",mesh);
            Row(body,joint,join,weight,wide);
            body.Children.Add(Note("Проверьте номер плиты и число ярусов от основания. Поле высот необязательно, например 3200 2*3000 2050. План, q и линейные нагрузки повторяются на всех ярусах. KΣ = 0 — неподвижное основание. Коэффициенты опытные."));
            if(source!=null)
            {
                wind.ItemsSource=new[]{"Как в Вариаторе · "+source.Case,"Пять случаев · V, V±X, V±Y"};
                wind.SelectedIndex=0;
            }
            Row(body,"Загружение",wind);
            body.Children.Add(forces);
            Row(forces,"|Fx|, кН",fx,"Центр X",zx,"e по Y, м",ex,"Множитель ветра",factor);
            Row(forces,"|Fy|, кН",fy,"Центр Y",zy,"e по X, м",ey);
            forces.Children.Add(Note("Укажите модули сил на всё здание, высоты равнодействующих от основания в м или % и смещения от центра габарита. Обратные ветры зеркальны. В огибающей As и M/Mlim, остальные поля по вертикали. Сочетания РСУ и пульсация не определяются."));
            profile.SelectionChanged+=(sender,e)=>Preset();
            profile.SelectedIndex=(int)DjRigidity.Identify(title);
            Preset();
            if(variant!=null)
            {
                var rig=source?.Rigidity??variant.Rigidity;
                SetRigidity(rig);
                count.Text=(source?.Floors??variant.Floors).ToString();
                level.Text=(source?.Level??variant.Level).ToString();
                height.Text=F(source?.H??variant.StoreyMm);
                modulus.Text=F((source?.E??variant.ModulusMpa)/1000);
                wide.IsChecked=(source?.BottomWidth??variant.BottomWidth)==300;
                heights.Text=source?.HeightsMm==null?"":string.Join(" ",source.HeightsMm.Select(F));
            }
            if(source!=null)
            {
                joint.IsChecked=source.FlexibleJoint;join.IsChecked=source.JoinWalls;weight.IsChecked=source.MemberWeight;
                mesh.SelectedIndex=(int)source.Refinement;
                if(source.HasWind)
                {
                    bool x=source.Direction<2;
                    if(source.ForceKn>0)(x?fx:fy).Text=F(source.ForceKn);
                    (x?ex:ey).Text=F(source.Offset);
                    (x?zx:zy).Text=F(source.CenterRatio*100)+"%";
                }
            }
            void Toggle()
            {
                body.Visibility=Active?Visibility.Visible:Visibility.Collapsed;
                forces.Visibility=wind.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
            }
            enabled.Click+=(sender,e)=>{Toggle();changed();};
            wind.SelectionChanged+=(sender,e)=>Toggle();
            Toggle();
        }
        private static string F(double x)=>x.ToString("0.########",CultureInfo.CurrentCulture);
        private void SetRigidity(DjRigidity rig)
        {
            slab.Text=F(rig.PlateFactor);vertical.Text=F(rig.VerticalFactor);foundation.Text=F(rig.BaseKnMm);
        }
        private void Preset()
        {
            var type=(DjProfile)profile.SelectedIndex;
            SetRigidity(DjRigidity.Preset(type));
            bool sh=type==DjProfile.Shakhterov3,sol=type==DjProfile.Solar51;
            count.Text=sh?"24":sol?"25":"";
            height.Text=sh?"3150":"3000";
            heights.Text=sh?"5800 4550 4350 19*3150 3000 2500":sol?"3200 3400 22*3000 2050":"";
            fx.Text=sh?F(193.053*9.80665):sol?F(102.502*9.80665):"";
            fy.Text=sh?F(164.386*9.80665):sol?F(159.042*9.80665):"";
            zx.Text=sh?F(41.3813+5.65):sol?F(39.6266+4.55):"59%";
            zy.Text=sh?F(41.8721+5.65):sol?F(38.8283+4.55):"59%";
            ex.Text=sh?F(13.9884+1.692488-31.19249/2):sol?F(9.28822-9.3):"0";
            ey.Text=sh?F(13.13405+.44-27.3/2):sol?F(14.13635-28.275/2):"0";
            factor.Text="1";
        }
        internal void FloorChanged(double top,double[] elevations)
        {
            if(inherited!=null || !PlateSection.Finite(top))return;
            bool generic=profile.SelectedIndex==0 || profile.SelectedIndex==3;
            int[] steps=elevations.Where(PlateSection.Finite).Select(z=>(int)Math.Round(z*10)).Distinct().OrderBy(z=>z).ToArray();
            if(generic)count.Text=steps.Length.ToString();
            int index=Array.IndexOf(steps,(int)Math.Round(top*10));
            level.Text=index<0?"":(index+1).ToString();
        }
        internal DjSpaceInput Read()
        {
            if(!Active)return null;
            double Val(TextBox b,string name,double min,double max,bool integer=false)
            {
                if(!double.TryParse(b.Text.Trim().Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double v)
                    || !(v>=min && v<=max) || integer && Math.Truncate(v)!=v)
                    throw new ArgumentException($"Проверьте поле «{name}». Диапазон {min}…{max}.");
                return v;
            }
            int n=(int)Val(count,"Ярусов",1,150,true);
            var cfg=new DjSpaceInput{Floors=n,Level=(int)Val(level,"Плита №",1,n,true),H=Val(height,"Высота",500,15000),
                HeightsMm=DjSpaceInput.ParseHeights(heights.Text,n),E=1000*Val(modulus,"E",.1,100),
                Rigidity=new DjRigidity(Val(slab,"k плиты",.1,2),Val(vertical,"k вертикалей",.1,2),Val(foundation,"KΣ",0,1e9)),
                JoinWalls=join.IsChecked==true,MemberWeight=weight.IsChecked==true,FlexibleJoint=joint.IsChecked==true,
                BottomWidth=wide.IsChecked==true?300:250,Refinement=(DjRefinement)mesh.SelectedIndex};
            if(wind.SelectedIndex==1)
            {
                double mult=Val(factor,"Множитель",.01,10);
                cfg.Sweep=Enumerable.Range(0,4).Select(i=>new DjSpaceInput.WindDirection{
                    Force=Val(i<2?fx:fy,i<2?"Fx":"Fy",.001,1e6)*mult,
                    Center=DjSpaceInput.ParseCenter((i<2?zx:zy).Text,cfg.TotalHeight),
                    Eccentricity=Val(i<2?ex:ey,"e",-200,200)}).ToArray();
            }
            else if(inherited!=null)
            {
                cfg.ForceKn=inherited.ForceKn;cfg.CenterRatio=inherited.CenterRatio;cfg.Direction=inherited.Direction;
                cfg.Pressure=inherited.Pressure;cfg.Offset=inherited.Offset;
            }
            return cfg;
        }
    }
}
