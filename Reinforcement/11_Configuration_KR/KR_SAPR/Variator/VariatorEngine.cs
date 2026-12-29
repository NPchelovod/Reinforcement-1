using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Reinforcement
{
    internal enum DjDepth { House, Geometry, Coarse, Detailed }
    internal enum DjMode { KeepAndAdd, ExistingOnly, MoveAndAdd, Replace }

    internal enum DjProfile { General, Shakhterov3, Solar51, Nominal }

    // Одни и те же параметры при отборе схем, конденсации и уточнении плиты.
    internal sealed class DjRigidity
    {
        internal readonly double PlateFactor, VerticalFactor, BaseKnMm;

        // Опытная настройка по межэтажным перемещениям двух корпусов.
        // KΣ относится ко всему корпусу и не переносится на произвольный проект.
        internal static DjProfile Identify(string title)
        {
            var s=Regex.Replace((title ?? "").ToLowerInvariant().Replace('ё','е'),@"[^а-яa-z0-9]+"," ").Trim();
            bool sh=Regex.IsMatch(s,@"(?:^| )шахтеров (?:дск )?(?:(?:корпус|корп|к|дом) ?)?3(?!\d| \d)(?: |$)");
            bool sun=Regex.IsMatch(s,@"(?:^| )солнечный (?:дск )?(?:(?:дом|корпус|корп|к) ?)?5 1(?!\d| \d)(?: |$)");
            return sh==sun ? DjProfile.General : sh ? DjProfile.Shakhterov3 : DjProfile.Solar51;
        }

        internal static DjRigidity Preset(DjProfile profile)
        {
            if(profile==DjProfile.Nominal) return new DjRigidity(1,1);
            return new DjRigidity(foundation:profile==DjProfile.Shakhterov3 ? 32000 :
                profile==DjProfile.Solar51 ? 8000 : 0);
        }

        internal DjRigidity(double plate=.30, double vertical=.48, double foundation=0)
        {
            if (!(plate>=.1 && plate<=2 && vertical>=.1 && vertical<=2 &&
                  foundation>=0 && foundation<=1e9))
                throw new ArgumentException("Проверьте коэффициенты E и суммарную жёсткость основания.");
            PlateFactor=plate;
            VerticalFactor=vertical;
            BaseKnMm=foundation;
        }

        internal SlabConcreteClass Plate(SlabConcreteClass c) =>
            new SlabConcreteClass{Name=c.Name,Eb=c.Eb*PlateFactor,Rb=c.Rb,Rbt=c.Rbt};

        internal string Describe(bool compliant) =>
            $"k плиты {PlateFactor:G4} · " + (!compliant ? "неподвижные опоры" :
            $"k вертикалей {VerticalFactor:G4} · " + (BaseKnMm==0 ? "жёсткое основание" :
            $"KΣ {BaseKnMm:G6} кН/мм, двусторонние пружины по сечениям опор"));

        internal static double Area(DjAxis a,int width) => a.Column ? a.SectionMm2 :
            a.Length*(a.Pylon && width==300 ? Math.Max(300,a.Width) : a.Width);

        // кН/мм -> Н/мм. Нулевой ввод означает отключение податливости.
        internal double Foot(DjAxis p,int width,double totalArea)
        {
            if (BaseKnMm==0) return double.PositiveInfinity;
            double k=1000*BaseKnMm*Area(p,width)/totalArea;
            if (!(k>0 && PlateSection.Finite(k))) throw new ArgumentException("Проверьте сечения у основания.");
            return k;
        }
    }

    // Класс относится к нижнему сечению Дж. Все данные Revit уже сняты на потоке API.
    internal static class DjConcrete
    {
        // Тяжёлый бетон, СП 63.13330.2018, таблица 6.8. Половина Rb — фильтр подбора.
        private static readonly Dictionary<string,double> Rb = new Dictionary<string,double> {
            {"В3,5",2.1},{"В5",2.8},{"В7,5",4.5},{"В10",6},{"В12,5",7.5},{"В15",8.5},{"В20",11.5},{"В25",14.5},{"В30",17},
            {"В35",19.5},{"В40",22},{"В45",25},{"В50",27.5},{"В55",30},{"В60",33},
            {"В70",37},{"В80",41},{"В90",44},{"В100",47.5}
        };
        internal static IEnumerable<string> Grades => Rb.Keys.OrderBy(x=>Rb[x]);
        internal static double Limit(string grade) => grade=="В25" ? 7.3 : .5*Rb[grade];
        private static readonly Regex Mark = new Regex(
            @"(?:(?<![\p{L}\d])|(?<=бетон)|(?<=concrete))[ВB]\s*[-:]?\s*(\d{1,3}(?:[.,]\d+)?)(?!\d|[.,]\d)(?=$|[^\p{L}\d]|[FW]\d)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static string Detect(string type,string material,out string source)
        {
            // Не принимаем за класс номер марки, F150, W4 или толщину слоя.
            string first=null;
            bool conflict=false,unknown=false;
            source="тип";
            foreach(var text in new[]{type,material})
            {
                foreach(Match m in Mark.Matches(text??""))
                {
                    string grade="В"+m.Groups[1].Value.Replace('.',',');
                    if(!Rb.ContainsKey(grade)){unknown=true;continue;}
                    if(first!=null && first!=grade)conflict=true;
                    if(first==null || Rb[grade]<Rb[first])first=grade;
                }
                if(first==null)source="материал";
            }
            if(first==null)source=unknown?"класс вне таблицы":"не распознан";
            else if(conflict)source="разные классы, принят меньший";
            else if(unknown)source="проверьте маркировку";
            return first;
        }

        internal static Dictionary<long,string> Exceptions(string value)
        {
            var map=new Dictionary<long,string>();
            foreach(string part in (value??"").Split(new[]{';','\r','\n'},StringSplitOptions.RemoveEmptyEntries))
            {
                if(string.IsNullOrWhiteSpace(part))continue;
                var pair=part.Split('=');
                string name=pair.Last().Trim().ToUpperInvariant().Replace('B','В').Replace('.',',');
                if(pair.Length!=2 || !long.TryParse(pair[0].Trim(),out var id) || id<=0 ||
                    !Rb.ContainsKey(name) || map.ContainsKey(id))
                    throw new InvalidOperationException("Проверьте класс по ID Дж. Пример 1461676=В25; 1199775=В30. Каждый ID указывается один раз.");
                map.Add(id,name);
            }
            return map;
        }
    }

    internal sealed class DjOptions
    {
        public int Floors, Limit, BottomWidth, Budget, Level;
        public DjRigidity Rigidity=new DjRigidity();
        public double StoreyMm=3000, ModulusMpa=30000;
        internal double[] HeightsMm;
        public bool Elastic, ExistingBuilding, AllowRoom;
        internal bool CanRoom => AllowRoom && !ExistingBuilding && Mode!=DjMode.ExistingOnly && Limit>0;
        public double Load, SpanFactor = 30, Stress, Step;
        internal bool CommonLimit;
        internal string BottomGrade, NewGrade;
        internal Dictionary<long,string> GradeById=new Dictionary<long,string>();
        internal readonly Dictionary<long,string> DetectedGrades=new Dictionary<long,string>();
        internal readonly Dictionary<long,string> GradeSources=new Dictionary<long,string>();

        internal string Grade(long id)
        {
            if(CommonLimit)return null;
            if(id==0)return NewGrade??BottomGrade;
            if(GradeById.TryGetValue(id,out var manual))return manual;
            return BottomGrade??(DetectedGrades.TryGetValue(id,out var grade)?grade:null);
        }
        internal double LimitFor(DjAxis p)
        {
            var grade=Grade(p.Id);
            return grade==null?Stress:DjConcrete.Limit(grade);
        }
        internal string SourceFor(long id)
        {
            if(CommonLimit)return "общий предел";
            if(id==0)return Grade(id)==null?"новый, резерв":"новый";
            if(GradeById.ContainsKey(id))return "вручную по ID";
            if(BottomGrade!=null)return "вручную для низа";
            GradeSources.TryGetValue(id,out string source);
            return Grade(id)==null?(source??"не распознан")+", резерв":source;
        }
        internal string LimitInfo => CommonLimit ? $"Общий предел {Stress:0.###} МПа" :
            $"Бетон низа Дж · {BottomGrade??"авто по стене под плитой"}, новые · {Grade(0)??"резерв"}, резерв {Stress:0.###} МПа"+
            (GradeById.Count>0?$", исключений по ID {GradeById.Count}":"");

        internal void ResolveGrades(DjInput data,List<string> log,List<string> warnings)
        {
            DetectedGrades.Clear(); GradeSources.Clear();
            var ids=data.Existing.Concat(data.Replaced).Where(a=>a.Id>0).Select(a=>a.Id).Distinct().ToList();
            var check=new List<long>();
            foreach(long id in ids)
            {
                data.WallTypes.TryGetValue(id,out var type);
                data.WallMaterials.TryGetValue(id,out var material);
                string grade=DjConcrete.Detect(type,material,out var source);
                if(grade!=null)DetectedGrades[id]=grade;
                GradeSources[id]=source;
                if(!CommonLimit && BottomGrade==null && !GradeById.ContainsKey(id) &&
                    (grade==null || (source!="тип" && source!="материал")))check.Add(id);
            }
            if(!CommonLimit && GradeById.Keys.Except(ids).Any())
                throw new InvalidOperationException("Нет Дж для заданных ID в выбранной схеме · "+string.Join(", ",GradeById.Keys.Except(ids)));
            log.Add(LimitInfo+".");
            if(!CommonLimit && ids.Count>0)
                log.Add("Бетон исходных Дж · "+string.Join(", ",ids.GroupBy(id=>Grade(id)??"резерв").Select(g=>g.Key+" × "+g.Count()))+".");
            if(check.Count>0)
            {
                string note="Проверьте класс Дж в реакциях. Неоднозначный или неизвестный класс у "+check.Count+" Дж. ID "+string.Join(", ",check.Take(12))+(check.Count>12?"…":".");
                warnings.Add(note);
                log.Add(note+" "+string.Join(", ",check.Select(id=>id+" · "+SourceFor(id))));
            }
        }
        public double ConsoleCap=2000;
        internal double FreeLimit(int t)=>Math.Min(10.0*t,ConsoleCap);
        internal double BaseWidth(DjAxis a)=>BottomWidth==300?Math.Max(300,a.Width):a.Width;
        public int[] Lengths, Thicknesses;
        public DjMode Mode;
        public bool SkipSelected;
        internal bool AutoDj, Sketch;
        internal DjDepth Depth;
        internal static long LargestOnLevel(IEnumerable<KeyValuePair<long,double>> floors) =>
            floors.Where(f=>f.Value>0 && PlateSection.Finite(f.Value))
                .OrderByDescending(f=>f.Value).ThenBy(f=>f.Key).Select(f=>f.Key).FirstOrDefault();
        internal int MinDjLength=800,MaxDjLength=2500,MinDjWidth=200,MaxDjWidth=300;
        public bool LockEdgeEnds = true;
        public bool ContinueBrick = true;
        public string Concrete;
    }

    // Локальные координаты прямоугольника, мм. Id > 0 только у исходных опор.
    internal sealed class DjAxis
    {
        public SlabPoint Center;
        public double U, V, Length, Width;
        public long Id;
        public bool Fixed, Pylon, Column, InRoom;
        internal bool Detected;
        internal static bool ConcreteName(string name) => Regex.IsMatch(name??"",
            @"(?<![а-яёa-z])(?:железобетон|ж[ /-]?б(?:етон)?|бетон(?:н[а-яё]*)?|concrete)(?![а-яёa-z])",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

        // Проверяем прямоугольники в плане по осям обоих сечений.
        // Касание концами тоже исключает автоматическую классификацию.
        internal bool IsolatedDj(DjOptions opt,IEnumerable<DjAxis> neighbours)
        {
            const double tol=2;
            if(!opt.AutoDj || Length<opt.MinDjLength-tol || Length>opt.MaxDjLength+tol ||
                Width<opt.MinDjWidth-tol || Width>opt.MaxDjWidth+tol || Length<=Width)return false;
            bool Apart(DjAxis a,DjAxis b)
            {
                double c=Math.Abs(a.U*b.U+a.V*b.V),s=Math.Abs(a.U*b.V-a.V*b.U);
                double l=a.Length+(a.Column?a.Width:0), m=b.Length+(b.Column?b.Width:0);
                return Math.Abs(a.Along(b.Center))>(l+c*m+s*b.Width)/2+5 ||
                    Math.Abs(a.Across(b.Center))>(a.Width+s*m+c*b.Width)/2+5;
            }
            return !neighbours.Any(b=>b!=this && (Id==0 || b.Id!=Id) && !Apart(this,b) && !Apart(b,this));
        }
        public DjAxis Lane;
        // -1 и +1 — торцы в локальных координатах, 2 — оба. Ограничение действует только на существующие Дж.
        internal int EdgeEnd;
        private double minLength;
        internal void CheckEdge(IList<SlabPoint> outline)
        {
            if (!Pylon || outline == null || outline.Count < 3) return;
            // Ищем пересечение оси с наружной границей у торца, исключая касание продольной стороной.
            var a=outline[outline.Count-1];
            foreach(var b in outline)
            {
                double va=Across(a), vb=Across(b), du=Along(b)-Along(a), dv=vb-va;
                if (Math.Abs(dv)>.001 && Math.Abs(du)<=Math.Abs(dv)*.57735027)
                {
                    double t=-va/dv;
                    if (t>=-1e-8 && t<=1+1e-8)
                    {
                        double x=Along(a)+t*du;
                        if (Math.Abs(Math.Abs(x)-Length/2)<=50.001)
                        {
                            int side=x<0?-1:1;
                            if (EdgeEnd!=0 && EdgeEnd!=side) { EdgeEnd=2; Fixed=true; return; }
                            EdgeEnd=side;
                        }
                    }
                }
                a=b;
            }
        }

        internal void SetLane(double left,double right)
        {
            if (EdgeEnd==2) { Fixed=true; return; }
            if (EdgeEnd<0) left=-Length/2;
            if (EdgeEnd>0) right=Length/2;
            Lane=new DjAxis(At(left),At(right),Width) { EdgeEnd=EdgeEnd, minLength=EdgeEnd==0?0:Length };
            if (EdgeEnd!=0 && right-left<=Length+.01) Fixed=true;
        }
        public double N, Zone, Target, SectionMm2;
        // N сохраняет реакцию типовой плиты × этажность для быстрой оценки.
        internal double? Gravity;
        internal double BottomForce => Gravity ?? N;
        public bool Short => Pylon && Target > Length + 1e-7;
        public DjAxis Copy() => (DjAxis)MemberwiseClone();

        public DjAxis(SlabPoint a, SlabPoint b, double width)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            Length = Math.Sqrt(dx * dx + dy * dy);
            if (Length < 1) throw new ArgumentException("Вырожденная ось опоры.");
            U = dx / Length; V = dy / Length; Width = width;
            Center = new SlabPoint((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        }

        public SlabPoint At(double x, double y = 0) =>
            new SlabPoint(Center.X + x * U - y * V, Center.Y + x * V + y * U);
        public double Along(SlabPoint p) => (p.X - Center.X) * U + (p.Y - Center.Y) * V;
        public double Across(SlabPoint p) => (p.Y - Center.Y) * U - (p.X - Center.X) * V;
        public SlabPoint Project(SlabPoint p) => At(Math.Max(-Length / 2, Math.Min(Length / 2, Along(p))));
        public double Distance2(SlabPoint p)
        {
            double x = Math.Max(0, Math.Abs(Along(p)) - Length / 2), y = Across(p);
            return x * x + y * y;
        }
        private bool Separated(DjAxis b)
        {
            double c = Math.Abs(U * b.U + V * b.V), s = Math.Abs(U * b.V - V * b.U);
            double l = Length + (Column ? Width : 0), m = b.Length + (b.Column ? b.Width : 0);
            return 2 * Math.Abs(Along(b.Center)) >= l + c * m + s * b.Width - 0.1 ||
                2 * Math.Abs(Across(b.Center)) >= Width + s * m + c * b.Width - 0.1;
        }
        public bool Intersects(DjAxis b) => !Separated(b) && !b.Separated(this);
        public DjAxis Fit(double length, double offset)
        {
            if (length > Length + 0.01 || length + .001 < minLength) return null;
            double free = Math.Max(0, (Length - length) / 2);
            if (EdgeEnd!=0) offset=EdgeEnd*free;
            return new DjAxis(At(-length / 2), At(length / 2), Width)
            {
                Lane = this, InRoom = InRoom, EdgeEnd = EdgeEnd, Center = At(Math.Max(-free, Math.Min(free, offset))), Pylon = true
            };
        }
    }

    // Один повторяющийся план, одинаковые нагрузки R на каждом уровне.
    // Под плитой m суммируем сжатие этажей 1…m при N_i=(n-i+1) R.
    internal static class DjSupportModel
    {
        internal static List<SlabSupportWall> Walls(List<DjAxis> layout) =>
            layout.Select((p,i)=>new SlabSupportWall
            {
                WidthMm=p.Width, WallId=i+1, IsRigid=false,
                Polyline=new List<SlabPoint>{p.At(-p.Length/2),p.At(p.Length/2)}
            }).ToList();

        internal static double Stiffness(DjOptions o,DjAxis p,double baseArea,int? floor=null)
        {
            int level=floor ?? o.Level;
            if (level<1 || level>o.Floors || !(o.StoreyMm>0 && o.ModulusMpa>0 && p.Width>0 && p.Length>0))
                throw new ArgumentException("Проверьте номер плиты, высоту этажа, сечение и модуль опор.");
            double a=DjRigidity.Area(p,o.BottomWidth);
            if (!(a>0)) throw new ArgumentException("Не определено сечение опоры "+p.Id);
            double upper=(level-1)*(2.0*o.Floors-level)/2;
            double compliance=o.StoreyMm/(o.ModulusMpa*o.Rigidity.VerticalFactor)*
                (o.Floors/a+upper/DjRigidity.Area(p,0));
            return 1/(compliance+o.Floors/o.Rigidity.Foot(p,o.BottomWidth,baseArea));
        }

        // В пересечении стен ближайшая ось может занять все узлы соседнего
        // сечения. Отдаём один реальный узел внутри прямоугольника, только
        // если у донора останется собственная точка контакта. Никаких новых
        // связей вне сечения и двойных реакций в одном узле.
        internal static int Recover(SlabFeMesh mesh,List<DjAxis> layout,int[] owners,int[] count)
        {
            int restored=0;
            bool Inside(DjAxis a,SlabPoint p) =>
                Math.Abs(a.Along(p))<=a.Length*.5+.01 && Math.Abs(a.Across(p))<=a.Width*.5+.01;
            var direct=new int[layout.Count];
            foreach(var n in mesh.Nodes)
            {
                int k=owners[n.Index];
                if(k>=0 && Inside(layout[k],new SlabPoint(n.X,n.Y)))direct[k]++;
            }
            for(int k=0;k<count.Length;k++)
            {
                if(count[k]!=0)continue;
                int best=-1; double cost=double.PositiveInfinity;
                foreach(var n in mesh.Nodes)
                {
                    int from=owners[n.Index];
                    if(from<0 || count[from]<2 || layout[from].Pylon || layout[from].Column)continue;
                    var p=new SlabPoint(n.X,n.Y);
                    if(!Inside(layout[k],p))continue;
                    bool own=Inside(layout[from],p);
                    if(own && direct[from]<2)continue;
                    double d=layout[k].Distance2(p)+(own?1e9:0);
                    if(d<cost){cost=d;best=n.Index;}
                }
                if(best<0)continue;
                int donor=owners[best];var node=mesh.Nodes[best];
                if(Inside(layout[donor],new SlabPoint(node.X,node.Y)))direct[donor]--;
                owners[best]=k; count[donor]--; count[k]++;direct[k]++;restored++;
            }
            return restored;
        }

        internal static SlabSupportSet Build(SlabFeMesh mesh,List<DjAxis> layout,DjOptions o,bool elastic,
            out int[] owners)
        {
            double band=Math.Max(0,mesh.CharacteristicSizeMm*.51-100);
            var supports=SlabSupportBuilder.Build(mesh,SlabSupportMode.Walls,Walls(layout),band);
            owners=Enumerable.Repeat(-1,mesh.Nodes.Count).ToArray();
            var count=new int[layout.Count];
            foreach (var node in mesh.Nodes)
            {
                if (!supports.Hinged[node.Index]) continue;
                var q=new SlabPoint(node.X,node.Y);
                double min=double.PositiveInfinity;
                for (int k=0;k<layout.Count;k++)
                {
                    var p=layout[k];
                    double d=p.Distance2(q);
                    if (d<min && d<=Math.Pow(p.Width/2+band+.001,2))
                    { owners[node.Index]=k; min=d; }
                }
                int owner=owners[node.Index];
                if (owner<0) throw new InvalidOperationException("Не сопоставлен опорный узел.");
                count[owner]++;
            }
            if(count.Contains(0))Recover(mesh,layout,owners,count);
            if (count.Where((n,i)=>n==0 && (layout[i].Pylon || layout[i].Column)).Any()) return null;
            if (elastic)
            {
                double baseArea=layout.Sum(a=>DjRigidity.Area(a,o.BottomWidth));
                var k=layout.Select(a=>Stiffness(o,a,baseArea)).ToArray();
                supports.SpringNmm=new double[mesh.Nodes.Count];
                // Делим жёсткость сечения между его узлами, не дублируя её при сгущении.
                for(int i=0;i<owners.Length;i++)
                {
                    int j=owners[i];
                    if (j>=0) supports.SpringNmm[i]=k[j]/count[j];
                }
            }
            return supports;
        }

        internal static double[] Movements(SlabArmResult calc,int[] owners,int count)
        {
            var sums=new double[count]; var n=new int[count];
            for(int i=0;i<owners.Length;i++)
            {
                int k=owners[i];
                if(k<0) continue;
                sums[k]+=calc.W[i]; n[k]++;
            }
            for(int i=0;i<count;i++) sums[i]=n[i]==0 ? double.NaN : sums[i]/n[i];
            return sums;
        }
    }

    internal sealed class DjInput
    {
        public DjOptions Options;
        public SlabRegion Plate;
        public List<SlabPoint> Outline;
        // Снятые Дж не являются опорами. Допустимые полосы условной кладки сохраняем отдельно.
        internal readonly List<DjAxis> Infill = new List<DjAxis>();
        internal readonly List<DjAxis> RoomObstacles = new List<DjAxis>();
        internal readonly List<DjAxis> Blocked = new List<DjAxis>();
        public readonly List<DjAxis> Partitions = new List<DjAxis>();
        public readonly List<DjAxis> Replaced = new List<DjAxis>();
        public readonly List<DjAxis> Rails = new List<DjAxis>();
        public readonly List<DjAxis> Supports = new List<DjAxis>();
        public readonly List<DjAxis> Existing = new List<DjAxis>();
        public string Info;
        internal readonly List<object> Attempts=new List<object>();
        internal long FloorId;
        internal string FloorLevel, ViewName, WallSource;
        internal bool AutoFloor, Above;
        internal double? WallCutMm;
        internal readonly Dictionary<long,string> WallMaterials=new Dictionary<long,string>();
        internal readonly Dictionary<long,string> WallTypes=new Dictionary<long,string>();
        internal readonly Dictionary<long,string> Recognition=new Dictionary<long,string>();

        internal void PrepareLanes()
        {
            if(Options.Mode==DjMode.Replace && Options.ContinueBrick)
            {
                foreach(var p in Replaced.Where(a=>a.Detected || Math.Abs(a.Width-250)<=2 || Math.Abs(a.Width-200)<=2))
                {
                    // Для условной кладки исключаем вставки в самой стене Дж и разрывы соосных стен АР.
                    double start=-p.Length/2,end=p.Length/2;
                    var cuts=Blocked.Where(a=>Math.Abs(a.U*p.V-a.V*p.U)<.01 && Math.Abs(p.Across(a.Center))<=125)
                        .Select(a=>new { Lo=p.Along(a.Center)-a.Length/2, Hi=p.Along(a.Center)+a.Length/2 })
                        .Where(c=>c.Hi>start && c.Lo<end).OrderBy(c=>c.Lo).ToArray();
                    void Add(double from,double to)
                    {
                        if(to-from>10)Infill.Add(new DjAxis(p.At(from),p.At(to),p.Width));
                    }
                    foreach(var cut in cuts){Add(start,cut.Lo);start=Math.Max(start,cut.Hi);}
                    Add(start,end);
                }
                // Каждая полоса соединяет только касающиеся её отрезки, включая цепочку снятых Дж.
                foreach(var strip in Infill)
                {
                    double lo=-strip.Length/2,hi=strip.Length/2;
                    var chain=Connected(strip,ref lo,ref hi);
                    Rails.RemoveAll(chain.Contains);
                    Rails.Add(new DjAxis(strip.At(lo),strip.At(hi),strip.Width));
                }
            }
            foreach(var p in Existing.Where(a=>!a.Fixed))
            {
                double left=-p.Length/2,right=p.Length/2;
                Connected(p,ref left,ref right);
                p.SetLane(left,right);
            }
        }

        private HashSet<DjAxis> Connected(DjAxis p,ref double left,ref double right)
        {
            var used=new HashSet<DjAxis>();
            bool changed;
            do
            {
                changed=false;
                foreach(var r in Rails)
                {
                    if(Math.Abs(p.Width-r.Width)>4 || used.Contains(r) || Math.Abs(p.Across(r.At(-r.Length/2)))>5 ||
                        Math.Abs(p.Across(r.At(r.Length/2)))>5)continue;
                    double pos=p.Along(r.Center);
                    if(pos-r.Length/2>right+2 || pos+r.Length/2<left-2)continue;
                    left=Math.Min(left,pos-r.Length/2);
                    right=Math.Max(right,pos+r.Length/2);
                    used.Add(r);changed=true;
                }
            }while(changed);
            return used;
        }
    }

    internal sealed class DjChanges
    {
        internal readonly List<DjAxis> Before, Removed, Proposed;
        internal static bool Same(DjAxis a,DjAxis b) =>
            Math.Abs(a.Center.X-b.Center.X)<.1 && Math.Abs(a.Center.Y-b.Center.Y)<.1 &&
            Math.Abs(a.Width-b.Width)<.1 && Math.Abs(a.Length-b.Length)<.1 &&
            Math.Abs(a.U*b.U+a.V*b.V)>.999999;

        internal DjChanges(DjInput data,DjVariant variant)
        {
            Before=data.Existing.Concat(data.Replaced).ToList();
            Removed=Before.ToList();
            Proposed=new List<DjAxis>();
            // По геометрии, чтобы совпавший новый Дж при полной замене не красить дважды.
            foreach(var a in variant.Layout.Where(p=>p.Pylon))
            {
                int index=Removed.FindIndex(b=>Same(a,b));
                if(index>=0) Removed.RemoveAt(index);
                else Proposed.Add(a);
            }
        }
    }

    internal sealed class DjVariant
    {
        public List<DjAxis> Layout;
        public SlabFeMesh Mesh;
        public int[] Owner;
        public int Thickness;
        public bool Baseline, Sketch;
        internal bool GeometryOnly;
        internal string Rejection, Stage;
        internal bool Failed => !string.IsNullOrEmpty(Rejection);
        public int Rank;
        public string Comparison;
        public DjVariant Immovable;
        public double[] Movements;
        public double Spread;
        internal double? PeakStress,CheckStress;
        internal int Indirect,CheckIndirect;
        internal double CheckStep;
        public double Free, W, M, As, Span, Cost, Ratio, Total, Area, PeakZone;
        public string Caption => (Failed?"ОТКЛОНЁН · ":Stage!=null?Stage+" · ":"") +
            (GeometryOnly?(Baseline?"Исх. · ":Rank>0?$"№{Rank} · ":"")+$"{Thickness} мм · Дж {Layout.Count(p=>p.Pylon)} · шаг {Span/1000:0.00} м · консоль {Free/1000:0.00} м · без МКЭ":
            (Sketch ? "Эскиз · " : "") + (Baseline ? "Исх. · " : Rank > 0 ? $"№{Rank} · " : "") + $"{Thickness} мм   ·   Дж {Layout.Count(a => a.Pylon)}   ·   " +
            $"w {W:0.0} мм   ·   M {M:0.0} кН·м/м   ·   As {As:0.0} см²/м   ·   шаг {Span / 1000:0.00} м · консоль {Free/1000:0.00} м" +
            (Layout.Any(p=>p.InRoom) ? $" · вне стен {Layout.Count(p=>p.InRoom)}" : "") +
            (PeakStress.HasValue ? $" · N/A {Math.Max(PeakStress.Value,CheckStress??0):0.###} МПа" : " · N/A 3D не проверено"));
        public string Building(DjOptions o)
        {
            if(GeometryOnly)return "Только геометрия. Реакции и перемещения не рассчитывались.";
            var lines=new List<string>{
                $"Повторение одной плиты · {o.Floors} эт. · {Area:0.0} м² · на этаж {Total:0.0} кН · на основание {Total*o.Floors:0.0} кН.",
                "Ниже показана быстрая оценка R × этажность. "+(PeakStress.HasValue?"Контроль 3D с весом опор приведён в реакциях и размерах.":"Нет проверки дома 3D."),
                "Без веса вертикальных конструкций, если он не включён в q. Без ползучести, стадий и ветра.",
                o.Rigidity.Describe(Movements!=null),
                "Этажи считаются снизу. N — нагрузка на ярус под плитой. Знак + для перемещения вниз."
            };
            if (Movements==null) lines.Add("Для прогноза перемещений включите укорочение опор.");
            else lines.Add($"Реакции определены на этаже {o.Level}. На остальных уровнях та же доля реакции. E опор {o.ModulusMpa/1000:0.##} ГПа.");
            if(Layout.Any(a=>a.N < -0.01*o.Floors)) lines.Add("Есть отрицательные реакции. Связи работают в обе стороны. Проверьте опирание и узлы.");
            if(Movements!=null && Movements.Any(x=>!PlateSection.Finite(x)))
                lines.Add($"Без отдельного узла опирания участков стен {Movements.Count(x=>!PlateSection.Finite(x))}. Они исключены из диапазона u. Проверьте сетку.");
            lines.Add(" Ярус       ΣN, кН     N Дж макс, кН"+(Movements==null ? "" : "      u мин / макс, мм       Δu, мм"));
            double baseArea=Layout.Sum(a=>DjRigidity.Area(a,o.BottomWidth));
            var pmax=Layout.Where(a=>a.Pylon).Select(a=>a.N/o.Floors).DefaultIfEmpty(0).Max();
            for (int i=o.Floors;i>=1;i--)
            {
                int n=o.Floors-i+1;
                string row=$"{(Movements!=null && i==o.Level?"→":" ")}{i,4} {Total*n,13:0.0} {pmax*n,15:0.0}";
                if (Movements!=null)
                {
                    var moves=Layout.Select((p,k)=>PlateSection.Finite(Movements[k])
                        ? 1000*p.N/o.Floors/DjSupportModel.Stiffness(o,p,baseArea,i) : double.NaN).Where(PlateSection.Finite).ToArray();
                    row+=$"  {moves.Min(),9:0.###} / {moves.Max(),8:0.###}   {moves.Max()-moves.Min(),9:0.###}";
                }
                lines.Add(row);
            }
            lines.Add("Оценка по одному плану. Для переменных по высоте опор и нагрузок нужна пространственная схема.");
            return string.Join(Environment.NewLine,lines);
        }

        public string Details(DjOptions o)
        {
            if(GeometryOnly)return (Rejection??"Геометрический отбор без МКЭ.")+Environment.NewLine+
                string.Join(Environment.NewLine,Layout.Where(p=>p.Pylon).Select((p,k)=>
                    $"{k+1} · {(p.Id==0?"новый":p.Id.ToString())} · {p.Width:0} × {p.Length:0} мм · X {p.Center.X:0}, Y {p.Center.Y:0} мм"));
            var lines = new List<string>
            {
                $"Плита {Thickness} мм  ·  q = {o.Load + Thickness * 0.025:0.##} кПа  ·  A КЭ = {Area:0.0} м²  ·  ΣR = {Total:0} кН",
                $"Макс. шаг соседних опор ≈ {Span / 1000:0.00} м / ориентир {Thickness * o.SpanFactor / 1000:0.00} м. " +
                $"Консоль {Free/1000:0.00} м / предел {o.FreeLimit(Thickness)/1000:0.00} м. Макс. удаление от оси {PeakZone / 1000:0.00} м.",
                $"Пики |w|, |Mх,у|, As по одному слою. Сечение плиты {Ratio:0}% по критерию решателя.",
                $"Низ {(o.BottomWidth==300?"300 мм":"по ширине пилона")}. {o.LimitInfo}. * превышение. R от одной плиты.",
                " №    Источник       b × L, мм       R, кН     N, кН    МПа  Класс  Предел  Lор, мм     м²      X / Y, мм  Источник класса"
            };
            if(PeakStress.HasValue)
            {
                lines.Insert(0,$"Дом 3D · низ Дж с весом опор, без ветра · N/A макс {PeakStress:0.###} МПа, стен через стык {Indirect}." +
                    (CheckStress.HasValue ? $" Контроль {CheckStep:0} мм · {CheckStress:0.###} МПа, стен через стык {CheckIndirect}. Для каждого Дж показано большее N." : ""));
            }
            else lines.Insert(0,"Нет проверки 3D. Значения N получены как R × этажность.");
            if (!string.IsNullOrEmpty(Comparison)) lines.Insert(0, Comparison);
            if(Failed)lines.Insert(0,Rejection);
            int i = 0;
            foreach (var p in Layout.Where(x => x.Pylon))
            {
                string source = p.InRoom ? "вне стен" : p.Id == 0 ? "новый" : (p.Fixed ? "фикс " : "вар ") + p.Id;
                lines.Add($"{++i,2} {(p.Short ? "*" : " ")} {source,-14} {p.Width,3:0} × {p.Length,4:0}  {p.N / o.Floors,9:0.0} {p.BottomForce,9:0} {p.BottomForce*1000/(o.BaseWidth(p)*p.Length),7:0.000} {o.Grade(p.Id)??"—",6} {o.LimitFor(p),7:0.###} {p.Target,7:0} {p.Zone,7:0.0}    {p.Center.X:0} / {p.Center.Y:0}  {o.SourceFor(p.Id)}");
            }
            lines.Add("Вертикальные реакции от одной плиты и суммарные усилия в нижнем ярусе. Координаты центра в мм.");
            foreach (var a in Layout)
            {
                string kind=a.Column ? "Колонна" : a.Pylon ? "Дж" : "Стена";
                lines.Add($"{kind} {(a.Id==0?"новый":a.Id.ToString())} ({a.Center.X:0}, {a.Center.Y:0})   R {a.N/o.Floors:0.##} кН   N {a.BottomForce:0.##} кН");
            }
            if (Immovable!=null)
                lines.Insert(0,$"Без укорочения · w {Immovable.W:0.##} мм · M {Immovable.M:0.##} кН·м/м · As {Immovable.As:0.##} см²/м.");
            if (Movements!=null)
            {
                lines.Insert(0,$"Перемещение до плиты {o.Level} из {o.Floors} · E опор {o.ModulusMpa/1000:0.##} ГПа · разброс {Spread:0.###} мм. w относительно среднего перемещения опор.");
                lines.Add("Среднее перемещение вниз и разность с минимумом по опорам, мм. Податливость основания исключена.");
                double min=Movements.Where(PlateSection.Finite).Min();
                if (Movements.Any(v=>v<0)) lines.Add("Есть опоры с перемещением вверх. Проверьте знаки реакций и работу на растяжение.");
                for(int k=0;k<Layout.Count;k++)
                {
                    var p=Layout[k];
                    string name=p.Column?"Колонна":p.Pylon?"Дж":"Стена";
                    lines.Add($"{name} {(p.Id==0?"новый":p.Id.ToString())} ({p.Center.X:0}, {p.Center.Y:0})   " +
                        (PlateSection.Finite(Movements[k]) ? $"{Movements[k]:0.###}   Δ {Movements[k]-min:0.###}" : "нет отдельного узла"));
                }
            }
            if (Span > o.SpanFactor * Thickness) lines.Add("Превышен целевой шаг. Проверьте местные пролёты и консоли.");
            if (Layout.Any(p => p.Pylon && p.N <= 0)) lines.Add("Есть нулевые или отрицательные реакции Дж. Проверьте контакт.");
            return string.Join(Environment.NewLine, lines);
        }
    }

    internal sealed partial class DjSearch
    {
        private readonly DjInput input;
        private readonly DjOptions o;
        private readonly CancellationToken token;
        private readonly List<SlabPoint> samples = new List<SlabPoint>();
        private readonly List<DjAxis> candidates = new List<DjAxis>();
        private SlabFeMesh mesh;
        private double area;
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Log = new List<string>();

        public DjSearch(DjInput data, CancellationToken cancel)
        {
            input = data; o = data.Options; token = cancel;
        }

        public List<DjVariant> Run(Action<string> progress)
        {
            adjacent=null; samples.Clear(); candidates.Clear(); area = 0; Log.Clear(); Warnings.Clear(); Diagnostics.Clear(); Rejected=null;
            input.Attempts.Clear(); timer.Restart();
            o.ResolveGrades(input,Log,Warnings);
            var s = input.Plate;
            if (o.ExistingBuilding)
            {
                var layout=input.Supports.Concat(input.Existing).Select(p=>p.Copy()).ToList();
                if (layout.Count==0) throw new InvalidOperationException("Под плитой не найдены несущие опоры.");
                mesh=SlabAssembly.BuildMesh(new[]{s},o.Step,16000,DjSupportModel.Walls(layout));
                if (!SlabSupportBuilder.IsConnected(mesh)) throw new InvalidOperationException("Проверьте связность плиты.");
                for (int e=0;e<mesh.Elements.Count;e++)
                {
                    samples.Add(PlateSection.Center(mesh,e));
                    area+=mesh.Area(e)/1e6;
                }
                Log.Add(mesh.OpeningInfo);
                progress("Оценка дома по существующим опорам…");
                var real=FinalCheck((int)Math.Round(s.ThicknessMm),layout);
                if(real==null) throw new InvalidOperationException("Расчёт не выполнен. "+string.Join(" ",Log));
                WarnGeometry(real.Thickness,Measure(layout,real.Thickness),"Исходная схема");
                VerifyGravity(real,false);
                real.Baseline=true;
                return new List<DjVariant>{real};
            }
            mesh = PlateGrid.BuildMeshFromTriangles(s.FaceTriangles, s.MinX, s.MaxX, s.MinY, s.MaxY,
                s.AreaMm2, o.Step, 16000, s.TopZmm, "плиты", s.Openings);
            if (mesh.Elements.Count == 0 || !SlabSupportBuilder.IsConnected(mesh))
                throw new InvalidOperationException("Нужна одна связная плита. Проверьте шаг сетки и отверстия.");
            for (int e = 0; e < mesh.Elements.Count; e++)
            {
                samples.Add(PlateSection.Center(mesh, e));
                area += mesh.Area(e) / 1e6;
            }
            Log.Add($"Сетка {mesh.Elements.Count} КЭ, шаг {mesh.CharacteristicSizeMm:0} мм. {mesh.OpeningInfo}");
            int small = o.Lengths[0];
            foreach (var rail in input.Rails)
            {
                token.ThrowIfCancellationRequested();
                if (rail.Length < small) continue;
                int n = Math.Max(1, (int)Math.Ceiling((rail.Length - small) / 400));
                for (int j = 0; j <= n; j++)
                {
                    var p = rail.Fit(small, (rail.Length - small) * (j / (double)n - 0.5));
                    if (Fits(p, input.Supports)) candidates.Add(p);
                }
            }
            Log.Add($"Допустимых стартовых позиций {candidates.Count}.");
            if(o.LockEdgeEnds) Log.Add($"Торец у контура закреплён у {input.Existing.Count(p=>p.EdgeEnd!=0)} Дж. Допускается только удлинение внутрь.");
            if (o.Budget > 0 || o.CanRoom) return Multistage(progress);
            var results = new List<DjVariant>();
            var done = new HashSet<string>();
            foreach (int t in o.Thicknesses)
            for (int pass = input.Existing.Count > 0 && o.Mode != DjMode.Replace ? -1 : 0; pass < 3; pass++)
            {
                token.ThrowIfCancellationRequested();
                string stage = pass < 0 ? "исходные Дж" : $"схема {pass + 1} из 3";
                progress($"Плита {t} мм · {stage} · отбор по грузовым зонам");
                var layout = Seed(t, pass);
                if (!layout.Any(p => p.Pylon))
                {
                    Log.Add($"{t} мм. Нет Дж. Проверьте режим, этаж и доступные стены АР 200/250.");
                    continue;
                }
                for (int iter = 0; iter < 3; iter++)
                {
                    token.ThrowIfCancellationRequested();
                    string key = t + "/" + string.Join(";", layout.Where(p => p.Pylon)
                        .Select(p => $"{p.Id},{p.Center.X:0.0},{p.Center.Y:0.0},{p.U:0.000},{p.V:0.000},{p.Length:0}"));
                    if (!done.Add(key)) break;
                    progress($"Плита {t} мм · {stage} · МКЭ {iter + 1}");
                    if ((pass >= 0 || iter > 0) && !Measure(layout,t).OK) break;
                    var variant = Solve(t, layout,true);
                    if (variant == null) break;
                    variant.Baseline = pass < 0 && iter == 0;
                    if(variant.Baseline) {VerifyGravity(variant,false);results.Add(variant);}
                    else if(VerifyGravity(variant,true) && EvaluateLoad(variant.Layout,o).Count==0 &&
                        variant.Layout.Where(a=>a.Pylon).All(a=>a.BottomForce>0))results.Add(variant);
                    if (!Resize(layout)) break;
                }
            }
            return results.OrderBy(v => v.Span > v.Thickness * o.SpanFactor).ThenBy(v => v.Cost).ToList();
        }

        private bool Fits(DjAxis p, List<DjAxis> layout, DjAxis exclude = null)
        {
            if (p == null || layout.Any(a => a != exclude && p.Intersects(a))) return false;
            return FitsFootprint(p);
        }

        // У фасада ось существующего продольного Дж может лежать на кромке плиты.
        // Только в пределах его свободного пятна допускаем опирание одной половиной.
        internal bool FitsFootprint(DjAxis p)
        {
            if(p.InRoom)
            {
                // Для свободного Дж требуем всё пятно, в том числе при последующем удлинении.
                if(!o.CanRoom || input.Outline==null || input.Outline.Count<3 ||
                    input.RoomObstacles.Any(p.Intersects) || input.Blocked.Any(p.Intersects) ||
                    input.Rails.Any(p.Intersects) || input.Partitions.Any(p.Intersects) ||
                    input.Infill.Any(p.Intersects))return false;
                bool Cuts(IList<SlabPoint> loop)
                {
                    if(loop.Count==0)return false;
                    var a=loop[loop.Count-1];
                    foreach(var b in loop)
                    {
                        if(Math.Abs(p.Along(b))<=p.Length/2 && Math.Abs(p.Across(b))<=p.Width/2)return true;
                        if(D2(a,b)>=1 && p.Intersects(new DjAxis(a,b,1)))return true;
                        a=b;
                    }
                    return false;
                }
                if(Cuts(input.Outline) || input.Plate.Openings.Loops.Any(loop=>Cuts(loop)))return false;
            }
            // Проверка полосы по исходной грани, включая контуры отверстий, до округления по КЭ.
            int n = (int)Math.Ceiling(p.Length / 75);
            for (int j = 0; j <= n; j++)
            for (int side = -1; side <= 1; side++)
            {
                var z = p.At((p.Length - 2) * (j / (double)n - .5), (p.Width / 2 - 1) * side);
                if (!input.Plate.Contains(z.X, z.Y)) return !p.InRoom && FitsPreviousEdge(p,n);
            }
            return true;
        }

        private bool FitsPreviousEdge(DjAxis p,int n)
        {
            if (o.Mode!=DjMode.Replace || !o.ContinueBrick || p.EdgeEnd!=0) return false;
            bool Within(DjAxis a) => Math.Abs(a.U*p.V-a.V*p.U)<1e-6 &&
                Math.Abs(a.Across(p.Center))+p.Width/2<=a.Width/2+.01 &&
                Math.Abs(a.Along(p.Center))+p.Length/2<=a.Length/2+.01;
            if (!input.Infill.Any(Within) || !input.Replaced.Any(Within)) return false;
            bool left=true,right=true;
            for(int j=0;j<=n;j++)
            {
                double t=(p.Length-2)*(j/(double)n-.5);
                var axis=p.At(t);
                if(!input.Plate.Contains(axis.X,axis.Y))return false;
                for(int s=-1;s<=1;s+=2)
                {
                    var q=p.At(t,s*(p.Width/2-1));
                    if(input.Plate.Openings.Contains(q.X,q.Y))return false;
                    if(input.Plate.Contains(q.X,q.Y))continue;
                    if(s<0)left=false;else right=false;
                }
                if(!left && !right)return false;
            }
            return true;
        }

        private List<DjAxis> Seed(int t, int pass)
        {
            var layout = input.Supports.Select(x => x.Copy()).ToList();
            foreach (var x in input.Existing)
            {
                var p = x.Copy();
                if (o.Mode == DjMode.Replace && p.EdgeEnd==0) continue;
                p.Fixed |= o.Mode == DjMode.KeepAndAdd || p.Lane == null;
                layout.Add(p);
            }
            if (pass < 0)
            {
                foreach (var a in layout) a.Fixed = true;
                return layout;
            }
            double spacing = t * o.SpanFactor * new[] { 1.0, .88, 1.12 }[pass];
            if (o.Mode != DjMode.ExistingOnly && candidates.Count != 0)
            {
                var gap = samples.Select(q => layout.Count == 0 ? double.PositiveInfinity :
                    layout.Min(w => w.Distance2(q))).ToArray();
                for (int add = 0; add < o.Limit; add++)
                {
                    token.ThrowIfCancellationRequested();
                    // Прирост покрытия. Четвёртая степень расстояния выделяет наиболее удалённые зоны плиты.
                    DjAxis best = null;
                    double gain = 0, range = spacing * spacing, target = range * .26;
                    int stride = Math.Max(1, samples.Count / 850);
                    foreach (var c in candidates)
                    {
                        if (layout.Any(p => p.Intersects(c) || p.Distance2(c.Center) < range * .105)) continue;
                        double sum = 0;
                        for (int j = 0; j < gap.Length; j += stride)
                        {
                            double old = Math.Min(gap[j], range);
                            if (old <= target) continue;
                            double next = Math.Max(target, c.Distance2(samples[j]));
                            if (next < old) sum += (old - next) * (old + next);
                        }
                        if (sum > gain) { best = c; gain = sum; }
                    }
                    if (best == null || gain < range * range * .025) break;
                    layout.Add(best.Copy());
                    for (int j = 0; j < gap.Length; j++)
                        gap[j] = Math.Min(gap[j], best.Distance2(samples[j]));
                }
            }
            if (layout.Count == 0) return layout;
            for (int round = 0; round < 3; round++)
            {
                var mass = new double[layout.Count];
                var shift = new double[layout.Count];
                for (int e = 0; e < samples.Count; e++)
                {
                    var q = samples[e];
                    int k = Nearest(layout, q);
                    double a = mesh.Area(e) / 1e6;
                    mass[k] += a;
                    shift[k] += layout[k].Along(q) * a;
                }
                for (int i = 0; i < layout.Count; i++)
                {
                    DjAxis p = layout[i];
                    p.N = mass[i] * (o.Load + t * .025) * o.Floors;
                    if (p.Fixed || p.EdgeEnd!=0 || p.Lane == null || mass[i] <= 0) continue;
                    double delta = shift[i] / mass[i] * (pass == 0 ? .6 : pass == 1 ? .95 : .3);
                    var moved = p.Lane.Fit(p.Length, p.Lane.Along(p.Center) + delta);
                    if (!Fits(moved, layout, p)) continue;
                    moved.Id = p.Id; moved.N = p.N;
                    layout[i] = moved;
                }
                Resize(layout);
            }
            return layout;
        }

        private bool Resize(List<DjAxis> layout)
        {
            bool changed = false;
            for (int i = 0; i < layout.Count; i++)
            {
                var p = layout[i];
                if (p.Fixed || p.Lane == null || !p.Pylon || p.N <= 0) continue;
                double wanted = p.N * 1000 / (o.LimitFor(p) * o.BaseWidth(p));
                // Сначала достаточные размеры, с небольшим преимуществом уже применённых длин.
                var sizes = o.Lengths.OrderBy(x => x < wanted ? 1000000 - x :
                    x - (layout.Any(a => a != p && a.Pylon && Math.Abs(a.Length - x) < 1) ? 110 : 0));
                foreach (int size in sizes)
                {
                    var next = p.Lane.Fit(size, p.Lane.Along(p.Center));
                    if (!Fits(next, layout, p)) continue;
                    next.Id = p.Id; next.N = p.N;
                    if (Math.Abs(size - p.Length) > .1 || Math.Abs(next.Along(p.Center)) > .1) changed = true;
                    layout[i] = next;
                    break;
                }
            }
            return changed;
        }

        private static int Nearest(List<DjAxis> layout, SlabPoint p)
        {
            int best = 0;
            double d = double.PositiveInfinity;
            for (int k = 0; k < layout.Count; k++)
            {
                double next = layout[k].Distance2(p);
                if (next < d) { d = next; best = k; }
            }
            return best;
        }

        private DjVariant Solve(int t, List<DjAxis> layout, bool final=false)
        {
            // Контрольная исходная схема допускается к расчёту и при превышениях.
            // Все альтернативы уже прошли Screen или проверку в цикле простого подбора.
            var geometry=final ? Measure(layout,t) : null;
            var supports=DjSupportModel.Build(mesh,layout,o,final && o.Elastic,out int[] owners);
            if (supports==null)
            {
                Log.Add($"{t} мм. Сетка не захватила один из Дж или колонну. Уменьшите шаг КЭ.");
                return null;
            }
            var reactions = new double[owners.Length];
            var calc = SlabPlateSolver.Solve(mesh, supports,
                new SlabArmOptions { ThicknessMm = t, LoadKnPerM2 = o.Load, IncludeSelfWeight = true },
                o.Rigidity.Plate(SlabMaterialTable.Get(o.Concrete)), SlabRebarTable.Get("A500C"),
                uniformReactionsKn: reactions, cancellation: token);
            if (!calc.Success) { Log.Add($"{t} мм. {calc.Message}"); return null; }
            double sum = reactions.Sum(), weight = area * calc.QTotalKnPerM2;
            if (!PlateSection.Finite(sum) || Math.Abs(sum - weight) > .001 * weight)
                throw new InvalidOperationException($"Нарушен баланс сил. ΣR {sum:0.00}, qA {weight:0.00} кН.");
            foreach (var p in layout) { p.N = 0; p.Zone = 0; }
            for (int j = 0; j < owners.Length; j++)
                if (owners[j] >= 0) layout[owners[j]].N += reactions[j] * o.Floors;

            var v = new DjVariant
            {
                Mesh = mesh, Owner = new int[samples.Count],
                Sketch = o.Sketch, Thickness = t, Total = sum, Area = area, W = calc.MaxDeflectionMm,
                M = Math.Max(calc.MaxMx, calc.MaxMy) / 1000,
                As = Enumerable.Range(0, 4).Max(i => calc.Areas(i).Max()) / 100,
                Ratio = calc.LimitRatio.Max()
            };
            if (supports.SpringNmm!=null)
            {
                v.Movements=DjSupportModel.Movements(calc,owners,layout.Count);
                var moves=v.Movements.Where(PlateSection.Finite).ToArray();
                v.Spread=moves.Max()-moves.Min();
                double datum=moves.Average();
                v.W=calc.W.Max(w=>Math.Abs(w-datum));
            }
            if(geometry!=null)v.Free=geometry.Free;
            // Соседние зоны сравниваем по общей стороне КЭ, а не по диагонали через отверстие.
            var edges = new Dictionary<long, int>();
            for (int e = 0; e < samples.Count; e++)
            {
                var q = samples[e];
                int k = Nearest(layout, q);
                v.Owner[e] = k;
                layout[k].Zone += mesh.Area(e) / 1e6;
                v.PeakZone = Math.Max(v.PeakZone, Math.Sqrt(layout[k].Distance2(q)));
                var ns = mesh.Elements[e].Nodes;
                for (int j = 0; j < 4; j++)
                {
                    int a = ns[j], b = ns[(j + 1) % 4];
                    long key = ((long)Math.Min(a,b) << 32) | (uint)Math.Max(a,b);
                    if (!edges.TryGetValue(key, out int other)) { edges[key] = k; continue; }
                    if (other == k) continue;
                    SlabPoint u = layout[k].Project(q), z = layout[other].Project(q);
                    v.Span = Math.Max(v.Span, Math.Sqrt((u.X-z.X)*(u.X-z.X)+(u.Y-z.Y)*(u.Y-z.Y)));
                }
            }
            var pylons = layout.Where(a => a.Pylon).ToList();
            foreach (var p in pylons) p.Target = Math.Max(0, p.N) * 1000 / (o.LimitFor(p) * o.BaseWidth(p));
            double deficit = pylons.Sum(p => Math.Max(0, p.Target / p.Length - 1));
            double coverage = Math.Max(v.Span, 1.5 * v.PeakZone) / (o.SpanFactor * t);
            v.Cost = v.W / 10 + v.M / 80 + v.As / 15 + 2 * t / 200.0 +
                .04 * pylons.Count + .06 * pylons.Select(p => Math.Round(p.Length)).Distinct().Count() + pylons.Sum(p => p.Length) / 40000 +
                8 * Math.Max(0, coverage - 1) + 3 * deficit + 5 * pylons.Count(p => p.N <= 0);
            v.Layout = layout.Select(p => p.Copy()).ToList();
            return v;
        }
    }
}
