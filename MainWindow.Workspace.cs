using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Streams;

namespace FluentCanvas;

public sealed partial class MainWindow
{
    private sealed class ImageDocument
    {
        public string Name { get; set; } = "未命名";
        public ImageSource? Source { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double Zoom { get; set; } = 1;
        public double HorizontalOffset { get; set; }
        public double VerticalOffset { get; set; }
        public List<UIElement> Elements { get; set; } = new();
        public IEditCommand[] Undo { get; set; } = Array.Empty<IEditCommand>();
        public IEditCommand[] Redo { get; set; } = Array.Empty<IEditCommand>();
        public LocalOcrLine[] OcrLines { get; set; } = Array.Empty<LocalOcrLine>();
        public Rect? Region { get; set; }
        public EditorTool Tool { get; set; }
        public bool Dirty { get; set; }
        public TabViewItem? Tab { get; set; }
        public override string ToString() => Name;
    }

    private readonly List<ImageDocument> _documents = new();
    private ImageDocument? _activeDocument;
    private bool _switchingDocument;
    private bool _workspaceBusy;
    private bool _allowWindowClose;
    private bool _closePromptOpen;
    private bool _modalOpen;

    private void InitializeWorkspace()
    {
        AppWindow.Closing += async (_, args) =>
        {
            if (_allowWindowClose) return;
            if (_workspaceBusy || _modalOpen) { args.Cancel = true; return; }
            if (!_documents.Any(document => document.Dirty)) return;
            args.Cancel = true;
            if (_closePromptOpen) return;
            _closePromptOpen = true;
            try
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = RootLayout.XamlRoot,
                    Title = "关闭窗口？",
                    Content = "此窗口有尚未导出的编辑。关闭会丢弃这些编辑，原图片文件不会被修改。",
                    PrimaryButtonText = "丢弃编辑并关闭",
                    CloseButtonText = "继续编辑",
                    DefaultButton = ContentDialogButton.Close
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    _allowWindowClose = true;
                    Close();
                }
            }
            finally { _closePromptOpen = false; }
        };
    }

    private void SaveActiveDocument()
    {
        if (_activeDocument is null) return;
        CancelMosaicStroke();
        // A document snapshot must never contain an uncommitted pointer preview.
        if (_isDrawing || _isMoving || _isResizing)
        {
            if (_dragElement is not null) _dragBeforeSnapshot?.Apply(_dragElement);
            if (_previewElement is not null) AnnotationCanvas.Children.Remove(_previewElement);
            _previewElement = _dragElement = null;
            _dragBeforeSnapshot = null;
            _isDrawing = _isMoving = _isResizing = false;
            EditorSurface.ReleasePointerCaptures();
        }
        _activeDocument.Source = SourceImage.Source;
        _activeDocument.Width = _imageWidth;
        _activeDocument.Height = _imageHeight;
        _activeDocument.Elements = AnnotationCanvas.Children.ToList();
        _activeDocument.Undo = _undo.ToArray();
        _activeDocument.Redo = _redo.ToArray();
        _activeDocument.OcrLines = _ocrLines.ToArray();
        _activeDocument.Region = _region;
        _activeDocument.Tool = _tool;
        _activeDocument.Zoom = _zoom;
        _activeDocument.HorizontalOffset = CanvasScroller.HorizontalOffset;
        _activeDocument.VerticalOffset = CanvasScroller.VerticalOffset;
    }

    private void RestoreDocument(ImageDocument document)
    {
        _ocrGeneration++;
        _ocrCancellation?.Cancel();
        EditorSurface.ReleasePointerCaptures();
        _isDrawing = _isMoving = _isResizing = _isPanning = _isRegionSelecting = false;
        _previewElement = _dragElement = null;
        _activeDocument = document;
        SelectionOverlayCanvas.Visibility = Visibility.Visible;
        _documentName = document.Name;
        ClearOcrOverlay();
        ResetInteractionState();
        SourceImage.Source = document.Source;
        _imageWidth = document.Width;
        _imageHeight = document.Height;
        EditorSurface.Width = AnnotationCanvas.Width = SelectionOverlayCanvas.Width = _imageWidth;
        EditorSurface.Height = AnnotationCanvas.Height = SelectionOverlayCanvas.Height = _imageHeight;
        AnnotationCanvas.Children.Clear();
        foreach (var element in document.Elements) AnnotationCanvas.Children.Add(element);
        RestoreStack(_undo, document.Undo);
        RestoreStack(_redo, document.Redo);
        ActivateTool(document.Tool);
        _region = document.Region;
        if (_region.HasValue) UpdateRegionVisual();
        if (document.OcrLines.Length > 0) ApplyOcrLines(document.OcrLines);
        OcrTextOverlayCanvas.IsHitTestVisible = document.Tool == EditorTool.Ocr && document.OcrLines.Length > 0;
        OcrProgressBar.Visibility = Visibility.Collapsed;
        OcrProgressBar.IsIndeterminate = false;
        OcrWholeButton.IsEnabled = true;
        OcrRegionButton.IsEnabled = _region.HasValue;
        OcrRegionButton.IsEnabled = _region.HasValue;
        OcrCancelButton.IsEnabled = false;
        OcrStatusText.Text = document.OcrLines.Length > 0 ? $"识别完成：{document.OcrLines.Length} 行" : "未运行";
        SurfaceHost.Visibility = Visibility.Visible;
        EmptyState.Visibility = Visibility.Collapsed;
        ImageInfoText.Text = $"{_imageWidth:0} × {_imageHeight:0}";
        SetZoom(document.Zoom);
        UpdateZoom();
        CanvasScroller.ChangeView(document.HorizontalOffset, document.VerticalOffset, null, true);
        CloseSettingsView();
        UpdateToolProperties();
    }

    private static void RestoreStack(Stack<IEditCommand> stack, IEditCommand[] topFirst)
    {
        stack.Clear();
        foreach (var command in topFirst.Reverse()) stack.Push(command);
    }

    private void AddDocumentTab(ImageDocument document)
    {
        var tab = new TabViewItem { Header = document.Name, Tag = document, IsClosable = true };
        tab.IconSource = new ImageIconSource { ImageSource = document.Source };
        document.Tab = tab;
        _switchingDocument = true;
        try
        {
            DocumentTabs.TabItems.Add(tab);
            DocumentTabs.SelectedItem = tab;
            DocumentTabs.Visibility = Visibility.Visible;
        }
        finally { _switchingDocument = false; }
        RefreshTabHeaders();
    }

    private void RefreshTabHeaders()
    {
        foreach (var document in _documents)
            if (document.Tab is not null) document.Tab.Header = document.Name + (document.Dirty ? " •" : "");
    }

    private void MarkDocumentDirty()
    {
        if (_activeDocument is null) return;
        _activeDocument.Dirty = true;
        RefreshTabHeaders();
        ClearOcrOverlay();
        _ocrGeneration++;
        _ocrCancellation?.Cancel();
        OcrProgressBar.Visibility = Visibility.Collapsed;
        OcrCancelButton.IsEnabled = false;
        OcrWholeButton.IsEnabled = true;
    }

    private void DocumentTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_switchingDocument || _workspaceBusy || DocumentTabs.SelectedItem is not TabViewItem { Tag: ImageDocument document }) return;
        if (ReferenceEquals(document, _activeDocument)) return;
        SaveActiveDocument();
        RestoreDocument(document);
    }

    private async void DocumentTabs_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (_workspaceBusy || _modalOpen || args.Tab.Tag is not ImageDocument document) return;
        if (document.Dirty)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = RootLayout.XamlRoot, Title = $"关闭“{document.Name}”？",
                Content = "此图片有尚未导出的编辑。请导出后关闭，或选择丢弃编辑。",
                PrimaryButtonText = "丢弃并关闭", CloseButtonText = "继续编辑", DefaultButton = ContentDialogButton.Close
            };
            _modalOpen = true;
            try { if (await dialog.ShowAsync() != ContentDialogResult.Primary) return; }
            finally { _modalOpen = false; }
        }
        var wasActive = ReferenceEquals(document, _activeDocument);
        _switchingDocument = true;
        try
        {
            _documents.Remove(document);
            DocumentTabs.TabItems.Remove(args.Tab);
            if (wasActive)
            {
                _activeDocument = null;
                if (_documents.Count > 0)
                {
                    var next = _documents.Last();
                    RestoreDocument(next);
                    DocumentTabs.SelectedItem = next.Tab;
                }
                else
                {
                    _ocrGeneration++;
                    _ocrCancellation?.Cancel();
                    ClearOcrOverlay();
                    ResetInteractionState();
                    SourceImage.Source = null;
                    AnnotationCanvas.Children.Clear();
                    _undo.Clear(); _redo.Clear();
                    _imageWidth = _imageHeight = 0;
                    SurfaceHost.Visibility = Visibility.Collapsed;
                    EmptyState.Visibility = Visibility.Visible;
                    ImageInfoText.Text = string.Empty;
                    DocumentTabs.Visibility = Visibility.Collapsed;
                }
            }
        }
        finally { _switchingDocument = false; }
    }

    private async Task ImportFilesAsync(IEnumerable<StorageFile> files)
    {
        if (_workspaceBusy) return;
        SetWorkspaceBusy(true);
        var errors = new List<string>();
        try
        {
            foreach (var file in files.Where(IsSupportedImage))
            {
                try { await LoadStorageFileAsync(file); }
                catch (Exception ex) { errors.Add($"{file.Name}：{ex.Message}"); }
            }
        }
        finally { SetWorkspaceBusy(false); }
        if (errors.Count > 0) ShowMessage("部分图片未能导入", string.Join(Environment.NewLine, errors.Take(5)), InfoBarSeverity.Warning);
    }

    private void SetWorkspaceBusy(bool busy)
    {
        _workspaceBusy = busy;
        DocumentTabs.IsEnabled = !busy;
        WorkspaceCommands.IsEnabled = !busy;
        EditorContent.IsHitTestVisible = !busy;
    }

    private void Workspace_DragOver(object sender, DragEventArgs e)
    {
        if (!_workspaceBusy && e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "添加图片到工作区";
        }
    }

    private async void Workspace_Drop(object sender, DragEventArgs e)
    {
        try { await ImportFilesAsync((await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>()); }
        catch (Exception ex) { ShowMessage("无法导入拖放图片", ex.Message, InfoBarSeverity.Error); }
    }

    private void NewWindow_Click(object sender, RoutedEventArgs e) => App.OpenWindow();

    private async Task<byte[]> CaptureCurrentPngAsync()
    {
        ClearTextEditorFocus();
        EditorSurface.UpdateLayout();
        using var stream = new InMemoryRandomAccessStream();
        await RenderToStreamAsync(stream, Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId);
        stream.Seek(0);
        using var input = stream.AsStreamForRead();
        using var output = new MemoryStream();
        await input.CopyToAsync(output);
        return output.ToArray();
    }

    private async Task OpenPngDocumentAsync(byte[] png, string name, bool edited)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(png);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        await LoadStreamAsync(stream, name);
        if (edited) MarkDocumentDirty();
    }

    private async void CopyToWindow_Click(object sender, RoutedEventArgs e)
    {
        if (!HasImage || _workspaceBusy) return;
        SetWorkspaceBusy(true);
        try
        {
            var bytes = await CaptureCurrentPngAsync();
            var window = App.OpenWindow();
            await window.OpenPngDocumentAsync(bytes, _documentName + "（副本）", true);
        }
        catch (Exception ex) { ShowMessage("无法创建窗口副本", ex.Message, InfoBarSeverity.Error); }
        finally { SetWorkspaceBusy(false); }
    }

    private async void AddImageLayer_Click(object sender, RoutedEventArgs e)
    {
        if (!HasImage || _workspaceBusy) return;
        SetWorkspaceBusy(true);
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".webp" }) picker.FileTypeFilter.Add(extension);
            InitializePicker(picker);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            using var stream = await file.OpenReadAsync();
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            if ((long)decoder.PixelWidth * decoder.PixelHeight > 80_000_000)
                throw new InvalidOperationException("图片图层过大，请先缩小至 8000 万像素以内。");
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            var scale = Math.Min(1, Math.Min(_imageWidth / bitmap.PixelWidth, _imageHeight / bitmap.PixelHeight) * 0.65);
            var layer = new Image { Source = bitmap, Width = bitmap.PixelWidth * scale, Height = bitmap.PixelHeight * scale, Stretch = Stretch.Fill };
            Canvas.SetLeft(layer, (_imageWidth - layer.Width) / 2);
            Canvas.SetTop(layer, (_imageHeight - layer.Height) / 2);
            AnnotationCanvas.Children.Add(layer);
            Commit(new AddElementsCommand(this, new[] { layer }));
            ActivateTool(EditorTool.ObjectSelect);
            SelectElements(new[] { layer });
        }
        catch (Exception ex) { ShowMessage("无法添加图片图层", ex.Message, InfoBarSeverity.Error); }
        finally { SetWorkspaceBusy(false); }
    }
}
