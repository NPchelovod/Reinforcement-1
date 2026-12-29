using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Reinforcement.Heat
{
    public partial class HeatWindow
    {
        private CancellationTokenSource _flowCancel;
        private string _flowText;

        private void FlowInputs()
        {
            var p = _p;
            if (_tab == 5)
            {
                SectionTitle(Inputs, "Зимовка  ·  температура в центре клуба +21 °C");
                var row = Group(Inputs);
                Select(row, "Масса пчёл, кг", new[] { "1", "1,5", "2", "2,5", "3" }, p.BeeMass, v => p.BeeMass = v, 130);
                Num(row, "Улица, °C", p.HiveOutside, v => p.HiveOutside = v, -50, 15, 115);
                Num(row, "Влажность, %", p.HiveHumidity, v => p.HiveHumidity = v, 0, 100, 120);
                Num(row, "Утепление спереди, мм", p.FrontInsulation, v => p.FrontInsulation = v, 0, 400, 175);
                Num(row, "Сзади, мм", p.BackInsulation, v => p.BackInsulation = v, 0, 400, 115);
                Select(row, "Дно", new[] { "Закрыто", "Sd = 0,30 м" }, p.OpenFloor ? 1 : 0, v => p.OpenFloor = v == 1, 145);
                row = Group(Inputs);
                Num(row, "Нижний леток, мм", p.LowerEntrance, v => p.LowerEntrance = (int)v, 0, 450, 148, true);
                Num(row, "Верхний, мм", p.UpperEntrance, v => p.UpperEntrance = (int)v, 0, 450, 125, true);
                Num(row, "Перепад, Па", p.HivePressure, v => p.HivePressure = v, -10, 10, 114);
                Num(row, "Обмен, м/с", p.HiveExchange, v => p.HiveExchange = v, 0, .2, 115);
                Num(row, "Множитель влаги", p.HiveWater, v => p.HiveWater = v, .1, 3, 148);
                Select(row, "Срез от боковой стенки", new[] { "1 · у стенки", "2", "3", "4", "5", "6 · у центра" },
                    p.HiveSlice, v => p.HiveSlice = v, 180);
            }
            else
            {
                SectionTitle(Inputs, "Вертикальный срез   ·   " + (p.UseImportedRoom ? p.ImportedRoom?.Name : "Комната вручную"));
                var row = Group(Inputs);
                if (p.UseImportedRoom)
                    Num(row, "Длина среза, м (0 = из Revit)", p.ImportedSectionLength, v => p.ImportedSectionLength = v, 0, 30, 196);
                else
                {
                    Num(row, "Длина по X, м", p.Length, v => p.Length = v, .1, 1000, 112);
                    Num(row, "Глубина, м", p.Width, v => p.Width = v, .1, 1000, 101);
                    Num(row, "Высота, м", p.Height, v => p.Height = v, .1, 100, 93);
                }
                Select(row, "Режим", new[] { "По времени", "Стационарный" },
                    p.FlowSteady ? 1 : 0, v => p.FlowSteady = v == 1, 140);
                if (!p.FlowSteady)
                {
                    var minutes = Number("Время, мин", p.FlowMinutes, v => p.FlowMinutes = (int)v, 1, 360, true);
                    Field(row, "Время, мин", minutes, 94);
                    foreach (int hour in new[] { 1, 2 })
                    {
                        var preset = new Button { Content = hour + " ч", VerticalAlignment = System.Windows.VerticalAlignment.Bottom };
                        preset.Click += (s, e) => minutes.Text = (hour * 60).ToString();
                        row.Children.Add(preset);
                    }
                }
                Select(row, "Старт воздуха", new[] { "Как внутри", "Задать °C" },
                    p.CustomFlowStart ? 1 : 0, v => p.CustomFlowStart = v == 1, 116);
                if (p.CustomFlowStart)
                    Num(row, "Старт, °C", p.FlowStart, v => p.FlowStart = v, -40, 60, 85);
                Select(row, "Теплоотдача на срезе", new[] { "Авто по потерям", "Полная мощность" },
                    p.FlowFullPower ? 1 : 0, v => p.FlowFullPower = v == 1, 171);
                var button = new Button { Content = "К отоплению →", VerticalAlignment = System.Windows.VerticalAlignment.Bottom };
                button.Click += (s, e) => ((RadioButton)Tabs.Children[3]).IsChecked = true;
                row = Group(Inputs);
                Select(row, "Окна на срезе", new[] { "Слева", "Справа", "С обеих сторон", "Вне среза" },
                    p.WindowOffSection ? 3 : (int)p.FlowWindows, v =>
                    {
                        p.WindowOffSection = v == 3;
                        if (!p.WindowOffSection) p.FlowWindows = (WindowSide)v;
                    }, 150);
                if (!p.UseImportedRoom)
                    Num(row, "Все окна, м²", p.WindowArea, v => p.WindowArea = v, 0, 100000, 106);
                if (!p.WindowOffSection)
                {
                    Num(row, "Подоконник, м", p.SillHeight, v => p.SillHeight = v, 0, 10, 114);
                    Num(row, "Высота окна, м", p.GlassHeight, v => p.GlassHeight = v, .05, 10, 116);
                    Num(row, "Доп. потери окна, %", p.ExtraWindowLoss, v => p.ExtraWindowLoss = v, 0, 200, 146);
                }
                if (!p.UseImportedRoom)
                {
                    Num(row, "Наружных стен по X", p.LongWalls, v => p.LongWalls = (int)v, 0, 2, 148, true);
                    Num(row, "По глубине", p.ShortWalls, v => p.ShortWalls = (int)v, 0, 2, 100, true);
                }
                row.Children.Add(button);
                HeatingInputs();
            }
        }

        private async void CalculateFlow()
        {
            bool hive = _tab == 5;
            var p = _p.FlowSnapshot();
            var cancel = _flowCancel = new CancellationTokenSource();
            Status.Text = "Расчёт температур и потоков…";
            try
            {
                // Баланс считывает редактируемые списки. В рабочий поток передаём только снимок.
                Balance balance = null;
                if (!hive)
                {
                    var wall = Physics.Calculate(p, false);
                    var slab = Physics.Calculate(p, true);
                    var glass = Physics.Window(p);
                    balance = Physics.Room(p, wall, slab, glass);
                }
                await Task.Delay(160, cancel.Token).ConfigureAwait(false);
                var field = await Task.Run(() => hive ? HiveModel.Solve(p, cancel.Token) :
                    RoomConvection.Solve(p, balance, cancel.Token, minute =>
                    {
                        if (p.FlowMinutes >= 30 && minute % 5 == 0 && !cancel.IsCancellationRequested)
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (!cancel.IsCancellationRequested) Status.Text = $"Рассчитано {minute} из {p.FlowMinutes} мин…";
                            }));
                    }), cancel.Token);
                if (!cancel.IsCancellationRequested)
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (!cancel.IsCancellationRequested) DisplayFlow(field, p, hive, hive ? null : FlowConclusion.Evaluate(p, balance, field));
                    });
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (cancel.IsCancellationRequested) return;
                    Status.Text = error.Message;
                    Status.Foreground = Warn;
                    Line(error.Message, true);
                });
            }
            finally
            {
                if (!Dispatcher.HasShutdownStarted)
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_flowCancel == cancel) _flowCancel = null;
                        cancel.Dispose();
                    }));
                else cancel.Dispose();
            }
        }

        private void DisplayFlow(FlowField field, HeatProject p, bool hive, FlowConclusion conclusion)
        {
            if (field.T.Any(v => double.IsNaN(v) || double.IsInfinity(v)))
                throw new ArgumentException("Не удалось получить устойчивое решение. Проверьте исходные данные.");
            if (hive)
            {
                Metric("Мощность клуба", $"{field.Power:0.00} Вт");
                Metric("Обмен воздуха", $"{field.Air:0.000} м³/ч");
                Metric("Влага", $"{field.Water:0.00} г/сут");
                Metric("Конденсат", $"{field.Condensate:0.00} г/сут");
                string title = $"Зимовка · {1 + p.BeeMass * .5} кг · улица {p.HiveOutside} °C / {p.HiveHumidity} % · летки {p.LowerEntrance} / {p.UpperEntrance} мм · срез {p.HiveSlice + 1}";
                _flowText = title + $"\nУтепление {p.FrontInsulation} / {p.BackInsulation} мм · дно {(p.OpenFloor ? "Sd 0,30 м" : "закрыто")} · перепад {p.HivePressure} Па · обмен {p.HiveExchange} м/с · множитель влаги {p.HiveWater}\n" +
                    $"Мощность {field.Power:0.00} Вт · воздух {field.Air:0.000} м³/ч · вода {field.Water:0.00} г/сут · конденсат {field.Condensate:0.00} г/сут";
            }
            else
            {
                Metric("Минимум", $"{field.T.Min():0.00} °C");
                Metric("Средняя", $"{field.T.Average():0.00} °C");
                Metric("Максимум", $"{field.T.Max():0.00} °C");
                Metric("Обогрев", $"{field.Power:0} Вт");
                string time = p.FlowSteady ? "стационарный режим" : $"{p.FlowMinutes} мин";
                string title = $"Конвекция · {time} · от {field.T.Min():0.00} до {field.T.Max():0.00} °C";
                _flowText = title + $"\nСредняя {field.T.Average():0.00} °C · улица {p.Outside} °C";
                var color = conclusion.Condensation ? Warn : conclusion.Damp ? System.Windows.Media.Brushes.DarkGoldenrod : Teal;
                var lines = new StackPanel();
                lines.Children.Add(Text(conclusion.Title, 15, color, true));
                lines.Children.Add(Text(conclusion.Detail, 13, conclusion.Shortfall ? Warn : Muted));
                Results.Children.Add(new Border
                {
                    BorderBrush = color, BorderThickness = new System.Windows.Thickness(4, 0, 0, 0),
                    Padding = new System.Windows.Thickness(8, 0, 0, 0), Margin = new System.Windows.Thickness(2, 0, 0, 9),
                    Child = lines
                });
                _flowText += "\n" + conclusion.Title + "\n" + conclusion.Detail;
            }
            var cursor = Text(hive ? "Наведите курсор на срез, чтобы увидеть температуру и компоненты скорости." :
                "Наведите курсор на стекло или стену для проверки температуры и влажности поверхности, на воздух — для просмотра скорости.", 13, Muted);
            Results.Children.Add(new FlowView(field, hive, p, text => cursor.Text = text));
            Results.Children.Add(cursor);
            Line(field.Details);
            if (!hive && !p.FlowSteady)
            {
                const string columns = "Мин\tВоздух ср.\tСтена слева\tСтекло слева\tСтекло справа\tСтена справа";
                var table = new UniformGrid { Columns = 6 };
                foreach (var name in columns.Split('\t')) table.Children.Add(Text(name, 12, Muted, true));
                foreach (var record in field.History)
                    foreach (var value in record.Split('\t')) table.Children.Add(Text(value, 13));
                SectionTitle(Results, "Температуры по времени · воздух и минимумы поверхностей, °C");
                Results.Children.Add(table);
                _flowText += "\n" + columns + "\n" + string.Join("\n", field.History);
            }
            Status.Text = hive ? "Модель зимовки · симметричное гнездо, шесть срезов. Стрелки показывают направление потока." :
                "Условный срез. Влажность задана на старте, точка росы постоянна. Отметки на границах показывают участки риска, кружок — самый холодный из них.";
            if (!field.Converged)
            {
                Status.Foreground = Warn;
                Status.Text = "Расчёт не достиг допуска. Значения ориентировочные. " + Status.Text;
            }
            _flowText += "\n" + field.Details + "\n" + Status.Text;
        }
    }
}
