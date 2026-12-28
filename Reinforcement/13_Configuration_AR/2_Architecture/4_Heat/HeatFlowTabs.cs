using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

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
                Select(row, "Положение обогревателя", new[] { "У наружной стены", "По центру", "У внутренней стены" },
                    p.HeaterPosition, v => p.HeaterPosition = v, 179);
                Select(row, "Окно на срезе", new[] { p.HeaterPosition == 0 ? "Над радиатором" : "В наружной стене", "Вне среза" },
                    p.WindowOffSection ? 1 : 0, v => p.WindowOffSection = v == 1, 161);
                if (!p.WindowOffSection)
                {
                    Num(row, "Подоконник, м", p.SillHeight, v => p.SillHeight = v, 0, 10, 114);
                    Num(row, "Высота окна, м", p.GlassHeight, v => p.GlassHeight = v, .05, 10, 116);
                    Num(row, "Доп. потери окна, %", p.ExtraWindowLoss, v => p.ExtraWindowLoss = v, 0, 200, 146);
                }
                Num(row, "Время, мин", p.FlowMinutes, v => p.FlowMinutes = (int)v, 1, 30, 93, true);
                var button = new Button { Content = "К отоплению →", VerticalAlignment = System.Windows.VerticalAlignment.Bottom };
                button.Click += (s, e) => ((RadioButton)Tabs.Children[3]).IsChecked = true;
                row.Children.Add(button);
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
                Balance balance = hive ? null : Physics.Room(p, Physics.Calculate(p, false), Physics.Calculate(p, true), Physics.Window(p));
                await Task.Delay(160, cancel.Token).ConfigureAwait(false);
                var field = await Task.Run(() => hive ? HiveModel.Solve(p, cancel.Token) :
                    RoomConvection.Solve(p, balance, cancel.Token), cancel.Token);
                if (!cancel.IsCancellationRequested)
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (!cancel.IsCancellationRequested) DisplayFlow(field, p, hive);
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

        private void DisplayFlow(FlowField field, HeatProject p, bool hive)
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
                string title = $"Конвекция · {p.FlowMinutes} мин · от {field.T.Min():0.00} до {field.T.Max():0.00} °C";
                _flowText = title + $"\nСредняя {field.T.Average():0.00} °C · улица {p.Outside} °C";
            }
            var cursor = Text("Наведите курсор на срез, чтобы увидеть температуру и компоненты скорости.", 13, Muted);
            Results.Children.Add(new FlowView(field, hive, p, text => cursor.Text = text));
            Results.Children.Add(cursor);
            Line(field.Details);
            Status.Text = hive ? "Модель зимовки · симметричное гнездо, шесть срезов. Стрелки показывают направление потока." :
                "Условный срез. Площадь окон задаётся в комнате. Вне среза их потери распределены по стене. Добавка действует только в этом расчёте.";
            if (!field.Converged)
            {
                Status.Foreground = Warn;
                Status.Text = "Расчёт не достиг допуска. Значения ориентировочные. " + Status.Text;
            }
            _flowText += "\n" + field.Details + "\n" + Status.Text;
        }
    }
}
