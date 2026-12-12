using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Data;

namespace Reinforcement
{
    public partial class WPF_FOP : Window
    {
        private ExternalCommandData _externalCommandData;
        private ObservableCollection<FopParameterItem> _allFopParams;
        private ICollectionView _fopParamsView;

        public static string FOPWriters = "ЕС_Автор,ЕС_Посл Автор";
        public static bool _identity = true;
        public static bool _igeneral = false;
        public static bool _idata = false;
        public static bool _itext = false;
        public static bool _createInFopIfMissing = true;

        public WPF_FOP(ExternalCommandData commandData)
        {
            InitializeComponent();
            _externalCommandData = commandData;
            InitialData();
            LoadFopParameters();
        }

        private void InitialData()
        {
            namesFop.Text = FOPWriters;
            chkCreateInFop.IsChecked = _createInFopIfMissing;

            // Группы параметров в проекте
            var groups = new List<ParameterGroupItem>
            {
                new ParameterGroupItem { DisplayName = "Идентификация", Group = BuiltInParameterGroup.PG_IDENTITY_DATA },
                new ParameterGroupItem { DisplayName = "Общие",          Group = BuiltInParameterGroup.PG_GENERAL },
                new ParameterGroupItem { DisplayName = "Данные",         Group = BuiltInParameterGroup.PG_DATA },
                new ParameterGroupItem { DisplayName = "Текст",          Group = BuiltInParameterGroup.PG_TEXT }
            };
            cmbParameterGroup.ItemsSource = groups;
            cmbParameterGroup.SelectedValuePath = "Group";

            if (_igeneral) cmbParameterGroup.SelectedValue = BuiltInParameterGroup.PG_GENERAL;
            else if (_idata) cmbParameterGroup.SelectedValue = BuiltInParameterGroup.PG_DATA;
            else if (_itext) cmbParameterGroup.SelectedValue = BuiltInParameterGroup.PG_TEXT;
            else cmbParameterGroup.SelectedValue = BuiltInParameterGroup.PG_IDENTITY_DATA;

            // Типы данных для создания параметра в ФОП (Revit 2022+)
            var specTypes = new List<SpecTypeItem>
            {
                new SpecTypeItem { DisplayName = "Текст",   SpecTypeId = SpecTypeId.String.Text },
                new SpecTypeItem { DisplayName = "Число",   SpecTypeId = SpecTypeId.Number },
                new SpecTypeItem { DisplayName = "Целое",   SpecTypeId = SpecTypeId.Int.Integer },
                new SpecTypeItem { DisplayName = "Длина",   SpecTypeId = SpecTypeId.Length },
                new SpecTypeItem { DisplayName = "Площадь", SpecTypeId = SpecTypeId.Area },
                new SpecTypeItem { DisplayName = "Объём",   SpecTypeId = SpecTypeId.Volume },
                new SpecTypeItem { DisplayName = "Угол",    SpecTypeId = SpecTypeId.Angle },
                new SpecTypeItem { DisplayName = "Да/Нет",  SpecTypeId = SpecTypeId.Boolean.YesNo }
            };
            cmbSpecType.ItemsSource = specTypes;
            cmbSpecType.SelectedIndex = 0;
        }

        private void LoadFopParameters()
        {
            _allFopParams = new ObservableCollection<FopParameterItem>();
            try
            {
                var defFile = _externalCommandData.Application.Application.OpenSharedParameterFile();
                if (defFile != null)
                {
                    foreach (DefinitionGroup group in defFile.Groups)
                    {
                        foreach (Definition def in group.Definitions)
                        {
                            _allFopParams.Add(new FopParameterItem
                            {
                                Name = def.Name,
                                GroupName = group.Name,
                                IsSelected = false
                            });
                        }
                    }
                }
                else
                {
                    TaskDialog.Show("Внимание",
                        "Файл общих параметров не найден. Список параметров будет пуст.");
                }
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Ошибка", "Не удалось прочитать ФОП: " + ex.Message);
            }

            _fopParamsView = CollectionViewSource.GetDefaultView(_allFopParams);
            _fopParamsView.Filter = FilterFopParams;
            lstFopParams.ItemsSource = _fopParamsView;
        }

        private void txtSearch_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            _fopParamsView?.Refresh();
        }

        private bool FilterFopParams(object obj)
        {
            if (!(obj is FopParameterItem item)) return false;
            string search = txtSearch.Text?.Trim();
            if (string.IsNullOrEmpty(search)) return true;
            string s = search.ToLowerInvariant();
            return (item.Name?.ToLowerInvariant().Contains(s) == true)
                || (item.GroupName?.ToLowerInvariant().Contains(s) == true);
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            var selectedGroup = (BuiltInParameterGroup)cmbParameterGroup.SelectedValue;
            _identity = selectedGroup == BuiltInParameterGroup.PG_IDENTITY_DATA;
            _igeneral = selectedGroup == BuiltInParameterGroup.PG_GENERAL;
            _idata = selectedGroup == BuiltInParameterGroup.PG_DATA;
            _itext = selectedGroup == BuiltInParameterGroup.PG_TEXT;

            _createInFopIfMissing = chkCreateInFop.IsChecked == true;
            var specType = (cmbSpecType.SelectedItem as SpecTypeItem)?.SpecTypeId;

            // 1. Имена из текстового поля
            var names = namesFop.Text
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => !string.IsNullOrEmpty(s))
                .ToList();

            // 2. Имена из отмеченных чекбоксов (без дубликатов)
            if (_allFopParams != null)
            {
                foreach (var item in _allFopParams)
                {
                    if (item.IsSelected && !names.Contains(item.Name))
                        names.Add(item.Name);
                }
            }

            // Сохраняем общий список для следующего открытия
            FOPWriters = string.Join(",", names);

            if (names.Count > 0)
            {
                foreach (string paramName in names)
                {
                    if (_createInFopIfMissing && specType != null)
                    {
                        FopAdd.EnsureDefinitionInFop(_externalCommandData, paramName, specType);
                    }
                    FopAdd.RegParameter(_externalCommandData, paramName, selectedGroup);
                }
            }

            DialogResult = true;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        // ---------- Вспомогательные модели ----------

        private class ParameterGroupItem
        {
            public string DisplayName { get; set; }
            public BuiltInParameterGroup Group { get; set; }
        }

        private class SpecTypeItem
        {
            public string DisplayName { get; set; }
            public ForgeTypeId SpecTypeId { get; set; }
        }

        public class FopParameterItem
        {
            public string Name { get; set; }
            public string GroupName { get; set; }
            public bool IsSelected { get; set; }
        }
        private void btnResetChecks_Click(object sender, RoutedEventArgs e)
        {
            if (_allFopParams == null) return;
            foreach (var item in _allFopParams)
                item.IsSelected = false;

            // Чтобы чекбоксы визуально обновились, т.к. INotifyPropertyChanged не реализован
            lstFopParams.Items.Refresh();
        }
    }
}