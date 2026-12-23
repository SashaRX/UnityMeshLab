// GuideWords.cs — the few words the guide's own pane and the Start tab need round the
// pages, in the language the pages are read in. The interface of the tabs stays English;
// the guide explains it in the reader's language, and so do the buttons of the guide.
using System.Collections.Generic;

namespace SashaRX.UnityMeshLab
{
    internal static class GuideWords
    {
        static readonly Dictionary<string, string> Russian = new Dictionary<string, string>
        {
            ["Contents"] = "Содержание",
            ["Every page and lesson of the guide."] = "Все страницы и уроки руководства.",
            ["Close"] = "Закрыть",
            ["Close the guide. The Guide button in the row of tabs opens it again."] = "Закрыть руководство. Снова открыть: кнопка Guide в строке вкладок.",
            ["This tab"] = "Эта вкладка",
            ["The page about the tab shown."] = "Страница об открытой вкладке.",
            ["Lesson"] = "Урок",
            ["Lessons"] = "Уроки",
            ["Start the lesson"] = "Начать урок",
            ["Pages"] = "Страницы",
            ["Take the job step by step: the lesson points at each control in the window."] = "Пройти работу по шагам: урок показывает в окне каждую нужную кнопку.",
            ["{0} min"] = "{0} мин",
            ["Step {0} of {1}"] = "Шаг {0} из {1}",
            ["Next"] = "Дальше",
            ["Back"] = "Назад",
            ["Finish"] = "Готово",
            ["Stop the lesson"] = "Прервать урок",
            ["Back to the lesson"] = "Вернуться к уроку",
            ["Done"] = "Сделано",
            ["The work was cancelled or stopped by an error, so there is no result yet. Press the button again, or go on without it."] =
                "Работа отменена или остановлена ошибкой, результата пока нет. Нажмите кнопку ещё раз или идите дальше без него.",
            ["Go to the next step."] = "К следующему шагу.",
            ["Go to the step before."] = "К предыдущему шагу.",
            ["Open the tab"] = "Открыть вкладку",
            ["This step is in the tab {0}."] = "Этот шаг выполняется на вкладке {0}.",
            ["Open this first"] = "Сначала откройте это",
            ["Press this"] = "Нажмите это",
            ["Look here"] = "Смотрите сюда",
            ["Wait: the work is running"] = "Подождите: идёт работа",
            ["It is off now: point at it to read why"] = "Сейчас выключено: наведите курсор, подсказка скажет почему",
            ["What this step is about is not in the window now. No model is shown, a step before was left out, or your model does not need this step."] =
                "Того, о чём этот шаг, сейчас нет в окне. Модель не показана, один из прошлых шагов пропущен или вашей модели этот шаг не нужен.",
            ["Under the pointer"] = "Под курсором",
            ["Point at a control in the window to read what it does."] = "Наведите курсор на элемент окна, чтобы прочитать, что он делает.",
            ["Nothing is written about it yet."] = "Описания пока нет.",
            ["The guide has no page about this tab yet. Below is the page about the window."] =
                "Страницы об этой вкладке пока нет. Ниже страница об окне.",
            ["Links"] = "Ссылки",
            ["Reading the guide…"] = "Читаю руководство…",
            ["This copy of the package came without the guide. It is on the package's page on GitHub."] =
                "В этой копии пакета нет руководства. Оно есть на странице пакета на GitHub.",
            ["What do you want to do?"] = "Что нужно сделать?",
            ["New here?"] = "Впервые здесь?",
            ["Take the tour of the window"] = "Обзорный тур по окну",
            ["Five minutes: how to show a model, find a tab, check a result and save it."] =
                "Пять минут: как показать модель, найти вкладку, проверить результат и сохранить его.",
            ["Read the guide"] = "Открыть руководство",
            ["The guide opens beside the tabs and follows the one you are in."] = "Руководство откроется рядом с вкладкой и будет переключаться вместе с ней.",
            ["Language of the guide"] = "Язык руководства",
            ["Open"] = "Открыть",
            ["Whole jobs"] = "Работа целиком",
            ["Read"] = "Читать",
            ["No model is shown"] = "Модель не выбрана",
            ["Select an object with a mesh or a LODGroup in the Hierarchy. The tabs of Model and Surface work on it."] =
                "Выделите в Hierarchy объект с мешем или LODGroup. С ним работают вкладки групп Model и Surface.",
            ["'{0}' has no LODGroup"] = "У объекта «{0}» нет LODGroup",
            ["Its meshes can be shown together as they are, as one level."] = "Его меши можно показать вместе как есть, одним уровнем.",
            ["Show Its Meshes ({0})"] = "Показать его меши ({0})",
            ["Shown now: {0}"] = "Сейчас показана модель: {0}",
            ["LOD levels: {0}"] = "Уровней LOD: {0}",
            ["No LOD levels"] = "Уровней LOD нет",
            ["FBX: {0}"] = "FBX: {0}",
            ["No FBX file: results stay in the scene"] = "Без файла FBX: результат остаётся в сцене",
        };

        internal static string Of(string english) =>
            GuideLibrary.Language == GuideLanguage.Russian && Russian.TryGetValue(english, out string russian) ? russian : english;

        internal static string Of(string english, params object[] values) => string.Format(Of(english), values);
    }
}
