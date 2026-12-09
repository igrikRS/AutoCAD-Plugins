// Microsoft
using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;

// Autodesk
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.DatabaseServices;
using acad = Autodesk.AutoCAD.ApplicationServices.Application;
using Bargool.Acad.Library;
using LayoutsFromModel.Helpers;

[assembly: CommandClass(typeof(LayoutsFromModel.CommandClass))]

namespace LayoutsFromModel
{
    /// <summary>
    /// Данный класс содержит методы для непосредственной работы с AutoCAD
    /// </summary>
    public class CommandClass
    {
        /// <summary>
        /// Открывает окно выбора способа создания листов.
        /// </summary>
        [CommandMethod("bargLFM", CommandFlags.Modal | CommandFlags.NoPaperSpace | CommandFlags.UsePickSet)]
        [CommandMethod("igrikCreateLayouts", CommandFlags.Modal | CommandFlags.NoPaperSpace | CommandFlags.UsePickSet)]
        public void OpenLayoutsCreationDialog()
        {
            while (true)
            {
                LayoutsCreationDialog dialog = new LayoutsCreationDialog();
                if (acad.ShowModalWindow(dialog) != true)
                    return;

                IBordersCollectionBuilder bordersBuilder = null;
                bool requestInitialBorderIndex = true;
                switch (dialog.SelectedAction)
                {
                    case LayoutsCreationAction.AutomaticBlocks:
                        bordersBuilder = new UserAutoBlocksBordersBuilder();
                        requestInitialBorderIndex = string.IsNullOrWhiteSpace(
                            Configuration.AppConfig.Instance.TagName);
                        break;
                    case LayoutsCreationAction.AutomaticSpdsFormats:
                        bordersBuilder = new UserSpdsFormatBordersBuilder();
                        requestInitialBorderIndex = false;
                        break;
                    case LayoutsCreationAction.ManualBlocks:
                        bordersBuilder = new UserInputBlocksBordersBuilder();
                        break;
                    case LayoutsCreationAction.ManualFrameByLine:
                        bordersBuilder = new ManualFrameByLineBordersBuilder();
                        break;
                    case LayoutsCreationAction.ManualFrameByFormat:
                        bordersBuilder = new ManualFrameByFormatBordersBuilder();
                        break;
                    case LayoutsCreationAction.SortLayouts:
                        new LayoutCreator().SortLayouts();
                        continue;
                    case LayoutsCreationAction.DeleteLayouts:
                        System.Windows.MessageBoxResult confirmation = System.Windows.MessageBox.Show(
                            "Вы уверены, что хотите удалить все существующие листы?",
                            "Удаление листов",
                            System.Windows.MessageBoxButton.YesNo,
                            System.Windows.MessageBoxImage.Warning,
                            System.Windows.MessageBoxResult.No);
                        if (confirmation == System.Windows.MessageBoxResult.Yes)
                            new LayoutCreator().DeleteExistingLayouts();
                        continue;
                    case LayoutsCreationAction.Settings:
                        Configuration.AppConfig.Instance.ShowDialog();
                        continue;
                    case LayoutsCreationAction.Template:
                        new InitialUserInteraction().SelectTemplate();
                        continue;
                    default:
                        return;
                }

                CreateLayouts(bordersBuilder, requestInitialBorderIndex);
                return;
            }
        }

        /// <summary>
        /// Создаёт листы по границам, полученным выбранным построителем.
        /// </summary>
        /// <param name="bordersBuilder">Построитель границ чертежей.</param>
        /// <param name="requestInitialBorderIndex">Нужно ли запрашивать номер первого листа.</param>
        private void CreateLayouts(IBordersCollectionBuilder bordersBuilder, bool requestInitialBorderIndex = true)
        {
            InitialUserInteraction initial = new InitialUserInteraction();
            initial.GetInitialData(requestInitialBorderIndex);
            if (initial.InitialDataStatus == PromptResultStatus.Cancelled)
                return;
            initial.FillPlotInfoManager();
            bordersBuilder.InitialBorderIndex = initial.index;
            List<DrawingBorders> borders = bordersBuilder.GetDrawingBorders();
            if (borders == null || borders.Count == 0)
            {
                acad.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\nОтсутствуют элементы для создания листов");
                return;
            }

            Editor ed = acad.DocumentManager.MdiActiveDocument.Editor;

            LayoutCreator layoutCreator = new LayoutCreator();
            int existingLayoutsCount = layoutCreator.GetPaperLayoutCount();
            int availableLayoutsCount = Math.Max(
                0,
                LayoutCreator.MaximumPaperLayoutCount - existingLayoutsCount);
            int layoutsToCreateCount = Math.Min(borders.Count, availableLayoutsCount);

            if (layoutsToCreateCount < borders.Count)
            {
                System.Windows.MessageBox.Show(
                    string.Format(
                        "В чертеже уже существует листов: {0}.\n" +
                        "AutoCAD допускает не более {1} листов в одном чертеже.\n" +
                        "Из найденных {2} листов будет создано: {3}.",
                        existingLayoutsCount,
                        LayoutCreator.MaximumPaperLayoutCount,
                        borders.Count,
                        layoutsToCreateCount),
                    "Ограничение количества листов",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
            }

            if (layoutsToCreateCount == 0)
            {
                ed.WriteMessage(
                    "\nСоздание листов невозможно: достигнут предел AutoCAD в {0} листов.\n",
                    LayoutCreator.MaximumPaperLayoutCount);
                return;
            }

            Stopwatch stopwatch = new Stopwatch();
            stopwatch.Start();

            EscapeCancellation cancellation = new EscapeCancellation();
            bool creationCancelled = false;
            int createdLayoutsCount = 0;

            // Коллекция созданных viewports, которые необходимо будет включить массово.
            // Для ускоренного создания листов - создание необходимо производить:
            //  - viewport.On = false
            var viewportIds = new List<ObjectId>();

            var progressDialog = new LayoutsProgressDialog(layoutsToCreateCount);
            acad.ShowModelessWindow(progressDialog);
            progressDialog.CenterOnAutoCadMonitor(acad.MainWindow.Handle);
            progressDialog.UpdateProgress(0, layoutsToCreateCount);

            try
            {
                // Создание листов производим с отключённым кешированием
                using (var sysVariable = new AcadSystemVariableSwitcher("LAYOUTREGENCTL", 0))
                {
                    foreach (DrawingBorders border in borders)
                    {
                        if (createdLayoutsCount >= layoutsToCreateCount)
                        {
                            break;
                        }

                        int createdBefore = viewportIds.Count;
                        bool continueCreation = layoutCreator.CreateLayout(
                            border,
                            viewportIds,
                            () => progressDialog.IsCancellationRequested ||
                                  cancellation.IsCancellationRequested());

                        if (viewportIds.Count > createdBefore)
                        {
                            createdLayoutsCount++;
                            progressDialog.UpdateProgress(
                                createdLayoutsCount,
                                layoutsToCreateCount);
                        }

                        if (!continueCreation)
                        {
                            creationCancelled = true;
                            break;
                        }
                    }
                }
            }
            finally
            {
                progressDialog.CloseProgress();
            }

            if (viewportIds.Count > 0 && !creationCancelled)
            {
                layoutCreator.DeleteLayoutIfExists("Y");
            }

            stopwatch.Stop();
            ed.WriteMessage("\nВремя выполнения: {0} с\n", stopwatch.ElapsedMilliseconds / 1000);

            // Возвращаемся в модель
            acad.SetSystemVariable("TILEMODE", 1);

            // Включаем массово viewports
            layoutCreator.SetViewportsEnabled(viewportIds, true);

            if (creationCancelled)
            {
                ed.WriteMessage("\nСоздание листов прервано пользователем. Уже созданные листы сохранены.\n");
            }

            ed.Regen();
        }

    }
}
