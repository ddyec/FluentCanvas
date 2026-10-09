using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace FluentCanvas;

public sealed partial class MainWindow
{
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(IntPtr first, IntPtr second);
    [DllImport("shcore.dll")] private static extern int GetProcessDpiAwareness(IntPtr process, out int awareness);

    internal async Task RunDisplaySmokeAsync(string reportPath)
    {
        // App-owned diagnostic, offscreen and never activated. No desktop automation,
        // screenshots of other apps, display settings changes, or mouse/keyboard input.
        AppWindow.Move(new Windows.Graphics.PointInt32(-12000, -12000));
        AppWindow.Show(false);
        for (int attempt = 0; attempt < 100 && RootLayout.XamlRoot is null; attempt++)
            await Task.Delay(50);
        await Task.Delay(250);
        RootLayout.UpdateLayout();
        var hwnd = WindowNative.GetWindowHandle(this);
        GetProcessDpiAwareness(IntPtr.Zero, out var awareness);
        var scale = RootLayout.XamlRoot?.RasterizationScale ?? 0;
        var lines = new List<string>
        {
            $"ProcessDpiAwareness={awareness} (0=Unaware, 1=System, 2=PerMonitor)",
            $"WindowPerMonitorV2={AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(hwnd), new IntPtr(-4))}",
            $"WindowDpi={GetDpiForWindow(hwnd)}",
            $"XamlRasterizationScale={scale}",
            $"RootLayoutRounding={RootLayout.UseLayoutRounding}"
        };
        var buttons = _toolButtons.Append(SettingsButton).ToArray();
        foreach (var button in buttons)
        {
            var panel = (StackPanel)button.Content;
            var icon = (FrameworkElement)panel.Children[0];
            lines.Add($"{button.Name}: {icon.GetType().Name}, {icon.ActualWidth}x{icon.ActualHeight} DIP, physical={icon.ActualWidth * scale}x{icon.ActualHeight * scale}");
        }
        if (awareness != 2 || !AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(hwnd), new IntPtr(-4)))
            throw new InvalidOperationException("应用未启用 Per-Monitor V2 DPI 感知。");
        foreach (var button in buttons)
            if (((StackPanel)button.Content).Children[0] is not ToolIcon { Width: 20, Height: 20 })
                throw new InvalidOperationException("侧栏图标不是统一的 20x20 矢量图标。");
        foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light })
        {
            RootLayout.RequestedTheme = theme;
            await Task.Delay(350);
            // RenderTargetBitmap omits the system Mica backplate. Supply an opaque
            // diagnostic-only backdrop so alpha does not misrepresent theme contrast.
            RootLayout.Background = new SolidColorBrush(theme == ElementTheme.Dark ? Microsoft.UI.ColorHelper.FromArgb(255, 32, 32, 32) : Microsoft.UI.ColorHelper.FromArgb(255, 244, 244, 244));
            RootLayout.UpdateLayout();
            var render = new RenderTargetBitmap();
            await render.RenderAsync(RootLayout);
            var buffer = await render.GetPixelsAsync();
            var bytes = new byte[buffer.Length];
            using (var input = buffer.AsStream()) await input.ReadExactlyAsync(bytes);
            using var stream = new InMemoryRandomAccessStream();
            await EncodePixelsAsync(stream, Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, bytes, render.PixelWidth, render.PixelHeight);
            stream.Seek(0);
            using var output = File.Create(reportPath + "." + theme + ".png");
            using var source = stream.AsStreamForRead();
            await source.CopyToAsync(output);
            var expectedWidth = RootLayout.ActualWidth * scale;
            if (Math.Abs(render.PixelWidth - expectedWidth) > 1)
                throw new InvalidOperationException("XAML 渲染像素宽度未与真实 DPI 对齐。");
            lines.Add($"PASS {theme}: XAML {RootLayout.ActualWidth}x{RootLayout.ActualHeight} DIP -> {render.PixelWidth}x{render.PixelHeight} physical pixels");
        }
        ToolRailToggle_Click(ToolRailToggle, new RoutedEventArgs());
        RootLayout.UpdateLayout();
        if (ToolColumn.Width.Value != 56 || buttons.Any(button => ((FrameworkElement)((StackPanel)button.Content).Children[0]).ActualWidth != 20))
            throw new InvalidOperationException("折叠侧栏时图标尺寸或栏宽发生异常。");
        ToolRailToggle_Click(ToolRailToggle, new RoutedEventArgs());
        lines.Add("PASS sidebar collapse retains 20x20 vector icon size");
        await RunToolRenderCheckAsync(reportPath, lines);
        File.WriteAllText(reportPath, string.Join(Environment.NewLine, lines));
    }
}
