using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Autodesk.Revit.DB;

namespace Reinforcement.Worksets
{
    public partial class WorksetRuleEditor : Window
    {
        private readonly List<CategoryChoice> _choices;

        private sealed class CategoryChoice
        {
            public BuiltInCategory Value { get; set; }
            public string Label { get; set; }
            public bool IsChecked { get; set; }
        }

        internal WorksetRule Rule { get; private set; }

        internal WorksetRuleEditor(WorksetRule rule, IReadOnlyDictionary<BuiltInCategory, string> modelCategories,
            IEnumerable<string> worksets)
        {
            Rule = rule?.Copy() ?? new WorksetRule();
            var labels = modelCategories.ToDictionary(pair => pair.Key, pair => pair.Value);
            foreach (var category in Rule.Categories)
                if (!labels.ContainsKey(category)) labels.Add(category, category.ToString());

            _choices = labels.Select(pair => new CategoryChoice
                { Value = pair.Key, Label = pair.Value, IsChecked = Rule.Categories.Contains(pair.Key) })
                .OrderBy(choice => choice.Label, StringComparer.CurrentCultureIgnoreCase).ToList();

            InitializeComponent();
            enabled.IsChecked = Rule.IsEnabled;
            target.ItemsSource = worksets.Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name).ToArray();
            target.Text = Rule.WorksetName ?? "";
            family.Text = Rule.FamilyNameContains ?? "";
            includeType.Text = Rule.TypeNameContains ?? "";
            excludeType.Text = Rule.TypeNameExcludes ?? "";
            fileName.Text = Rule.LinkNameContains ?? "";
            kind.ItemsSource = Enum.GetValues(typeof(WorksetRuleKind)).Cast<WorksetRuleKind>().Select(WorksetRule.KindLabel);
            kind.SelectedIndex = (int)Rule.Kind;
            categories.ItemsSource = _choices;
        }

        private void Kind_Changed(object sender, SelectionChangedEventArgs args)
        {
            if (categoryPicker == null) return;
            bool isModel = kind.SelectedIndex == (int)WorksetRuleKind.ModelCategory;
            familyFilter.Visibility = categoryPicker.Visibility = isModel ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            fileFilter.Visibility = isModel ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
        }

        private void CategorySearch_Changed(object sender, TextChangedEventArgs args)
        {
            if (categories?.ItemsSource == null) return;
            string search = categorySearch.Text.Trim();
            CollectionViewSource.GetDefaultView(categories.ItemsSource).Filter = item =>
            {
                var choice = (CategoryChoice)item;
                return choice.Label.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                    choice.Value.ToString().IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
            };
        }

        private void Save_Click(object sender, RoutedEventArgs args)
        {
            Rule.Kind = (WorksetRuleKind)kind.SelectedIndex;
            bool isModel = Rule.Kind == WorksetRuleKind.ModelCategory;
            Rule.WorksetName = target.Text;
            Rule.IsEnabled = enabled.IsChecked == true;
            Rule.FamilyNameContains = isModel ? family.Text : null;
            Rule.LinkNameContains = isModel ? null : fileName.Text;
            Rule.Categories = isModel ? _choices.Where(choice => choice.IsChecked).Select(choice => choice.Value).ToList()
                : new List<BuiltInCategory>();
            Rule.TypeNameContains = includeType.Text;
            Rule.TypeNameExcludes = excludeType.Text;
            try
            {
                Rule.Validate();
                DialogResult = true;
            }
            catch (InvalidOperationException ex) { error.Text = ex.Message; }
        }
    }
}
