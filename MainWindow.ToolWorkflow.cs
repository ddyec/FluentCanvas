using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.UI.Text;
using FontWeights = Microsoft.UI.Text.FontWeights;

namespace FluentCanvas;

public sealed partial class MainWindow
{
    private sealed class ActionEditCommand(Action undo, Action redo) : IEditCommand
    {
        public void Undo() => undo();
        public void Redo() => redo();
    }

    private sealed class MosaicStroke
    {
        public required Task<byte[]> Pixels;
        public required ImageDocument Document;
        public required Polyline Preview;
        public required int Width, Height, BlockSize;
        public required double Diameter;
        public bool Square;
        public List<BrushPoint> Points = new();
    }
    private MosaicStroke? _mosaicStroke;
    private double DrawingAlpha => Math.Clamp(double.IsFinite(DrawingOpacity?.Value ?? 100) ? DrawingOpacity?.Value ?? 100 : 100, 10, 100) / 100;
    private DoubleCollection DrawingDash => DashPicker?.SelectedIndex switch { 1 => new() { 4, 2 }, 2 => new() { 1, 2 }, _ => new() };
    private static double ValidValue(NumberBox? box, double fallback) => box is not null && double.IsFinite(box.Value) ? box.Value : fallback;

    private void UpdateEnhancedProperties()
    {
        if (ObjectActions is null) return;
        ObjectActions.Visibility = _tool == EditorTool.ObjectSelect ? Visibility.Visible : Visibility.Collapsed;
        ObjectSelectionInfo.Text = _selectedElements.Count > 0 ? $"已选 {_selectedElements.Count} 个对象；方向键微调，Alt + 方向键移动 10 像素。" : "单击图片上的标注选择对象。";
        DrawingOptions.Visibility = _tool is EditorTool.Rectangle or EditorTool.Ellipse or EditorTool.Arrow or EditorTool.Pen
            || (_tool == EditorTool.ObjectSelect && _selectedElements.Any(e => e is Shape)) ? Visibility.Visible : Visibility.Collapsed;
        ArrowOptions.Visibility = _tool == EditorTool.Arrow ? Visibility.Visible : Visibility.Collapsed;
        MosaicOptions.Visibility = _tool == EditorTool.Mosaic ? Visibility.Visible : Visibility.Collapsed;
        TextOptions.Visibility = _tool == EditorTool.Text || (_tool == EditorTool.ObjectSelect && _selectedElements.Any(e => e is TextBox or TextBlock)) ? Visibility.Visible : Visibility.Collapsed;
        StickerOptions.Visibility = _tool == EditorTool.Emoji ? Visibility.Visible : Visibility.Collapsed;
        PrecisionRegionOptions.Visibility = _tool is EditorTool.RegionSelect or EditorTool.Crop ? Visibility.Visible : Visibility.Collapsed;
        if (_tool is EditorTool.RegionSelect or EditorTool.Crop && _region is { } region)
        {
            RegionX.Value = Math.Round(region.X); RegionY.Value = Math.Round(region.Y);
            RegionWidth.Value = Math.Round(region.Width); RegionHeight.Value = Math.Round(region.Height);
        }
        if (_tool is EditorTool.Text or EditorTool.Emoji or EditorTool.Mosaic) SizeSection.Visibility = Visibility.Collapsed;
        if (_tool == EditorTool.ObjectSelect)
        {
            bool shapeSelected = _selectedElements.Any(element => element is Shape);
            bool textSelected = _selectedElements.Any(element => element is TextBox or TextBlock);
            ColorSection.Visibility = shapeSelected || textSelected ? Visibility.Visible : Visibility.Collapsed;
            SizeSection.Visibility = shapeSelected ? Visibility.Visible : Visibility.Collapsed;
            FillSection.Visibility = _selectedElements.Any(element => element is Rectangle or Ellipse) ? Visibility.Visible : Visibility.Collapsed;
        }
        StrokeColorLabel.Text = _tool == EditorTool.Text || (_tool == EditorTool.ObjectSelect && _selectedElements.Any(element => element is TextBox or TextBlock)) ? "文字颜色" : "描边颜色";
    }

    private void BeginMosaicStroke(Point point)
    {
        CancelMosaicStroke();
        if (_imageWidth * _imageHeight > 40_000_000)
        {
            ShowMessage("图片过大", "马赛克画笔支持最多 4000 万像素；请先缩小或裁剪。", InfoBarSeverity.Warning);
            return;
        }
        ClearSelection();
        var capture = RenderPixelsAsync();
        // This guide is in the non-exported overlay, not in the sampled image.
        var preview = new Polyline
        {
            Stroke = new SolidColorBrush(Colors.DeepSkyBlue), Opacity = .45,
            StrokeThickness = MosaicDiameter.Value, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        preview.Points.Add(point); preview.Points.Add(new Point(point.X + .001, point.Y));
        SelectionOverlayCanvas.Children.Add(preview);
        _mosaicStroke = new MosaicStroke
        {
            Pixels = capture, Document = _activeDocument!, Preview = preview,
            Width = (int)_imageWidth, Height = (int)_imageHeight,
            BlockSize = (int)Math.Clamp(ValidValue(MosaicBlockSize, 12), 2, 64),
            Diameter = MosaicDiameter.Value, Square = MosaicShape.SelectedIndex == 1,
            Points = new() { new(point.X, point.Y) }
        };
        // Cancellation can abandon an asynchronous renderer: observe failures too.
        _ = capture.ContinueWith(task => System.Diagnostics.Debug.WriteLine(task.Exception), TaskContinuationOptions.OnlyOnFaulted);
    }

    private void ExtendMosaicStroke(Point point, bool force = false)
    {
        if (_mosaicStroke is not { } stroke || stroke.Points.Count >= 10_000) return;
        var last = stroke.Points.Last();
        if (!force && Math.Sqrt(Math.Pow(point.X - last.X, 2) + Math.Pow(point.Y - last.Y, 2)) < Math.Max(1, stroke.Diameter / 8)) return;
        stroke.Points.Add(new(point.X, point.Y));
        stroke.Preview.Points.Add(point);
    }

    private void CancelMosaicStroke()
    {
        if (_mosaicStroke is { } stroke) SelectionOverlayCanvas.Children.Remove(stroke.Preview);
        _mosaicStroke = null;
    }

    private async Task FinishMosaicStrokeAsync(Point point)
    {
        if (_mosaicStroke is not { } stroke) return;
        ExtendMosaicStroke(point, true);
        SetWorkspaceBusy(true);
        try
        {
            byte[] source = await stroke.Pixels;
            if (!ReferenceEquals(stroke, _mosaicStroke) || !ReferenceEquals(stroke.Document, _activeDocument)) return;
            var patch = await Task.Run(() => MosaicBrushPainter.Paint(source, stroke.Width, stroke.Height, stroke.Points, stroke.Diameter, stroke.BlockSize, stroke.Square));
            if (!ReferenceEquals(stroke, _mosaicStroke)) return;
            var bitmap = new WriteableBitmap(patch.Width, patch.Height);
            using (var output = bitmap.PixelBuffer.AsStream()) await output.WriteAsync(patch.Bytes);
            bitmap.Invalidate();
            var image = new Image { Source = bitmap, Width = patch.Width, Height = patch.Height, Stretch = Stretch.Fill };
            Canvas.SetLeft(image, patch.Left); Canvas.SetTop(image, patch.Top);
            AnnotationCanvas.Children.Add(image);
            Commit(new AddElementsCommand(this, new[] { image }));
        }
        catch (Exception ex) { ShowMessage("马赛克绘制失败", ex.Message, InfoBarSeverity.Error); }
        finally { CancelMosaicStroke(); SetWorkspaceBusy(false); }
    }

    private Point ConstrainEndpoint(Point start, Point end, bool region)
    {
        double ratio = region ? RegionRatio.SelectedIndex switch { 1 => 1, 2 => 4d / 3, 3 => 3d / 4, 4 => 16d / 9, 5 => 9d / 16, _ => 0 } : ConstrainShape.IsChecked == true ? 1 : 0;
        if (ratio == 0) return end;
        double width = Math.Abs(end.X - start.X), height = Math.Abs(end.Y - start.Y);
        double targetWidth = Math.Max(width, height * ratio), targetHeight = targetWidth / ratio;
        double sx = end.X < start.X ? -1 : 1, sy = end.Y < start.Y ? -1 : 1;
        double factor = Math.Min(1, Math.Min((sx > 0 ? _imageWidth - start.X : start.X) / Math.Max(1, targetWidth), (sy > 0 ? _imageHeight - start.Y : start.Y) / Math.Max(1, targetHeight)));
        return new Point(start.X + sx * targetWidth * factor, start.Y + sy * targetHeight * factor);
    }

    private void ApplyPreciseRegion_Click(object sender, RoutedEventArgs e)
    {
        if (!HasImage || _workspaceBusy) return;
        double x = Math.Clamp(ValidValue(RegionX, 0), 0, _imageWidth - 1), y = Math.Clamp(ValidValue(RegionY, 0), 0, _imageHeight - 1);
        _region = new Rect(x, y, Math.Clamp(ValidValue(RegionWidth, 100), 1, _imageWidth - x), Math.Clamp(ValidValue(RegionHeight, 100), 1, _imageHeight - y));
        UpdateRegionVisual(); UpdateToolProperties();
    }
    private void SelectWholeRegion_Click(object sender, RoutedEventArgs e)
    {
        if (!HasImage || _workspaceBusy) return;
        _region = new Rect(0, 0, _imageWidth, _imageHeight);
        UpdateRegionVisual(); UpdateToolProperties();
    }
    private async void RecognizeRegion_Click(object sender, RoutedEventArgs e)
    {
        if (!_region.HasValue || _workspaceBusy) return;
        ActivateTool(EditorTool.Ocr);
        await StartOcrAsync(true);
    }

    private void ObjectAction_Click(object sender, RoutedEventArgs e)
    {
        if (_workspaceBusy || _selectedElements.Count == 0 || sender is not Button { Tag: string action }) return;
        var selected = _selectedElements.ToArray();
        if (action == "Delete") { DeleteSelection(); return; }
        if (action == "Duplicate")
        {
            var copies = selected.Select(CloneAnnotation).Where(element => element is not null).Cast<UIElement>().ToArray();
            foreach (var copy in copies) AnnotationCanvas.Children.Add(copy);
            if (copies.Length > 0) { Commit(new AddElementsCommand(this, copies)); SelectElements(copies); }
            return;
        }
        if (action is "Front" or "Back")
        {
            var before = AnnotationCanvas.Children.ToArray();
            var rest = before.Except(selected);
            var after = action == "Front" ? rest.Concat(selected).ToArray() : selected.Concat(rest).ToArray();
            void Apply(UIElement[] order) { AnnotationCanvas.Children.Clear(); foreach (var item in order) AnnotationCanvas.Children.Add(item); SelectElements(selected); }
            Apply(after); Commit(new ActionEditCommand(() => Apply(before), () => Apply(after)));
            return;
        }
        var changes = new List<(UIElement, ElementSnapshot, ElementSnapshot)>();
        foreach (var item in selected)
        {
            var before = ElementSnapshot.Capture(item); var bounds = GetElementBounds(item);
            MoveElement(item, action == "CenterX" ? (_imageWidth - bounds.Width) / 2 - bounds.X : 0, action == "CenterY" ? (_imageHeight - bounds.Height) / 2 - bounds.Y : 0);
            changes.Add((item, before, ElementSnapshot.Capture(item)));
        }
        Commit(new GeometryCommand(changes, this)); UpdateSelectionVisual();
    }

    private UIElement? CloneAnnotation(UIElement element)
    {
        UIElement? copy = element switch
        {
            Rectangle rectangle => new Rectangle { RadiusX = rectangle.RadiusX, RadiusY = rectangle.RadiusY },
            Ellipse => new Ellipse(),
            Polyline line => new Polyline { Points = new PointCollection() },
            Microsoft.UI.Xaml.Shapes.Path path => new Microsoft.UI.Xaml.Shapes.Path { Data = path.Data },
            Image image => new Image { Source = image.Source, Stretch = image.Stretch },
            TextBox text => new TextBox { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight, FontStyle = text.FontStyle, TextAlignment = text.TextAlignment, Foreground = text.Foreground, Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinWidth = 96, MaxWidth = text.MaxWidth, Padding = text.Padding },
            TextBlock text => new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight, FontStyle = text.FontStyle, TextAlignment = text.TextAlignment, Foreground = text.Foreground, IsHitTestVisible = false },
            _ => null
        };
        if (copy is null) return null;
        if (element is Polyline originalLine && copy is Polyline clonedLine) foreach (var point in originalLine.Points) clonedLine.Points.Add(point);
        if (element is Shape originalShape && copy is Shape clonedShape)
        {
            clonedShape.Stroke = originalShape.Stroke; clonedShape.Fill = originalShape.Fill; clonedShape.StrokeThickness = originalShape.StrokeThickness;
            clonedShape.StrokeDashArray = new DoubleCollection(); foreach (var dash in originalShape.StrokeDashArray) clonedShape.StrokeDashArray.Add(dash);
            clonedShape.StrokeStartLineCap = originalShape.StrokeStartLineCap; clonedShape.StrokeEndLineCap = originalShape.StrokeEndLineCap; clonedShape.StrokeLineJoin = originalShape.StrokeLineJoin;
            clonedShape.IsHitTestVisible = false;
        }
        copy.Opacity = element.Opacity;
        ElementSnapshot.Capture(element).Apply(copy);
        Canvas.SetLeft(copy, (double.IsNaN(Canvas.GetLeft(copy)) ? 0 : Canvas.GetLeft(copy)) + 16);
        Canvas.SetTop(copy, (double.IsNaN(Canvas.GetTop(copy)) ? 0 : Canvas.GetTop(copy)) + 16);
        if (copy is TextBox editor)
        {
            editor.TextChanged += (_, _) => MarkDocumentDirty();
            editor.DoubleTapped += (_, _) => editor.Focus(FocusState.Programmatic);
            editor.PointerPressed += (_, args) =>
            {
                if (_tool != EditorTool.ObjectSelect) return;
                SelectElements(new[] { editor });
                _startPoint = _lastPoint = ClampPoint(args.GetCurrentPoint(EditorSurface).Position);
                _dragElement = editor; _dragBeforeSnapshot = ElementSnapshot.Capture(editor);
                _dragStartScaleX = _dragBeforeSnapshot.ScaleX; _dragStartScaleY = _dragBeforeSnapshot.ScaleY;
                _dragStartBounds = GetElementBounds(editor); _isMoving = true;
                _isResizing = TryGetResizeAnchor(_startPoint, _dragStartBounds, out _resizeAnchor);
                EditorSurface.CapturePointer(args.Pointer); args.Handled = true;
            };
        }
        return copy;
    }

    private void ApplyDrawingStyle_Click(object sender, RoutedEventArgs e)
    {
        if (_workspaceBusy) return;
        var shapes = _selectedElements.OfType<Shape>().ToArray();
        if (shapes.Length == 0) { ShowMessage("未选择形状", "切换对象选择，选中形状后应用。当前选项也会用于新绘制的形状。", InfoBarSeverity.Informational); return; }
        var before = shapes.Select(shape => (shape, shape.Stroke, shape.StrokeThickness, shape.Opacity, shape.StrokeDashArray)).ToArray();
        var brush = CurrentBrush; double size = CurrentSize, opacity = DrawingAlpha; var dash = DrawingDash;
        void Apply() { foreach (var shape in shapes) { shape.Stroke = brush; shape.StrokeThickness = size; shape.Opacity = opacity; shape.StrokeDashArray = dash; } UpdateSelectionVisual(); }
        Apply();
        Commit(new ActionEditCommand(() => { foreach (var item in before) { item.shape.Stroke = item.Stroke; item.shape.StrokeThickness = item.StrokeThickness; item.shape.Opacity = item.Opacity; item.shape.StrokeDashArray = item.StrokeDashArray; } UpdateSelectionVisual(); }, Apply));
    }

    private void ApplyTextStyle_Click(object sender, RoutedEventArgs e)
    {
        if (_workspaceBusy) return;
        var texts = _selectedElements.Where(element => element is TextBox or TextBlock).ToArray();
        if (texts.Length == 0) { ShowMessage("未选择文字", "请选择文字对象，或在图片上新建文字。", InfoBarSeverity.Informational); return; }
        var undo = new List<Action>(); var redo = new List<Action>();
        var family = new FontFamily(((ComboBoxItem)TextFontPicker.SelectedItem).Content.ToString()!);
        double size = Math.Clamp(ValidValue(TextFontSize, 28), 10, 160);
        var weight = TextBold.IsChecked == true ? FontWeights.Bold : FontWeights.Normal;
        var style = TextItalic.IsChecked == true ? FontStyle.Italic : FontStyle.Normal;
        var alignment = TextAlignPicker.SelectedIndex switch { 1 => TextAlignment.Center, 2 => TextAlignment.Right, _ => TextAlignment.Left };
        var brush = CurrentBrush;
        foreach (var element in texts)
        {
            if (element is TextBox text)
            {
                var old = (text.FontFamily, text.FontSize, text.FontWeight, text.FontStyle, text.TextAlignment, text.Foreground);
                undo.Add(() => { text.FontFamily = old.FontFamily; text.FontSize = old.FontSize; text.FontWeight = old.FontWeight; text.FontStyle = old.FontStyle; text.TextAlignment = old.TextAlignment; text.Foreground = old.Foreground; });
                redo.Add(() => { text.FontFamily = family; text.FontSize = size; text.FontWeight = weight; text.FontStyle = style; text.TextAlignment = alignment; text.Foreground = brush; });
            }
            else if (element is TextBlock block)
            {
                var old = (block.FontFamily, block.FontSize, block.FontWeight, block.FontStyle, block.TextAlignment, block.Foreground);
                undo.Add(() => { block.FontFamily = old.FontFamily; block.FontSize = old.FontSize; block.FontWeight = old.FontWeight; block.FontStyle = old.FontStyle; block.TextAlignment = old.TextAlignment; block.Foreground = old.Foreground; });
                redo.Add(() => { block.FontFamily = family; block.FontSize = size; block.FontWeight = weight; block.FontStyle = style; block.TextAlignment = alignment; block.Foreground = brush; });
            }
        }
        void Apply(List<Action> actions) { foreach (var action in actions) action(); UpdateSelectionVisual(); }
        Apply(redo); Commit(new ActionEditCommand(() => Apply(undo), () => Apply(redo)));
    }
}
