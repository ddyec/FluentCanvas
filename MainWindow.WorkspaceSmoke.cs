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
        File.WriteAllText(reportPath, string.Join(Environment.NewLine, passes));
    }
}
