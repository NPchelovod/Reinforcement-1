using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using DB = Autodesk.Revit.DB;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;

namespace Reinforcement
{
    internal sealed partial class VariatorWindow : Window
    {
        public DB.Document Host { get; }
        private readonly DjHandler handler;
        private readonly ExternalEvent external;
        private readonly StackPanel settings = new StackPanel();
        private readonly CheckBox autoFloor=Check("Автопоиск плиты",true);
        private readonly TextBlock slab = Note("Выберите одно перекрытие КР");
        private readonly TextBlock status = Note("Предварительное сравнение. Стены и перекрытие в модели не меняются.");
        private readonly ComboBox ar = new ComboBox(), mode = new ComboBox(), variants = new ComboBox();
        private readonly ComboBox lastStep = new ComboBox();
        private readonly ComboBox depth = new ComboBox();
        private readonly CheckBox ignore = Check("Исключить выделенные Дж", false);
        private readonly CheckBox continueBrick = Check("Продолжать кирпичные стены сквозь Дж", true);
        private readonly CheckBox autoDj = Check("Автоопределение Дж",false);
        private readonly TextBox autoLength = Box("800–2500"), autoWidth = Box("200–300");
        private readonly TextBlock warning = Note("");
        private readonly CheckBox room = Check("Принудительное введение пилонов в комнату",false);
        private readonly CheckBox lockEnds = Check("Пилоны торцом к контуру плиты не двигать", true);
        private readonly Button jsonButton=Btn("Выгрузить JSON");
        private readonly CheckBox above = Check("Брать кирпич над плитой", true);
        private readonly ComboBox bottomClass=new ComboBox(),newClass=new ComboBox();
        private readonly TextBox classIds=Box("");
        private readonly CheckBox thick = Check("Низ Дж 300 мм вместо ширины по плану", false);
        private readonly CheckBox zones = Check("Грузовые зоны", true);
        private readonly CheckBox[] plates = {Check("200",true),Check("220",true),Check("250",true)};
        private readonly TextBox floors = Box("20"), load = Box("4,5"), stress = Box("7,3"), step = Box("400"),
            factor = Box("30"), consoleCap = Box("2000"), limit = Box("40"), sizes = Box("800 1000 1200 1400 1450 1500 1650 1800 1900 1950 2100 2200 2350 2500");
        private readonly TextBox details = Report(), log = Report();
        private readonly CheckBox elastic = Check("Укорочение опор при отборе по плите",true);
        private readonly TextBox level = Box("1"), heightsSearch = Box(""), storey = Box("3000"), modulus = Box("30");
        private readonly TextBox kPlate=Box(""), kVertical=Box(""), foundation=Box("");
        private readonly TextBox spacePlate=Box(""), spaceVertical=Box(""), spaceBase=Box("");
        private readonly Button house = Btn("Оценить дом без подбора");
        private readonly TextBox storyResults=Report();
        private readonly Button refine = Btn("Уточнить плиту");
        private readonly Button run = Btn("Подобрать"), stop = Btn("Стоп"), html = Btn("Сохранить HTML"), draw = Btn("На вид"), clear = Btn("Убрать заливки");
        private readonly DjMap plan = new DjMap();
        private CancellationTokenSource cancellation;
        private DjInput input;
        private string floorUid;
        private Guid slabVersion;
        private bool closed, busy;
        private readonly ComboBox direction = new ComboBox { ItemsSource = new[] { "Ветер +X", "Ветер +Y" }, SelectedIndex = 0 };
        private readonly TextBox force = Box(""), moment = Box(""), offset = Box("0"), wind = Report();
        private readonly TabControl tabs = new TabControl();

        private readonly bool building;
        private readonly Button saveHouse=Btn("HTML 3D");
        private readonly CheckBox compareMesh=Check("Две сетки и прогноз As",true);
        private HousePreview preview;
        private readonly Button saveLira=Btn("Экспорт ЛИРА"), sendLira=Btn("Уточнить в ЛИРА");
        private readonly CheckBox partitions=Check("Вес стен АР в доме 3D · исключите из q",false),
            scan=Check("Толщины Дж из Revit · исходная схема",false);
        private readonly TextBox scales=Box("");
        private SlabWallLoads houseLoads;

        public VariatorWindow(UIDocument ui,bool building=false)
        {
            this.building=building;
            Host = ui.Document;
            handler = new DjHandler { Fail = Error };
            external = ExternalEvent.Create(handler);
            Title = (building?"Вариатор   /   Дом 3D   ·   ":"Вариатор   /   Пилоны Дж   ·   ") + Host.Title;
            Width = Math.Min(1150,SystemParameters.WorkArea.Width*.92);
            Height = Math.Min(790,SystemParameters.WorkArea.Height*.92);
            MinWidth = 780; MinHeight = 530;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Brushes.White; FontFamily = new FontFamily("Segoe UI"); FontSize = 13;
            var root = new DockPanel { Margin = new Thickness(14) };
            Content = root;
            var foot = new WrapPanel { Margin = new Thickness(0,8,0,0) };
            foreach (var btn in new[]{house,run,stop,refine,draw,html,clear}) foot.Children.Add(btn);
            if(building)
            {
                var next=Btn("К расчёту 3D →");
                next.Click+=(s,e)=>tabs.SelectedIndex=5;
                foot.Children.Insert(2,next);
                step.Text="350";
                foot.Children.Add(saveHouse);
                foot.Children.Add(saveLira);foot.Children.Add(sendLira);
                var comparison=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ENS","Variator","Сверка 3D.html");
                if(System.IO.File.Exists(comparison)){
                    var demo=Btn("Сверка 3 домов");
                    demo.ToolTip="Контрольные этажи 5.1, 5.4 и Шахтёров 3. Независимо от открытой плиты.";
                    demo.Click+=(s,e)=>{
                        try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(comparison){UseShellExecute=true});}
                        catch(Exception ex){status.Text=ex.Message;}
                    };
                    foot.Children.Add(demo);
                }
                saveLira.Click+=(s,e)=>Transfer(false);
                sendLira.Click+=(s,e)=>Transfer(true);
                saveHouse.Click+=(s,e)=>ExportHouse();
                html.Content="HTML плана";
            }
            run.Background = Brushes.MidnightBlue; run.Foreground = Brushes.White;
            DockPanel.SetDock(foot,Dock.Bottom); root.Children.Add(foot);
            DockPanel.SetDock(status,Dock.Bottom); root.Children.Add(status);
            warning.Foreground=Brushes.SaddleBrown;
            warning.Background=Brushes.Cornsilk;
            warning.Padding=new Thickness(7);
            warning.Visibility=System.Windows.Visibility.Collapsed;
            DockPanel.SetDock(warning,Dock.Bottom);root.Children.Add(warning);
            var scroll = new ScrollViewer { Width = 304, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(0,0,14,6), Content = settings };
            DockPanel.SetDock(scroll,Dock.Left); root.Children.Add(scroll);
            var panel = new DockPanel();
            root.Children.Add(panel);
            variants.Margin = new Thickness(0,0,0,8); variants.Height = 32;
            var head=new DockPanel();
            DockPanel.SetDock(head,Dock.Top);panel.Children.Add(head);
            var export=jsonButton;
            export.Margin=new Thickness(8,0,0,8);
            export.ToolTip="Сохранить входные данные, геометрию этажа, параметры, журнал и варианты. До расчёта читает текущую плиту и стены без МКЭ. Файл остаётся на компьютере.";
            export.Click+=(s,e)=>
            {
                if(busy)return;
                if(input!=null){SaveSnapshot(input);return;}
                Post(doc=>
                {
                    var snapshot=ReadInput(doc,false);
                    Dispatcher.BeginInvoke(new Action(()=>
                    {
                        if(closed)return;
                        SetBusy(false);
                        SaveSnapshot(snapshot);
                    }));
                });
            };
            DockPanel.SetDock(export,Dock.Right);head.Children.Add(export);
            // Стандартная F1 на ленте и клавиша внутри окна ведут на одну карточку.
            void CommandHelp()
            {
                var command=building ? typeof(HouseVariatorCommand) : typeof(VariatorCommand);
                if (!OpenInstructionCommand.TryOpenCommandHelp(EPanels.Расчёт, command, out string error))
                    MessageBox.Show(this,error,"Вариатор · справка",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            PreviewKeyDown+=(s,e)=>
            {
                if (e.Key!=System.Windows.Input.Key.F1 ||
                    System.Windows.Input.Keyboard.Modifiers!=System.Windows.Input.ModifierKeys.None) return;
                e.Handled=true;
                if (!e.IsRepeat) CommandHelp();
            };
            if (building) tabs.Template=HouseTabs(CommandHelp);
            var guide=Btn(building ? "Подбор Дж · справка" : "Инструкция");
            guide.Margin=new Thickness(8,0,0,8);
            guide.ToolTip="Открыть подробную инструкцию по подбору Дж в браузере. Интернет не требуется.";
            guide.Click+=(s,e)=>
            {
                try { DjHtml.OpenGuide(); }
                catch(Exception ex) { MessageBox.Show(this,ex.Message,"Вариатор · инструкция",MessageBoxButton.OK,MessageBoxImage.Warning); }
            };
            DockPanel.SetDock(guide,Dock.Right);head.Children.Add(guide);head.Children.Add(variants);
            var legend = Note("Зелёный — поставить   ·   Фиолетовый — Дж вне стен   ·   Красный — убрать   ·   Серый — оставить   ·   Синий — постоянная опора");
            DockPanel.SetDock(legend,Dock.Bottom); panel.Children.Add(legend);
            DockPanel.SetDock(zones,Dock.Bottom); panel.Children.Add(zones);
            tabs.Items.Add(new TabItem { Header = "План", Content = plan });
            tabs.Items.Add(new TabItem { Header = "Реакции и размеры", Content = details });
            tabs.Items.Add(new TabItem { Header = "Журнал", Content = log });
            tabs.Items.Add(new TabItem { Header = "Ветер", Content = WindTab() });
            tabs.Items.Add(new TabItem { Header = "Дом по этажам", Content = storyResults });
            tabs.Items.Add(new TabItem { Header = "Дом 3D", Content = SpaceTab() });
            if(building)tabs.Items.Add(new TabItem{Header="КР → ЛИРА",Content=ActualTab()});
            panel.Children.Add(tabs);

            if(building)settings.Children.Add(Note("Быстрый старт • проверьте толщину, этажность и q. Подберите по геометрии или оцените существующий дом. Выберите схему → «К расчёту 3D» → задайте ярус и рассчитайте. HTML 3D покажет N по высоте и 4 карты As выбранного яруса."));
            Heading("01    Плита и архитектура");
            settings.Children.Add(Note("«Оценить дом без подбора» использует толщину выбранной плиты и все опоры под ней. Связь АР и настройки поиска для этого не требуются."));
            settings.Children.Add(autoFloor);
            autoFloor.ToolTip="При каждом запуске берётся выделенная плита или самое большое по площади видимое перекрытие уровня активного плана. Ручной выбор закрепляет плиту.";
            autoFloor.Click+=(s,e)=>
            {
                Invalidate();
                if(autoFloor.IsChecked==true)
                    Post(doc=>{ResolveFloor(doc);SetBusy(false);});
            };
            settings.Children.Add(slab);
            var pick = Btn("Выбрать плиту в Revit");
            settings.Children.Add(pick);
            pick.Click += (s,e) => Post(doc =>
            {
                var r = doc.Selection.PickObject(ObjectType.Element,handler,"Выберите одно перекрытие");
                autoFloor.IsChecked=false;
                SetFloor((DB.Floor)Host.GetElement(r));
                SetBusy(false);
            });
            var initial = ui.Selection.GetElementIds().Select(id=>Host.GetElement(id)).OfType<DB.Floor>().ToList();
            if (initial.Count == 1) {autoFloor.IsChecked=false;SetFloor(initial[0]);}
            else slab.Text="При запуске будет выбрано крупнейшее перекрытие уровня текущего плана.";
            settings.Children.Add(Note("Стены АР · Кирпич 200 и 250 мм"));
            ar.ItemsSource = SlabWallSource.List(Host); ar.SelectedIndex = 0;
            above.ToolTip="Включено — ищем стены АР на 200 мм выше верха плиты. Выключено — на 200 мм ниже низа. Несущие опоры берём снизу в обоих случаях. Нагрузку от стен эта галочка не добавляет.";
            settings.Children.Add(ar); settings.Children.Add(above);
            if(building){settings.Children.Add(partitions);partitions.Click+=(s,e)=>Invalidate();}
            Heading("02    Что можно менять");
            mode.ItemsSource = new[] { "Сохранить Дж и добавить новые", "Варьировать только существующие",
                "Варьировать и добавлять", "Только торцевые Дж + новые", "Все Дж заново" };
            mode.SelectedIndex = 0;
            settings.Children.Add(mode);
            settings.Children.Add(autoDj);
            autoDj.ToolTip="Искать отдельные прямые бетонные стены без вставок под плитой. Исключаются примыкания к бетону, несущим стенам и колоннам. Марка в Revit не меняется.";
            Field("Авто · длина, мм",autoLength);
            Field("Авто · толщина, мм",autoWidth);
            autoLength.ToolTip=autoWidth.ToolTip="Минимум–максимум включительно, допуск 2 мм. Для одного размера укажите одно число.";
            autoLength.IsEnabled=autoWidth.IsEnabled=false;
            autoDj.Click+=(s,e)=>{autoLength.IsEnabled=autoWidth.IsEnabled=autoDj.IsChecked==true;Invalidate();};
            var rebuildNote=Note("");
            rebuildNote.Visibility=System.Windows.Visibility.Collapsed;
            settings.Children.Add(rebuildNote);
            continueBrick.Content=new TextBlock{Text=(string)continueBrick.Content,TextWrapping=TextWrapping.Wrap,MaxWidth=232};
            continueBrick.ToolTip="Место снятого прямого Дж 200 или 250 мм условно доступно под кирпич и новые Дж, даже без соседней кладки. "+
                "Смежные соосные участки объединяются. На кромке в прежнем пятне допускается опирание половиной ширины. Проверьте опирание и проёмы. Модель не изменяется.";
            continueBrick.Visibility=System.Windows.Visibility.Collapsed;
            settings.Children.Add(continueBrick);
            settings.Children.Add(ignore);
            lockEnds.Content=new TextBlock { Text=(string)lockEnds.Content, TextWrapping=TextWrapping.Wrap, MaxWidth=232 };
            lockEnds.ToolTip="У существующего Дж сохраняются торец у наружного края и исходная длина как минимум. "+
                "Разрешено удлинение внутрь вдоль кирпичной стены. Допуск 50 мм, отклонение от нормали до 30°. "+
                "Закрепление имеет приоритет при исключении и полной замене. Отверстия не учитываются.";
            settings.Children.Add(lockEnds);
            room.Content=new TextBlock { Text=(string)room.Content, TextWrapping=TextWrapping.Wrap, MaxWidth=232 };
            room.ToolTip="Если по стенам не удалось выдержать шаг и консоли, пробовать Дж 250 мм на свободных местах плиты. "+
                "Действует общий лимит новых Дж. Проверьте помещения, пути прохода и опоры по этажам вручную.";
            settings.Children.Add(room);
            settings.Children.Add(Note("Выделите исключаемые Дж в Revit перед подбором. Остальные несущие стены и колонны закреплены."));
            Field("Макс. новых Дж",limit);
            settings.Children.Add(Note("Длины Дж, мм · через пробел"));
            sizes.TextWrapping = TextWrapping.Wrap;
            settings.Children.Add(sizes);
            Heading("03    Один типовой этаж");
            Field("Число этажей",floors);
            Field("Сверх веса плиты, кПа",load);
            settings.Children.Add(Note("Бетон нижнего яруса Дж"));
            var grades=DjConcrete.Grades.Select(g=>$"{g} · {DjConcrete.Limit(g):0.###} МПа").ToArray();
            bottomClass.ItemsSource=new[]{"Авто по каждому Дж","Общий предел вручную"}.Concat(grades).ToArray();
            bottomClass.SelectedIndex=0;
            settings.Children.Add(bottomClass);
            settings.Children.Add(Note("Новые Дж без исходной стены"));
            newClass.ItemsSource=new[]{"Как для низа, при авто — резерв"}.Concat(grades).ToArray();
            newClass.SelectedIndex=0;
            settings.Children.Add(newClass);
            Field("Резерв / общий N/A, МПа",stress);
            stress.ToolTip="При авто этот предел применяется, если класс не определён. В режиме общего предела он действует на все Дж.";
            var overrides=new Expander{Header="Исключения по ID Дж",Margin=new Thickness(0,3,5,3)};
            var classPanel=new StackPanel();
            classPanel.Children.Add(Note("Пример 1461676=В25; 1199775=В30. Эти классы имеют приоритет над выбором низа."));
            classPanel.Children.Add(classIds);
            overrides.Content=classPanel;
            settings.Children.Add(overrides);
            var gradeHint=Note("");
            settings.Children.Add(gradeHint);
            void ShowGradeMode()
            {
                bool common=bottomClass.SelectedIndex==1;
                newClass.IsEnabled=overrides.IsEnabled=!common;
                gradeHint.Text=common?"Один предел для всех Дж. Исключения отключены.":
                    (bottomClass.SelectedIndex==0?"Авто читает тип и материал стены под плитой. Проверьте класс внизу здания. ":
                    "Выбранный класс задаёт предел нижнего сечения. ")+
                    "Ориентир 0,5 Rb. Класс плиты и модуль E не меняются.";
            }
            ShowGradeMode();
            bottomClass.SelectionChanged+=(s,e)=>{ShowGradeMode();Invalidate();};
            newClass.SelectionChanged+=(s,e)=>Invalidate();
            classIds.TextChanged+=(s,e)=>Invalidate();
            settings.Children.Add(thick);
            settings.Children.Add(Note("При превышении удлиняем Дж или добавляем опору в пределах лимита и повторяем расчёт. Сжатие внизу проверяем на двух сетках. Это фильтр подбора, прочность проверяется отдельно."));
            var row = new WrapPanel();
            row.Children.Add(Note("Плита, мм   "));
            foreach (var c in plates) row.Children.Add(c);
            settings.Children.Add(row);
            Field("Шаг опор ≤ t ×",factor);
            Field("Предел консоли, мм",consoleCap);
            settings.Children.Add(Note("До МКЭ проверяются шаг соседних опор и вылет наружной кромки. Для консоли берётся меньшее из 10 × t и заданного предела. Исходная схема доступна для сравнения."));
            Field("Шаг сетки МКЭ, мм",step);
            settings.Children.Add(Note("На плиту действует q + 25t (t в м). Кроме эскиза, финальный контроль N/A выполняется в доме 3D с весом опор, без ветра."));
            settings.Children.Add(Note("Опытные коэффициенты по перемещениям ЛИРА. Проверьте корпус и жёсткость основания перед расчётом."));
            var profile=new ComboBox { ItemsSource=new[]{
                "Общий · жёсткое основание", "Шахтёров 3 · KΣ 32 000", "Солнечный 5.1 · KΣ 8 000",
                "Исходные E · жёсткое основание", "Свои значения" } };
            settings.Children.Add(profile);
            bool applying=false;
            profile.SelectionChanged+=(s,e)=>
            {
                if(profile.SelectedIndex<0 || profile.SelectedIndex>=4) return;
                var preset=DjRigidity.Preset((DjProfile)profile.SelectedIndex);
                applying=true;
                try
                {
                    kPlate.Text=spacePlate.Text=preset.PlateFactor.ToString("0.00",CultureInfo.CurrentCulture);
                    kVertical.Text=spaceVertical.Text=preset.VerticalFactor.ToString("0.00",CultureInfo.CurrentCulture);
                    foundation.Text=spaceBase.Text=preset.BaseKnMm.ToString(CultureInfo.InvariantCulture);
                }
                finally { applying=false; }
            };
            foreach(var field in new[]{kPlate,kVertical,foundation})
                field.TextChanged+=(s,e)=>{if(!applying)profile.SelectedIndex=4;};
            profile.SelectedIndex=(int)DjRigidity.Identify(Host.Title);
            Field("k плиты × E",kPlate);
            settings.Children.Add(elastic);
            Field("№ плиты от основания",level);
            Field("Высота этажа, мм",storey);
            Field("Высоты для 3D, мм",heightsSearch);
            heightsSearch.ToolTip="Необязательно. Высоты от низа, например 3200 3400 22*3000 2050. Число высот должно совпасть с этажностью.";
            Field("E опор, ГПа",modulus);
            Field("k вертикалей × E",kVertical);
            Field("KΣ основания, кН/мм",foundation);
            settings.Children.Add(Note("k от 0,1 до 2. Для упругих опор и дома 3D жёсткость KΣ делится по площадям нижних сечений. 0 — жёсткое основание. Сечение низа относится только к первому ярусу."));
            elastic.Click += (s,e) => Invalidate();
            Heading("04    Многоступенчатый поиск");
            depth.ItemsSource = building ? new[]{"Эскиз · 1 000 · без дома 3D","Быстрый · 10 000 попыток","Средний · 40 000 попыток","Полный · 100 000 попыток","Старт · 1 000 попыток"} : new[] { "Эскиз · 1 000 · без дома 3D", "Быстрый · 10 000 попыток", "Средний · 40 000 попыток", "Полный · 100 000 попыток" };
            depth.SelectedIndex = building?4:1;
            settings.Children.Add(depth);
            settings.Children.Add(Note("Эскиз даёт до одного предложения на толщину. В остальных режимах выберите конечный этап ниже. Контроль N/A выполняется на этапе «Дом 3D»."));
            settings.Children.Add(Note("Остановиться после этапа"));
            lastStep.ItemsSource=new[]{"Геометрия · без МКЭ","Укрупнённый МКЭ","Подробный МКЭ плиты","Дом 3D · контроль и коррекция"};
            lastStep.SelectedIndex=building?0:3;
            settings.Children.Add(lastStep);
            var stepNote=Note("");
            settings.Children.Add(stepNote);
            void DescribeStep()
            {
                lastStep.IsEnabled=depth.SelectedIndex!=0;
                stepNote.Text=depth.SelectedIndex==0
                    ?"Эскиз рассчитывает одну плиту по основной сетке. Переключатель этапов действует с глубины «Быстрый»."
                    :new[]{"Только шаг и консоли. Нет реакций и проверки N/A.",
                        "Без подробного МКЭ. Сравнение по укрупнённой сетке, неподвижные опоры. N ≈ R × этажность.",
                        "Основная сетка и выбранная податливость. Без проверки и коррекции в доме 3D.",
                        "Полный цикл. Номер 3/3 означает третьего кандидата. Возможны до пяти повторных коррекций каждого."}[lastStep.SelectedIndex];
                Invalidate();
            }
            depth.SelectionChanged += (s,e) => DescribeStep();
            lastStep.SelectionChanged += (s,e) => DescribeStep();
            DescribeStep();
            ar.SelectionChanged += (s,e) => Invalidate();
            mode.SelectionChanged += (s,e) =>
            {
                bool rebuild=mode.SelectedIndex>=3;
                ignore.IsEnabled=!rebuild;
                room.IsEnabled=mode.SelectedIndex!=1;
                continueBrick.Visibility=rebuild?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
                rebuildNote.Visibility=rebuild?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
                if(rebuild)
                {
                    lockEnds.IsChecked=mode.SelectedIndex==3;
                    rebuildNote.Text=(mode.SelectedIndex==3
                        ? "Остаются только Дж торцом к краю плиты. Возможны удлинения внутрь."
                        : "Исключаются все исходные Дж, включая торцевые.")+
                        " Стены и колонны сохраняются. Лимит задаёт общее число новых Дж.";
                }
                Invalidate();
            };
            lockEnds.Click+=(s,e)=>
            {
                if(mode.SelectedIndex>=3)mode.SelectedIndex=lockEnds.IsChecked==true?3:4;
            };
            foreach (var check in plates.Concat(new[]{ignore,above,thick,lockEnds,continueBrick,room})) check.Click += (s,e) => Invalidate();
            foreach (var box in new[]{floors,load,stress,factor,consoleCap,limit,step,sizes,level,storey,heightsSearch,autoLength,autoWidth,modulus,kPlate,kVertical,foundation}) box.TextChanged += (s,e) => Invalidate();
            variants.SelectionChanged += (s,e) => { ResetSpace(); Refresh(); };
            zones.Click += (s,e) => Refresh();
            stop.Click += (s,e) => cancellation?.Cancel();
            house.Click += (s,e) => Start(true);
            run.Click += (s,e) => Start(false);
            void Start(bool existing)
            {
                Invalidate();
                Post(doc =>
                {
                    input=ReadInput(doc,existing);
                    // Запускаем продолжение на диспетчере окна, даже если у ExternalEvent нет SynchronizationContext.
                    Dispatcher.BeginInvoke(new Action(() => { if (!closed) Calculate(input); }));
                });
            }
            refine.IsEnabled=html.IsEnabled=false;
            html.ToolTip="Два плана выбранного варианта и таблица координат. Файл открывается в браузере без сети.";
            html.Click+=(s,e)=>
            {
                if(busy || input==null || !(variants.SelectedItem is DjVariant selected))return;
                var dialog=new Microsoft.Win32.SaveFileDialog { Title="Сохранить сравнение Дж",
                    Filter="Страница HTML|*.html",DefaultExt=".html",FileName=$"Вариатор Дж — {selected.Thickness} мм — {selected.Rank}.html" };
                try
                {
                    if(dialog.ShowDialog(this)!=true)return;
                    var basis=variants.Items.OfType<DjVariant>().FirstOrDefault(a=>a.Baseline && a.Thickness==selected.Thickness);
                    DjHtml.Save(dialog.FileName,slab.Text,input,selected,basis);
                    status.Text="Сохранено сравнение на момент подбора · "+dialog.FileName;
                }
                catch(Exception ex){ Error("Не удалось сохранить HTML. "+ex.Message); }
            };
            draw.ToolTip="Красный — убрать старое положение, зелёный — предложенное. Серый — исходная схема. Модель не меняется.";
            refine.Click += (s,e) => OpenPlate(false);
            draw.Click += (s,e) => Post(doc =>
            {
                if (Host.GetElement(floorUid)?.VersionGuid != slabVersion) throw new InvalidOperationException("Плита изменилась. Повторите расчёт.");
                var chosen=(DjVariant)variants.SelectedItem;
                int n = DjRevit.Preview(doc,chosen,floorUid,input);
                status.Text = $"На плане «{Host.ActiveView.Name}» заливок {n}. " + (chosen.Baseline?"Серым показаны исходные Дж.":"Красный — убрать, зелёный — поставить. Неизменные Дж без заливки.")+" Модель не менялась.";
                SetBusy(false);
            });
            clear.Click += (s,e) => Post(doc =>
            {
                int n = DjRevit.Preview(doc,null,null);
                status.Text = $"С активного вида убрано заливок Вариатора: {n}.";
                SetBusy(false);
            });
            Closed += (s,e) =>
            {
                closed = true;
                cancellation?.Cancel();
                handler.Request = null;
                external.Dispose();
            };
            SetBusy(false);
        }

        private readonly TextBox spaceFloor=Box("1"), spaceHeight=Box("3000"), spaceE=Box("30"),
            spacePressure=Box("0"), spaceOffset=Box("0"), spaceReport=Report(),
            spaceHeights=Box(""), spaceCenter=Box("59%");
        private readonly CheckBox spaceJoint=Check("Упругий стык плиты с Дж и стенами",true);
        private readonly ComboBox spaceMesh=new ComboBox { ItemsSource=new[]{"Без сгущения","Сгущение у торцов Дж","Все торцы · проверка пиков"},SelectedIndex=0,Width=213 };
        private readonly CheckBox spaceOnly=Check("Только ветер · сверка",false);
        private readonly CheckBox spaceJoin=Check("Совместная работа стен · опытно",true);
        private readonly ComboBox spaceUnits=new ComboBox { ItemsSource=new[]{"Среднее, кПа","Сила, кН","Сила, тс"},SelectedIndex=0,Width=116 };
        private readonly CheckBox spaceWeight=Check("Собственный вес опор 25 кН/м³",true);
        private readonly ComboBox spaceDir=new ComboBox { ItemsSource=new[]{"+X","−X","+Y","−Y"},SelectedIndex=0,Width=65 };
        private readonly StackPanel spaceFields=new StackPanel();
        private readonly Button spaceRun=Btn("Рассчитать дом 3D"), spaceRefine=Btn("Уточнить плиту 3D");
        private DjSpaceInput calculatedSpace;
        private DjVariant spatialVariant;

        private void ResetSpace()
        {
            preview=null;saveHouse.IsEnabled=saveLira.IsEnabled=sendLira.IsEnabled=false;
            spatialVariant=null; calculatedSpace=null;
            spaceRefine.IsEnabled=false;
            spaceReport.Text=variants.SelectedItem==null ?
                "Выберите плиту и нажмите «Оценить дом без подбора» либо «Подобрать»." :
                "Для выбранной схемы задайте этаж и ветер. При нулевом давлении действуют только вертикальные нагрузки.";
        }

        private DockPanel SpaceTab()
        {
            var panel=new DockPanel { Margin=new Thickness(8) };
            var scroll=new ScrollViewer{Content=spaceFields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            panel.SizeChanged+=(s,e)=>scroll.MaxHeight=Math.Max(110,panel.ActualHeight*.70);
            DockPanel.SetDock(scroll,Dock.Top);
            panel.Children.Add(scroll);
            spaceFields.Children.Add(Note("Один план по высоте. Отсчёт снизу. KΣ = 0 закрепляет низ. Изменения здесь не требуют нового подбора."));
            var geometry=new WrapPanel();
            var pressure=new WrapPanel();
            void Field3(WrapPanel row,string title,TextBox box)
            {
                row.Children.Add(Note("  "+title+"  "));
                box.Width=62; box.Tag=title;
                row.Children.Add(box); box.TextChanged+=(s,e)=>ResetSpace();
            }
            Field3(geometry,"Этаж",spaceFloor); Field3(geometry,"Высота, мм",spaceHeight);
            Field3(geometry,"E опор, ГПа",spaceE);
            spaceFields.Children.Add(geometry);
            var heights=new WrapPanel();
            Field3(heights,"Высоты снизу, мм",spaceHeights);
            spaceHeights.Width=238;
            spaceHeights.ToolTip="Необязательно. Через пробел, например 3200 3400 22*3000 2050 для 25 этажей. Заменяет общую высоту этажа.";
            spaceHeights.TextChanged+=(s,e)=>spaceHeight.IsEnabled=string.IsNullOrWhiteSpace(spaceHeights.Text);
            heights.Children.Add(Note("  Пример   3200 3400 22*3000 2050"));
            spaceFields.Children.Add(heights);
            if(building){
                var extra=new WrapPanel();
                Field3(extra,"Множители плит",scales);scales.Width=178;
                extra.Children.Add(scan);scan.Click+=(s,e)=>ResetSpace();
                spaceFields.Children.Add(extra);
                spaceFields.Children.Add(Note("Множители полной нагрузки с весом плит и АР через пробел снизу, у выбранного яруса 1. Пусто = все 1. Для прогноза и ЛИРА задайте ветер 0. Подвал и основание требуют уточнения."));
            }
            var rigidity=new WrapPanel();
            Field3(rigidity,"k плиты",spacePlate);
            Field3(rigidity,"k вертикалей",spaceVertical);
            Field3(rigidity,"KΣ основания, кН/мм",spaceBase);
            spaceFields.Children.Add(rigidity);
            pressure.Children.Add(spaceUnits);
            Field3(pressure,"Ветер",spacePressure);
            spacePressure.Width=80;
            spaceUnits.SelectionChanged+=(s,e)=>{ spacePressure.Text="0"; ResetSpace(); };
            pressure.Children.Add(spaceDir);
            Field3(pressure,"e, м",spaceOffset);
            Field3(pressure,"Центр, м или %",spaceCenter);
            spaceCenter.Width=78;
            spaceFields.Children.Add(pressure);
            var checks=new WrapPanel();
            checks.Children.Add(spaceWeight);checks.Children.Add(spaceJoin);checks.Children.Add(spaceOnly);
            spaceOnly.Click+=(s,e)=>{spaceWeight.IsEnabled=spaceOnly.IsChecked!=true; ResetSpace();};
            checks.Children.Add(spaceJoint);
            checks.Children.Add(spaceMesh);
            if(building){checks.Children.Add(compareMesh);compareMesh.Click+=(s,e)=>ResetSpace();}
            spaceJoint.ToolTip="Экспериментальная податливость контакта по вертикали и поворотам. Снимите галочку для жёсткой привязки.";
            spaceMesh.ToolTip="Местное деление КЭ для пространственной схемы и уточнения плиты. У торцов стен возможны пики выше предела сечения. Проверьте сходимость.";
            spaceMesh.SelectionChanged+=(s,e)=>ResetSpace();
            spaceJoint.Click+=(s,e)=>ResetSpace();
            spaceFields.Children.Add(checks);
            spaceJoin.ToolTip="Упругие связи по вертикальному сдвигу у примыкающих стен. Пилоны Дж и колонны исключены. Проверьте стыки и проёмы.";
            spaceJoin.Click+=(s,e)=>ResetSpace();
            spaceFields.Children.Add(Note("Линейный профиль. Задайте среднее давление с отсосом или модуль силы на всё здание. Центр от низа в метрах или % высоты, от 1/3 до 2/3. 50% — равномерно, 59% — пробно. e от центра габарита по +Y для X и по +X для Y. Не дублируйте вес опор в q."));
            spaceWeight.Click+=(s,e)=>ResetSpace();
            spaceDir.SelectionChanged+=(s,e)=>ResetSpace();
            var buttons=new WrapPanel();
            buttons.Children.Add(spaceRun);buttons.Children.Add(spaceRefine);
            spaceFields.Children.Add(buttons);
            spaceRun.Click+=(s,e)=>Post(doc=>
            {
                var item=variants.SelectedItem as DjVariant;
                if(item==null || input==null)throw new InvalidOperationException("Сначала оцените дом или подберите схему.");
                if(Host.GetElement(floorUid)?.VersionGuid!=slabVersion)throw new InvalidOperationException("Плита изменилась. Повторите оценку.");
                var options=input.Options;
                double Value(TextBox box,double lo,double hi,bool integer=false)
                {
                    if(!double.TryParse(box.Text.Trim().Replace(',','.'),NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture,out double v) || !(v>=lo && v<=hi) || integer && Math.Truncate(v)!=v)
                        throw new InvalidOperationException($"Проверьте «{box.Tag}». Допустимо {lo}…{hi}.");
                    return v;
                }
                var heightsMm=DjSpaceInput.ParseHeights(spaceHeights.Text,options.Floors);
                bool asPressure=spaceUnits.SelectedIndex==0;
                double magnitude=Value(spacePressure,0,asPressure?20:spaceUnits.SelectedIndex==2?100000:1e6);
                var cfg=new DjSpaceInput{Floors=options.Floors,Level=(int)Value(spaceFloor,1,options.Floors,true),
                    Rigidity=new DjRigidity(Value(spacePlate,.1,2),Value(spaceVertical,.1,2),Value(spaceBase,0,1e9)),
                    H=heightsMm==null?Value(spaceHeight,500,15000):heightsMm[0],HeightsMm=heightsMm,
                    FlexibleJoint=spaceJoint.IsChecked==true,Refinement=(DjRefinement)spaceMesh.SelectedIndex,
                    JoinWalls=spaceJoin.IsChecked==true,E=Value(spaceE,.1,100)*1000,BottomWidth=options.BottomWidth,
                    Direction=spaceDir.SelectedIndex,Pressure=asPressure?magnitude:0,
                    ForceKn=asPressure?0:magnitude*(spaceUnits.SelectedIndex==2?9.80665:1),
                    Offset=magnitude==0?0:Value(spaceOffset,-200,200),
                    WindOnly=spaceOnly.IsChecked==true,MemberWeight=spaceOnly.IsChecked!=true && spaceWeight.IsChecked==true};
                if(cfg.WindOnly && !cfg.HasWind)throw new ArgumentException("Для сверки задайте ненулевой ветер.");
                if(cfg.HasWind)cfg.CenterRatio=DjSpaceInput.ParseCenter(spaceCenter.Text,cfg.TotalHeight);
                if(building&&!string.IsNullOrWhiteSpace(scales.Text)){
                    cfg.PlateScale=scales.Text.Split(new[]{' ',';'},StringSplitOptions.RemoveEmptyEntries)
                        .Select(x=>double.TryParse(x.Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double num)?num:0).ToArray();
                    if(cfg.PlateScale.Length!=cfg.Floors || cfg.PlateScale.Any(x=>!(x>0&&x<=10)) || cfg.Scale(cfg.Level)!=1)
                        throw new ArgumentException("По одному множителю (0…10] на каждый ярус. Выбранный ярус должен иметь множитель 1.");
                }
                var grids=building?HouseStoreys.Snapshot(Host,input,item,cfg,houseLoads,compareMesh.IsChecked==true,scan.IsChecked==true):null;
                Dispatcher.BeginInvoke(new Action(()=>{if(!closed) CalculateSpace(item,options,cfg,grids);}));
            });
            spaceRefine.Click+=(s,e)=>OpenPlate(true);
            ResetSpace();
            panel.Children.Add(spaceReport);
            return panel;
        }

        private async void CalculateSpace(DjVariant item,DjOptions options,DjSpaceInput cfg,HouseGrids grids)
        {
            ResetSpace();
            var cancel=cancellation=new CancellationTokenSource();
            stop.IsEnabled=true;
            status.Text=spaceReport.Text="Конденсация плиты и расчёт пространственной схемы…";
            try
            {
                var source=input;
                var compare=building && compareMesh.IsChecked==true && !cfg.WindOnly;
                HousePreview result=null;
                var report=await Task.Run(()=>
                {
                    if(building)
                    {
                        result=new HousePreview(source,item,cfg,cancel.Token,grids:grids);
                        if(compare)result.Compare(cancel.Token);
                        return result.Report();
                    }
                    var mesh=DjSpatialMesh.Refine(item.Mesh,item.Layout,cfg.Refinement);
                    int[] owners;
                    var supports=cfg.FlexibleJoint
                        ? DjSpatialMesh.Contact(mesh,item.Layout,options,out owners)
                        : DjSupportModel.Build(mesh,item.Layout,options,false,out owners);
                    if(supports==null)throw new InvalidOperationException("Сетка не захватила одну из опор.");
                    var solver=new DjSpace(mesh,item.Layout,owners,cfg,cancel.Token);
                    var slab=SlabPlateSolver.Solve(mesh,supports,
                        new SlabArmOptions{ThicknessMm=item.Thickness,LoadKnPerM2=cfg.WindOnly?0:options.Load,IncludeSelfWeight=!cfg.WindOnly},
                        cfg.Rigidity.Plate(SlabMaterialTable.Get(options.Concrete)),SlabRebarTable.Get("A500C"),
                        cancellation:cancel.Token,spatialSolve:solver.Solve);
                    if(solver.Levels==null)throw new InvalidOperationException(slab.Message);
                    if(cfg.WindOnly)return $"Сверка · плита {item.Thickness} мм, {options.Concrete}, без q и собственного веса.\n"+solver.Report(slab);
                    return $"Плита {item.Thickness} мм, {options.Concrete}, A500C, Ø12, слой 30 мм, q с плитой {options.Load+.025*item.Thickness:0.###} кПа.\n"+
                        solver.Report(slab);
                });
                if(closed) return;
                cancel.Token.ThrowIfCancellationRequested();
                if(variants.SelectedItem!=item){ResetSpace();return;}
                spaceReport.Text=report;
                if(cfg.WindOnly)
                {
                    status.Text="Сверка без вертикальных нагрузок. Для уточнения плиты отключите «Только ветер» и пересчитайте дом.";
                    return;
                }
                preview=result; spatialVariant=item; calculatedSpace=cfg;
                status.Text="Расчёт 3D выполнен. Проверьте сообщения и опоры. Для передачи перекоса выберите «Уточнить плиту 3D».";
            }
            catch(OperationCanceledException){if(!closed)status.Text=spaceReport.Text="Расчёт остановлен.";}
            catch(Exception ex){if(!closed)status.Text=spaceReport.Text=ex.Message;}
            finally
            {
                cancellation=null;cancel.Dispose();
                if(!closed)SetBusy(false);
            }
        }

        private void Transfer(bool open)
        {
            if(busy||preview==null||preview.Item!=variants.SelectedItem)return;
            Post(doc=>{
                if(Host.GetElement(floorUid)?.VersionGuid!=slabVersion)throw new InvalidOperationException("Плита изменилась. Пересчитайте схему.");
                var dialog=new Microsoft.Win32.SaveFileDialog{Filter="ЛИРА-САПР TXT|*.txt",DefaultExt=".txt",
                    FileName="ENS_"+DateTime.Now.ToString("yyyyMMdd_HHmmss"),Title="Сохранить повторяемый план и одно вертикальное загружение"};
                if(dialog.ShowDialog(this)!=true){SetBusy(false);return;}
                var snapshot=preview;var file=dialog.FileName;
                Dispatcher.BeginInvoke(new Action(async ()=>{
                    try{
                        status.Text="Формирование пространственной задачи ЛИРА…";
                        var note=await Task.Run(()=>HouseLira.Export(snapshot,file));
                        if(closed)return;
                        spaceReport.Text=note+"\n"+file+"\n"+snapshot.Report();
                        status.Text="Сохранено · "+file;
                        if(open)status.Text=HouseLira.Open(file);
                    }catch(Exception ex){status.Text="ЛИРА · "+ex.GetBaseException().Message+" · "+file;}
                    finally{if(!closed)SetBusy(false);}
                }));
            });
        }

        private void ExportHouse()
        {
            if(busy || preview==null || preview.Item!=variants.SelectedItem)return;
            var dialog=new Microsoft.Win32.SaveFileDialog { Title="Сохранить расчёт и открыть в браузере",
                Filter="Страница HTML|*.html",DefaultExt=".html",FileName=$"Дом 3D — ярус {preview.Config.Level}.html" };
            try
            {
                if(dialog.ShowDialog(this)!=true)return;
                if(!string.Equals(System.IO.Path.GetExtension(dialog.FileName),".html",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Укажите расширение .html");
                preview.Save(dialog.FileName,slab.Text);
                status.Text="Снимок на момент расчёта · "+dialog.FileName;
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName){UseShellExecute=true}); }
                catch(System.ComponentModel.Win32Exception){status.Text="Откройте вручную · "+dialog.FileName;}
            }
            catch(Exception error){status.Text="Ошибка экспорта · "+error.Message;}
        }

        private void OpenPlate(bool spatial)
        {
            Post(doc=>
            {
                var floor=Host.GetElement(floorUid) as DB.Floor;
                if(floor==null || floor.VersionGuid!=slabVersion || !(variants.SelectedItem is DjVariant selected))
                    throw new InvalidOperationException("Повторите расчёт после изменения плиты.");
                var cfg=spatial?calculatedSpace:null;
                if(building&&houseLoads!=null && MessageBox.Show(this,"В окне плиты нужно заново задать веса стен АР. В TXT ЛИРА нагрузки уже включены. Открыть расчёт плиты?","Стены АР",MessageBoxButton.YesNo)!=MessageBoxResult.Yes){SetBusy(false);return;}
                if(spatial && (cfg==null || spatialVariant!=selected))
                    throw new InvalidOperationException("Повторите расчёт 3D выбранного варианта.");
                var options=input.Options;
                var id=floor.Id;
                RevitModelessWindow.Show(doc.Application,session=>new SlabArmCalculationWindow(session,id,selected,options,cfg));
                status.Text=spatial?"Открыта плита в составе дома. Уточнённая нагрузка повторяется на всех этажах.":
                    "Открыт расчёт с опорами выбранного варианта. Проверьте q перед добавлением стен АР.";
                SetBusy(false);
            });
        }

        private DockPanel WindTab()
        {
            var root = new DockPanel { Margin = new Thickness(10) };
            var head = new StackPanel();
            head.Children.Add(Note("Задайте результирующие усилия всего здания в основании для одного направления. " +
                "Для поэтажных сил V = ΣFi, M = Σ(Fi × zi). При постоянном давлении по высоте M = V × H / 2."));
            var row = new WrapPanel();
            row.Children.Add(direction);
            void Add(string label, TextBox field)
            {
                var caption = Note("   " + label + "  ");
                row.Children.Add(caption);
                field.Width = 85;
                row.Children.Add(field);
                field.TextChanged += (s,e) => UpdateWind();
            }
            Add("V, кН",force); Add("M, кН·м",moment); Add("e, м",offset);
            direction.SelectionChanged += (s,e) => UpdateWind();
            head.Children.Add(row);
            head.Children.Add(Note("e от центра площади по +Y для ветра X и по +X для Y. " +
                "Жёсткий диск, отдельные консоли с одинаковым E. Учитываются ядра по стенам. " +
                "Таблица меняется вместе с вариантом. Ветер не меняет рейтинг и прогиб плиты."));
            head.Children.Add(Note("Только для сопоставления. Не учитываются совместная работа стен ядра, трещины, " +
                "податливость основания, динамика и эффекты второго порядка. Это не проверка по СП."));
            DockPanel.SetDock(head,Dock.Top); root.Children.Add(head);
            root.Children.Add(wind);
            return root;
        }

        private void UpdateWind()
        {
            if (!(variants.SelectedItem is DjVariant item) || input == null)
            { wind.Text = "Сначала оцените дом или подберите схему."; return; }
            if(item.GeometryOnly || item.Failed){wind.Text="Для ветра выберите рассчитанную схему без отклонения.";return;}
            bool Parse(TextBox box,out double v) => double.TryParse(box.Text.Trim().Replace(',','.'),
                NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out v);
            if (!Parse(force,out double v0) || !Parse(moment,out double m) || !Parse(offset,out double e0))
            { wind.Text = "Введите V, M и эксцентриситет."; return; }
            try { wind.Text = DjWind.Evaluate(item,input.Options,direction.SelectedIndex==1,v0,m,e0).Report(); }
            catch (Exception ex) { wind.Text = ex.Message; }
        }

        private string runState;
        private long elapsedMs;
        private string[] trace=Array.Empty<string>();
        private DjVariant rejected;

        private DjInput ReadInput(UIDocument doc,bool existing)
        {
            var floor=ResolveFloor(doc);
            slabVersion=floor.VersionGuid;
            var options=Options(existing);
            var weights=building&&partitions.IsChecked==true?HouseStoreys.Choose(this,Host,(SlabWallSource)ar.SelectedItem):null;
            var data=DjRevit.Read(Host,floor,options,(SlabWallSource)ar.SelectedItem,
                doc.Selection.GetElementIds(),above.IsChecked==true,wallLoads:weights);
            if(building)houseLoads=weights;
            data.AutoFloor=autoFloor.IsChecked==true && !doc.Selection.GetElementIds().Contains(floor.Id);
            data.Info=slab.Text+Environment.NewLine+data.Info;
            options.Concrete=((SlabSlabInfo)data.Plate).ConcreteClass;
            return data;
        }

        private void SaveSnapshot(DjInput data)
        {
            bool calculated=data==input;
            var dialog=new Microsoft.Win32.SaveFileDialog {
                Title="Диагностика Вариатора · содержит геометрию и ID элементов",
                Filter="Данные JSON|*.json",DefaultExt=".json",
                FileName=$"Вариатор — плита {data.FloorId} — {DateTime.Now:yyyyMMdd-HHmmss}.json"
            };
            try
            {
                if(dialog.ShowDialog(this)!=true)return;
                DjHtml.SaveDiagnostics(dialog.FileName,data,calculated?runState:"input",
                    calculated?log.Text:data.Info,calculated?variants.Items.OfType<DjVariant>():Enumerable.Empty<DjVariant>(),
                    calculated?variants.SelectedItem as DjVariant:null,calculated?elapsedMs:0,
                    calculated?trace:Array.Empty<string>(),calculated && calculatedSpace!=null?spaceReport.Text:null,
                    calculated?rejected:null);
                status.Text="JSON сохранён локально · "+dialog.FileName;
            }
            catch(Exception ex){status.Text="Не удалось сохранить JSON. "+ex.Message;}
        }

        private DB.Floor ResolveFloor(UIDocument doc)
        {
            if(autoFloor.IsChecked==true)
            {
                floorUid=null;
                slab.Text="Автопоиск на текущем плане…";
                var selected=doc.Selection.GetElementIds().Select(id=>Host.GetElement(id)).OfType<DB.Floor>().ToList();
                if(selected.Count>1)throw new InvalidOperationException("Выделено несколько плит. Оставьте одну или снимите выделение для автопоиска.");
                var floor=selected.Count==1?selected[0]:DjRevit.LargestFloor(Host);
                SetFloor(floor,selected.Count==0);
                return floor;
            }
            return (floorUid==null?null:Host.GetElement(floorUid) as DB.Floor) ??
                throw new InvalidOperationException("Выберите плиту или включите автопоиск.");
        }
        private void SetFloor(DB.Floor f,bool automatic=false)
        {
            Invalidate();
            floorUid = f.UniqueId;
            slab.Text=(automatic?"Авто · ":"")+f.Name+" · ID "+f.Id.Value+
                $" · {DjRevit.FloorArea(f):0.##} м² · "+Host.GetElement(f.LevelId)?.Name;
            status.Text = "Плита выбрана. Уточните этажность и нагрузку.";
        }
        private void Invalidate()
        {
            input = null;
            rejected=null;
            variants.ItemsSource = null;
            warning.Visibility=System.Windows.Visibility.Collapsed;
            log.Clear();
            Refresh();
            status.Text = "Нажмите «Оценить дом без подбора» или «Подобрать». Заливки на виде обновляются кнопкой «На вид».";
        }
        private void Refresh()
        {
            var item = variants.SelectedItem as DjVariant;
            SetResultActions(item);
            storyResults.Text=item==null ? "" : item.Building(input.Options);
            details.Text = item == null ? "" : item.Details(input.Options);
            plan.Show(item,input,zones.IsChecked == true);
            UpdateWind();
            if(item!=null && item.Failed)
                status.Text="ОТКЛОНЁН · Только для разбора. "+item.Rejection+" Доступны план, таблица и HTML.";
            else if(item!=null && item.GeometryOnly)
                status.Text=building?"Схема без МКЭ. Нажмите «К расчёту 3D →» для проверки выбранной расстановки.":"Геометрия без расчёта нагрузок. Для реакций выберите этап МКЭ.";
            else if (item != null)
                status.Text = (item.Sketch?"Эскиз без контроля 3D. ":"") + (item.Baseline ? "Исходная схема для сравнения. " : "Красный — убрать, зелёный — поставить. ") + $"Схем {variants.Items.Count}. Превышений N/A у Дж {item.Layout.Count(p=>p.Short)}. " +
                    (item.Span > input.Options.SpanFactor * item.Thickness ? "Превышен шаг. " : "") +
                    (item.Free > input.Options.FreeLimit(item.Thickness) ? "Превышен вылет консоли. " : "") +
                    "Предварительная оценка. Проверьте журнал, продавливание, устойчивость и РСУ.";
        }
        private void Post(Action<UIDocument> action)
        {
            if (busy || closed) return;
            SetBusy(true);
            handler.Request = doc =>
            {
                if (closed) return;
                if (doc == null || !Host.IsValidObject || !doc.Document.Equals(Host))
                    throw new InvalidOperationException("Перейдите в исходный проект или откройте Вариатор заново.");
                action(doc);
            };
            if (external.Raise() != ExternalEventRequest.Accepted)
            {
                handler.Request = null;
                Error("Revit занят. Завершите текущую команду и повторите.");
            }
        }
        private async void Calculate(DjInput data)
        {
            var cancel = cancellation = new CancellationTokenSource();
            stop.IsEnabled = true;
            var search = new DjSearch(data,cancel.Token);
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var stages=new System.Collections.Generic.List<string>();
            runState="running";
            string failure=null;
            try
            {
                warning.Visibility=System.Windows.Visibility.Collapsed;
                status.Text = data.Info;
                log.Text = data.Info;
                // Поток поиска использует только числа, треугольники и массивы. Revit API остаётся в ExternalEvent.
                var results = await Task.Run(() => search.Run(line =>
                {
                    stages.Add($"{watch.ElapsedMilliseconds} ms · {line}");
                    Dispatcher.BeginInvoke(new Action(() => { if (!closed && cancellation == cancel) status.Text = line; }));
                }));
                results.AddRange(search.Diagnostics);
                results=results.OrderBy(v=>v.Thickness).ThenBy(v=>v.Baseline?0:v.Failed?10:v.Rank).ToList();
                runState=results.Any(v=>v.Failed) && results.All(v=>v.Failed || v.Baseline)?"diagnosticsOnly":results.Count==0?"noResults":!data.Options.ExistingBuilding && results.All(v=>v.Baseline)?"baselineOnly":"finished";
                if (closed) return;
                cancel.Token.ThrowIfCancellationRequested();
                log.Text = data.Info + Environment.NewLine + $"Бетон {data.Options.Concrete}, A500C. " +
                    data.Options.Rigidity.Describe(data.Options.Elastic)+". " +
                    (data.Options.Elastic ? "Сравнение шарниров с неподвижными и упругими опорами." : "Вертикальные шарнирные опоры.") +
                    Environment.NewLine + string.Join(Environment.NewLine, search.Log.Distinct());
                warning.Text=string.Join(Environment.NewLine,search.Warnings.Distinct());
                warning.Visibility=search.Warnings.Count==0?System.Windows.Visibility.Collapsed:System.Windows.Visibility.Visible;
                spacePlate.Text=kPlate.Text;
                spaceVertical.Text=kVertical.Text;
                spaceBase.Text=foundation.Text;
                spaceHeights.Text=heightsSearch.Text;
                spaceFloor.Text=data.Options.Level.ToString(CultureInfo.InvariantCulture);
                spaceHeight.Text=data.Options.StoreyMm.ToString(CultureInfo.InvariantCulture);
                spaceE.Text=(data.Options.ModulusMpa/1000).ToString(CultureInfo.InvariantCulture);
                variants.ItemsSource = results;
                variants.DisplayMemberPath = "Caption";
                if (results.Count > 0) {
                    int pick=results.FindIndex(v=>v.Rank==1);
                    if(pick<0)pick=results.FindLastIndex(v=>v.Failed && !v.GeometryOnly);
                    if(pick<0)pick=results.FindIndex(v=>v.Failed);
                    variants.SelectedIndex=Math.Max(0,pick);
                    tabs.SelectedIndex = data.Options.ExistingBuilding ? (building?5:4) : 0;
                    if(!data.Options.ExistingBuilding && results.All(v=>v.Baseline))
                    {
                        tabs.SelectedIndex=2;
                        status.Text="Новых схем после проверок нет. Показан исходный проект. Причины по толщинам в журнале.";
                    }
                }
                else { tabs.SelectedIndex = 2; status.Text = "Нет рассчитанных вариантов. Проверьте опоры и журнал."; }
            }
            catch (OperationCanceledException) { runState="cancelled";failure="Расчёт остановлен."; }
            catch (Exception ex) { runState="error";failure=ex.Message; }
            finally
            {
                elapsedMs=watch.ElapsedMilliseconds;
                trace=stages.ToArray();
                rejected=search.Rejected;
                if(!closed)
                {
                    if(failure!=null)
                    {
                        status.Text=failure;
                        log.Text=data.Info+Environment.NewLine+string.Join(Environment.NewLine,search.Log)+Environment.NewLine+failure;
                    }
                    log.AppendText(Environment.NewLine+$"Время решателя {elapsedMs/1000.0:0.00} с.");
                }
                cancellation = null;
                cancel.Dispose();
                if (!closed) SetBusy(false);
            }
        }
        private void SetBusy(bool value)
        {
            busy = value;
            realButtons.IsEnabled=jsonButton.IsEnabled=spaceFields.IsEnabled=!busy;
            spaceRefine.IsEnabled=!busy && calculatedSpace!=null && spatialVariant==variants.SelectedItem;
            settings.IsEnabled = variants.IsEnabled = house.IsEnabled = run.IsEnabled = clear.IsEnabled = !busy;
            stop.IsEnabled = busy && cancellation != null;
            SetResultActions(variants.SelectedItem as DjVariant);
        }
        private void SetResultActions(DjVariant item)
        {
            html.IsEnabled=!busy && item!=null;
            draw.IsEnabled=html.IsEnabled && !item.Failed;
            refine.IsEnabled=draw.IsEnabled && !item.GeometryOnly;
            spaceRun.IsEnabled=draw.IsEnabled && (building || !item.GeometryOnly);
            spaceRefine.IsEnabled=spaceRun.IsEnabled && calculatedSpace!=null && spatialVariant==item;
            saveHouse.IsEnabled=spaceRefine.IsEnabled && preview!=null;
            saveLira.IsEnabled=sendLira.IsEnabled=saveHouse.IsEnabled&&!preview.Config.HasWind;
        }
        private void Error(string message) { SetBusy(false); status.Text = message; }
        private DjOptions Options(bool existing)
        {
            double Num(TextBox field, double min, double max, bool whole = false)
            {
                if (!double.TryParse(field.Text.Trim().Replace(',','.'),NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,out double x) || !(x >= min && x <= max) || whole && x != Math.Round(x))
                    throw new InvalidOperationException($"Проверьте «{field.Tag}». Допустимо {min}…{max}.");
                return x;
            }
            int[] RangeMm(TextBox box,int min,int max)
            {
                if(autoDj.IsChecked!=true)return new[]{min,max};
                var pair=box.Text.Trim().Split('-','–','—');
                if(pair.Length>2 || !int.TryParse(pair[0],out int lo) || !int.TryParse(pair.Last(),out int hi) ||
                    lo<min || hi>max || lo>hi)
                    throw new InvalidOperationException($"Проверьте «{box.Tag}». Введите диапазон в пределах {min}–{max} мм.");
                return new[]{lo,hi};
            }
            var autoL=RangeMm(autoLength,1,50000);
            var autoB=RangeMm(autoWidth,1,5000);
            var lengths = sizes.Text.Split(new[]{' ', ',', ';', '\r','\n','\t'},StringSplitOptions.RemoveEmptyEntries)
                .Select(v=>int.TryParse(v,out int n)?n:0).Distinct().OrderBy(n=>n).ToArray();
            if (existing) lengths=new[]{1000};
            if (lengths.Length == 0 || lengths[0]<400 || lengths.Last()>8000)
                throw new InvalidOperationException("Введите длины от 400 до 8000 мм целыми числами.");
            var ts = plates.Where(c=>c.IsChecked==true).Select(c=>int.Parse((string)c.Content)).ToArray();
            if (existing) ts=new[]{200};
            if (ts.Length == 0) throw new InvalidOperationException("Выберите толщину плиты.");
            return new DjOptions
            {
                ExistingBuilding=existing, AutoDj=autoDj.IsChecked==true,
                MinDjLength=autoL[0],MaxDjLength=autoL[1],MinDjWidth=autoB[0],MaxDjWidth=autoB[1],
                Rigidity=new DjRigidity(Num(kPlate,.1,2),Num(kVertical,.1,2),Num(foundation,0,1e9)),
                Load = Num(load,0,100), Floors = (int)Num(floors,1,150,true), Step = Num(step,150,600),
                Elastic = elastic.IsChecked==true,
                Level = (int)Num(level,1,Num(floors,1,150,true),true),
                HeightsMm=DjSpaceInput.ParseHeights(heightsSearch.Text,(int)Num(floors,1,150,true)),
                StoreyMm = Num(storey,500,15000),
                ModulusMpa = Num(modulus,0.1,100)*1000,
                CommonLimit=bottomClass.SelectedIndex==1,
                BottomGrade=bottomClass.SelectedIndex>=2?DjConcrete.Grades.ElementAt(bottomClass.SelectedIndex-2):null,
                NewGrade=bottomClass.SelectedIndex!=1 && newClass.SelectedIndex>0?DjConcrete.Grades.ElementAt(newClass.SelectedIndex-1):null,
                GradeById=DjConcrete.Exceptions(bottomClass.SelectedIndex==1?"":classIds.Text),
                Stress = Num(stress,.1,50), BottomWidth = thick.IsChecked==true?300:250,
                SpanFactor = Num(factor,5,100), ConsoleCap = Num(consoleCap,1,20000), Mode = existing ? DjMode.KeepAndAdd : mode.SelectedIndex>=3 ? DjMode.Replace : (DjMode)mode.SelectedIndex,
                AllowRoom = !existing && mode.SelectedIndex!=1 && room.IsChecked==true,
                LockEdgeEnds = lockEnds.IsChecked == true, ContinueBrick = continueBrick.IsChecked == true,
                SkipSelected = !existing && mode.SelectedIndex<3 && ignore.IsChecked == true, Limit = existing ? 0 : (int)Num(limit,0,200,true),
                Depth = existing || depth.SelectedIndex==0 ? DjDepth.House :
                    new[]{DjDepth.Geometry,DjDepth.Coarse,DjDepth.Detailed,DjDepth.House}[lastStep.SelectedIndex],
                Thicknesses = ts, Lengths = lengths, Sketch = !existing && depth.SelectedIndex==0,
                Budget = new[] {1000,10000,40000,100000,1000}[depth.SelectedIndex]
            };
        }

        // Справка занимает место рядом с заголовками и не участвует в нумерации вкладок.
        private static ControlTemplate HouseTabs(Action openHelp)
        {
            var root = new FrameworkElementFactory(typeof(DockPanel));
            var strip = new FrameworkElementFactory(typeof(WrapPanel));
            strip.SetValue(DockPanel.DockProperty, Dock.Top);
            var headers = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.TabPanel));
            headers.SetValue(Panel.IsItemsHostProperty, true);
            headers.SetValue(System.Windows.Input.KeyboardNavigation.TabNavigationProperty,
                System.Windows.Input.KeyboardNavigationMode.Once);
            strip.AppendChild(headers);

            var button = new FrameworkElementFactory(typeof(Button), "HouseInstructions");
            button.SetValue(ContentControl.ContentProperty, "Инструкция");
            button.SetValue(FrameworkElement.ToolTipProperty, "Вариатор · Дом 3D — инструкция и примеры (F1)");
            button.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 2));
            button.SetValue(Control.PaddingProperty, new Thickness(10, 2, 10, 2));
            button.SetValue(Control.BackgroundProperty, Brushes.AliceBlue);
            button.SetValue(Control.ForegroundProperty, Brushes.DarkSlateBlue);
            button.AddHandler(Button.ClickEvent, new RoutedEventHandler((s,e) => openHelp()));
            strip.AppendChild(button);
            root.AppendChild(strip);

            var frame = new FrameworkElementFactory(typeof(Border));
            frame.SetValue(Border.BorderBrushProperty, SystemColors.ActiveBorderBrush);
            frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            frame.SetValue(Border.BackgroundProperty, SystemColors.WindowBrush);
            frame.SetValue(Border.PaddingProperty, new Thickness(3));
            var content = new FrameworkElementFactory(typeof(ContentPresenter), "PART_SelectedContentHost");
            content.SetValue(ContentPresenter.ContentSourceProperty, "SelectedContent");
            frame.AppendChild(content);
            root.AppendChild(frame);
            return new ControlTemplate(typeof(TabControl)) { VisualTree = root };
        }

        private static TextBox Box(string v) => new TextBox { Text=v, Padding=new Thickness(5,3,5,3) };
        private static CheckBox Check(string s,bool on) => new CheckBox { Content=s,IsChecked=on, Margin=new Thickness(0,6,9,4) };
        private static Button Btn(string s) => new Button { Content=s, Padding=new Thickness(14,6,14,6), Margin=new Thickness(0,2,6,2) };
        private static TextBlock Note(string text) => new TextBlock { Text=text, TextWrapping=TextWrapping.Wrap,
            Foreground=Brushes.DarkSlateGray, Margin=new Thickness(0,4,0,5) };
        private static TextBox Report() => new TextBox { IsReadOnly=true, FontFamily=new FontFamily("Consolas"),
            FontSize=13,Padding=new Thickness(8),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Auto };
        private void Heading(string text) => settings.Children.Add(new TextBlock { Text=text, FontSize=15,
            Foreground=Brushes.MidnightBlue,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,8,0,6) });
        private void Field(string label,TextBox field)
        {
            var row = new DockPanel { Margin = new Thickness(0,2,5,2) };
            field.Tag = label; field.Width = 85;
            DockPanel.SetDock(field,Dock.Right); row.Children.Add(field); row.Children.Add(Note(label));
            settings.Children.Add(row);
        }
    }

    internal sealed class DjMap : FrameworkElement
    {
        private DjVariant variant;
        private DjInput data;
        private bool zones;
        public void Show(DjVariant v, DjInput source, bool color)
        {
            variant = v; data = source; zones = color; InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (variant == null || data == null || ActualWidth < 40 || ActualHeight < 40) return;
            var mesh = variant.Mesh;
            double w = mesh.MaxX-mesh.MinX, h = mesh.MaxY-mesh.MinY;
            double scale = Math.Min((ActualWidth-32)/w,(ActualHeight-32)/h);
            Point Pt(double x,double y) => new Point(ActualWidth/2+(x-mesh.MinX-w/2)*scale,
                ActualHeight/2-(y-mesh.MinY-h/2)*scale);
            Point End(SlabPoint p) => Pt(p.X,p.Y);
            Brush[] colors = { Brushes.LightCyan,Brushes.Lavender,Brushes.Honeydew,Brushes.LemonChiffon,
                Brushes.MistyRose,Brushes.AliceBlue,Brushes.PapayaWhip };
            dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
            for (int i=0;i<mesh.Elements.Count;i++)
            {
                var poly = new StreamGeometry();
                var ns = mesh.Elements[i].Nodes;
                using (var g = poly.Open())
                {
                    for (int j=0;j<4;j++)
                    {
                        var n = mesh.Nodes[ns[j]];
                        Point p = Pt(n.X,n.Y);
                        if (j==0) g.BeginFigure(p,true,true); else g.LineTo(p,true,false);
                    }
                }
                poly.Freeze();
                var brush = zones ? colors[variant.Owner[i] % colors.Length] : Brushes.WhiteSmoke;
                dc.DrawGeometry(brush,new Pen(brush,.6),poly);
            }
            void Stroke(DjAxis a,Brush b,double width) => dc.DrawLine(new Pen(b,Math.Max(1,width*scale)),
                End(a.At(-(a.Length+(a.Column?a.Width:0))/2)),End(a.At((a.Length+(a.Column?a.Width:0))/2)));
            foreach (var a in data.Partitions) Stroke(a,Brushes.Gainsboro,a.Width);
            foreach (var a in data.Rails) Stroke(a,Brushes.Silver,a.Width);
            foreach (var a in data.Infill) Stroke(a,Brushes.SandyBrown,a.Width);
            var changes=new DjChanges(data,variant);
            foreach(var a in changes.Removed) Stroke(a,Brushes.Crimson,a.Width);
            int iDj = 0;
            foreach (var a in variant.Layout)
            {
                Stroke(a,!a.Pylon ? Brushes.MidnightBlue : a.InRoom ? Brushes.DarkViolet :
                    changes.Proposed.Contains(a) ? Brushes.SeaGreen : Brushes.SlateGray,a.Width);
                if (!a.Pylon) continue;
                var label = new FormattedText((++iDj).ToString(),CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"),11,Brushes.Black,VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(label,End(a.At(0,a.Width/2))+new Vector(3,-13));
            }
            if(variant.Failed)
            {
                var tag=new FormattedText("ОТКЛОНЁН · только для разбора",CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                    new Typeface("Segoe UI Semibold"),13,Brushes.DarkRed,VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawRectangle(Brushes.MistyRose,null,new Rect(0,0,tag.Width+16,tag.Height+8));
                dc.DrawText(tag,new Point(8,4));
            }
            dc.Pop();
        }
    }
}