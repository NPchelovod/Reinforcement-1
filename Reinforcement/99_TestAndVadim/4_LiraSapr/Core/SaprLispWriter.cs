using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace LiraSapr.Core
{
    /// <summary>Рамка одного типового этажа в модельном пространстве расчётного DWG.</summary>
    public sealed class SaprFrameInfo
    {
        public SaprStorey Storey;
        public string LayerName;
        public double X0, Y0, X1, Y1;
        public Pt2 BasePoint;
        public double TitleX, TitleY;
        public int Polylines;
        public int Points;
    }

    /// <summary>Результат планирования: текст LISP-скрипта и раскладка рамок.</summary>
    public sealed class SaprLispPlan
    {
        public string LispText = string.Empty;
        public List<SaprFrameInfo> Frames = new List<SaprFrameInfo>();
        public int PolylineCount;
        public int PointCount;
        public int TextCount;
        public double FrameWidthMm;
        public double FrameHeightMm;
        public double OriginX;
        public double OriginY;
    }

    /// <summary>
    /// Готовит AutoLISP-скрипт, который:
    ///   1) чистит в копии шаблона всё, что относится к прежнему расчёту (рамки STOREY*, планы, заголовки),
    ///      сохраняя легенду элементов и служебные объекты SAPFIR;
    ///   2) рисует рамки типовых этажей, точку вставки BASE POINT и план в слоях SAPR;
    ///   3) сохраняет чертёж (QSAVE) и пишет файл-отчёт и файл-признак завершения.
    ///
    /// Почему LISP: шаблон содержит proxy-объекты SAPFIR; «собрать DWG с нуля» нельзя —
    /// файл должен быть копией шаблона, а наполнять его нужно внутри AutoCAD.
    /// </summary>
    public sealed class SaprLispWriter
    {
        private readonly SaprSettings _settings;
        private readonly StringBuilder _sb = new StringBuilder(1024 * 256);
        private readonly CultureInfo _ci = CultureInfo.InvariantCulture;

        private const double DefaultFrameY0 = -57107.14433237054; // низ рамки в шаблоне Шаблон_нодов.dwg
        private const double DefaultFrameX0 = -15000.0;           // левый край первой рамки в шаблоне
        private const double TitleGap = 7900.0;                   // отступ подписи над рамкой (как в шаблоне)

        public SaprLispWriter(SaprSettings settings)
        {
            _settings = settings ?? new SaprSettings();
        }

        /// <summary>Строит LISP-скрипт для выбранных типовых этажей.</summary>
        public SaprLispPlan Build(SaprModel model, IList<SaprStorey> storeys,
            string reportPath, string markerPath)
        {
            if (model == null) throw new ArgumentNullException("model");
            if (storeys == null || storeys.Count == 0) throw new InvalidOperationException("Не выбрано ни одного типового этажа.");

            _sb.Clear();
            model = new SaprModel { Levels = storeys.Select(s => s.Representative).Where(l => l != null).ToList() };
            model.RecalcBounds();
            if (model.TotalElements == 0)
                throw new InvalidOperationException("В модели не найдено элементов для расчёта (стены, перекрытия, проёмы).");

            double planW = Math.Max(1000.0, model.WidthMm);
            double planH = Math.Max(1000.0, model.HeightMm);
            double margin = _settings.FrameMarginMm;

            double frameW = Math.Max(_settings.FrameWidthMm, planW + 2 * margin);
            double frameH = Math.Max(_settings.FrameHeightMm, planH + 2 * margin);
            // Верх рамки всегда ниже легенды. Сохраняем начало КР, если план помещается целиком.
            double top = DefaultFrameY0 + _settings.FrameHeightMm;
            double y0 = top - frameH;
            double baseY = Math.Min(0, top - planH - margin);
            bool fits = model.MinX > -margin && model.MaxX < frameW - margin &&
                model.MinY + baseY > y0 && model.MaxY + baseY < top;

            var plan = new SaprLispPlan
            {
                FrameWidthMm = frameW,
                FrameHeightMm = frameH,
                OriginX = fits ? 0 : model.MinX,
                OriginY = fits ? 0 : model.MinY
            };

            WriteHeader();
            _sb.AppendLine("(defun sapr-run-body ( / i frame lay bx by el poly p txt)");
            _sb.AppendLine("  (setq *sapr-poly* 0 *sapr-pts* 0 *sapr-txt* 0 *sapr-purged* 0)");
            // слой BASE POINT в шаблоне заморожен: на замороженном слое entdel не удаляет объекты
            _sb.AppendLine("  (sapr-set-layer-flags \"BASE POINT\" 0)");
            _sb.AppendLine("  (setq *sapr-eras* (sapr-clean))");
            _sb.AppendLine("  (sapr-clean-blocks)");
            _sb.AppendLine("  (setvar \"INSUNITS\" 4)");

            for (int index = 0; index < storeys.Count; index++)
            {
                SaprStorey storey = storeys[index];
                if (storey == null) continue;

                double x0 = DefaultFrameX0 + index * frameW;
                double x1 = x0 + frameW;
                double y1 = y0 + frameH;
                var basePoint = new Pt2(x0 + margin, baseY);

                var frame = new SaprFrameInfo
                {
                    Storey = storey,
                    LayerName = storey.LayerName,
                    X0 = x0,
                    Y0 = y0,
                    X1 = x1,
                    Y1 = y1,
                    BasePoint = basePoint,
                    TitleY = y1 + TitleGap
                };

                if (frame.LayerName.Length > 255)
                    throw new InvalidOperationException("Слишком длинное имя слоя, сократите название этажа: " + storey.Name);
                string title = BuildTitle(storey);
                frame.TitleX = x0 + frameW / 2.0 - title.Length * _settings.StoreyTitleHeightMm * 0.30;

                _sb.AppendLine();
                _sb.AppendLine("  ;; ===== " + Escape(string.IsNullOrEmpty(storey.Name) ? "этаж" : storey.Name) + " =====");
                _sb.AppendFormat("  (sapr-layer {0} {1}){2}", Quote(frame.LayerName), SaprLayers.ColorForLayer(frame.LayerName), Environment.NewLine);

                _sb.AppendFormat("  (setq frame '(({0} {1}) ({2} {1}) ({2} {3}) ({0} {3}))){4}",
                    Num(x0), Num(y0), Num(x1), Num(y1), Environment.NewLine);
                _sb.AppendFormat("  (if (sapr-poly {0} frame T) (setq *sapr-poly* (1+ *sapr-poly*))){1}",
                    Quote(frame.LayerName), Environment.NewLine);

                _sb.AppendFormat("  (if (sapr-pt {0} {1} {2}) (setq *sapr-pts* (1+ *sapr-pts*))){3}",
                    Quote(SaprLayers.BasePoint), Num(basePoint.X), Num(basePoint.Y), Environment.NewLine);

                _sb.AppendFormat("  (sapr-text \"0\" {0} {1} {2} {3}){4} (setq *sapr-txt* (1+ *sapr-txt*)){4}",
                    Num(frame.TitleX), Num(frame.TitleY), Num(_settings.StoreyTitleHeightMm), Quote(title), Environment.NewLine);

                // ---- элементы плана
                var elements = storey.Elements;
                string currentLayer = null;
                for (int e = 0; e < elements.Count; e++)
                {
                    SaprElement element = elements[e];
                    if (element == null) continue;

                    if (!string.Equals(currentLayer, element.Layer, StringComparison.Ordinal))
                    {
                        currentLayer = element.Layer;
                        _sb.AppendFormat("  (sapr-layer {0} {1}){2}", Quote(currentLayer),
                            SaprLayers.ColorForLayer(currentLayer), Environment.NewLine);
                    }

                    for (int pi = 0; pi < element.Polylines.Count; pi++)
                    {
                        string points = EmitPoints(element.Polylines[pi].Points, basePoint, plan);
                        if (points == null) continue;
                        _sb.AppendFormat("  (if (sapr-poly {0} '{1} {3}) (setq *sapr-poly* (1+ *sapr-poly*))){2}",
                            Quote(currentLayer), points, Environment.NewLine, element.Polylines[pi].Closed ? "T" : "nil");
                        frame.Polylines++;
                    }

                    for (int pi = 0; pi < element.Points.Count; pi++)
                    {
                        Pt2 p = Translate(element.Points[pi], basePoint, plan);
                        _sb.AppendFormat("  (if (sapr-pt {0} {1} {2}) (setq *sapr-pts* (1+ *sapr-pts*))){3}",
                            Quote(currentLayer), Num(p.X), Num(p.Y), Environment.NewLine);
                        frame.Points++;
                    }
                }

                plan.Frames.Add(frame);
                plan.PolylineCount += frame.Polylines;
                plan.PointCount += frame.Points;
            }

            _sb.AppendLine("  (princ)");
            _sb.AppendLine(")");
            WriteFooter();
            plan.LispText = _sb.ToString();
            plan.TextCount = storeys.Count;
            return plan;
        }

        private string BuildTitle(SaprStorey storey)
        {
            string name = string.IsNullOrEmpty(storey.Name) ? "этаж" : storey.Name;
            var sb = new StringBuilder(name);
            sb.Append(" (").Append(storey.ElevationsText);
            if (storey.RoofParapetMm > 1.0)
                sb.Append(" H = ").Append(Math.Round(storey.RoofParapetMm).ToString("0", _ci));
            sb.Append(')');
            return sb.ToString();
        }

        private string EmitPoints(List<Pt2> points, Pt2 basePoint, SaprLispPlan plan)
        {
            if (points == null || points.Count < 2) return null;
            var sb = new StringBuilder(points.Count * 24 + 2);
            sb.Append('(');
            for (int i = 0; i < points.Count; i++)
            {
                Pt2 p = Translate(points[i], basePoint, plan);
                if (i > 0) sb.Append(' ');
                sb.Append('(').Append(Num(p.X)).Append(' ').Append(Num(p.Y)).Append(')');
            }
            sb.Append(')');
            return sb.ToString();
        }

        private static Pt2 Translate(Pt2 point, Pt2 basePoint, SaprLispPlan plan)
        {
            return new Pt2(basePoint.X + (point.X - plan.OriginX), basePoint.Y + (point.Y - plan.OriginY));
        }

        // ==========================================================================
        //  Каркас LISP
        // ==========================================================================

        private void WriteHeader()
        {
            _sb.AppendLine(";; ==========================================================================");
            _sb.AppendLine(";;  Сгенерировано командой «Создать расчётный DWG» (Revit -> SAPFIR).");
            _sb.AppendLine(";;  Не редактировать вручную: файл создаётся заново при каждом запуске.");
            _sb.AppendLine(";; ==========================================================================");
            _sb.AppendLine("(setvar \"CMDECHO\" 0)");            _sb.AppendLine("(setvar \"OSMODE\" 0)");
            _sb.AppendLine("(setvar \"ATTDIA\" 0)");
            _sb.AppendLine("(setvar \"FILEDIA\" 0)");
            _sb.AppendLine();
            _sb.AppendLine("(defun sapr-layer (lname lcolor / res)");
            _sb.AppendLine("  (if (not (tblsearch \"LAYER\" lname))");
            _sb.AppendLine("    (entmake (list '(0 . \"LAYER\") '(100 . \"AcDbSymbolTableRecord\") '(100 . \"AcDbLayerTableRecord\")");
            _sb.AppendLine("                   (cons 2 lname) '(70 . 0) (cons 62 lcolor) '(6 . \"Continuous\")))");
            _sb.AppendLine("  )");
            _sb.AppendLine("  lname");
            _sb.AppendLine(")");
            _sb.AppendLine();
            _sb.AppendLine(";; Полилиния по списку точек '((x y) (x y) ...)");
            _sb.AppendLine("(defun sapr-poly (llay pts lclosed / data p n res)");
            _sb.AppendLine("  (setq n (length pts) res nil)");
            _sb.AppendLine("  (if (>= n (if lclosed 3 2))");
            _sb.AppendLine("    (progn");
            _sb.AppendLine("      (setq data (list '(0 . \"LWPOLYLINE\") '(100 . \"AcDbEntity\") (cons 8 llay)");
            _sb.AppendLine("                        '(100 . \"AcDbPolyline\") (cons 90 n) (cons 70 (if lclosed 1 0))))");
            _sb.AppendLine("      (foreach p pts");
            _sb.AppendLine("        (setq data (append data (list (list 10 (car p) (cadr p)))))");
            _sb.AppendLine("      )");
            _sb.AppendLine("      (setq res (entmake data))");
            _sb.AppendLine("    )");
            _sb.AppendLine("  )");
            _sb.AppendLine("  res");
            _sb.AppendLine(")");
            _sb.AppendLine();
            _sb.AppendLine(";; Точка");
            _sb.AppendLine("(defun sapr-pt (llay x y)");
            _sb.AppendLine("  (entmake (list '(0 . \"POINT\") '(100 . \"AcDbEntity\") (cons 8 llay)");
            _sb.AppendLine("                 '(100 . \"AcDbPoint\") (list 10 x y 0.0)))");
            _sb.AppendLine(")");
            _sb.AppendLine();
            _sb.AppendLine(";; Текст (шрифт ГОСТ 2.304, если он есть в шаблоне)");
            _sb.AppendLine("(defun sapr-text (llay x y h str / sty)");
            _sb.AppendLine("  (setq sty (if (tblsearch \"STYLE\" \"ГОСТ 2.304\") \"ГОСТ 2.304\" (getvar \"TEXTSTYLE\")))");
            _sb.AppendLine("  (entmake (list '(0 . \"TEXT\") '(100 . \"AcDbEntity\") (cons 8 llay) '(100 . \"AcDbText\")");
            _sb.AppendLine("                 (list 10 x y 0.0) (cons 40 h) (cons 1 str) (cons 7 sty)))");
            _sb.AppendLine(")");
            _sb.AppendLine();
            _sb.AppendLine(";; Максимальная Y примитива — чтобы не стирать легенду над рамками");
            _sb.AppendLine("(defun sapr-maxY (ed / ym pr y)");
            _sb.AppendLine("  (setq ym -1e30)");
            _sb.AppendLine("  (foreach pr ed");
            _sb.AppendLine("    (if (or (= (car pr) 10) (= (car pr) 11))");
            _sb.AppendLine("      (progn");
            _sb.AppendLine("        (setq y (caddr pr))");
            _sb.AppendLine("        (if (and y (> y ym)) (setq ym y))");
            _sb.AppendLine("      )");
            _sb.AppendLine("    )");
            _sb.AppendLine("  )");
            _sb.AppendLine("  ym");
            _sb.AppendLine(")");
            _sb.AppendLine();
            _sb.AppendLine(";; Флаги слоя (бит 1 = заморожен); нужно, чтобы можно было удалить точки BASE POINT");
            _sb.AppendLine("(defun sapr-set-layer-flags (lname lflags / lr ed)");
            _sb.AppendLine("  (setq lr (tblobjname \"LAYER\" lname))");
            _sb.AppendLine("  (if lr");
            _sb.AppendLine("    (progn");
            _sb.AppendLine("      (setq ed (entget lr))");
            _sb.AppendLine("      (if (assoc 70 ed)");
            _sb.AppendLine("        (progn");
            _sb.AppendLine("          (setq ed (subst (cons 70 lflags) (assoc 70 ed) ed))");
            _sb.AppendLine("          (entmod ed)");
            _sb.AppendLine("        )");
            _sb.AppendLine("      )");
            _sb.AppendLine("    )");
            _sb.AppendLine("  )");
            _sb.AppendLine("  (princ)");
            _sb.AppendLine(")");
            _sb.AppendLine();
            _sb.AppendLine(";; Чистка прошлого результата: рамки STOREY*, точки BASE POINT, заголовки этажей,");
            _sb.AppendLine(";; геометрия планов на слоях SAPR (легенда над рамками сохраняется).");
            _sb.AppendLine("(defun sapr-clean ( / ss i e ed lay ty n)");
            _sb.AppendLine("  (setq n 0)");
            _sb.AppendLine("  (setq ss (ssget \"X\"))");
            _sb.AppendLine("  (if ss");
            _sb.AppendLine("    (progn");
            _sb.AppendLine("      (setq i 0)");
            _sb.AppendLine("      (while (< i (sslength ss))");
            _sb.AppendLine("        (setq e (ssname ss i) i (1+ i))");
            _sb.AppendLine("        (setq ed (entget e))");
            _sb.AppendLine("        (if ed");
            _sb.AppendLine("          (progn");
            _sb.AppendLine("            (setq lay (cdr (assoc 8 ed)) ty (cdr (assoc 0 ed)))");
            _sb.AppendLine("            (if (or");
            _sb.AppendLine("                  (and lay (wcmatch lay \"STOREY*\"))");
            _sb.AppendLine("                  (and (= ty \"POINT\") (= lay \"BASE POINT\"))");
            _sb.AppendLine("                  (and (= ty \"TEXT\") (assoc 40 ed) (> (cdr (assoc 40 ed)) 4000.0) (> (sapr-maxY ed) 115000.0))");
            _sb.AppendLine("                  (and lay (wcmatch lay \"SAPR *\") (< (sapr-maxY ed) 115000.0))");
            _sb.AppendLine("                )");
            _sb.AppendLine("              (progn (entdel e) (setq n (1+ n)))");
            _sb.AppendLine("            )");
            _sb.AppendLine("          )");
            _sb.AppendLine("        )");
            _sb.AppendLine("      )");
            _sb.AppendLine("    )");
            _sb.AppendLine("  )");
            _sb.AppendLine("  n");
            _sb.AppendLine(")");
            _sb.AppendLine();
            _sb.AppendLine(";; Рамки STOREY*, сохранённые внутри определений блоков.");
            _sb.AppendLine(";; В шаблоне есть «снимок» чертежа в блоке A$C… (104 объекта), он дублирует рамки.");
            _sb.AppendLine(";; Удаляем такие блоки через -PURGE: он сработает только для НЕвставленных блоков,");
            _sb.AppendLine(";; то есть реально используемые блоки не пострадают.");
            _sb.AppendLine("(defun sapr-clean-blocks ( / bt bname bdef e ed lay found names res cnt)");
            _sb.AppendLine("  (setq names nil)");
            _sb.AppendLine("  (setq bt (tblnext \"BLOCK\" T))");
            _sb.AppendLine("  (while bt");
            _sb.AppendLine("    (setq bname (cdr (assoc 2 bt)) found nil)");
            _sb.AppendLine("    (if (and bname (not (wcmatch bname \"`**\")))");
            _sb.AppendLine("      (progn");
            _sb.AppendLine("        (setq bdef (tblobjname \"BLOCK\" bname))");
            _sb.AppendLine("        (if bdef");
            _sb.AppendLine("          (progn");
            _sb.AppendLine("            (setq e (cdr (assoc -2 bt)))");
            _sb.AppendLine("            (while e");
            _sb.AppendLine("              (setq ed (entget e))");
            _sb.AppendLine("              (if (and ed (/= (cdr (assoc 0 ed)) \"ENDBLK\"))");
            _sb.AppendLine("                (progn");
            _sb.AppendLine("                  (setq lay (cdr (assoc 8 ed)))");
            _sb.AppendLine("                  (if (and lay (wcmatch lay \"STOREY*\")) (setq found T))");
            _sb.AppendLine("                )");
            _sb.AppendLine("              )");
            _sb.AppendLine("              (setq e (entnext e))");
            _sb.AppendLine("            )");
            _sb.AppendLine("            (if found (setq names (cons bname names)))");
            _sb.AppendLine("          )");
            _sb.AppendLine("        )");
            _sb.AppendLine("      )");
            _sb.AppendLine("    )");
            _sb.AppendLine("    (setq bt (tblnext \"BLOCK\"))");
            _sb.AppendLine("  )");
            _sb.AppendLine("  (setq cnt 0)");
            _sb.AppendLine("  (foreach bname names");
            _sb.AppendLine("    (setq res (vl-catch-all-apply '(lambda () (command \"_.-PURGE\" \"_B\" bname \"_N\")) nil))");
            _sb.AppendLine("    (if (not (tblobjname \"BLOCK\" bname)) (setq cnt (1+ cnt)))");
            _sb.AppendLine("  )");
            _sb.AppendLine("  cnt");
            _sb.AppendLine(")");
            _sb.AppendLine();
            _sb.AppendLine(";; Удаление опустевших слоёв STOREY*: иначе в файле остаются «фантомные» типовые этажи");
            _sb.AppendLine("(defun sapr-purge-storey-layers ( / n nm lst res cnt)");
            _sb.AppendLine("  (setq lst nil)");
            _sb.AppendLine("  (setq n (tblnext \"LAYER\" T))");
            _sb.AppendLine("  (while n");
            _sb.AppendLine("    (setq nm (cdr (assoc 2 n)))");
            _sb.AppendLine("    (if (and nm (wcmatch nm \"STOREY*\")) (setq lst (cons nm lst)))");
            _sb.AppendLine("    (setq n (tblnext \"LAYER\"))");
            _sb.AppendLine("  )");
            _sb.AppendLine("  (setq cnt 0)");
            _sb.AppendLine("  (foreach nm lst");
            _sb.AppendLine("    (setq res (vl-catch-all-apply '(lambda () (command \"_.-PURGE\" \"_LA\" nm \"_N\")) nil))");
            _sb.AppendLine("    (if (not (vl-catch-all-error-p res)) (setq cnt (1+ cnt)))");
            _sb.AppendLine("  )");
            _sb.AppendLine("  cnt");
            _sb.AppendLine(")");
            _sb.AppendLine();
            _sb.AppendLine(";; Запись короткого файла (отчёт / признак завершения)");
            _sb.AppendLine("(defun sapr-write (path str / f)");
            _sb.AppendLine("  (setq f (open path \"w\"))");
            _sb.AppendLine("  (if f (progn (write-line str f) (close f)))");
            _sb.AppendLine("  (princ)");
            _sb.AppendLine(")");
            _sb.AppendLine();
        }

        private void WriteFooter()
        {
            _sb.AppendLine();
            _sb.AppendLine(";; --------------------------------------------------------------------------");
            _sb.AppendLine(";; Скрипт выполняется тремя отдельными командами AutoCAD:");
            _sb.AppendLine(";;   (sapr-run)                  — чистка + построение планов");
            _sb.AppendLine(";;   (sapr-purge-empty-storeys)  — удаление опустевших слоёв STOREY*");
            _sb.AppendLine(";;                                  (удалённые entdel объекты освобождают слой");
            _sb.AppendLine(";;                                   только к началу следующей команды)");
            _sb.AppendLine(";;   (sapr-finish)               — заморозка BASE POINT, сохранение, отчёт");
            _sb.AppendLine(";; --------------------------------------------------------------------------");
            _sb.AppendLine("(defun sapr-run ( / res)");
            _sb.AppendLine("  (setq *sapr-err* nil)");
            _sb.AppendLine("  (setq res (vl-catch-all-apply 'sapr-run-body nil))");
            _sb.AppendLine("  (if (vl-catch-all-error-p res)");
            _sb.AppendLine("    (setq *sapr-err* (vl-catch-all-error-message res))");
            _sb.AppendLine("  )");
            _sb.AppendLine("  (princ)");
            _sb.AppendLine(")");
            _sb.AppendLine();
            _sb.AppendLine("(defun sapr-purge-empty-storeys ( / )");
            _sb.AppendLine("  (if (not *sapr-err*)");
            _sb.AppendLine("    (setq *sapr-purged* (sapr-purge-storey-layers))");
            _sb.AppendLine("  )");
            _sb.AppendLine("  (princ)");
            _sb.AppendLine(")");
            _sb.AppendLine();
            _sb.AppendLine("(defun sapr-finish ( / res)");
            _sb.AppendLine("  (vl-catch-all-apply 'sapr-set-layer-flags (list \"BASE POINT\" 1))");
            _sb.AppendLine("  (cond");
            _sb.AppendLine("    (*sapr-err*");
            _sb.AppendLine("      (sapr-write " + Quote(ReportPlaceholder) + " (strcat \"ERROR|\" *sapr-err*))");
            _sb.AppendLine("      (sapr-write " + Quote(MarkerPlaceholder) + " \"ERROR\")");
            _sb.AppendLine("    )");
            _sb.AppendLine("    (T");
            _sb.AppendLine("      (setq res (vl-catch-all-apply '(lambda () (command \"_.QSAVE\")) nil))");
            _sb.AppendLine("      (if (vl-catch-all-error-p res)");
            _sb.AppendLine("        (progn");
            _sb.AppendLine("          (sapr-write " + Quote(ReportPlaceholder) + " (strcat \"SAVEERROR|\" (vl-catch-all-error-message res)))");
            _sb.AppendLine("          (sapr-write " + Quote(MarkerPlaceholder) + " \"ERROR\")");
            _sb.AppendLine("        )");
            _sb.AppendLine("        (progn");
            _sb.AppendLine("          (sapr-write " + Quote(ReportPlaceholder) + " (strcat \"OK|\"");
            _sb.AppendLine("             (itoa *sapr-poly*) \"|\" (itoa *sapr-pts*) \"|\" (itoa *sapr-txt*) \"|\" (itoa *sapr-eras*) \"|\" (itoa *sapr-purged*)))");
            _sb.AppendLine("          (sapr-write " + Quote(MarkerPlaceholder) + " \"OK\")");
            _sb.AppendLine("        )");
            _sb.AppendLine("      )");
            _sb.AppendLine("    )");
            _sb.AppendLine("  )");
            _sb.AppendLine("  (princ)");
            _sb.AppendLine(")");
        }

        private const string ReportPlaceholder = "@@REPORT_PATH@@";
        private const string MarkerPlaceholder = "@@MARKER_PATH@@";

        /// <summary>Подставляет реальные пути в готовый текст скрипта.</summary>
        public static string ApplyPaths(string lispText, string reportPath, string markerPath)
        {
            return lispText
                .Replace(Quote(ReportPlaceholder), Quote(ToLispPath(reportPath)))
                .Replace(Quote(MarkerPlaceholder), Quote(ToLispPath(markerPath)));
        }

        public static string ToLispPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            return path.Replace('\\', '/');
        }

        // ==========================================================================
        //  Форматирование
        // ==========================================================================

        private string Num(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) value = 0.0;
            if (Math.Abs(value) < 0.000005) value = 0.0;
            return value.ToString("0.0####", _ci);
        }

        /// <summary>Строковый литерал AutoLISP (кавычки и служебные символы экранируются).</summary>
        public static string Quote(string text)
        {
            if (text == null) return "\"\"";
            var sb = new StringBuilder(text.Length + 2);
            sb.Append('"');
            foreach (char c in text)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c == '\r') continue;
                else if (c == '\n') sb.Append("\\n");
                else sb.Append(c);
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static string Escape(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace("\r", " ").Replace("\n", " ");
        }
    }
}
