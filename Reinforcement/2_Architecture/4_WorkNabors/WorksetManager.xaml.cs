using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.Revit.DB;
using Microsoft.Win32;

namespace Reinforcement.Worksets
{
    public partial class WorksetManagerWindow : Window
    {
        private readonly RevitModelessWindow _session;
        private readonly IReadOnlyDictionary<BuiltInCategory, string> _categories;
        private readonly IReadOnlyCollection<string> _worksetNames;
        private readonly ObservableCollection<WorksetProfile> _profiles;
        private string _revision;
        private bool _dirty;
        private WorksetPlan _plan;

        internal WorksetManagerWindow(RevitModelessWindow session)
        {
            _session = session;
            var document = session.Document;
            _categories = document.Settings.Categories.Cast<Category>()
                .Where(category => category.CategoryType == CategoryType.Model && category.BuiltInCategory != BuiltInCategory.INVALID)
                .GroupBy(category => category.BuiltInCategory)
                .ToDictionary(group => group.Key, group => group.First().Name);
            using (var collector = new FilteredWorksetCollector(document))
                _worksetNames = collector.OfKind(WorksetKind.UserWorkset).Select(workset => workset.Name).ToList();

            string warning = null;
            List<WorksetProfile> loaded;
            try { loaded = WorksetProfileStore.Load(out _revision); }
            catch (Exception ex)
            {
                loaded = WorksetDefaults.Create();
                // Не перезаписываем файл, который не удалось загрузить.
                _revision = null;
                warning = "Не удалось открыть сохранённые профили. " + ex.Message;
            }

            _profiles = new ObservableCollection<WorksetProfile>(loaded);
            InitializeComponent();
            profiles.ItemsSource = _profiles;
            profiles.SelectedIndex = _profiles.Count > 0 ? 0 : -1;
            Report(warning ?? "Выберите профиль и проверьте правила.", warning != null);
        }

        private WorksetProfile SelectedProfile => profiles.SelectedItem as WorksetProfile;
        private WorksetRule SelectedRule => rules.SelectedItem as WorksetRule;

        private void Profiles_SelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            if (rules == null) return;
            rules.ItemsSource = SelectedProfile?.Rules;
            profileName.Text = SelectedProfile?.Name ?? string.Empty;
            InvalidatePlan();
        }

        private void NewProfile_Click(object sender, RoutedEventArgs args) =>
            AddProfile(new WorksetProfile { Name = "Новый профиль" });

        private void CopyProfile_Click(object sender, RoutedEventArgs args)
        {
            var source = SelectedProfile;
            if (source != null)
                AddProfile(new WorksetProfile
                {
                    Name = source.Name + " — копия",
                    Rules = new ObservableCollection<WorksetRule>(source.Rules.Select(rule => rule.Copy()))
                });
        }

        private void AddProfile(WorksetProfile profile)
        {
            profile.Name = UniqueName(profile.Name);
            _profiles.Add(profile);
            profiles.SelectedItem = profile;
            Changed();
        }

        private string UniqueName(string name)
        {
            string candidate = name;
            for (int i = 2; _profiles.Any(profile => SameName(profile.Name, candidate)); i++)
                candidate = $"{name} ({i})";
            return candidate;
        }

        private static bool SameName(string first, string second) =>
            string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

        private void RenameProfile_Click(object sender, RoutedEventArgs args)
        {
            var profile = SelectedProfile;
            if (profile == null) return;
            string name = profileName.Text.Trim();
            if (name.Length == 0 || _profiles.Any(item => !ReferenceEquals(item, profile) && SameName(item.Name, name)))
            {
                Report("Введите уникальное имя профиля.", true);
                return;
            }

            if (profile.Name == name) return;
            profile.Name = name;
            profiles.Items.Refresh();
            profiles.SelectedItem = profile;
            Changed();
        }

        private void DeleteProfile_Click(object sender, RoutedEventArgs args)
        {
            var profile = SelectedProfile;
            if (profile == null || MessageBox.Show(this, $"Удалить профиль «{profile.Name}»?", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            int index = profiles.SelectedIndex;
            _profiles.Remove(profile);
            profiles.SelectedIndex = Math.Min(index, _profiles.Count - 1);
            Changed();
        }

        private void Import_Click(object sender, RoutedEventArgs args)
        {
            var dialog = new OpenFileDialog { Filter = "Профили рабочих наборов (*.json)|*.json", CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                var imported = WorksetProfileStore.Import(dialog.FileName);
                foreach (var profile in imported) AddProfile(profile);
                Report($"Импортировано профилей: {imported.Count}. Для записи нажмите «Сохранить профили».");
            }
            catch (Exception ex) { Report("Импорт не выполнен. " + ex.Message, true); }
        }

        private void Export_Click(object sender, RoutedEventArgs args)
        {
            var profile = SelectedProfile;
            if (profile == null) return;
            var invalid = Path.GetInvalidFileNameChars();
            string fileName = string.Concat(profile.Name.Select(c => invalid.Contains(c) ? '_' : c));
            var dialog = new SaveFileDialog
            {
                Filter = "Профиль рабочих наборов (*.json)|*.json", DefaultExt = ".json",
                FileName = fileName, AddExtension = true, OverwritePrompt = true
            };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                WorksetProfileStore.Export(dialog.FileName, profile);
                Report($"Профиль «{profile.Name}» экспортирован.");
            }
            catch (Exception ex) { Report("Экспорт не выполнен. " + ex.Message, true); }
        }

        private void Save_Click(object sender, RoutedEventArgs args) => SaveProfiles();

        private bool SaveProfiles()
        {
            try
            {
                _revision = WorksetProfileStore.Save(_profiles, _revision);
                _dirty = false;
                Report("Профили сохранены.");
                return true;
            }
            catch (Exception ex)
            {
                Report("Профили не сохранены. " + ex.Message, true);
                return false;
            }
        }

        private void Window_Closing(object sender, CancelEventArgs args)
        {
            if (args.Cancel || !_dirty) return;
            var result = MessageBox.Show(this, "Сохранить изменения профилей?", Title,
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            args.Cancel = result == MessageBoxResult.Cancel || (result == MessageBoxResult.Yes && !SaveProfiles());
        }

        private void AddRule_Click(object sender, RoutedEventArgs args) => EditRule(null);
        private void EditRule_Click(object sender, RoutedEventArgs args)
        {
            if (SelectedRule != null) EditRule(SelectedRule);
        }

        private void Rules_MouseDoubleClick(object sender, MouseButtonEventArgs args)
        {
            if (ItemsControl.ContainerFromElement(rules, args.OriginalSource as DependencyObject) is DataGridRow row &&
                row.Item is WorksetRule rule)
                EditRule(rule);
        }

        private void EditRule(WorksetRule original)
        {
            var profile = SelectedProfile;
            if (profile == null) { Report("Сначала выберите или создайте профиль.", true); return; }
            var knownNames = _worksetNames.Concat(_profiles.SelectMany(item => item.Rules).Select(rule => rule.WorksetName));
            var dialog = new WorksetRuleEditor(original, _categories, knownNames) { Owner = this };
            if (dialog.ShowDialog() != true) return;

            if (original == null) profile.Rules.Add(dialog.Rule);
            else profile.Rules[profile.Rules.IndexOf(original)] = dialog.Rule;
            rules.SelectedItem = dialog.Rule;
            Changed();
        }

        private void CopyRule_Click(object sender, RoutedEventArgs args)
        {
            var rule = SelectedRule;
            if (rule == null) return;
            // Сначала отредактируйте копию, иначе она повторит условие и будет перекрыта исходным правилом.
            var knownNames = _worksetNames.Concat(SelectedProfile.Rules.Select(item => item.WorksetName));
            var dialog = new WorksetRuleEditor(rule, _categories, knownNames) { Owner = this };
            if (dialog.ShowDialog() != true) return;

            SelectedProfile.Rules.Insert(SelectedProfile.Rules.IndexOf(rule) + 1, dialog.Rule);
            rules.SelectedItem = dialog.Rule;
            Changed();
        }

        private void DeleteRule_Click(object sender, RoutedEventArgs args)
        {
            if (SelectedRule == null) return;
            SelectedProfile.Rules.Remove(SelectedRule);
            Changed();
        }

        private void MoveUp_Click(object sender, RoutedEventArgs args) => MoveRule(-1);
        private void MoveDown_Click(object sender, RoutedEventArgs args) => MoveRule(1);

        private void MoveRule(int offset)
        {
            var rule = SelectedRule;
            if (rule == null) return;
            var list = SelectedProfile.Rules;
            int index = list.IndexOf(rule);
            int destination = index + offset;
            if (destination < 0 || destination >= list.Count) return;

            list.Move(index, destination);
            rules.SelectedItem = rule;
            Changed();
        }

        private void Changed()
        {
            _dirty = true;
            InvalidatePlan();
            Report("Есть несохранённые изменения профилей.");
        }

        private void Scope_Changed(object sender, SelectionChangedEventArgs args) => InvalidatePlan();
        private void CreateMissing_Changed(object sender, RoutedEventArgs args) => InvalidatePlan();

        private void InvalidatePlan()
        {
            _plan = null;
            if (apply == null) return;
            apply.IsEnabled = false;
            planRows.ItemsSource = null;
            planSummary.Text = "Нажмите «Предпросмотр», чтобы проверить текущие правила.";
        }

        private void Preview_Click(object sender, RoutedEventArgs args)
        {
            InvalidatePlan();
            var profile = SelectedProfile;
            if (profile == null || !profile.Rules.Any(rule => rule.IsEnabled))
            {
                Report("Выберите профиль и включите хотя бы одно правило.", true);
                return;
            }

            try
            {
                var request = new WorksetAssignmentRequest(profile.Rules, (WorksetScope)scope.SelectedIndex, createMissing.IsChecked == true);
                Report("Проверка модели…");
                _session.Run(document => WorksetAssignService.Preview(document, request),
                    plan => ShowPlan(plan, "Предпросмотр готов."), SetBusy, message => Report(message, true));
            }
            catch (Exception ex) { Report(ex.Message, true); }
        }

        private void Apply_Click(object sender, RoutedEventArgs args)
        {
            var confirmed = _plan;
            if (confirmed == null || !confirmed.HasChanges) return;

            Report("Применение плана…");
            _session.Run(document => WorksetAssignService.Apply(document, confirmed),
                result =>
                {
                    if (result.NewPlan != null) ShowPlan(result.NewPlan, result.Message);
                    else
                    {
                        InvalidatePlan();
                        Report(result.Message);
                    }
                }, SetBusy, message => { InvalidatePlan(); Report(message, true); });
        }

        private void ShowPlan(WorksetPlan plan, string message)
        {
            _plan = plan;
            planRows.ItemsSource = plan.Rows;
            planSummary.Text = $"К переносу: {plan.Moves.Count}. К созданию: {plan.ToCreate.Count}. " +
                $"Уже на месте: {plan.Rows.Sum(row => row.AlreadyAssigned)}. Пропуски: {plan.Rows.Sum(row => row.Blocked)}. Без правила: {plan.Unmatched}.";
            apply.IsEnabled = plan.HasChanges;
            tabs.SelectedItem = planTab;
            Report(message);
        }

        private void SetBusy(bool busy) => root.IsEnabled = !busy;

        private void Report(string message, bool isError = false)
        {
            status.Text = message;
            status.Foreground = isError ? Brushes.Firebrick : Brushes.DimGray;
        }
    }
}
