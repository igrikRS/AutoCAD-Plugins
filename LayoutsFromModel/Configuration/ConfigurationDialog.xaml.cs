using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using AcadDocument = Autodesk.AutoCAD.ApplicationServices.Document;

namespace LayoutsFromModel.Configuration
{
    /// <summary>
    /// Interaction logic for ConfigurationDialog.xaml
    /// </summary>
    public partial class ConfigurationDialog : Window
    {
        public string Prefix { get; private set; }
        public string Suffix { get; private set; }
        public int? Precision { get; set; }
        public double? ReferenceDimension { get; set; }
        
        public string BlockName { get; set; }
        public string TagName { get; set; }
        public int? BlockRatioScale { get; set; }
        public bool LockViewPorts { get; set; }
        public bool ManualFrameWithPaperFormat { get; set; }
        
        /// <summary>
        /// Создаёт окно настроек.
        /// </summary>
        public ConfigurationDialog()
        {
            InitializeComponent();
        }
        
        /// <summary>
        /// Создаёт окно с текущими значениями настроек.
        /// </summary>
        public ConfigurationDialog
            (string prefix, string suffix, Nullable<int> precision,
            double referenceDimension,
            string blockname, string tagname, int blockRatioScale, bool lockViewPorts,
            bool manualFrameWithPaperFormat)
            :this()
        {
            this.Prefix = prefix;
            this.Suffix = suffix;
            this.Precision = precision;
            this.ReferenceDimension = referenceDimension;
            this.BlockName = blockname;
            this.TagName = tagname;
            this.BlockRatioScale = blockRatioScale;
            this.LockViewPorts = lockViewPorts;
            this.ManualFrameWithPaperFormat = manualFrameWithPaperFormat;
        }
        
        /// <summary>
        /// Заполняет элементы окна текущими настройками.
        /// </summary>
        void Window_Loaded(object sender, RoutedEventArgs e)
        {
            txtPrefix.Text = this.Prefix;
            txtSuffix.Text = this.Suffix;
            txtPrecision.Text = this.Precision.ToString();
            txtBlockName.Text = this.BlockName;
            txtTagName.Text = this.TagName;
            txtBlockRatioScale.Text = this.BlockRatioScale.ToString();
            chkLockVP.IsChecked = this.LockViewPorts;
            chkManualFrameWithPaperFormat.IsChecked = this.ManualFrameWithPaperFormat;
        }

        /// <summary>
        /// Считывает значения элементов перед закрытием окна.
        /// </summary>
        void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            this.Prefix = txtPrefix.Text.Trim();
            this.Suffix = txtSuffix.Text.Trim();

            int precision;
            this.Precision = int.TryParse(txtPrecision.Text.Trim(), out precision)
                            ? (int?)Math.Abs(precision)
                            : null;

            this.BlockName = txtBlockName.Text.Trim();
            this.TagName = txtTagName.Text.Trim();
            this.LockViewPorts = chkLockVP.IsChecked ?? false;
            this.ManualFrameWithPaperFormat = chkManualFrameWithPaperFormat.IsChecked ?? false;

            int outBlockRatioScale;
            this.BlockRatioScale = int.TryParse(txtBlockRatioScale.Text.Trim(), out outBlockRatioScale)
                                    ? (int?)Math.Abs(outBlockRatioScale) : 1;
        }

        /// <summary>
        /// Подтверждает изменения настроек.
        /// </summary>
        void OnButtonOkClick(object sender, RoutedEventArgs e)
        {
            this.DialogResult = true;
        }

        /// <summary>
        /// Запрашивает вхождение блока и тег атрибута для номера листа.
        /// </summary>
        void OnSelectBlockNameClick(object sender, RoutedEventArgs e)
        {
            AcadDocument document = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;

            string selectedBlockName = null;
            List<string> tagNames = null;
            using (document.Editor.StartUserInteraction(this))
            {
                while (true)
                {
                    PromptEntityOptions blockOptions = new PromptEntityOptions("\nВыберите блок-рамку:");
                    blockOptions.SetRejectMessage("\nНеобходимо выбрать блок.");
                    blockOptions.AddAllowedClass(typeof(BlockReference), false);

                    PromptEntityResult blockResult = document.Editor.GetEntity(blockOptions);
                    if (blockResult.Status != PromptStatus.OK)
                        return;

                    tagNames = new List<string>();
                    HashSet<string> uniqueTagNames = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
                    using (Transaction transaction = document.Database.TransactionManager.StartTransaction())
                    {
                        BlockReference blockReference = (BlockReference)transaction.GetObject(
                            blockResult.ObjectId, OpenMode.ForRead);
                        ObjectId definitionId = blockReference.IsDynamicBlock
                            ? blockReference.DynamicBlockTableRecord
                            : blockReference.BlockTableRecord;
                        BlockTableRecord definition = (BlockTableRecord)transaction.GetObject(
                            definitionId, OpenMode.ForRead);
                        selectedBlockName = definition.Name;

                        foreach (ObjectId attributeId in blockReference.AttributeCollection)
                        {
                            AttributeReference attribute = (AttributeReference)transaction.GetObject(
                                attributeId, OpenMode.ForRead);
                            if (!string.IsNullOrWhiteSpace(attribute.Tag) && uniqueTagNames.Add(attribute.Tag))
                                tagNames.Add(attribute.Tag);
                        }

                        transaction.Commit();
                    }

                    if (tagNames.Count == 0)
                    {
                        document.Editor.WriteMessage(
                            "\nДанный блок не имеет тегов для указания номера листа. Выберите другой блок.");
                        continue;
                    }

                    break;
                }
            }

            tagNames.Sort(StringComparer.CurrentCultureIgnoreCase);
            TagSelectionDialog tagDialog = new TagSelectionDialog(tagNames)
            {
                Owner = this
            };
            if (tagDialog.ShowDialog() != true)
                return;

            txtBlockName.Text = selectedBlockName;
            txtTagName.Text = tagDialog.SelectedTagName;
        }

        /// <summary>
        /// Модальное окно выбора тега блока.
        /// </summary>
        private sealed class TagSelectionDialog : Window
        {
            public string SelectedTagName { get; private set; }

            public TagSelectionDialog(IList<string> tagNames)
            {
                Title = "Выбор тега блока";
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
                ShowInTaskbar = false;
                ResizeMode = ResizeMode.NoResize;
                MinWidth = 300;
                MinHeight = 180;

                int columns = GetColumnsCount(tagNames.Count);
                int maximumTagLength = 0;
                foreach (string tagName in tagNames)
                    maximumTagLength = Math.Max(maximumTagLength, tagName.Length);

                double buttonWidth = Math.Min(260, Math.Max(150, maximumTagLength * 8 + 30));
                Rect workArea = SystemParameters.WorkArea;
                Width = Math.Min(workArea.Width * 0.85, columns * (buttonWidth + 8) + 32);
                MaxHeight = workArea.Height * 0.85;
                SizeToContent = SizeToContent.Height;

                DockPanel root = new DockPanel
                {
                    Margin = new Thickness(10)
                };

                TextBlock caption = new TextBlock
                {
                    Text = "Выберите тег для номера листа:",
                    Margin = new Thickness(2, 0, 2, 8),
                    FontWeight = FontWeights.SemiBold
                };
                DockPanel.SetDock(caption, Dock.Top);
                root.Children.Add(caption);

                Button cancelButton = new Button
                {
                    Content = "Отмена",
                    IsCancel = true,
                    Width = 100,
                    Height = 26,
                    Margin = new Thickness(0, 8, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                DockPanel.SetDock(cancelButton, Dock.Bottom);
                root.Children.Add(cancelButton);

                UniformGrid buttonsGrid = new UniformGrid
                {
                    Columns = columns
                };
                foreach (string tagName in tagNames)
                {
                    Button tagButton = new Button
                    {
                        Content = new TextBlock
                        {
                            Text = tagName,
                            TextAlignment = System.Windows.TextAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        },
                        Tag = tagName,
                        ToolTip = tagName,
                        Height = 26,
                        Margin = new Thickness(3)
                    };
                    tagButton.Click += OnTagButtonClick;
                    buttonsGrid.Children.Add(tagButton);
                }

                ScrollViewer scrollViewer = new ScrollViewer
                {
                    Content = buttonsGrid,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                };
                root.Children.Add(scrollViewer);

                Content = root;
            }

            /// <summary>
            /// Получить количество колонок тегов.
            /// </summary>
            private static int GetColumnsCount(int tagsCount)
            {
                if (tagsCount <= 4)
                    return 1;
                if (tagsCount <= 12)
                    return 2;
                if (tagsCount <= 24)
                    return 3;
                if (tagsCount <= 40)
                    return 4;
                return 5;
            }
            /// <summary>
            /// При клике на кнопку тега.
            /// </summary>
            private void OnTagButtonClick(object sender, RoutedEventArgs e)
            {
                Button button = (Button)sender;
                SelectedTagName = (string)button.Tag;
                DialogResult = true;
            }
        }
    }
}
