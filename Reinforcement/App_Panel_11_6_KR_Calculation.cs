using Autodesk.Revit.UI;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Reinforcement
{
    public static class App_Panel_11_6_KR_Calculation
    {
        public static void KR_Calculation(RibbonPanel panel, string tabName)
        {
            var menu = App_Helper_Button.CreatePulldownButton(panel, "ES_KR_Calculation", "Калькулятор", null);
            if (menu == null) return;

            menu.Image = Icon(Glyph.Calculator, 16);
            menu.LargeImage = Icon(Glyph.Calculator, 32);
            menu.ToolTip = "Подбор пилонов Дж, расчёт армирования, осадки, расхода стали, объёмов и длин.";

            AddButton<ReinforcementCalculationCommand>(menu, "АрмированиеРасчет", "Расчёт армирования", Glyph.Mesh,
                "Предварительный подбор арматуры плиты, стены или свайного ростверка.",
                "Выделите конструкцию перед запуском, чтобы открыть нужную вкладку. " +
                "Соседние плиты можно рассчитать совместно с опиранием на стены и колонны. " +
                "Учитываются проёмы и пересекающие конструкцию кубики. " +
                "Доступны карты требуемой арматуры и дефицита, перемещения и экспорт результатов по элементам сетки в CSV.");

            AddButton<VariatorCommand>(menu, "EC_BIM_Variator", "Вариатор", Glyph.Pylons,
                "Подбор пилонов Дж и сравнение вариантов опирания плиты.",
                "Выберите плиту и источник стен АР. Вариатор ищет положения Дж вдоль кирпичных стен 250 мм. " +
                "Сравните варианты на плане или в HTML, проверьте дом в 3D и передайте выбранную схему в расчёт армирования.");

            AddButton<HouseVariatorCommand>(menu, "EC_BIM_HouseVariator", "Вариатор · Дом 3D", Glyph.Pylons,
                "Расчёт дома, прогноз As в HTML 3D и экспорт в ЛИРА-САПР.",
                "«Дом 3D» повторяет один план. «КР → ЛИРА» собирает реальные этажи, сравнивает сдвиг пилона и читает результаты. Нажмите F1 для инструкции с примерами.");

            AddButton<RebarAnchorageCommand>(menu, "Анкеровка арматуры", "Анкеровка и нахлёстка", Glyph.Lap,
                "Определяет длину анкеровки и нахлёстки стержней по СП 63.13330.2018.",
                "Задайте бетон, арматуру, условия работы и долю стыкуемых стержней. " +
                "Сравните длины по диаметрам в таблице. Для выбранного диаметра можно проверить расчёт и конструктивные минимумы.");

            AddButton<GruntCalculationCommand>(menu, "Обработка грунта", "Обработка грунта", Glyph.Soil,
                "Оценивает осадку свайного фундамента и массу здания.",
                "Задайте ростверк, сваи, слои грунта и уровень подземных вод. Массу можно ввести вручную или оценить по габаритам здания. " +
                "Цветной разрез показывает вклад слоёв в осадку. Отчёт можно сохранить в CSV.");

            menu.AddSeparator();

            AddButton<CalculateSteelConsumptionCommand>(menu, "Арм/ВРС", "Проверить расход стали", Glyph.Steel,
                "Рассчитывает расход стали по готовым спецификациям арматуры.",
                "Выберите спецификации в открывшемся окне. Сверьте итоговые массы по строкам и выгрузите ведомость расхода стали (ВРС) в Excel.");

            AddButton<GenerateArmSpecificationCommand>(menu, "Арм/Спец/ВРС", "Спецификация арматуры и ВРС", Glyph.Schedule,
                "Формирует спецификацию и ведомость расхода стали по арматуре из модели.",
                "Выберите марку конструкции и укажите, нужно ли разбирать каркасы на отдельные стержни. " +
                "Команда соберёт арматуру и распределит её по группам спецификации.");

            menu.AddSeparator();

            AddButton<CalculateMaterialVolumeCommand>(menu, "Объём материала", "Объём материала", Glyph.Volume,
                "Суммирует объём или другой числовой параметр элементов.",
                "Выделите элементы или оставьте выделение пустым для расчёта по активному виду. " +
                "Выберите параметр и сгруппируйте результаты по материалу или свойствам элементов.");

            AddButton<GetLengthElectricalWiring>(menu, "Длина линий (электроразводки)", "Длина труб и линий", Glyph.Wiring,
                "Считает длины линий детализации и труб электроразводки на активном виде.",
                "Откройте план с линиями детализации. Для электроразводки задайте диаметр и количество труб в имени стиля линии. " +
                "Например, «ЭЛ_d25x2, d40» означает две трубы диаметром 25 мм и одну диаметром 40 мм.");
        }

        private static void AddButton<TCommand>(PulldownButton menu, string id, string label, Glyph glyph,
            string tooltip, string description) where TCommand : IExternalCommand
        {
            menu.AddPushButton(App_Helper_Button.CreateButtonDataWithIcons(id, label, typeof(TCommand).FullName,
                Icon(glyph, 16), Icon(glyph, 32), tooltip, description));
        }

        private enum Glyph { Calculator, Mesh, Pylons, Lap, Soil, Steel, Schedule, Volume, Wiring }

        // Та же белая подложка, что у кнопок КР. Для 16 px убираем мелкие детали.
        private static BitmapSource Icon(Glyph glyph, int size)
        {
            bool small = size == 16;
            return RibbonImageHelper.RenderTile(size, dc =>
            {
                var ink = new SolidColorBrush(Color.FromRgb(24, 67, 117));
                var blue = new SolidColorBrush(Color.FromRgb(36, 108, 205));
                var pale = new SolidColorBrush(Color.FromRgb(211, 232, 255));
                var teal = new SolidColorBrush(Color.FromRgb(0, 143, 140));
                var gold = new SolidColorBrush(Color.FromRgb(239, 148, 34));

                void Stroke(Brush color, double width, string path)
                {
                    var pen = new Pen(color, width)
                    {
                        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round,
                        LineJoin = PenLineJoin.Round
                    };
                    dc.DrawGeometry(null, pen, Geometry.Parse(path));
                }
                void Fill(Brush color, string path) => dc.DrawGeometry(color, null, Geometry.Parse(path));
                void Box(Brush color, double x, double y, double w, double h, double radius = 0) =>
                    dc.DrawRoundedRectangle(color, null, new Rect(x, y, w, h), radius, radius);

                switch (glyph)
                {
                    case Glyph.Calculator:
                        Box(ink, 6, 4, 20, 24, 3);
                        Box(pale, 9, 7, 14, 6, 1);
                        Box(teal, 18, 9, 3, 2);
                        for (int row = 0; row < 2; row++)
                            for (int col = 0; col < 2; col++)
                                Box(Brushes.White, 9 + col * 5, 16 + row * 5, 3.5, 3.5, 0.8);
                        Box(gold, 19, 16, 4, 8.5, 1);
                        break;

                    case Glyph.Mesh:
                        Box(pale, 6, 6, 20, 20, 2);
                        Stroke(blue, 2.5, "M9,5 V27 M16,5 V27 M23,5 V27");
                        Stroke(ink, 2.5, "M5,9 H27 M5,16 H27 M5,23 H27");
                        Box(gold, 13, 13, 6, 6, 1.5);
                        break;

                    case Glyph.Pylons:
                        Box(pale, 4, 5, 24, 22, 2);
                        Box(ink, 6, 7, 4, 9, 0.8);
                        Box(ink, 18, 7, 8, 4, 0.8);
                        Box(ink, 6, 21, 8, 4, 0.8);
                        Box(teal, 22, 16, 4, 9, 0.8);
                        Stroke(blue, small ? 2.5 : 2, "M12,16 H20 M17,13 L20,16 L17,19");
                        break;

                    case Glyph.Lap:
                        Stroke(ink, 3.5, "M5,17 H22");
                        Stroke(teal, 3.5, "M10,23 H27");
                        Stroke(blue, small ? 2.5 : 1.8, "M10,5 V12 M22,5 V12 M7,8.5 H25");
                        if (!small) Stroke(pale, 1.1, "M7,18 L9,16 M12,18 L14,16 M17,18 L19,16 M13,24 L15,22 M18,24 L20,22 M23,24 L25,22");
                        break;

                    case Glyph.Soil:
                        Fill(gold, "M4,15 H28 V18 L4,21 Z");
                        Fill(teal, "M4,23 L28,20 V26 H4 Z");
                        Stroke(ink, 2.5, "M6,12 H26 M10,12 V20 M22,12 V19");
                        Stroke(blue, 2.5, "M16,4 V9 M12,6 L16,10 L20,6");
                        break;

                    case Glyph.Steel:
                        foreach (var point in new[] { new Point(10, 11), new Point(20, 11), new Point(10, 21) })
                            dc.DrawEllipse(pale, new Pen(ink, 2.3), point, 4, 4);
                        Stroke(teal, 3.4, "M16,22 L20,26 L27,17");
                        break;

                    case Glyph.Schedule:
                        Box(ink, 5, 5, 22, 22, 2);
                        Box(Brushes.White, 7, 12, 18, 13);
                        Box(blue, 7, 7, 18, 4);
                        Stroke(ink, 2, "M13,12 V25 M7,18 H25");
                        if (!small) Stroke(teal, 2, "M17,15 H22 M17,21.5 H20");
                        break;

                    case Glyph.Volume:
                        Fill(pale, "M16,4 L27,10 L16,16 L5,10 Z");
                        Fill(teal, "M5,10 L16,16 V28 L5,22 Z");
                        Fill(blue, "M27,10 L16,16 V28 L27,22 Z");
                        Stroke(ink, 1.7, "M16,4 L27,10 V22 L16,28 L5,22 V10 Z");
                        Stroke(Brushes.White, small ? 2 : 1.5, "M6,10.5 L16,16 L26,10.5 M16,16 V27");
                        break;

                    case Glyph.Wiring:
                        Stroke(ink, 3, "M6,6 V20 Q6,26 12,26 H26");
                        Stroke(blue, 3, "M12,6 V17 Q12,20 15,20 H26");
                        Fill(gold, "M21,4 H27 L23,9 H28 L19,18 L21,12 H16 Z");
                        break;
                }
            });
        }
    }
}
