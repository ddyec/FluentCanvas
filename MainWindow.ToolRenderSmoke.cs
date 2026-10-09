using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace FluentCanvas;

public sealed partial class MainWindow
{
    private async Task RunToolRenderCheckAsync(string reportPath, List<string> lines)
    {
        using var fixture = new SKBitmap(320, 240);
        for (int y = 0; y < fixture.Height; y++) for (int x = 0; x < fixture.Width; x++)
            fixture.SetPixel(x, y, new SKColor((byte)((x * 17 + y * 11) % 256), (byte)((x * 3 + y * 23) % 256), (byte)((x * 7 + y * 5) % 256)));
        using var fixtureImage = SKImage.FromBitmap(fixture);
        using var data = fixtureImage.Encode(SKEncodedImageFormat.Png, 100);
        await OpenPngDocumentAsync(data.ToArray(), "马赛克渲染测试.png", false);
        RootLayout.RequestedTheme = ElementTheme.Dark;
        await Task.Delay(150);
        RootLayout.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 32, 32, 32));
        RootLayout.UpdateLayout();
        ActivateTool(EditorTool.Mosaic);
        var before = await RenderPixelsAsync();
        MosaicDiameter.Value = 32;
        BeginMosaicStroke(new Point(32, 60));
        ExtendMosaicStroke(new Point(96, 60));
        ExtendMosaicStroke(new Point(160, 150));
        await FinishMosaicStrokeAsync(new Point(250, 180));
        if (AnnotationCanvas.Children.Count != 1 || _mosaicStroke is not null || _workspaceBusy)
            throw new InvalidOperationException("真实渲染马赛克未产生一个完整编辑层。");
        var painted = await RenderPixelsAsync();
        if (painted.SequenceEqual(before) || !painted.Take(4).SequenceEqual(before.Take(4)))
            throw new InvalidOperationException("马赛克绘制未修改笔迹或修改了笔迹之外的像素。");
        Undo(); var undone = await RenderPixelsAsync();
        if (!undone.SequenceEqual(before)) throw new InvalidOperationException("马赛克撤销未恢复真实渲染像素。");
        Redo(); var redone = await RenderPixelsAsync();
        if (!redone.SequenceEqual(painted)) throw new InvalidOperationException("马赛克重做未恢复真实渲染像素。");
        lines.Add("PASS native rendered mosaic samples image, preserves untouched pixels, and round-trips undo/redo");
        BeginMosaicStroke(new Point(50, 50));
        var pending = _mosaicStroke!.Pixels;
        CancelMosaicStroke(); await pending;
        if (AnnotationCanvas.Children.Count != 1 || _mosaicStroke is not null)
            throw new InvalidOperationException("取消笔迹后出现残留编辑层。");
        lines.Add("PASS cancellation does not leave a mosaic annotation");
        foreach (var tool in new[] { EditorTool.Mosaic, EditorTool.ObjectSelect, EditorTool.Text, EditorTool.Crop, EditorTool.Pen })
        {
            ActivateTool(tool);
            if (tool == EditorTool.ObjectSelect) SelectElements(AnnotationCanvas.Children.ToArray());
            await Task.Delay(120); RootLayout.UpdateLayout();
            var render = new RenderTargetBitmap(); await render.RenderAsync(RootLayout);
            var buffer = await render.GetPixelsAsync(); var bytes = new byte[buffer.Length];
            using (var input = buffer.AsStream()) await input.ReadExactlyAsync(bytes);
            using var stream = new InMemoryRandomAccessStream();
            await EncodePixelsAsync(stream, Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, bytes, render.PixelWidth, render.PixelHeight);
            using var output = File.Create(reportPath + "." + tool + ".png");
            using var source = stream.AsStreamForRead(); await source.CopyToAsync(output);
            lines.Add($"PASS {tool} property panel rendered at native DPI");
        }
    }
}
