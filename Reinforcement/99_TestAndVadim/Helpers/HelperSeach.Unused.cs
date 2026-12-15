using Autodesk.Revit.DB;
using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

namespace Reinforcement
{
    public partial class HelperSeach
    {
        private static bool Exact(HashSet<string> names, string actual)
        {
            var usable = names.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            return usable.Count == 0 || usable.Any(n => StringSimilarity.Normalize(n) == StringSimilarity.Normalize(actual));
        }

        //public static Element GetExistFamily(HashSet<string> PossibleNamesFamily, HashSet<string> PossibleNamesType, ElementTypeOrSymbol Type_seach)
        //{
        //    if (PossibleNamesFamily == null || PossibleNamesType == null) throw new ArgumentNullException("names");
        //    if (ResetNamesParam) { ClearCache(); PereopPossibleNamesType(PossibleNamesType); }
        //    var doc = RevitAPI.Document;
        //    if (NameKey(PossibleNamesFamily).Length + NameKey(PossibleNamesType).Length == 0) return null;
        //    var found = Cached(doc, Key(PossibleNamesFamily, PossibleNamesType, Type_seach));
        //    if (found != null) return found;
        //    var candidates = Collect(doc, Type_seach);
        //    for (int attempt = 0; attempt < 3; attempt++)
        //    {
        //        var exact = candidates.Where(t => Exact(PossibleNamesFamily, t.FamilyName) && Exact(PossibleNamesType, t.Name)).ToList();
        //        ElementType best;
        //        if (exact.Count > 0 && attempt==0)
        //        {
        //            // Несколько точных совпадений — молча берём первое попавшееся.
        //            //наверно надо то, которое можно разместить
        //            best = exact.First();
        //        }
        //        else
        //        {
        //            best = candidates.OrderByDescending(t => Score(PossibleNamesFamily, t.FamilyName) + Score(PossibleNamesType, t.Name)).FirstOrDefault();
        //            string description = best == null ? "Совпадений нет." : $"Использовать '{best.FamilyName}: {best.Name}' (ID {best.Id})?";
        //            if (best == null || MessageBox.Show(description, "Точное семейство не найдено", MessageBoxButtons.YesNo) != DialogResult.Yes)
        //            {
        //                var input = HelperPrivateStatic.GetUserInputWithForm(PossibleNamesType.FirstOrDefault());
        //                if (!input.Item2 || string.IsNullOrWhiteSpace(input.Item1)) return null;
        //                PossibleNamesType.Clear(); PossibleNamesType.Add(input.Item1.Trim()); continue;
        //            }
        //        }
        //        if (best == null) return null;
        //        PossibleNamesType.Add(best.Name);
        //        return Remember(doc, Key(PossibleNamesFamily, PossibleNamesType, Type_seach), best);
        //    }
        //    return null;
        //}

        public static Element GetExistFamily(HashSet<string> PossibleNamesFamily,
                                     HashSet<string> PossibleNamesType,
                                     ElementTypeOrSymbol Type_seach)
        {
            if (PossibleNamesFamily == null || PossibleNamesType == null)
                throw new ArgumentNullException("names");
            if (ResetNamesParam) { ClearCache(); PereopPossibleNamesType(PossibleNamesType); }

            var doc = RevitAPI.Document;

            var effFamily = GetEffective(doc, PossibleNamesFamily);
            var effType = GetEffective(doc, PossibleNamesType);

            if (NameKey(effFamily).Length + NameKey(effType).Length == 0) return null;

            var found = Cached(doc, Key(effFamily, effType, Type_seach));
            if (found != null) return found;

            var candidates = Collect(doc, Type_seach);

            for (int attempt = 0; attempt < 3; attempt++)
            {
                var exact = candidates
                    .Where(t => Exact(effFamily, t.FamilyName) && Exact(effType, t.Name))
                    .ToList();

                ElementType best;
                bool userPicked = false;

                if (exact.Count == 1)
                {
                    best = exact[0];
                }
                else
                {
                    var pool = exact.Count > 1 ? exact : candidates;
                    var ranked = pool
                        .OrderByDescending(t => Score(effFamily, t.FamilyName)
                                              + Score(effType, t.Name))
                        .Take(6)
                        .ToList();

                    string title = exact.Count > 1
                        ? "Несколько точных совпадений"
                        : "Точное семейство не найдено";

                    best = ShowCandidateSelection(ranked, title);

                    if (best == null)
                    {
                        // Отказались от окна — ручной ввод имени типоразмера.
                        var input = HelperPrivateStatic.GetUserInputWithForm(effType.FirstOrDefault());
                        if (!input.Item2 || string.IsNullOrWhiteSpace(input.Item1)) return null;

                        var effectiveType = GetEffective(doc, PossibleNamesType, createIfMissing: true);
                        effectiveType.Add(input.Item1.Trim());
                        effType = effectiveType;
                        continue;
                    }
                    userPicked = true;
                }

                if (best == null) return null;

                if (userPicked)
                {
                    // ФИКС: пользователь сделал явный выбор — фиксируем его
                    // в эффективных наборах, чтобы следующий вызов (даже при пустом
                    // кэше элементов или нестабильном порядке HashSet) уже
                    // не считался неоднозначным.
                    if (!string.IsNullOrEmpty(best.FamilyName))
                    {
                        var effFamilyFinal = GetEffective(doc, PossibleNamesFamily, createIfMissing: true);
                        effFamilyFinal.Clear();
                        effFamilyFinal.Add(best.FamilyName);
                        effFamily = effFamilyFinal;
                    }
                    var effTypeFinal = GetEffective(doc, PossibleNamesType, createIfMissing: true);
                    effTypeFinal.Clear();
                    effTypeFinal.Add(best.Name);
                    effType = effTypeFinal;
                }
                else
                {
                    // Тихий выбор (одно точное совпадение) — просто фиксируем имя типа.
                    var effTypeFinal = GetEffective(doc, PossibleNamesType, createIfMissing: true);
                    effTypeFinal.Add(best.Name);
                    effType = effTypeFinal;
                }

                return Remember(doc, Key(effFamily, effType, Type_seach), best);
            }

            return null;
        }

        public static ElementType SeachNameElement(
    HashSet<string> PossibleNamesFamilySymbol,
    List<ElementType> elements,
    Func<ElementType, string> getName)
    => SeachNameElement(PossibleNamesFamilySymbol, elements, getName, out _);

        /// <summary>
        /// Показывает окно выбора из строковых кандидатов. Возвращает выбранную строку
        /// или null, если пользователь отменил выбор.
        /// </summary>
        private static string ShowCandidateSelection(List<string> candidates, List<string> displays, string title)
        {
            if (candidates == null || candidates.Count == 0) return null;
            if (candidates.Count == 1) return candidates[0];

            using (var form = new System.Windows.Forms.Form())
            {
                form.Text = title;
                form.ClientSize = new System.Drawing.Size(500, 230);
                form.StartPosition = FormStartPosition.CenterScreen;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MaximizeBox = false;
                form.MinimizeBox = false;
                form.ShowInTaskbar = false;

                var label = new Label
                {
                    Left = 12,
                    Top = 10,
                    Width = 476,
                    Height = 20,
                    Text = "Выберите подходящий вариант (от наиболее вероятного к менее вероятному):"
                };

                var listBox = new ListBox
                {
                    Left = 12,
                    Top = 35,
                    Width = 476,
                    Height = 150,
                    Font = new System.Drawing.Font("Segoe UI", 9.5f),
                    IntegralHeight = false
                };

                for (int i = 0; i < candidates.Count; i++)
                {
                    string text = (displays != null && i < displays.Count) ? displays[i] : candidates[i];
                    listBox.Items.Add(text);
                }
                listBox.SelectedIndex = 0;

                var okButton = new Button
                {
                    Text = "Выбрать",
                    Left = 312,
                    Top = 195,
                    Width = 85,
                    Height = 28,
                    DialogResult = DialogResult.OK
                };
                var cancelButton = new Button
                {
                    Text = "Отмена",
                    Left = 403,
                    Top = 195,
                    Width = 85,
                    Height = 28,
                    DialogResult = DialogResult.Cancel
                };

                listBox.DoubleClick += (s, e) =>
                {
                    if (listBox.SelectedIndex >= 0)
                    {
                        form.DialogResult = DialogResult.OK;
                        form.Close();
                    }
                };

                form.Controls.Add(label);
                form.Controls.Add(listBox);
                form.Controls.Add(okButton);
                form.Controls.Add(cancelButton);
                form.AcceptButton = okButton;
                form.CancelButton = cancelButton;

                if (form.ShowDialog() == DialogResult.OK && listBox.SelectedIndex >= 0)
                    return candidates[listBox.SelectedIndex];
            }
            return null;
        }
    }
}
