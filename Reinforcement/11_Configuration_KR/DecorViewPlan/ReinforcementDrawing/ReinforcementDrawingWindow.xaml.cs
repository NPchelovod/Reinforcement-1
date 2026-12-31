using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Reinforcement
{
    public partial class ReinforcementDrawingWindow : Window
    {
        private readonly RevitModelessWindow _session;

        private readonly System.Windows.Threading.DispatcherTimer _previewTimer =
            new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        private bool _previewDirty;
        internal (string Plan, string Wall, string Sample) PreviewIds { get; set; }
        internal double JoinTolerance => Read(JoinToleranceBox);
        internal double DuplicateRadius => Read(DuplicateRadiusBox);
        internal bool TolerancesValid => WallPointLayout.ValidTolerance(JoinTolerance) &&
            WallPointLayout.ValidTolerance(DuplicateRadius);

        private double _length, _width;
        private List<(double Along, double Across)> _existing, _endPoints;
        internal bool UseExistingPoints => ExistingBox.IsChecked == true;
        private List<(double Start, double End)> _piers, _joins;
        private List<(double Start, double End, string Mark)> _allJoins;
        private string _wallMark;
        private string[] _ignoredMarks;
        internal bool IncludeJoins => JoinBox.IsChecked == true;
        internal bool FrameOpenings => FrameBox.IsChecked == true;

        private List<Point> _outline;
        private List<SlabBarLayout.Bar> _bars;
        private double _minLength;
        private List<Point> _stapleOutline;
        private List<SlabBarLayout.Bar> _distributions;
        private SlabBarLayout.Bar _stapleSample;
        private int _referenceSide;
        private double _stapleMinLength, _stapleStep;
        internal void SelectStaples() { StraightTab.IsSelected = true; StapleTab.IsSelected = true; }

        internal void SelectStraight()
        {
            StraightTab.IsSelected = true;
            SlabTab.IsSelected = true;
        }

        internal void SelectWallStraight(bool dimensions)
        {

            WallTab.IsSelected = true;
            if (dimensions) StraightDimensionsTab.IsSelected = true;
            else AutoStraightTab.IsSelected = true;
        }

        internal void SelectPoints(bool dimensions = false)
        {
            PointTab.IsSelected = true;
            if (dimensions) DimensionTab.IsSelected = true;
            else ReleaseTab.IsSelected = true;
        }
        internal void SelectView(bool section)
        {

            if (section) SelectWallStraight(false);
            else if (WallTab.IsSelected) SelectPoints();
        }

        // Только значения. Статическое состояние не удерживает окно, Document или Element.
        private sealed class Preferences
        {
            internal readonly Dictionary<string,string> Text = new Dictionary<string,string>();
            internal readonly Dictionary<string,bool> Flags = new Dictionary<string,bool>();
            internal int Direction;
            internal bool ShowReleases;
        }

        private sealed class ProjectSamples
        {
            internal readonly Dictionary<WallScheme.Kind,(string Id,string Label)> Samples =
                new Dictionary<WallScheme.Kind,(string Id,string Label)>();
            internal string Straight, StraightLabel, Point, PointLabel;
            internal WallReleases Releases;
            internal WallReleases.Plan Source;
            internal bool Selected, Use;
        }

        private static readonly Preferences Last = new Preferences();
        private static readonly Dictionary<string,ProjectSamples> LastProject =
            new Dictionary<string,ProjectSamples>(StringComparer.OrdinalIgnoreCase);
        private readonly string _projectKey;

        // Для двусторонних привязок сохраняем только исходное поле.
        private TextBox[] OptionFields() => new[] {
            AutoSkipGap,AutoPairGap,AutoPairSideMark,AutoPairCapMark,AutoPitch,AutoLimit,AutoLap,AutoDense,AutoRows,AutoExtension,AutoSideMark,AutoSideStep,
            AutoEndStep,AutoCapMark,AutoCapStep,BackgroundStep,BendMark,BendStep,BendRise,
            StraightDimOffset,AutoEdge,AutoEndClear,AutoStartClear,AutoOverhang,AutoTopExtra,
            AutoSideExtra,AutoCapExtra,EdgeOffset,StapleOffset,StapleTrim,IgnoredMarksBox,StepBox,
            SideBox,EndBox,JoinToleranceBox,DuplicateRadiusBox,MultipleValue,FrameStepBox,
            FrameOffsetBox,FrameCountBox,DimensionOffset
        };
        private CheckBox[] OptionFlags() => new[] {
            AutoBars,AutoFields,AutoContinue,AutoStaples,AutoPairStaples,AutoEnds,AutoBackground,AutoBends,
            StraightDimAbove,StraightDimCombine,StraightDimAxes,AutoDoors,AutoHoles,AutoStagger,AutoTags,
            SkipSide,FlipStaples,JoinBox,ExistingBox,MultipleBox,FrameBox,ReverseDimension,CombinePitch
        };

        private void SavePreferences()
        {
            foreach(var field in OptionFields())Last.Text[field.Name]=field.Text;
            foreach(var flag in OptionFlags())Last.Flags[flag.Name]=flag.IsChecked==true;
            Last.Direction=DimensionDirection.SelectedIndex;
            Last.ShowReleases=ReleasePanel.IsExpanded;
            var state=new ProjectSamples {
                Straight=StraightSampleId, StraightLabel=StraightSource.Text,
                Point=PointSampleId, PointLabel=PointSource.Text,
                Releases=_releases, Source=SourcePlans.SelectedItem as WallReleases.Plan,
                Selected=SelectedOnly.IsChecked==true, Use=UseReleases.IsChecked==true
            };
            foreach(var pair in _schemeSamples)
                state.Samples[pair.Key]=(pair.Value,((TextBlock)FindName("Sample"+pair.Key)).Text);
            LastProject[_projectKey]=state;
        }

        private void RestorePreferences()
        {
            foreach(var field in OptionFields())
                if(Last.Text.TryGetValue(field.Name,out string text))field.Text=text;
            foreach(var flag in OptionFlags())
                if(Last.Flags.TryGetValue(flag.Name,out bool value))flag.IsChecked=value;
            DimensionDirection.SelectedIndex=Last.Direction;
            ReleasePanel.IsExpanded=Last.ShowReleases;
            if(!LastProject.TryGetValue(_projectKey,out var state))return;

            // Выполняется при создании окна в контексте команды. При закрытии Revit API не вызывается.
            var doc=_session.Document;
            if(state.Point!=null && ReinforcementDrawingCommand.IsPoint(doc.GetElement(state.Point)))
            {
                PointSampleId=state.Point;
                PointSource.ToolTip=PointSource.Text=state.PointLabel;
                ResetSample.Visibility=Visibility.Visible;
            }
            if(state.Straight!=null && doc.GetElement(state.Straight) is Autodesk.Revit.DB.FamilyInstance)
            {
                StraightSampleId=state.Straight;
                StraightSource.ToolTip=StraightSource.Text=state.StraightLabel;
                ResetStraight.Visibility=Visibility.Visible;
            }
            foreach(var pair in state.Samples)
            {
                var f=doc.GetElement(pair.Value.Id) as Autodesk.Revit.DB.FamilyInstance;
                if(!WallSchemePlacement.Accept(f,pair.Key))continue;
                _schemeSamples[pair.Key]=pair.Value.Id;
                var label=(TextBlock)FindName("Sample"+pair.Key);
                label.ToolTip=label.Text=pair.Value.Label;
            }
            if(state.Source!=null && doc.GetElement(state.Source.Id) is Autodesk.Revit.DB.ViewPlan source)
            {
                SourcePlans.ItemsSource=new[]{new WallReleases.Plan{Id=source.UniqueId,Name=source.Name}};
                SourcePlans.SelectedIndex=0;
            }
            SelectedOnly.IsChecked=state.Selected;
            UseReleases.IsChecked=state.Use;
            _releases=state.Releases;
            if(_releases!=null)SourceDescription.Text=_releases.Description;
            if(state.Use)
            {
                ReleasePanel.IsExpanded=true;
                AutoReport.Text=_releases==null?"Загрузите выпуски из плана.":"Восстановлен источник выпусков. Проверьте план и этаж перед запуском.";
            }
        }
        internal ReinforcementDrawingWindow(RevitModelessWindow session)
        {
            _session = session;
            InitializeComponent();
            SourcePlans.SelectionChanged += (sender,args)=>ResetReleaseSource();
            SelectedOnly.Click += (sender,args)=>ResetReleaseSource();
            JoinToleranceBox.Text = WallPointLayout.DefaultJoinTolerance.ToString(CultureInfo.InvariantCulture);
            DuplicateRadiusBox.Text = WallPointIndex.DefaultRadius.ToString(CultureInfo.InvariantCulture);
            var doc=session.Document;
            _projectKey=doc.ProjectInformation.UniqueId+"|"+doc.PathName+"|"+doc.Title;
            RestorePreferences();
            Closed += (sender,args)=>SavePreferences();
            JoinToleranceBox.TextChanged += ToleranceChanged;
            ToleranceChanged(null,null);
            DuplicateRadiusBox.TextChanged += ToleranceChanged;
            _previewTimer.Tick += ReloadPreview;
            WallPreview.Expanded += (sender, args) => { if (_previewDirty) _previewTimer.Start(); };
            Closed += (sender, args) => _previewTimer.Stop();
            Title = ReinforcementDrawingCommand.Title;
            MaxHeight = SystemParameters.WorkArea.Height - 12;
            SizeChanged += KeepWindowOnScreen;
            foreach (var box in new[] { StepBox, SideBox, EndBox, MultipleValue, FrameStepBox, FrameOffsetBox, FrameCountBox })
                box.TextChanged += (sender, args) => RefreshLayout();
            MultipleBox.Checked += (sender, args) => RefreshLayout();
            MultipleBox.Unchecked += (sender, args) => RefreshLayout();
            ExistingBox.Checked += (sender, args) => RefreshLayout();
            ExistingBox.Unchecked += (sender, args) => RefreshLayout();
            JoinBox.Checked += (sender, args) => RefreshLayout();
            JoinBox.Unchecked += (sender, args) => RefreshLayout();
            FrameBox.Checked += (sender, args) => RefreshLayout();
            FrameBox.Unchecked += (sender, args) => RefreshLayout();
            IgnoredMarksBox.TextChanged += (sender, args) => UpdateMarkFilter();
            UpdateMarkFilter();
            EdgeOffset.TextChanged += (sender, args) => RefreshBars();
            StapleOffset.TextChanged += (sender, args) => RefreshStaples();
            StapleTrim.TextChanged += (sender, args) => RefreshStaples();
            foreach (var option in new[] { SkipSide, FlipStaples })
            {
                option.Checked += (sender, args) => RefreshStaples();
                option.Unchecked += (sender, args) => RefreshStaples();
            }
        }

        private void ToleranceChanged(object sender, TextChangedEventArgs e)
        {
            _previewTimer.Stop();
            ApplyButton.IsEnabled = TolerancesValid;
            ToleranceError.Text = "Укажите оба допуска в миллиметрах. Допустимы числа от 0.";
            ToleranceError.Visibility = TolerancesValid ? Visibility.Collapsed : Visibility.Visible;
            _previewDirty = PreviewIds.Wall != null;
            if (_previewDirty && TolerancesValid && WallPreview.IsExpanded) _previewTimer.Start();
            RefreshLayout();
        }

        // Границы поиска соседних стен и точек зависят от допусков.
        // Перечитываем данные плана через ExternalEvent после завершения ввода.
        private void ReloadPreview(object sender, EventArgs e)
        {
            _previewTimer.Stop();
            if (!_previewDirty || !TolerancesValid || !WallPreview.IsExpanded || !Tabs.IsEnabled) return;
            _session.Run(uiDoc => ReinforcementDrawingCommand.ReloadWallPreview(uiDoc, this),
                () => { }, SetBusy, message =>
                {
                    ClearWallPreview();
                    PointStatus.Text = message;
                });
        }

        private void KeepWindowOnScreen(object sender, SizeChangedEventArgs e)
        {
            if (!IsVisible || WindowState != WindowState.Normal || !e.HeightChanged ||
                e.NewSize.Height <= e.PreviousSize.Height) return;
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget == null) return;
            var screen = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            var area = screen.WorkingArea;
            var transform = source.CompositionTarget.TransformFromDevice;
            double bottom = transform.Transform(new Point(0, area.Bottom)).Y;
            double top = transform.Transform(new Point(0, area.Top)).Y;
            if (Top + ActualHeight > bottom) Top = Math.Max(top, bottom - ActualHeight);
        }

        private void SetBusy(bool busy) => Tabs.IsEnabled = !busy;

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        internal bool IgnoresWall(string mark) => !string.IsNullOrWhiteSpace(mark) &&
            _ignoredMarks.Any(part => mark.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0);

        internal string PointSampleId { get; private set; }

        private void PickSample_Click(object sender, RoutedEventArgs e)
        {
            _session.Run<(string Id, string Label)>(ReinforcementDrawingCommand.PickSample, sample =>
            {
                if (sample.Id == null) return;
                PointSampleId = sample.Id;
                PointSource.ToolTip = PointSource.Text = sample.Label;
                ResetSample.Visibility = Visibility.Visible;
                ClearWallPreview();
                PointStatus.Text = "Выделите стены на плане и нажмите «Выполнить». Используется выбранный образец.";
            }, SetBusy, message => PointStatus.Text = message);
        }

        private void ResetSample_Click(object sender, RoutedEventArgs e)
        {
            PointSampleId = null;
            PointSource.ToolTip = null;
            PointSource.Text = "Точка из выделения";
            ResetSample.Visibility = Visibility.Collapsed;
            ClearWallPreview();
            PointStatus.Text = "Выделите стены и одну точку арматуры.";
        }

        private void ExecutePoints_Click(object sender, RoutedEventArgs e)
        {
            if (!PointTab.IsSelected || !ReleaseTab.IsSelected || !TolerancesValid) return;
            PointStatus.Text = "Проверяю выделение на плане…";
            _session.Run(uiDoc => ReinforcementDrawingCommand.ExecutePoints(uiDoc, this),
                message => PointStatus.Text = message, SetBusy, message => PointStatus.Text = message);
        }

        private void ExecuteDimensions_Click(object sender, RoutedEventArgs e)
        {
            if (!PointTab.IsSelected || !DimensionTab.IsSelected) return;
            double offset = Read(DimensionOffset);
            if (!(offset > 0) || double.IsInfinity(offset))
            {
                DimensionStatus.Text = "Задайте положительный отступ на листе в миллиметрах.";
                return;
            }
            var direction = (PointDimensionLayout.Direction)DimensionDirection.SelectedIndex;
            bool reverse = ReverseDimension.IsChecked == true;
            bool combine = CombinePitch.IsChecked == true;
            DimensionStatus.Text = "Проверяю точки и оси на плане…";
            _session.Run(uiDoc => PointDimensionPlacement.Execute(uiDoc, direction, reverse, offset, combine),
                message => DimensionStatus.Text = message, SetBusy, message => DimensionStatus.Text = message);
        }

        internal void SetWallNotes(List<string> notes)
        {
            WallNotes.Text = string.Join(Environment.NewLine, notes);
            WallWarnings.Visibility = notes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            WallWarnings.Header = $"Проверить участки по ID · замечаний {notes.Count}";
        }

        internal void ClearWallPreview()
        {
            _previewTimer.Stop();
            _previewDirty = false;
            PreviewIds = default;
            WallWarnings.Visibility = Visibility.Collapsed;
            _allJoins = null;
            WallPreview.Visibility = Visibility.Collapsed;
        }

        private void UpdateMarkFilter()
        {
            _ignoredMarks = IgnoredMarksBox.Text.Split(',', ';')
                .Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            if (_allJoins == null) return;
            _joins = FilterJoins(_allJoins);
            RefreshLayout();
        }

        internal List<(double Start, double End)> FilterJoins(
            List<(double Start, double End, string Mark)> allJoins)
        {
            return allJoins.Where(j => !IgnoresWall(j.Mark)).Select(j => (j.Start, j.End)).ToList();
        }

        internal void SetWall(double length, double width,
            List<(double Along, double Across)> existing, string wall, string sample,
            List<(double Start, double End)> piers, List<(double Start, double End, string Mark)> joins, string mark,
            List<(double Along, double Across)> endPoints = null)
        {
            _previewTimer.Stop();
            _previewDirty = false;
            _endPoints = endPoints;
            _length = length;
            _width = width;
            _existing = existing;
            _piers = piers;
            _wallMark = mark;
            _allJoins = joins;
            WallPreview.Visibility = Visibility.Visible;
            WallText.ToolTip = WallText.Text = string.IsNullOrWhiteSpace(mark) ? wall : $"{mark}  ·  {wall}";
            SampleText.ToolTip = SampleText.Text = sample;
            SizeText.Text = $"Длина участка {length:0.###} мм   ·   Толщина {width:0.###} мм";
            UpdateMarkFilter();
        }

        internal void SetSlab(string floor, string sample, List<Point> outline,
            List<SlabBarLayout.Bar> bars, double minLength)
        {
            _outline = outline;
            _bars = bars;
            _minLength = minLength;
            SlabNames.Visibility = SlabPreview.Visibility = Visibility.Visible;
            SlabText.ToolTip = SlabText.Text = floor;
            LineText.ToolTip = LineText.Text = sample;
            RefreshBars();
        }

        private void RefreshBars()
        {
            if (_outline == null) return;
            var error = CalculateSlab(false, _outline, _minLength, _bars, default, out var layout);
            Perimeter.Children.Clear();
            TotalLength.Text = "";
            LineSummary.Foreground = error == null ? Brushes.DarkSlateGray : Brushes.Firebrick;
            if (error != null)
            {
                LineSummary.Text = error;
                return;
            }

            DrawPerimeter(Perimeter, _outline, layout, false);
            TotalLength.Text = $"Длина всех стержней по контуру — {layout.Bars.Sum(b => b.Length) / 1000:0.###} м";
            LineSummary.Text = $"Сторон {layout.Bars.Count}   ·   Уже на месте {layout.Existing.Count}   ·   Копий {layout.Copies}";
            LineHint.Text = "Бирюзовым показаны новые стержни, серым — уже размещённые. Образец останется на месте.";
        }

        internal void SetStaples(string floor, string sample, List<Point> outline,
            List<SlabBarLayout.Bar> distributions, double minLength, SlabBarLayout.Bar source, double step)
        {
            _stapleOutline = outline;
            _distributions = distributions;
            _stapleMinLength = minLength;
            _stapleSample = source;
            _stapleStep = step;
            _referenceSide = SlabBarLayout.ReferenceSide(outline, source);
            StapleNames.Visibility = StaplePreview.Visibility = Visibility.Visible;
            StapleFloor.ToolTip = StapleFloor.Text = floor;
            StapleSample.ToolTip = StapleSample.Text = sample;
            StapleStep.Text = step > 0 ? step.ToString("0.###") : "По образцу";
            RefreshStaples();
        }

        private void RefreshStaples()
        {
            if (_stapleOutline == null) return;
            var error = CalculateSlab(true, _stapleOutline, _stapleMinLength, _distributions, _stapleSample, out var layout);
            StapleDiagram.Children.Clear();
            StapleLength.Text = "";
            StapleSummary.Foreground = error == null ? Brushes.DarkSlateGray : Brushes.Firebrick;
            if (error != null)
            {
                StapleSummary.Text = error;
                return;
            }

            DrawPerimeter(StapleDiagram, _stapleOutline, layout, true);
            double added = layout.Bars.Where((bar, i) => !layout.Existing.Contains(i)).Sum(bar => bar.Length);
            StapleLength.Text = $"Длина новых распределений — {added / 1000:0.###} м";
            StapleSummary.Text = $"Сторон {layout.Bars.Count}   ·   Пропущено {layout.Existing.Count}   ·   Новых распределений {layout.Copies}";
            StapleHint.Text = _referenceSide < 0
                ? "Нет параллельной стороны у образца. Линии идут против часовой стрелки, насечки условные."
                : "Ориентация по образцу у ближайшей параллельной стороны. Насечки условные. Серые участки не копируются.";
        }

        private void DrawPerimeter(Canvas canvas, List<Point> outline, SlabBarLayout layout, bool staples)
        {
            var bounds = new Rect(outline[0], outline[0]);
            foreach (Point p in outline) bounds.Union(p);
            double scale = Math.Min((canvas.Width - 16) / bounds.Width, (canvas.Height - 16) / bounds.Height);
            Point Map(Point p) => new Point(
                canvas.Width / 2 + (p.X - bounds.Left - bounds.Width / 2) * scale,
                canvas.Height / 2 - (p.Y - bounds.Top - bounds.Height / 2) * scale);
            canvas.Children.Add(new Polygon
            {
                Points = new PointCollection(outline.Select(Map)), Fill = Brushes.White, Stroke = Brushes.SlateGray
            });
            for (int i = 0; i < layout.Bars.Count; i++)
            {
                var bar = layout.Bars[i];
                Point a = Map(bar.A), b = Map(bar.B);
                bool occupied = layout.Existing.Contains(i);
                Brush ink = occupied ? Brushes.SlateGray : Brushes.Teal;
                canvas.Children.Add(new Line
                {
                    X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, StrokeThickness = 2.4,
                    Stroke = ink
                });
                if (!staples) continue;

                // Насечки условные. Шаг и итоговое количество задаёт семейство Revit.
                Vector axis = Map(outline[(i + 1) % outline.Count]) - Map(outline[i]);
                axis.Normalize();
                Vector tick = new Vector(axis.Y, -axis.X) * (FlipStaples.IsChecked == true && !occupied ? -6 : 6);
                int n = Math.Max(1, (int)((b - a).Length / Math.Max(7, _stapleStep * scale)));
                for (int j = 0; j < n; j++)
                {
                    Point p = a + (b - a) * ((j + 0.5) / n);
                    canvas.Children.Add(new Line
                    {
                        X1 = p.X, Y1 = p.Y, X2 = p.X + tick.X, Y2 = p.Y + tick.Y,
                        Stroke = ink, StrokeThickness = 1.4
                    });
                }
            }
        }

        private static double Read(TextBox box) =>
            double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double value) ? value : double.NaN;

        internal string CalculatePoints(double length, double width,
            IEnumerable<(double Along, double Across)> existing, List<(double Start, double End)> piers,
            List<(double Start, double End)> joins, out WallPointLayout layout,
            IEnumerable<(double Along, double Across)> endPoints = null)
        {
            int.TryParse(FrameCountBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int rows);
            return WallPointLayout.Calculate(length, width, Read(StepBox), Read(SideBox), Read(EndBox),
                existing, out layout, piers,
                Read(FrameStepBox), Read(FrameOffsetBox), rows, IncludeJoins ? joins : null, FrameOpenings,
                UseExistingPoints ? endPoints ?? existing : null,
                MultipleBox.IsChecked == true ? Read(MultipleValue) : (double?)null, JoinTolerance, DuplicateRadius);
        }

        private void RefreshLayout()
        {
            FrameOptions.Visibility = FrameOpenings ? Visibility.Visible : Visibility.Collapsed;
            if (_allJoins == null) return;
            bool frame = FrameOpenings && _piers.Count > 1;
            double frameStep = Read(FrameStepBox), offset = Read(FrameOffsetBox);
            WallPointLayout layout = null;
            string error = IgnoresWall(_wallMark)
                ? $"Стена с маркой «{_wallMark}» исключена из раскладки."
                : CalculatePoints(_length, _width, _existing, _piers, _joins, out layout, _endPoints);
            Diagram.Children.Clear();
            Summary.Foreground = error == null ? Brushes.DarkSlateGray : Brushes.Firebrick;
            if (error != null)
            {
                Summary.Text = error;
                DimensionText.Text = Hint.Text = "";
                return;
            }

            var junctions = layout.Junctions;
            bool join = junctions.Count > 0;
            double pitch = frame ? Math.Min(frameStep, layout.Step) : layout.Step;
            if (join)
                foreach (var j in junctions) pitch = Math.Min(pitch, j.End - j.Start - 2 * Read(SideBox));
            DrawRows(layout, pitch);
            if (layout.SpacingWarning != null)
            {
                Summary.Foreground = Brushes.Firebrick;
                Summary.Text = layout.SpacingWarning;
                DimensionText.Text = "";
                Hint.Text = "Проверьте схему и замечания по ID стены.";
                return;
            }
            if (layout.Extra.Count > 0)
            {
                Summary.Text = $"Копий {layout.Copies}   ·   Из них дополнительных точек {layout.Extra.Count}";
                DimensionText.Text = $"Максимальный шаг {layout.Step:0.###} мм";
                Hint.Text = "Дополнительные точки закрывают увеличенные интервалы рядом с занятыми позициями.";
                return;
            }
            if (frame || join || _piers.Count > 1 || layout.JunctionWarnings.Count > 0)
            {
                string frameInfo = _piers.Count > 1 ? $"Проёмов {_piers.Count - 1}   ·   " : "";
                string joinInfo = join ? $"Примыканий {junctions.Count}   ·   " : "";
                Summary.Text = $"{frameInfo}{joinInfo}2 ряда по {layout.CountPerRow}   ·   Копий {layout.Copies}";
                DimensionText.Text = frame
                    ? $"Обрамление от {offset:0.###} мм   ·   Шаг {frameStep:0.###} мм   ·   Далее до {layout.Step:0.###} мм"
                    : $"Максимальный шаг {layout.Step:0.###} мм";
                if (join && junctions.Count == 1)
                {
                    double spacing = junctions[0].End - junctions[0].Start - 2 * Read(SideBox);
                    int intervals = layout.RequiredIntervals(spacing);
                    DimensionText.Text += (frame ? "\n" : "   ·   ") + $"В примыкании {spacing / intervals:0.###} мм";
                }
                var legend = new List<string> { "Бирюзовый — основной ряд" };
                if (join) legend.Add("синий — примыкание");
                if (frame) legend.Add("оранжевый — обрамление");
                if (layout.Occupied.Count > 0) legend.Add($"серый — занято в пределах {DuplicateRadius} мм ({layout.Occupied.Count})");
                Hint.Text = string.Join(", ", legend) + ".";
                if (layout.JunctionWarnings.Count > 0) Hint.Text += " " + layout.JunctionWarnings[0];
                if (layout.ReducedFrame) Hint.Text += " На тесных участках обрамление не поместилось, применён основной шаг.";
                return;
            }
            double firstGap = layout.StartGap, lastGap = layout.FinishGap;
            double lastEnd = _length - layout.Position(2 * layout.CountPerRow - 1).Along;
            string ends = Math.Abs(layout.End - lastEnd) <= WallPointLayout.Tolerance
                ? $"по {layout.End:0.###}" : $"{layout.End:0.###} и {lastEnd:0.###}";
            DimensionText.Text = layout.CountPerRow == 1
                ? $"Крайние промежутки {firstGap:0.###} и {lastGap:0.###} мм"
                : $"{firstGap:0.###}  +  {layout.CountPerRow - 1} × {layout.FirstPitch:0.###}  +  {lastGap:0.###} мм";
            Summary.Text = $"2 ряда по {layout.CountPerRow}   ·   От торцов {ends} мм   ·   Копий {layout.Copies}";
            if (layout.HasEndReferences)
            {
                Hint.Text = "Крайние промежутки измерены до ближайших точек за торцами. Если точки нет, отсчёт от торца.";
                return;
            }
            Hint.Text = layout.Occupied.Count == 0
                ? "Отступы отсчитываются до центра точки. Образец останется на месте."
                : $"Серым показаны занятые позиции в радиусе {DuplicateRadius} мм — {layout.Occupied.Count}.";
        }

        private void DrawRows(WallPointLayout layout, double pitch)
        {
            double w = Diagram.Width - 10, h = Diagram.Height - 10;
            void DrawPier(double start, double end)
            {
                var wall = new Rectangle
                {
                    Width = w * (end - start) / _length, Height = h,
                    Fill = Brushes.White, Stroke = Brushes.SlateGray
                };
                Canvas.SetTop(wall, 5);
                Canvas.SetLeft(wall, 5 + w * start / _length);
                Diagram.Children.Add(wall);
            }
            if (_piers.Count > 0)
            {
                foreach (var pier in _piers) DrawPier(pier.Start, pier.End);
            }
            else DrawPier(0, _length);

            if (JoinBox.IsChecked == true)
            {
                foreach (var join in layout.Junctions)
                {
                    var band = new Rectangle
                    {
                        Width = w * (join.End - join.Start) / _length, Height = h - 2,
                        Fill = Brushes.AliceBlue
                    };
                    Canvas.SetLeft(band, 5 + w * join.Start / _length);
                    Canvas.SetTop(band, 6);
                    Diagram.Children.Add(band);
                }
            }
            double radius = Math.Max(1, Math.Min(4, w * pitch / _length * 0.36));
            // Для плотных рядов на схеме достаточно одной пары точек на пиксель.
            int columns = Math.Min(layout.CountPerRow, (int)w);
            for (int j = 0; j < columns; j++)
            {
                int column = (int)Math.Round(j * (layout.CountPerRow - 1.0) / Math.Max(1, columns - 1));
                for (int row = 0; row < 2; row++)
                {
                    int i = 2 * column + row;
                    var point = layout.Position(i);
                    var dot = new Ellipse
                    {
                        Width = radius * 2, Height = radius * 2,
                        Fill = layout.Occupied.Contains(i) ? Brushes.SlateGray :
                            point.Kind == WallPointLayout.PointKind.Frame ? Brushes.DarkOrange :
                            point.Kind == WallPointLayout.PointKind.Junction ? Brushes.RoyalBlue : Brushes.Teal
                    };
                    Canvas.SetLeft(dot, 5 + w * point.Along / _length - radius);
                    Canvas.SetTop(dot, 5 + h * point.Across / _width - radius);
                    Diagram.Children.Add(dot);
                }
            }
            foreach (var point in layout.Extra)
            {
                var dot = new Ellipse { Width = radius * 2, Height = radius * 2, Fill = Brushes.Teal };
                Canvas.SetLeft(dot, 5 + w * point.Along / _length - radius);
                Canvas.SetTop(dot, 5 + h * point.Across / _width - radius);
                Diagram.Children.Add(dot);
            }
        }

        internal string CalculateSlab(bool staples, List<Point> outline, double minLength,
            List<SlabBarLayout.Bar> existing, SlabBarLayout.Bar sample, out SlabBarLayout layout)
        {
            if (!staples)
                return SlabBarLayout.Calculate(outline, Read(EdgeOffset), minLength, existing, out layout);
            return SlabBarLayout.CalculateStaples(outline, Read(StapleOffset), Read(StapleTrim),
                minLength, existing, sample, SlabBarLayout.ReferenceSide(outline, sample),
                SkipSide.IsChecked == true, FlipStaples.IsChecked == true, out layout);
        }

        internal void ClearSlabPreview(bool staples)
        {
            if (staples)
            {
                _stapleOutline = null;
                StapleNames.Visibility = StaplePreview.Visibility = Visibility.Collapsed;
                StapleSummary.Text = StapleHint.Text = "";
                StapleStep.Text = "—";
            }
            else
            {
                _outline = null;
                SlabNames.Visibility = SlabPreview.Visibility = Visibility.Collapsed;
                LineSummary.Text = LineHint.Text = "";
            }
        }

        internal void SetSlabStatus(bool staples, string message) =>
            (staples ? StapleStatus : LineStatus).Text = message;

        private readonly Dictionary<WallScheme.Kind,string> _schemeSamples = new Dictionary<WallScheme.Kind,string>();

        private WallReleases _releases;

        private void ResetReleaseSource()
        {
            if(_releases==null)return;
            _releases=null;
            SourceDescription.Text="Источник изменён. Нажмите «Загрузить выпуски из плана».";
        }

        private void ListReleasePlans(object sender,RoutedEventArgs e)
        {
            _session.Run(ui=>WallReleases.Plans(ui),plans=>
            {
                var selected=(SourcePlans.SelectedItem as WallReleases.Plan)?.Id;
                var previous=_releases;
                SourcePlans.ItemsSource=plans;
                SourcePlans.SelectedItem=plans.FirstOrDefault(p=>p.Id==selected)??plans.FirstOrDefault();
                if(previous!=null && (SourcePlans.SelectedItem as WallReleases.Plan)?.Id==selected)
                { _releases=previous;SourceDescription.Text=previous.Description; }
                SourcePlans.IsDropDownOpen=plans.Count>0;
            },SetBusy,message=>AutoReport.Text=message);
        }

        private void LoadReleases(object sender,RoutedEventArgs e)
        {
            bool current=(string)((Button)sender).Tag=="Current";
            var plan=current?null:(SourcePlans.SelectedItem as WallReleases.Plan)?.Id;
            bool selected=SelectedOnly.IsChecked==true;
            _session.Run(ui=>WallReleases.Load(ui,plan,current?ui.Selection.GetElementIds().Count>0:selected),data=>
            {

                if(current){SourcePlans.SelectedIndex=-1;SelectedOnly.IsChecked=data.IsSelection;}
                _releases=data;
                SelectWallStraight(false);
                ReleasePanel.IsExpanded=true;
                AutoBars.IsChecked=UseReleases.IsChecked=true;
                SourceDescription.Text=data.Description;
                AutoReport.Text="Откройте разрез, выберите прямую и выделите стену. «Проверить» покажет оси от левого края. Вертикальный шаг берётся из плана.";
            },SetBusy,message=>
            {
                _releases=null;
                SourceDescription.Text="Выпуски не загружены.";
                PointStatus.Text=AutoReport.Text=message;
            });
        }

        private void SchemePick(object sender, RoutedEventArgs e)
        {
            var role=(WallScheme.Kind)Enum.Parse(typeof(WallScheme.Kind),(string)((Button)sender).Tag);
            _session.Run(ui=>WallSchemePlacement.Pick(ui,role), result=>
            {
                if(result.Id==null)return;
                _schemeSamples[role]=result.Id;
                var label=(TextBlock)FindName("Sample"+role);
                label.ToolTip=label.Text=result.Label;
                if(role==WallScheme.Kind.Bar)
                    AutoLap.Text=result.Lap>0 ? result.Lap.ToString("0.###",CultureInfo.CurrentCulture) : "";
                if(!string.IsNullOrWhiteSpace(result.Mark))
                {
                    if(role==WallScheme.Kind.Side)AutoSideMark.Text=result.Mark;
                    if(role==WallScheme.Kind.Cap)AutoCapMark.Text=result.Mark;
                    if(role==WallScheme.Kind.Bend)BendMark.Text=result.Mark;
                }
                AutoReport.Text=result.Label;
            }, SetBusy, text=>AutoReport.Text=text);
        }

        private void SchemeClick(object sender, RoutedEventArgs e)
        {
            bool preview=(string)((Button)sender).Tag=="Check";
            int.TryParse(AutoRows.Text,out int rows);
            var s=new WallScheme.Settings
            {
                UseReleases=UseReleases.IsChecked==true, Background=AutoBackground.IsChecked==true, Bends=AutoBends.IsChecked==true, Tags=AutoTags.IsChecked==true, Stagger=AutoStagger.IsChecked==true,
                BendStep=Read(BendStep), BendMark=BendMark.Text.Trim(), BendRise=Read(BendRise), BackgroundStep=Read(BackgroundStep),
                Bars=AutoBars.IsChecked==true, Fields=AutoFields.IsChecked==true, Staples=AutoStaples.IsChecked==true,
                Continue=AutoContinue.IsChecked==true, Doors=AutoDoors.IsChecked==true, Holes=AutoHoles.IsChecked==true,
                Ends=AutoEnds.IsChecked==true, Step=Read(AutoPitch),
                StartClear=Read(AutoStartClear), EndClear=Read(AutoEndClear), Overhang=Read(AutoOverhang), TopExtra=Read(AutoTopExtra),
                SideExtra=Read(AutoSideExtra), CapExtra=Read(AutoCapExtra), Limit=Read(AutoLimit), Lap=Read(AutoLap),
                Edge=Read(AutoEdge), Dense=AutoBars.IsChecked==true?Read(AutoDense):0, Rows=rows,
                Extension=Read(AutoExtension), SideMark=AutoSideMark.Text.Trim(), CapMark=AutoCapMark.Text.Trim(),
                PairStaples=AutoPairStaples.IsChecked==true, SkipBelow=Read(AutoSkipGap), PairBelow=Read(AutoPairGap),
                PairSideMark=AutoPairSideMark.Text.Trim(), PairCapMark=AutoPairCapMark.Text.Trim(),
                SideStep=Read(AutoSideStep), CapStep=Read(AutoCapStep), EndStep=Read(AutoEndStep)
            };
            AutoReport.Text="Проверяю контуры стен и образцы…";
            _session.Run(ui=>WallSchemePlacement.Run(ui.Document,ui.ActiveView,
                ui.Selection.GetElementIds().Select(ui.Document.GetElement).ToList(),s,_schemeSamples,preview,IgnoresWall,_releases),
                text=>AutoReport.Text=text,SetBusy,text=>AutoReport.Text=text);
        }

        internal string StraightSampleId { get; private set; }

        private void PickStraight_Click(object sender, RoutedEventArgs e)
        {
            _session.Run<(string Id, string Label)>(WallStraightPlacement.Pick, sample =>
            {
                if (sample.Id == null) return;
                StraightSampleId = sample.Id;
                StraightSource.ToolTip = StraightSource.Text = sample.Label;
                ResetStraight.Visibility = Visibility.Visible;
                StraightStatus.Text = "Выделите стены на боковом виде и нажмите «Выполнить».";
                StraightIssues.Visibility = Visibility.Collapsed;
            }, SetBusy, message => StraightStatus.Text = message);
        }

        private void ResetStraight_Click(object sender, RoutedEventArgs e)
        {
            StraightSampleId = null;
            StraightSource.ToolTip = null;
            StraightSource.Text = "Прямая из выделения";
            ResetStraight.Visibility = StraightIssues.Visibility = Visibility.Collapsed;
            StraightStatus.Text = "Выделите стены и одну вертикальную прямую.";
        }

        internal void SetStraightNotes(List<string> notes)
        {
            StraightNotes.Text = string.Join(Environment.NewLine, notes);
            StraightIssues.Visibility = notes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            StraightIssues.Header = $"Проверить стены по ID · замечаний {notes.Count}";
        }

        private void ExecuteStraight_Click(object sender, RoutedEventArgs e)
        {
            if (!WallTab.IsSelected || !WallStraightTab.IsSelected) return;
            StraightStatus.Text = "Проверяю стены, примыкания и прямые…";
            _session.Run(uiDoc => WallStraightPlacement.Execute(uiDoc, this),
                message => StraightStatus.Text = message, SetBusy, message => StraightStatus.Text = message);
        }

        private void ExecuteStraightDimensions_Click(object sender, RoutedEventArgs e)
        {
            if (!WallTab.IsSelected || !StraightDimensionsTab.IsSelected) return;
            double offset = Read(StraightDimOffset);
            if (!(offset > 0) || double.IsInfinity(offset))
            {
                StraightDimStatus.Text = "Задайте положительный отступ на листе в миллиметрах.";
                return;
            }
            bool above = StraightDimAbove.IsChecked == true;
            bool combine = StraightDimCombine.IsChecked == true;
            bool axes = StraightDimAxes.IsChecked == true;
            StraightDimStatus.Text = "Проверяю выделение…";
            _session.Run(uiDoc => PointDimensionPlacement.ExecuteLines(uiDoc, above, offset, combine, axes),
                message => StraightDimStatus.Text = message, SetBusy, message => StraightDimStatus.Text = message);
        }

        private void ExecuteSlabs_Click(object sender, RoutedEventArgs e)
        {
            if (!StraightTab.IsSelected) return;
            bool staples = StapleTab.IsSelected;
            SetSlabStatus(staples, "Проверяю выделение на плане…");
            void Report(string message) => SetSlabStatus(staples, message);
            _session.Run(uiDoc => ReinforcementDrawingCommand.ExecuteSlabs(uiDoc, this, staples),
                Report, SetBusy, Report);
        }
    }
}
