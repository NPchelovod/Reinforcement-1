using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using View = Autodesk.Revit.DB.View;
namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class FopAdd : IExternalCommand
    {
        
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            RevitAPI.Initialize(commandData);

            RegParameter(commandData, PeriodicHandler.NameAvtor, BuiltInParameterGroup.PG_IDENTITY_DATA);
            RegParameter(commandData, PeriodicHandler.NameSoAvtor, BuiltInParameterGroup.PG_IDENTITY_DATA);
            return Result.Succeeded;
        }
        public static Definition GetDifinition(ExternalCommandData commandData, string name)
        {
            DefinitionFile sharedParamsFile = commandData.Application.Application.OpenSharedParameterFile();
            if (sharedParamsFile == null)
            {
                TaskDialog.Show("Ошибка", "Файл общих параметров не найден");
                return null;
            }
            foreach (DefinitionGroup group in sharedParamsFile.Groups)
            {
                foreach (Definition definition in group.Definitions)
                {
                    if (definition.Name == name)
                    {
                        return definition;
                    }
                }
            }
            return null;
        }

        public static bool RegParameter(ExternalCommandData commandData, string name, BuiltInParameterGroup builtInParameterGroup, bool allCat = true)
        {
            Definition definition = GetDifinition(commandData, name);
            if(definition == null) { return  false; }
            Document doc = RevitAPI.Document;

            // Проверяем, есть ли уже привязка для этого параметра
            // Способ 1: через итерацию BindingMap
            DefinitionBindingMapIterator it = doc.ParameterBindings.ForwardIterator();
            while (it.MoveNext())
            {
                if (it.Key.Name == name)
                {
                    // Параметр уже привязан – выходим
                    TaskDialog.Show("Информация", $"Параметр '{name}' уже привязан в проекте.");
                    return true; // или false, в зависимости от логики
                }
            }
            //CategorySet categories = commandData.Application.Application.Create.NewCategorySet();
            //foreach (var category in RegisterAutoFillUpdater.BuiltInCategorys)
            //{
            //    categories.Insert(doc.Settings.Categories.get_Item(category));
            //}



            CategorySet categories2 = GetCategories(commandData, doc, allCat);
            using (Transaction t = new Transaction(doc, "Привязка параметра"))
            {
                t.Start();

                
                //foreach (var category in RegisterAutoFillUpdater.BuiltInCategorys)
                //{
                //    categories.Insert(doc.Settings.Categories.get_Item(category));
                //}

                // Создаём привязку (InstanceBinding или TypeBinding)
                InstanceBinding binding = commandData.Application.Application.Create.NewInstanceBinding(categories2);
              
                // Вставляем определение в BindingMap проекта
                doc.ParameterBindings.Insert(definition, binding, builtInParameterGroup);

                t.Commit();
            }
            return true;

        }

        public static CategorySet GetCategories(ExternalCommandData commandData, Document doc, bool allCat=true)
        {
            CategorySet categories = commandData.Application.Application.Create.NewCategorySet();

            if (allCat)
            {
                Categories allCategories = doc.Settings.Categories;
                foreach (Category cat in allCategories)
                {
                    // Пропускаем категории, которые не могут иметь общие параметры
                    if (cat.AllowsBoundParameters)
                        categories.Insert(cat);
                }
            }
            else
            {
                foreach (var category in RegisterAutoFillUpdater.BuiltInCategorys)
                {
                    categories.Insert(doc.Settings.Categories.get_Item(category));
                }
            }
            return categories;
        }
        /// <summary>
        /// Проверяет наличие определения параметра в ФОП и при отсутствии создаёт его.
        /// </summary>
        public static void EnsureDefinitionInFop(ExternalCommandData commandData, string parameterName)
        {
            // Открываем файл общих параметров
            DefinitionFile sharedParamsFile = commandData.Application.Application.OpenSharedParameterFile();
            if (sharedParamsFile == null)
            {
                TaskDialog.Show("Ошибка", "Файл общих параметров не найден. Создание параметра в ФОП невозможно.");
                return;
            }

            // Ищем определение во всех группах
            Definition existingDefinition = null;
            foreach (DefinitionGroup group in sharedParamsFile.Groups)
            {
                foreach (Definition definition in group.Definitions)
                {
                    if (definition.Name == parameterName)
                    {
                        existingDefinition = definition;
                        break;
                    }
                }
                if (existingDefinition != null) break;
            }

            // Если определение уже есть — ничего не делаем
            if (existingDefinition != null) return;

            // Определения нет — создаём новое в группе по умолчанию (или можно запросить имя группы)
            // Для простоты используем первую группу или создаём группу "Общие"
            DefinitionGroup targetGroup = sharedParamsFile.Groups.get_Item("Общие");
            if (targetGroup == null)
            {
                targetGroup = sharedParamsFile.Groups.Create("Общие");
            }

            // Создаём определение. Тип данных — Text (можно вынести в настройки)
            ExternalDefinitionCreationOptions options = new ExternalDefinitionCreationOptions(
                parameterName,
                SpecTypeId.String.Text // для Revit 2022+; для старых версий используйте ParameterType.Text
            );
            options.Visible = true;
            options.UserModifiable = true;

            targetGroup.Definitions.Create(options);
        }
        /// <summary>
        /// Проверяет наличие определения параметра в ФОП и, если его нет, создаёт с заданным типом.
        /// </summary>
        public static void EnsureDefinitionInFop(ExternalCommandData commandData,
                                                 string parameterName,
                                                 ForgeTypeId specTypeId)
        {
            DefinitionFile sharedParamsFile = commandData.Application.Application.OpenSharedParameterFile();
            if (sharedParamsFile == null)
            {
                TaskDialog.Show("Ошибка",
                    "Файл общих параметров не найден. Создание параметра в ФОП невозможно.");
                return;
            }

            // Проверяем, существует ли уже определение
            foreach (DefinitionGroup group in sharedParamsFile.Groups)
            {
                foreach (Definition definition in group.Definitions)
                {
                    if (definition.Name == parameterName) return;
                }
            }

            // Ищем группу "Общие" или создаём её
            DefinitionGroup targetGroup = null;
            foreach (DefinitionGroup g in sharedParamsFile.Groups)
            {
                if (g.Name == "Общие") { targetGroup = g; break; }
            }
            if (targetGroup == null)
                targetGroup = sharedParamsFile.Groups.Create("Общие");

            // Создаём определение с заданным типом данных
            var options = new ExternalDefinitionCreationOptions(parameterName, specTypeId)
            {
                Visible = true,
                UserModifiable = true
            };
            targetGroup.Definitions.Create(options);
        }

    }
}
