using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using SkiaSharp;
using Windows.Foundation;

namespace FluentCanvas;

public sealed partial class MainWindow
{
    internal void CloseForSmoke() { _allowWindowClose = true; Close(); }

    internal async Task RunWorkspaceSmokeAsync(string reportPath)
    {
        var passes = new List<string>();
        void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            passes.Add("PASS " + description);
        }
        static byte[] Fixture(int width, int height, SKColor color)
        {
            using var bitmap = new SKBitmap(width, height);
            using (var canvas = new SKCanvas(bitmap)) canvas.Clear(color);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        await OpenPngDocumentAsync(Fixture(40, 30, SKColors.Red), "A.png", false);
        var first = _activeDocument!;
        var rectangle = new Rectangle { Width = 12, Height = 8, Fill = new SolidColorBrush(Microsoft.UI.Colors.Blue) };
        AnnotationCanvas.Children.Add(rectangle);
        Commit(new AddElementsCommand(this, new[] { rectangle }));
        _region = new Rect(2, 3, 8, 9);
        SetZoom(1.25);
        await OpenPngDocumentAsync(Fixture(20, 50, SKColors.Green), "B.png", false);
        var second = _activeDocument!;
        Check(_documents.Count == 2 && DocumentTabs.TabItems.Count == 2, "连续导入创建两份文档和标签");
        Check(AnnotationCanvas.Children.Count == 0 && _undo.Count == 0, "新文档不继承标注和撤销");
        Check(first.Dirty && !second.Dirty, "编辑状态按文档隔离");
        SaveActiveDocument();
        RestoreDocument(first);
        Check(_imageWidth == 40 && _imageHeight == 30 && AnnotationCanvas.Children.Contains(rectangle), "切回文档保留原尺寸和对象实例");
        Check(_region == new Rect(2, 3, 8, 9) && Math.Abs(_zoom - 1.25) < .001, "区域与缩放独立保存");
        Undo();
        Check(AnnotationCanvas.Children.Count == 0 && _redo.Count == 1, "当前文档撤销有效");
        SaveActiveDocument();
        RestoreDocument(second);
        Check(_undo.Count == 0 && _redo.Count == 0 && _imageHeight == 50, "另一文档撤销栈未受影响");
        SaveActiveDocument();
        RestoreDocument(first);
        Redo();
        Check(AnnotationCanvas.Children.Contains(rectangle), "跨标签返回后仍可重做");
        var beforeCrop = CaptureCropState();
        var afterCrop = new CropState(SourceImage.Source, 10, 10, Array.Empty<(UIElement, ElementSnapshot)>());
        ApplyCropState(afterCrop);
        Commit(new CropCommand(this, beforeCrop, afterCrop));
        SaveActiveDocument(); RestoreDocument(second); SaveActiveDocument(); RestoreDocument(first);
        Undo();
        Check(_imageWidth == 40 && _imageHeight == 30 && AnnotationCanvas.Children.Contains(rectangle), "切换后裁剪撤销恢复尺寸与对象");
        var lines = new[] { new LocalOcrLine("ABC 中文", 1f, new[] { new LocalOcrPoint(0, 0), new LocalOcrPoint(36, 0), new LocalOcrPoint(36, 12), new LocalOcrPoint(0, 12) }) };
        ApplyOcrLines(lines);
        ActivateTool(EditorTool.Ocr);
        SaveActiveDocument(); RestoreDocument(second); SaveActiveDocument(); RestoreDocument(first);
        Check(OcrResultTextBox.Text == "ABC 中文" && _ocrCharacters.Count == 6 && OcrTextOverlayCanvas.IsHitTestVisible, "OCR结果和可选文字层按文档恢复");
        Check(OcrTextOverlayCanvas.Background is not null, "文字层有透明命中背景");
        var otherWindow = new MainWindow();
        try
        {
            await otherWindow.OpenPngDocumentAsync(Fixture(15, 16, SKColors.White), "C.png", false);
            Check(otherWindow._documents.Count == 1 && _documents.Count == 2, "两个窗口拥有独立文档列表");
            Check(otherWindow._undo.Count == 0 && _undo.Count == 1, "两个窗口编辑历史独立");
        }
        finally { otherWindow.CloseForSmoke(); }
        Check(ZoomOutButton.Padding == new Thickness(0) && ZoomInButton.Padding == new Thickness(0) && ZoomText.TextAlignment == TextAlignment.Center, "编译XAML保留加减图形空间与百分比居中");
        var topLayer = new Image { Width = 10, Height = 10, Source = SourceImage.Source };
        AnnotationCanvas.Children.Add(topLayer);
        Commit(new AddElementsCommand(this, new[] { topLayer }));
        SelectElements(new[] { topLayer });
        DeleteSelection(); Undo();
        Check(ReferenceEquals(AnnotationCanvas.Children.Last(), topLayer), "图片图层删除撤销保持叠放顺序");
        _isDrawing = true;
        _previewElement = new Rectangle { Width = 3, Height = 3 };
        var unfinished = _previewElement;
        AnnotationCanvas.Children.Add(unfinished);
        SaveActiveDocument(); RestoreDocument(second); SaveActiveDocument(); RestoreDocument(first);
        Check(!AnnotationCanvas.Children.Contains(unfinished) && !_isDrawing, "切换文档不保存未提交的绘制预览");
        try { await OpenPngDocumentAsync(new byte[] { 1, 2, 3 }, "invalid.png", false); }
        catch { }
        Check(ReferenceEquals(first, _activeDocument) && _documents.Count == 2 && AnnotationCanvas.Children.Contains(topLayer), "无效图片导入不破坏当前编辑");
        ActivateTool(EditorTool.ObjectSelect); SelectElements(new[] { rectangle });
        ObjectAction_Click(new Button { Tag = "Duplicate" }, new RoutedEventArgs());
        var copy = _selectedElements.Single();
        Check(copy is Rectangle && !ReferenceEquals(copy, rectangle), "复制对象生成独立形状");
        Undo(); Check(!AnnotationCanvas.Children.Contains(copy), "复制对象可撤销");
        Redo(); Check(AnnotationCanvas.Children.Contains(copy), "复制对象可重做");
        SelectElements(new[] { rectangle });
        var orderBefore = AnnotationCanvas.Children.ToArray();
        ObjectAction_Click(new Button { Tag = "Front" }, new RoutedEventArgs());
        Check(ReferenceEquals(AnnotationCanvas.Children.Last(), rectangle), "对象置顶生效");
        Undo(); Check(AnnotationCanvas.Children.SequenceEqual(orderBefore), "置顶撤销恢复叠放顺序");
        ObjectAction_Click(new Button { Tag = "CenterX" }, new RoutedEventArgs());
        Check(Math.Abs(GetElementBounds(rectangle).X - (_imageWidth - GetElementBounds(rectangle).Width) / 2) < .01, "对象水平居中生效");
        Undo();
        DrawingOpacity.Value = 35; DashPicker.SelectedIndex = 1;
        ApplyDrawingStyle_Click(this, new RoutedEventArgs());
        Check(Math.Abs(rectangle.Opacity - .35) < .001 && rectangle.StrokeDashArray.Count == 2, $"透明度与虚线可应用至已有形状（{rectangle.Opacity:0.###} / {rectangle.StrokeDashArray.Count}）");
        Undo(); Check(rectangle.Opacity == 1 && rectangle.StrokeDashArray.Count == 0, "已有形状样式可撤销");
        TextBold.IsChecked = true; TextFontSize.Value = 42;
        ActivateTool(EditorTool.Text); AddTextEditor(new Point(1, 1));
        var text = AnnotationCanvas.Children.OfType<TextBox>().Last();
        Check(text.FontSize == 42 && text.FontWeight.Weight == 700, "新文字使用明确字号与粗体");
        TextFontSize.Value = 24; TextItalic.IsChecked = true;
        SelectElements(new[] { text }); ApplyTextStyle_Click(this, new RoutedEventArgs());
        Check(text.FontSize == 24 && text.FontStyle == Windows.UI.Text.FontStyle.Italic, "已有文字样式生效");
        Undo(); Check(text.FontSize == 42 && text.FontStyle == Windows.UI.Text.FontStyle.Normal, "文字样式可撤销");
        RegionRatio.SelectedIndex = 4;
        var constrained = ConstrainEndpoint(new Point(5, 5), new Point(30, 25), true);
        Check(Math.Abs((constrained.X - 5) / (constrained.Y - 5) - 16d / 9) < .001 && constrained.X <= _imageWidth && constrained.Y <= _imageHeight, "固定比例选区保持比例并限制在图片内");
        ActivateTool(EditorTool.Crop); RegionX.Value = 38; RegionY.Value = 28; RegionWidth.Value = 100; RegionHeight.Value = 100;
        ApplyPreciseRegion_Click(this, new RoutedEventArgs());
        Check(_region == new Rect(38, 28, 2, 2), "精确选区自动限制到图像边界");
        DoubleArrow.IsChecked = true; var arrow = CreateArrowPath(); UpdateArrow(arrow, new Point(20, 20));
        Check(((GeometryGroup)arrow.Data).Children.Count == 5, "双向箭头包含两端箭头线段");
        var pixels = new byte[40 * 30 * 4];
        for (int y = 0; y < 30; y++) for (int x = 0; x < 40; x++)
        { int i = (y * 40 + x) * 4; pixels[i] = (byte)(x * 5); pixels[i + 1] = (byte)(y * 5); pixels[i + 2] = 50; pixels[i + 3] = 255; }
        var originalPixels = pixels.ToArray();
        var round = MosaicBrushPainter.Paint(pixels, 40, 30, new[] { new BrushPoint(16, 16) }, 8, 4, false);
        var square = MosaicBrushPainter.Paint(pixels, 40, 30, new[] { new BrushPoint(16, 16) }, 8, 4, true);
        Check(round.Bytes[3] == 0 && square.Bytes[3] == 255, "圆形与方形马赛克笔刷遮罩不同");
        var fast = MosaicBrushPainter.Paint(pixels, 40, 30, new[] { new BrushPoint(2, 2), new BrushPoint(28, 28) }, 6, 4, false);
        Check(fast.Bytes[((15 - fast.Top) * fast.Width + 15 - fast.Left) * 4 + 3] == 255, "快速拖动的马赛克自动补点无中间断层");
        Check(pixels.SequenceEqual(originalPixels), "马赛克采样不修改原图像素");
        var edge = MosaicBrushPainter.Paint(pixels, 40, 30, new[] { new BrushPoint(0, 0) }, 8, 4, false);
        Check(edge.Left == 0 && edge.Top == 0 && edge.Bytes[3] == 255, "边缘单击马赛克无越界");
        ActivateTool(EditorTool.Mosaic);
        var preview = new Polyline(); SelectionOverlayCanvas.Children.Add(preview);
        _mosaicStroke = new MosaicStroke { Pixels = Task.FromResult(pixels), Document = _activeDocument!, Preview = preview, Width = 40, Height = 30, BlockSize = 4, Diameter = 8, Points = new() { new(2, 2) } };
        int countBeforeStroke = AnnotationCanvas.Children.Count;
        await FinishMosaicStrokeAsync(new Point(28, 28));
        Check(AnnotationCanvas.Children.Count == countBeforeStroke + 1 && _mosaicStroke is null, "整笔马赛克生成一个可撤销的图片层");
        Undo(); Check(AnnotationCanvas.Children.Count == countBeforeStroke, "整笔马赛克撤销");
        Redo(); Check(AnnotationCanvas.Children.Count == countBeforeStroke + 1, "整笔马赛克重做");
        File.WriteAllText(reportPath, string.Join(Environment.NewLine, passes));
    }
}
