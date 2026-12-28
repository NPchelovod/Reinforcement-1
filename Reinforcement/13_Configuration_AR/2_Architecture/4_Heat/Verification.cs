using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Serialization;

namespace Reinforcement.Heat
{
    internal static class Verification
    {
        private static int _checks;

        private static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
            _checks++;
        }

        private static void Near(double actual, double expected, string label, double tolerance = 1e-7)
        {
            Check(Math.Abs(actual - expected) < tolerance, label + " · " + actual);
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                TestPhysics();
                TestEnvelope();
                TestFlows();
                TestWindow();
                Console.WriteLine($"OK · {_checks} checks");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }

        private static void TestPhysics()
        {
            var p = HeatProject.Example();
            var wall = Physics.Calculate(p, false);
            Near(wall.R, 1 / 8.7 + .03 / .93 + .18 / 2.04 + .15 / .042 + 1.0 / 23, "R");
            Near(wall.Target, 3.15, "wall target");
            Near(wall.Ends.Last().Temperature, p.Outside + wall.Flux / 23, "exterior surface");
            Near(wall.Ends.Last().RH, 80 * Physics.Saturation(-20) / Physics.Saturation(wall.Ends.Last().Temperature), "vapour");
            Near(Physics.Dew(Physics.Saturation(20) * .5), 9.27, "dew", .05);
            foreach (var t in new[] { -40, -1, 0, 20, 45 }) Near(Physics.Dew(Physics.Saturation(t)), t, "inverse");
            p.Wall.Reverse();
            var flipped = Physics.Calculate(p, false);
            Near(flipped.R, wall.R, "reverse");
            Check(flipped.RiskLayers.Count > 0, "interstitial condensation");
            p.Wall.Reverse();
            var floor = Physics.Calculate(p, true);
            Near(floor.AlphaOut, 6, "basement");
            Near(floor.Target, 4.15, "floor target");
            Near(floor.Flux, 17 / floor.R, "adjacent");
            p.Boundary = Boundary.Roof;
            Near(Physics.Calculate(p, true).Target, 4.7, "roof target");
            p.Boundary = Boundary.Above;
            p.Adjacent = p.Inside;
            Near(Physics.Calculate(p, true).Flux, 0, "equal temperature");
            p = HeatProject.Example();
            p.Chambers = 0;
            Near(Physics.Window(p).Ug, 1 / (.125 + .004 + 1.0 / 23), "single glazing");
            p.Chambers = 1;
            p.Gas = 0;
            p.LowE = false;
            double regular = Physics.Window(p).Ug;
            Check(regular > 2.4 && regular < 3.4, "air gap");
            p.LowE = true;
            Check(Physics.Window(p).Ug < regular, "coating");
            p.WindowOverride = 1.4;
            var g = Physics.Window(p);
            Near(g.Uw, 1.4, "passport");
            p.UseSlab = true;
            var b = Physics.Room(p, wall, floor, g);
            Near(b.NetWall, 11, "window deducted once");
            Near(b.Windows, 3 * 1.4 * 42, "windows");
            Near(b.Air, 388.08, "ventilation");
            Near(b.Slab, 20 * 17 / floor.R, "floor");
            Near(b.Design, b.Required * 1.15, "reserve");
            p.HeaterCount = 0;
            Near(Physics.Room(p, wall, floor, g).Energy, 0, "no heat");
            p.WindowArea = 16;
            bool rejected = false;
            try { Physics.Room(p, wall, floor, g); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "invalid window area");
            Near(Physics.Airborne(450, 1), 55.17, "airborne", .02);
            Near(Physics.BareImpact(450).Value, 76, "table 19");
            Near(Physics.BareImpact(600).Value, 73, "upper edge");
            Check(!Physics.BareImpact(650).HasValue, "no extrapolation");
            p.ImpactReduction = 18;
            Near(new Acoustics(p).Ln.Value, 58, "floor finish");
            p.TestedLn = 54;
            Near(new Acoustics(p).Ln.Value, 54, "tested assembly");
            var xml = new XmlSerializer(typeof(HeatProject));
            using (var stream = new MemoryStream())
            {
                xml.Serialize(stream, p);
                stream.Position = 0;
                var parsed = (HeatProject)xml.Deserialize(stream);
                Near(Physics.Calculate(parsed, false).R, wall.R, "XML");
                Near(parsed.TestedLn, 54, "XML acoustic");
            }
        }

        internal static RoomEnvelope ExampleRoom()
        {
            var east = new RoomFace { Label = "Стена #257 · Железобетон с утеплением", Area = 14, U = .25,
                Kind = SurfaceKind.Wall, Exposure = AdjacentSpace.Outside, Source = "Наружный тип · U по слоям Revit" };
            east.Openings.Add(new RoomPiece { Label = "Окно #910 · 1,5 × 2", Kind = SurfaceKind.Glazing, Area = 3, U = 1.1, Source = "U типа Revit" });
            east.Openings.Add(new RoomPiece { Label = "Дверь #911 · 1 × 2", Kind = SurfaceKind.Door, Area = 2, Source = "Принято U = 2" });
            var north = new RoomFace { Label = "Стена #259 · Кирпич", Area = 10, U = .4, Kind = SurfaceKind.Wall,
                Exposure = AdjacentSpace.Outside, Source = "Наружный тип · U по слоям Revit" };
            north.Openings.Add(new RoomPiece { Label = "Окно #912 · 1 × 2", Kind = SurfaceKind.Glazing, Area = 2, Source = "Uw из вкладки" });
            return new RoomEnvelope
            {
                Name = "Помещение 3-36 · Кухня-столовая", Area = 18, Volume = 50.4, Length = 5, Width = 4, Perimeter = 18,
                Faces = { east, north,
                    new RoomFace { Label = "Стена #265", Kind = SurfaceKind.Wall, Area = 11, U = 2, Source = "Рядом спальня" },
                    new RoomFace { Label = "Пол #315", Kind = SurfaceKind.Floor, Area = 18, U = .3,
                        Exposure = AdjacentSpace.Custom, Temperature = 5, Source = "Рядом подвал" },
                    new RoomFace { Label = "Потолок #422", Kind = SurfaceKind.Ceiling, Area = 18, U = .2,
                        Exposure = AdjacentSpace.Outside, Source = "Покрытие" } }
            };
        }

        private static void TestEnvelope()
        {
            var p = HeatProject.Example();
            p.ImportedRoom = ExampleRoom();
            p.ImportedRoom.Validate();
            p.UseImportedRoom = true;
            p.UseSlab = true;
            p.WindowOverride = 1.5;
            Func<Balance> balance = () => Physics.Room(p, Physics.Calculate(p, false), Physics.Calculate(p, true), Physics.Window(p));
            var b = balance();
            Near(b.Area, 18, "true area");
            Near(b.Volume, 50.4, "true volume");
            Near(b.Air, .33 * 50.4 * .5 * 42, "room volume for ventilation");
            Near(b.NetWall, 17, "opaque area without doors and windows");
            Near(b.Wall, (9 * .25 + 8 * .4) * 42, "two U values");
            Near(b.WindowArea, 5, "glazing area");
            Near(b.Windows, (3 * 1.1 + 2 * 1.5) * 42, "U and fallback Uw");
            Near(b.Doors, 4 * 42, "door");
            Near(b.Floor, 18 * .3 * 17, "basement");
            Near(b.Ceiling, 18 * .2 * 42, "roof");
            Near(b.Required, b.Parts.Sum(x => x.Watts) + b.Air, "sum of parts");
            Near(b.Design, b.Required * 1.15, "power with reserve");
            p.Outside = 0;
            Near(balance().Floor, b.Floor, "adjacent independent of weather");
            Near(balance().Windows, (3 * 1.1 + 2 * 1.5) * 22, "weather on window");
            p.ImportedRoom.Faces[0].Exposure = AdjacentSpace.Heated;
            Near(balance().Doors, 0, "opening follows host");
            Near(balance().WindowArea, 2, "exclude internal glazing");
            var serializer = new XmlSerializer(typeof(HeatProject));
            using (var stream = new MemoryStream())
            {
                serializer.Serialize(stream, p);
                stream.Position = 0;
                p = (HeatProject)serializer.Deserialize(stream);
                p.ImportedRoom.Validate();
                Near(balance().NetWall, 8, "offline XML round trip");
            }
            p.ImportedRoom.Faces[1].Area = 1;
            bool rejected = false;
            try { balance(); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "openings exceed host area");
            p.UseImportedRoom = false;
            Near(balance().Area, 20, "manual still available");
            Near(balance().WindowArea, 3, "manual window retained");
        }

        private static void TestFlows()
        {
            var p = HeatProject.Example();
            var token = System.Threading.CancellationToken.None;
            void Hive(double watts, double closed, double permeable)
            {
                p.OpenFloor = false;
                var a = HiveModel.Solve(p, token);
                p.OpenFloor = true;
                var b = HiveModel.Solve(p, token);
                Near(a.Power, watts, "winter power", 1e-6);
                Near(a.Condensate, closed, "winter closed floor", 1e-5);
                Near(b.Condensate, permeable, "winter open floor", 1e-5);
                Check(a.Converged && b.Converged, "winter balances");
            }
            // Контрольные строки из исходной модели зимовки, основной режим.
            Hive(4.146852604, 9.128150653, 7.550621026);
            p.UpperEntrance = 0;
            Hive(3.976826622, 10.41961836, 8.497795171);
            p.BeeMass = 4;
            p.HiveOutside = 5;
            p.FrontInsulation = 70;
            p.BackInsulation = 130;
            p.LowerEntrance = 20;
            p.UpperEntrance = 5;
            Hive(2.296748014, 2.823914759, 1.430338448);
            FlowField Room() => RoomConvection.Solve(p,
                Physics.Room(p, Physics.Calculate(p, false), Physics.Calculate(p, true), Physics.Window(p)), token);
            var flow = Room();
            Check(flow.Converged && flow.V.Any(v => v > 0) && flow.V.Any(v => v < 0), "circulation");
            Check(flow.HasWindow && flow.Sill == .85, "opening above radiator");
            p.ExtraWindowLoss = 50;
            var cold = Room();
            Near(cold.WindowLoad, flow.WindowLoad * 1.5, "cooling scenario");
            Check(cold.T.Average() < flow.T.Average(), "window cools room");
            p.WindowOffSection = true;
            var off = Room();
            Near(off.WindowLoad, flow.WindowLoad, "no double counting");
            Check(!off.HasWindow, "off section");
            p.WindowOffSection = false;
            p.SillHeight = 2;
            bool rejected = false;
            try { Room(); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "head above ceiling");
            p.SillHeight = .85;
            p.WindowArea = 0;
            Check(!Room().HasWindow, "no glazing");
            p.WindowArea = 3;
            p.Outside = p.Inside;
            var still = Room();
            Check(still.T.All(v => Math.Abs(v - p.Inside) < 1e-6) && still.V.All(v => Math.Abs(v) < 1e-6), "equilibrium");
            p.UseImportedRoom = true;
            p.ImportedRoom = ExampleRoom();
            Check(Room().T.All(v => !double.IsNaN(v)), "imported room section");
        }

        private static void TestWindow()
        {
            var app = new Application();
            var window = new HeatWindow();
            var content = (FrameworkElement)window.Content;
            var tabs = (StackPanel)window.FindName("Tabs");
            var summary = (Panel)window.FindName("Summary");
            var climate = (Panel)window.FindName("Climate");
            var temperature = (TextBox)((Panel)climate.Children[0]).Children[1];
            temperature.Text = "-";
            Check(summary.Children.Count == 0, "invalid clears results");
            temperature.Text = "21,5";
            Check(summary.Children.Count == 4, "decimal comma");
            for (int i = 0; i < tabs.Children.Count; i++)
            {
                ((RadioButton)tabs.Children[i]).IsChecked = true;
                if (i >= 5)
                {
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                    int ticks = 0;
                    timer.Tick += (s, e) => { if (summary.Children.Count == 4 || ++ticks >= 200) frame.Continue = false; };
                    timer.Start();
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                    timer.Stop();
                    Check(((Panel)window.FindName("Results")).Children.OfType<FlowView>().Any(), "flow chart " + i);
                }
                var size = new Size(930, 620);
                content.Measure(size);
                content.Arrange(new Rect(size));
                content.UpdateLayout();
                Check(summary.Children.Count == 4, "tab " + i);
            }
            ((RadioButton)tabs.Children[3]).IsChecked = true;
            window.LoadRoom(ExampleRoom());
            content.Measure(new Size(930, 620));
            content.Arrange(new Rect(0, 0, 930, 620));
            content.UpdateLayout();
            Check(summary.Children.Count == 4, "offline room editor");
            var inputs = (StackPanel)window.FindName("Inputs");
            var toggle = (Button)((DockPanel)inputs.Children[0]).Children[0];
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(summary.Children.Count == 4, "manual after import");
            window.Close();
            app.Shutdown();
        }
    }
}
