using System;
using System.Text.RegularExpressions;
using System.Collections.Generic;

using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.EditorInput;

namespace LayoutsFromModel
{
    /// <summary>
    /// Класс для создания листов
    /// </summary>
    public class LayoutCreator
    {
        public const int MaximumPaperLayoutCount = 255;

        Database wdb;
        Editor ed;
        int counter;

        /// <summary>
        /// Создаёт обработчик листов текущего чертежа.
        /// </summary>
        public LayoutCreator()
        {
            this.wdb = HostApplicationServices.WorkingDatabase;
            this.ed = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument.Editor;
            counter = 1;
        }

        /// <summary>
        /// Возвращает количество листов пространства листа в текущем чертеже.
        /// Вкладка модели в результат не включается.
        /// </summary>
        public int GetPaperLayoutCount()
        {
            int layoutCount = 0;

            using (Transaction tr = wdb.TransactionManager.StartTransaction())
            {
                DBDictionary dictionary =
                    (DBDictionary)tr.GetObject(wdb.LayoutDictionaryId, OpenMode.ForRead);

                foreach (DBDictionaryEntry entry in dictionary)
                {
                    Layout layout = (Layout)tr.GetObject(entry.Value, OpenMode.ForRead);
                    if (!layout.ModelType)
                    {
                        layoutCount++;
                    }
                }

                tr.Commit();
            }

            return layoutCount;
        }

        /// <summary>
        /// Метод создаёт Layout по заданным параметрам
        /// </summary>
        /// <param name="borders">Границы выделенной области в пространстве модели</param>
        public bool CreateLayout(DrawingBorders borders)
        {
            var viewportIds = new List<ObjectId>();
            bool result = CreateLayout(borders, viewportIds, null);
            SetViewportsEnabled(viewportIds, true);
            return result;
        }

        /// <summary>
        /// Создаёт Layout и проверяет запрос отмены между безопасными этапами.
        /// Начатый Layout всегда доводится до корректного состояния.
        /// </summary>
        /// <param name="borders">Границы выделенной области в пространстве модели.</param>
        /// <param name="viewportIds">Идентификаторы созданных видовых экранов.</param>
        /// <param name="isCancellationRequested">Проверка запроса отмены.</param>
        /// <returns>False, если после проверки нужно прекратить создание листов.</returns>
        public bool CreateLayout(DrawingBorders borders, List<ObjectId> viewportIds, Func<bool> isCancellationRequested)
        {
            if (CancellationRequested(isCancellationRequested))
                return false;

            bool stopAfterCurrentLayout = false;

            // получаем название листа
            string layoutName = CheckLayoutName(borders.Name);
            // получаем/объявляем классы листа
            LayoutManager lm = LayoutManager.Current;
            Layout layout;
            // объявляем поворот листа 
            PlotRotation rotation = 0;

            using (Transaction tr = this.wdb.TransactionManager.StartTransaction())
            {
                try
                {
                    layout = tr.GetObject(lm.CreateLayout(layoutName), OpenMode.ForWrite) as Layout;
                }
                catch (Exception ex)
                {
                    throw new Exception(string.Format("Ошибка создания Layout {0}\n{1}", layoutName, ex.Message));
                }

                // получаем данные для создания настроек плоттера
                PlotSettings ps = ImportPlotSettings(borders, tr);
                // копируем их в созданные лист
                layout.CopyFrom(ps);
                // получаем данные о повороте листа
                rotation = ps.PlotRotation;

                tr.Commit();
            }

            stopAfterCurrentLayout = CancellationRequested(isCancellationRequested);

            // эту херню необходимо вынести из транзакции, иначе AutoCAD2016 получает Exception(eSetFailed)
            // © https://adn-cis.org/forum/index.php?topic=2723.msg12312#msg12312
            lm.CurrentLayout = layout.LayoutName;

            // получаем размеры листа
            double x = layout.PlotPaperSize.X;
            double y = layout.PlotPaperSize.Y;

            // если лист повёрнут: меняем координаты местами
            if (rotation == PlotRotation.Degrees090)
            {
                x = layout.PlotPaperSize.Y;
                y = layout.PlotPaperSize.X;
            }

            // пишем пользователю о создании листа и зуммируем чтобы выглядело эстетично
            this.ed.WriteMessage("\nСоздаётся лист \"{0}\" размером: {1}x{2} \n", layout.LayoutName, x, y);
            this.ed.ZoomWindow(new Point3d(0, 0, 0), new Point3d(x, y, 0));

            if (!stopAfterCurrentLayout)
                stopAfterCurrentLayout = CancellationRequested(isCancellationRequested);

            using (Transaction tr = this.wdb.TransactionManager.StartTransaction())
            {
                var viewport = CreateViewport(layout, borders, tr);
                viewportIds.Add(viewport.ObjectId);
                tr.Commit();
            }

            if (!stopAfterCurrentLayout)
                stopAfterCurrentLayout = CancellationRequested(isCancellationRequested);

            return !stopAfterCurrentLayout;
        }

        /// <summary>
        /// Метод создаёт Viewport на заданном Layout, в размер листа
        /// </summary>
        /// <param name="layout">Layout, на котором создаётся viewport</param>
        /// <param name="borders">Границы выделенной области в модели</param>
        public Viewport CreateViewport(Layout layout, DrawingBorders borders, Transaction tr)
        {
            int vpCount = layout.GetViewports().Count;
            if (vpCount == 0)
            {
                throw new Exception(string.Format("Layout {0} не инициализирован", layout.LayoutName));
                // Если еще нет ни одного Viewport у Layout, то нужно его инициализировать
                // layout.UpgradeOpen();
                // layout.Initialize();
                // layout.DowngradeOpen();
                // vpCount = layout.GetViewports().Count;
            }
            Viewport viewport;
            if (vpCount == 1)
            {
                BlockTableRecord paperSpace =
                    (BlockTableRecord)tr.GetObject(layout.BlockTableRecordId, OpenMode.ForWrite);
                viewport = new Viewport();
                viewport.SetDatabaseDefaults();
                paperSpace.AppendEntity(viewport);
                tr.AddNewlyCreatedDBObject(viewport, true);
                // viewport.On = true; // вот это заставляет вьюпорты обновляться и создаваться очень-очень долго
            }
            else
            {
                string exceptionMessage = "Не удалось получить вьюпорт!";
                ObjectId viewportId = layout.GetViewports()[vpCount - 1];
                if (viewportId.IsNull)
                    throw new Exception(exceptionMessage);

                viewport = (Viewport)tr.GetObject(viewportId, OpenMode.ForWrite);
                if (viewport == null)
                    throw new Exception(exceptionMessage);
            }
            // Высоту и ширину вьюпорта выставляем в размер выделенной области
            viewport.Height = borders.Height / borders.ScaleFactor;
            viewport.Width = borders.Width / borders.ScaleFactor;
            viewport.CenterPoint = new Point3d(viewport.Width / 2 + layout.PlotOrigin.X,
                                              viewport.Height / 2 + layout.PlotOrigin.Y,
                                              0);
            viewport.ViewTarget = borders.Center;
            viewport.ViewHeight = borders.Height;
            viewport.ViewCenter = Point2d.Origin;
            // Viewport twist rotates WCS into DCS. To align a frame rotated
            // counterclockwise in WCS with the viewport axes, use the opposite angle.
            viewport.TwistAngle = -borders.RotationZ;
            viewport.Locked = Configuration.AppConfig.Instance.LockViewPorts;
            viewport.On = false;

            return viewport;
        }

        /// <summary>
        /// Переключает параметр "Вкл" для коллекции видовых экранов.
        /// </summary>
        /// <param name="viewportIds">Коллекция видовых экранов</param>
        internal void SetViewportsEnabled(ICollection<ObjectId> viewportIds, bool enabled)
        {
            if (viewportIds.Count == 0)
                return;

            using (Transaction tr = this.wdb.TransactionManager.StartTransaction())
            {
                foreach (ObjectId viewportId in viewportIds)
                {
                    Viewport viewport = (Viewport)tr.GetObject(viewportId, OpenMode.ForWrite);
                    viewport.On = enabled;
                }

                tr.Commit();
            }
        }

        /// <summary>
        /// Запрос отмены операции пользователем в момент генерации листов и видовых экранов.
        /// </summary>
        /// <param name="isCancellationRequested"></param>
        private static bool CancellationRequested(Func<bool> isCancellationRequested)
        {
            return isCancellationRequested != null && isCancellationRequested();
        }

        /// <summary>
        /// Проверка корректности желаемого имени листа
        /// Если лист с желаемым именем уже существует, к данному имени добавится "(1)"
        /// Если и это имя уже есть - цифра в скобках будет увеличиваться, пока не будет найден
        /// уникальный вариант. Также данная функция обрабатывает "грязные" символы
        /// </summary>
        /// <param name="inputName">Название листа</param>
        /// <returns>Корректное имя листа</returns>
        private string CheckLayoutName(string inputName)
        {
            string templateFormat = "{0}({1})";
            string layoutName = Regex.Replace(inputName, @"(=|,|;|\@|:|\?|\*|\[|\]|<|>|#|""|%|\/|\||\\)", "");
            if (string.IsNullOrEmpty(layoutName)) layoutName = string.Format("Y{0}", this.counter);

            using (Transaction tr = this.wdb.TransactionManager.StartTransaction())
            {
                // Проверяем на наличие листа с указанным именем
                DBDictionary layoutsDic = (DBDictionary)tr.GetObject(wdb.LayoutDictionaryId, OpenMode.ForRead);
                if (layoutsDic.Contains(layoutName))
                {
                    // Если есть - добавляем номер в скобках, итерируем номер, пока имя не станет уникальным
                    int dublicateLayoutIndex = 1;
                    while (layoutsDic.Contains(string.Format(templateFormat, layoutName, dublicateLayoutIndex)))
                    {
                        ++dublicateLayoutIndex;
                    }
                    layoutName = string.Format(templateFormat, layoutName, dublicateLayoutIndex);
                }
                tr.Commit();
            }
            ++this.counter;
            return layoutName;
        }

        /// <summary>
        /// Метод добавляет из объекта границ чертежа новые
        /// именованые настройки печати в файл, если таковых там нет
        /// </summary>
        /// <param name="borders">Объект границ чертежа</param>
        /// <param name="tr">Текущая транзакция</param>
        /// <returns>Настройки печати, соответствующие границам чертежа</returns>
        private PlotSettings ImportPlotSettings(DrawingBorders borders, Transaction tr)
        {
            PlotSettings ps = new PlotSettings(false);
            ps.CopyFrom(borders.PSInfo.PSettings);

            DBDictionary psDict = (DBDictionary)tr.GetObject(this.wdb.PlotSettingsDictionaryId,
                                                             OpenMode.ForRead);
            if (!psDict.Contains(ps.PlotSettingsName))
            {
                psDict.UpgradeOpen();
                ps.AddToPlotSettingsDictionary(this.wdb);
                tr.AddNewlyCreatedDBObject(ps, true);
                psDict.DowngradeOpen();
            }
            return ps;
        }

        /// <summary>
        /// Удаляет лист с указанным именем, если он существует.
        /// </summary>
        /// <param name="layoutName">Имя удаляемого листа.</param>
        public bool DeleteLayoutIfExists(string layoutName)
        {
            bool layoutExists = false;

            if (string.IsNullOrWhiteSpace(layoutName)) return false;

            using (Transaction transaction = wdb.TransactionManager.StartTransaction())
            {
                DBDictionary layouts = (DBDictionary)transaction.GetObject(
                    wdb.LayoutDictionaryId,
                    OpenMode.ForRead);
                layoutExists = layouts.Contains(layoutName);
            }

            if (layoutExists)
            {
                LayoutManager.Current.DeleteLayout(layoutName);
            }

            return layoutExists;
        }

        /// <summary>
        /// Удаляет все листы, кроме первого по порядку вкладок.
        /// Оставшийся лист переименовывает в "Y".
        /// </summary>
        public void DeleteExistingLayouts()
        {
            var layouts = new List<KeyValuePair<int, string>>();

            using (Transaction tr = wdb.TransactionManager.StartTransaction())
            {
                DBDictionary dictionary =
                    (DBDictionary)tr.GetObject(wdb.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry entry in dictionary)
                {
                    Layout layout = (Layout)tr.GetObject(entry.Value, OpenMode.ForRead);
                    if (!layout.ModelType)
                    {
                        layouts.Add(new KeyValuePair<int, string>(
                            layout.TabOrder,
                            layout.LayoutName));
                    }
                }

                tr.Commit();
            }

            if (layouts.Count == 0)
                return;

            layouts.Sort((left, right) => left.Key.CompareTo(right.Key));

            LayoutManager layoutManager = LayoutManager.Current;
            string retainedLayoutName = layouts[0].Value;

            // Делаем сохраняемый лист активным, чтобы именно его BlockTableRecord
            // стал специальным *PAPER_SPACE, который нельзя удалять напрямую.
            layoutManager.CurrentLayout = retainedLayoutName;
            Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("TILEMODE", 1);

            using (Transaction tr = wdb.TransactionManager.StartTransaction())
            {
                DBDictionary dictionary =
                    (DBDictionary)tr.GetObject(wdb.LayoutDictionaryId, OpenMode.ForWrite);

                for (int i = 1; i < layouts.Count; i++)
                {
                    ObjectId layoutId = dictionary.GetAt(layouts[i].Value);
                    Layout layout = (Layout)tr.GetObject(layoutId, OpenMode.ForWrite);
                    BlockTableRecord paperSpace = (BlockTableRecord)tr.GetObject(
                        layout.BlockTableRecordId,
                        OpenMode.ForWrite);

                    if (string.Equals(
                        paperSpace.Name,
                        BlockTableRecord.PaperSpace,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            "Попытка удалить активный BlockTableRecord листа " +
                            layout.LayoutName);
                    }

                    var entityIds = new List<ObjectId>();
                    foreach (ObjectId entityId in paperSpace)
                    {
                        entityIds.Add(entityId);
                    }

                    foreach (ObjectId entityId in entityIds)
                    {
                        DBObject entity = tr.GetObject(entityId, OpenMode.ForWrite);
                        entity.Erase(true);
                    }

                    dictionary.Remove(layoutId);
                    layout.Erase(true);
                    if (!paperSpace.IsErased)
                    {
                        paperSpace.Erase(true);
                    }
                }

                tr.Commit();
            }

            if (!string.Equals(retainedLayoutName, "Y", StringComparison.OrdinalIgnoreCase))
            {
                layoutManager.RenameLayout(retainedLayoutName, "Y");
            }

            ed.Regen();
            ed.WriteMessage(
                "\nСуществующие листы удалены: {0}. Оставшийся лист переименован в \"Y\".\n",
                layouts.Count - 1);
        }

        /// <summary>
        /// Сортирует вкладки существующих листов по имени в естественном порядке.
        /// Вкладка модели в сортировке не участвует и остаётся первой.
        /// </summary>
        public void SortLayouts()
        {
            var layouts = new List<KeyValuePair<ObjectId, string>>();

            using (Transaction tr = wdb.TransactionManager.StartTransaction())
            {
                DBDictionary dictionary =
                    (DBDictionary)tr.GetObject(wdb.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry entry in dictionary)
                {
                    Layout layout = (Layout)tr.GetObject(entry.Value, OpenMode.ForRead);
                    if (!layout.ModelType)
                    {
                        layouts.Add(new KeyValuePair<ObjectId, string>(
                            entry.Value,
                            layout.LayoutName));
                    }
                }

                layouts.Sort((left, right) =>
                {
                    string leftKey = CompareHelper.AlphanumericCompare(left.Value);
                    string rightKey = CompareHelper.AlphanumericCompare(right.Value);
                    int result = string.Compare(
                        leftKey,
                        rightKey,
                        StringComparison.CurrentCultureIgnoreCase);

                    return result != 0
                        ? result
                        : string.Compare(left.Value, right.Value, StringComparison.CurrentCulture);
                });

                for (int i = 0; i < layouts.Count; i++)
                {
                    Layout layout =
                        (Layout)tr.GetObject(layouts[i].Key, OpenMode.ForWrite);
                    layout.TabOrder = i + 1;
                }

                tr.Commit();
            }

            ed.Regen();
            ed.WriteMessage("\nСуществующие листы отсортированы по возрастанию.\n");
        }

    }
}
