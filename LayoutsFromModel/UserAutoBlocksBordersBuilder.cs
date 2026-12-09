/*
 * Description:    Автоматическое создание листов из вхождений блоков на чертеже (только в пространстве модели):
 *                  - если задан тег, листы сортируются и именуются по значению атрибута
 *                  - если тег не задан, блоки сортируются по Y, затем по X, а листы нумеруются последовательно
 *                  - блоки на непечатаемых слоях не используются в создании листов
 */
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;


namespace LayoutsFromModel
{
    /// <summary>
    /// Класс, создающий коллекцию границ чертежей из вхождений блоков
    /// </summary>
    public class UserAutoBlocksBordersBuilder : IBordersCollectionBuilder
    {
        private Database _wdb = HostApplicationServices.WorkingDatabase;

        public int InitialBorderIndex { get; set; }

        /// <summary>
        /// Получение границ из вхождений блоков
        /// </summary>
        /// <returns>Массив границ чертежей</returns>
        public List<DrawingBorders> GetDrawingBorders()
        {
            List<DrawingBorders> borders = new List<DrawingBorders>();
            Editor ed = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager
                .MdiActiveDocument.Editor;
            string blockname = string.Empty;
            string tagname = string.Empty;

            try
            {
                blockname = GetBordersBlockName();
                tagname = Configuration.AppConfig.Instance.TagName;
                bool useBlockTag = !string.IsNullOrWhiteSpace(tagname);

                using (Transaction tr = _wdb.TransactionManager.StartTransaction())
                {
                    IEnumerable<ObjectId> blockRefIds = null;

                    BlockTable bt = (BlockTable)tr.GetObject(_wdb.BlockTableId, OpenMode.ForRead);
                    if (!bt.Has(blockname))
                    {
                        ed.WriteMessage(
                            "\nБлоков с именем \"{0}\" на чертеже нет!\n",
                            blockname);
                        return borders;
                    }
                    ObjectId btrId = bt[blockname];
                    ObjectId modelId = bt[BlockTableRecord.ModelSpace];
                    LayerTable lt = (LayerTable)tr.GetObject(_wdb.LayerTableId, OpenMode.ForRead);

                    PromptSelectionResult res = ed.SelectImplied();

                    if (res.Status == PromptStatus.OK)
                    {
                        blockRefIds = res.Value
                            .GetObjectIds()
                            .Where(id => id.ObjectClass.Name == "AcDbBlockReference")
                            .Where(id => ((BlockReference)tr.GetObject(id, OpenMode.ForRead)).DynamicBlockTableRecord == btrId)
                            .Select(id => (BlockReference)tr.GetObject(id, OpenMode.ForRead))
                            .Where(blockRef => IsSuitableBlock(
                                tr,
                                lt,
                                modelId,
                                tagname,
                                useBlockTag,
                                blockRef))
                            .Select(blockRef => blockRef.ObjectId);
                    }
                    else
                    {
                        blockRefIds = GetBlockAllReferences(btrId, tagname, useBlockTag);
                    }

                    IEnumerable<BlockReference> blockRefs = blockRefIds
                        .Select(id => (BlockReference)tr.GetObject(id, OpenMode.ForRead));

                    blockRefIds = useBlockTag
                        ? blockRefs
                            .OrderBy(blockRef => CompareHelper.AlphanumericCompare(
                                GetBlockAttribute(tr, tagname, blockRef)))
                            .Select(blockRef => blockRef.ObjectId)
                            .ToArray()
                        : blockRefs
                            .OrderBy(blockRef => blockRef.Position.Y)
                            .ThenBy(blockRef => blockRef.Position.X)
                            .Select(blockRef => blockRef.ObjectId)
                            .ToArray();

                    int borderIndex = InitialBorderIndex;

                    foreach (var brefId in blockRefIds)
                    {
                        try
                        {
                            string borderNumber = useBlockTag
                                ? GetBlockAttribute(
                                    tr,
                                    tagname,
                                    (BlockReference)tr.GetObject(brefId, OpenMode.ForRead))
                                : borderIndex.ToString();
                            string borderName = string.Format(
                                "{0}{1}{2}",
                                Configuration.AppConfig.Instance.Prefix,
                                borderNumber,
                                Configuration.AppConfig.Instance.Suffix);

                            borders.Add(CreateBorder(brefId, borderName));
                            if (!useBlockTag)
                                borderIndex++;
                        }
                        catch (Exception ex)
                        {
                            ed.WriteMessage(
                                "\nПропущен блок {0}: {1}",
                                brefId.Handle,
                                ex.Message);
                        }
                    }

                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                ed.WriteMessage("\nНе удалось автоматически обработать блоки: {0}\n", ex.Message);
                return borders;
            }

            if (borders.Count < 1)
            {
                if (string.IsNullOrWhiteSpace(tagname))
                    ed.WriteMessage($"\n\nНе найдено блоков с именем \"{blockname}\".\n");
                else
                    ed.WriteMessage($"\n\nНе найдено блоков с именем \"{blockname}\" и тегом \"{tagname}\".\n");
            }

            return borders;
        }

        /// <summary>
        /// Возвращает настроенное имя блока-рамки.
        /// </summary>
        private string GetBordersBlockName()
        {
            string blockname = Configuration.AppConfig.Instance.BlockName;

            if (string.IsNullOrEmpty(blockname))
                throw new System.Exception("Не задано имя блок-рамки!");
            return blockname;
        }

        /// <summary>
        /// Возвращает подходящие вхождения блока из пространства модели.
        /// </summary>
        private List<ObjectId> GetBlockAllReferences(
            ObjectId blockId,
            string tagname,
            bool useBlockTag)
        {
            List<ObjectId> result = null;
            using (Transaction tr = _wdb.TransactionManager.StartTransaction())
            {
                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead);
                BlockTable bt = (BlockTable)tr.GetObject(_wdb.BlockTableId, OpenMode.ForRead);
                ObjectId modelId = ((BlockTableRecord)tr
                                    .GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead)).ObjectId;

                LayerTable lt = tr.GetObject(_wdb.LayerTableId, OpenMode.ForRead) as LayerTable;

                result = btr.GetAllBlockReferenceIds(true)
                    .Select(n => (BlockReference)tr.GetObject(n, OpenMode.ForRead))
                    .Where(n => IsSuitableBlock(
                        tr,
                        lt,
                        modelId,
                        tagname,
                        useBlockTag,
                        n))
                    .Select(n => n.ObjectId)
                    .ToList();
                tr.Commit();
            }
            return result;
        }

        /// <summary>
        /// Проверяет пространство, печатаемость слоя и, при необходимости, атрибут блока.
        /// </summary>
        private bool IsSuitableBlock(
            Transaction tr,
            LayerTable layerTable,
            ObjectId modelId,
            string tagname,
            bool useBlockTag,
            BlockReference blockRef)
        {
            if (blockRef.OwnerId != modelId)
                return false;

            LayerTableRecord layer = (LayerTableRecord)tr.GetObject(
                layerTable[blockRef.Layer],
                OpenMode.ForRead);
            if (!layer.IsPlottable)
                return false;

            return !useBlockTag || IsBlockHasAttribute(tr, tagname, blockRef);
        }

        /// <summary>
        /// Создание объекта границы блока-рамки
        /// Масштаб берётся из масштаба вхождения блока по оси X
        /// </summary>
        /// <param name="brefId">ObjectId вхождения блока рамки</param>
        /// <param name="name">Имя будущего листа</param>
        /// <returns>Объект границ чертежа</returns>
        private DrawingBorders CreateBorder(ObjectId brefId, string name)
        {
            DrawingBorders border = null;

            using (Transaction tr = _wdb.TransactionManager.StartTransaction())
            {
                int blockRatioScale = Configuration.AppConfig.Instance.BlockRatioScale;
                if (blockRatioScale < 1 || blockRatioScale > 1000)
                {
                    blockRatioScale = 1;
                    Configuration.AppConfig.Instance.BlockRatioScale = blockRatioScale;
                }

                BlockReference bref = (BlockReference)tr.GetObject(brefId, OpenMode.ForRead);
                double scale = bref.ScaleFactors.X * blockRatioScale;
                BlockGeometryHelper.OrientedBlockBounds bounds =
                    BlockGeometryHelper.GetVisibleOrientedBounds(bref);

                border = DrawingBorders.CreateRotatedDrawingBorders(
                    bounds.Center,
                    bounds.Width,
                    bounds.Height,
                    bounds.RotationZ,
                    name,
                    scale);

                tr.Commit();
            }
            return border;
        }

        /// <summary>
        /// Проверка существания искомого атрибута в указанном экземпляре блока
        /// </summary>
        /// <param name="tr"></param>
        /// <param name="tagName"></param>
        /// <param name="blockRef"></param>
        /// <returns></returns>
        public bool IsBlockHasAttribute(Transaction tr, string tagName, BlockReference blockRef)
        {
            foreach (ObjectId id in blockRef.AttributeCollection)
            {
                var attRef = (AttributeReference)tr.GetObject(id, OpenMode.ForRead);

                if (attRef.Tag.Equals(tagName, StringComparison.CurrentCultureIgnoreCase))
                {
                    if (!string.IsNullOrEmpty(attRef.TextString))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Получение текста заданного атрибута в указанном экземпляре блока
        /// </summary>
        /// <param name="tr">Транзакция</param>
        /// <param name="tagName">Имя искомого атрибута</param>
        /// <param name="blockRef">Указатель на блок-рамку</param>
        /// <returns></returns>
        public string GetBlockAttribute(Transaction tr, string tagName, BlockReference blockRef)
        {
            foreach (ObjectId id in blockRef.AttributeCollection)
            {
                var attRef = (AttributeReference)tr.GetObject(id, OpenMode.ForRead);

                if (attRef.Tag.Equals(tagName, StringComparison.CurrentCultureIgnoreCase))
                    return attRef.TextString.Replace("\"", "");
            }

            return "";
        }
    }
}
