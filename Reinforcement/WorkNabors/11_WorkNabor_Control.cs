using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
namespace Reinforcement
{
    public enum ETypeWorkNabor
    { 
        None=0,
        Otdel,//конкретного отдела набор
        GeneralLevels,
        GeneralWorkNabor,
    }

    public struct ElementWorkNabor
    {
        public string Name;
        public EUserOtdel OtdelWorkNabor;
        public ETypeWorkNabor ETypeWorkNabor;
        
    }

    public static class WorkNabor_Control
    {
        public static bool ExistPossibleViewsAndPastControl(Document doc)
        {
            //проверка активного вида есть ли он вообще
            //иначе Messga даст ошибку return false
            return true;
        }
        public static void ControlWorkNabor(Document doc)
        {
            if(!ExistPossibleViewsAndPastControl(doc)) { return; }
            var CurrentWorkNabor = GetOtdelWorkNabor(doc);
            if (string.IsNullOrEmpty(CurrentWorkNabor.Name) || CurrentWorkNabor.OtdelWorkNabor== EUserOtdel.None)
            {
                //нет рабочего набора или отдел рабочего набора не определен
                return;
            }

            //проверка отдела, если отдел None or Ingeneer надо уточнить отдел
            ControlOtdel();

            //проверяем имя файла
            var otdelFile = GetOtdelFileName(doc);
            if(otdelFile== EUserOtdel.None ) {return; }

            if (UndefinedUser()) { return; }//пользователь не определен 

            var CurrentOtdelUser = App.EUserOtdel;

            //Файл конструкторов и пользователь - конструктор
            if (CurrentOtdelUser == otdelFile) { return; } //внутри конструктор внутри файла КР может делать что угодно

            if(CurrentWorkNabor.ETypeWorkNabor == ETypeWorkNabor.Otdel && CurrentWorkNabor.OtdelWorkNabor!= CurrentOtdelUser)
            {
                //значит мы не в своем рабочем наборе, в чужом файле
                ShowErrorWorkNabor(CurrentWorkNabor.Name);
            }

            //теперь ищем к какому Отделу данный рабочий набор принадлежит
            
        }

        public static void ShowErrorWorkNabor(string activeName)
        {
            TaskDialog dialog = new TaskDialog("Внимание: не тот рабочий набор");
            dialog.MainInstruction = "Вы находитесь не в том рабочем наборе!";

            dialog.MainContent =
                $"Текущий активный набор: «{activeName}»\n\n" +
                "Работа в этом наборе может привести к конфликтам или ошибкам.\n" +
                "Пожалуйста, переключитесь на правильный рабочий набор перед продолжением.";

            // Можно добавить иконку и кнопки
            dialog.CommonButtons = TaskDialogCommonButtons.Ok;
            dialog.DefaultButton = TaskDialogResult.Ok;

            dialog.Show();
        }


        /// <summary>
        /// Возвращает специализацию самого файла КР, АР или др он
        /// </summary>
        /// <param name="doc"></param>
        /// <returns></returns>
        public static EUserOtdel GetOtdelFileName(Document doc)
        {
            EUserOtdel EUserOtdelFileName = EUserOtdel.None;// отдел самомго файла КР_Дом1 - значит 
            var fileInfo = RevitAPIDoc.GetDocumentInfo(doc);
            if (fileInfo == null)
            {
                return EUserOtdelFileName;
            }
            string fileName = fileInfo.FileName;
            if (string.IsNullOrEmpty(fileName))
            {
                return EUserOtdelFileName;
            }
            
            foreach (var fpd in App.DictOtdelAndPrefixNameFile)
            {
                bool proxod = false;
                foreach (var fp in fpd.Value)
                {
                    if (fileName.StartsWith(fp))
                    {
                        EUserOtdelFileName=fpd.Key;
                        return EUserOtdelFileName;
                    }
                }
            }
            return EUserOtdelFileName;
        }
        public static ElementWorkNabor GetOtdelWorkNabor(Document doc)
        {
            EUserOtdel eWorkNabor = EUserOtdel.None;// рабочий набор например КР_кубики
            ETypeWorkNabor eTypeWorkNabor = ETypeWorkNabor.None;// например раб набор1 ?? то генерал

            string nameWorkNabor = GetActiveWorksetNameSafe(doc);

            ElementWorkNabor answer = new ElementWorkNabor() { Name = nameWorkNabor, OtdelWorkNabor=eWorkNabor, ETypeWorkNabor= eTypeWorkNabor };
            if (string.IsNullOrEmpty(nameWorkNabor))
            {
                return answer;
            }

            //это общий рабочий набор
            foreach (var fpd in App.GeneralWorkNaborsPrefix)
            {
                if(nameWorkNabor.Contains(fpd.Value))
                {
                    answer.ETypeWorkNabor=fpd.Key;
                    return answer;
                }
            }

            foreach (var fpd in App.DictOtdelAndPrefixNameFile)
            {
                bool proxod = false;
                foreach (var fp in fpd.Value)
                {
                    if (nameWorkNabor.StartsWith(fp))
                    {
                        answer.ETypeWorkNabor = ETypeWorkNabor.Otdel;
                        answer.OtdelWorkNabor = fpd.Key;
                       
                        return answer;
                    }
                }
            }

            return answer;
        }
        /// <summary>
        /// неизвестная конфигурация
        /// </summary>
        /// <returns></returns>
        public static bool UndefinedUser()
        {
            var CurrentOtdel = App.EUserOtdel;

            if (CurrentOtdel == EUserOtdel.None || CurrentOtdel == EUserOtdel.Engineer) { return true; }
            return false;
        }
        /// <summary>
        /// окно с установкой конфигурации
        /// </summary>
        public static void ControlOtdel()
        {
            if(!UndefinedUser())
            {
                return;
            }

            //иначе выводим окно WPF настройти отдел

        }

        /// <summary>
        /// Безопасно возвращает имя активного рабочего набора.
        /// Возвращает null, если документ невалиден, доступ запрещён
        /// или произошла любая другая ошибка.
        /// </summary>
        public static string GetActiveWorksetNameSafe(Document doc)
        {
            // 1. Проверка входного документа
            if (doc == null || !doc.IsValidObject)
                return null;
            //if (!doc.IsWorkshared)
            //{
            //    // Совместная работа не включена. Активный набор всё равно есть
            //    // (набор по умолчанию), но возможно, вам нужно другое поведение.
            //}
            try
            {
                // 2. Получаем таблицу рабочих наборов
                WorksetTable table = doc.GetWorksetTable();
                if (table == null)
                    return null; // крайне маловероятно, но защищаемся

                // 3. Получаем Id активного набора
                WorksetId activeId = table.GetActiveWorksetId();

                // 4. Ищем сам набор по Id
                Workset activeWorkset = table.GetWorkset(activeId);

                // 5. Возвращаем имя или null, если набор не найден
                return activeWorkset?.Name;
            }
            catch (Exception ex)
            {
                // Логируем ошибку, если это необходимо
                // Debug.WriteLine($"Не удалось получить активный рабочий набор: {ex.Message}");
                return null;
            }
        }

    }
}
