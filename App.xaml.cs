using Microsoft.UI.Xaml;

namespace FluentCanvas;

public partial class App : Application
{
    private static readonly List<MainWindow> Windows = new();
    public static MainWindow? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, args) => System.Diagnostics.Debug.WriteLine(args.Exception);
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var commandLine = Environment.GetCommandLineArgs();
        if (commandLine.Length >= 3 && commandLine[1] == "--display-smoke")
        {
            var testWindow = new MainWindow();
            try { await testWindow.RunDisplaySmokeAsync(commandLine[2]); }
            catch (Exception ex) { File.WriteAllText(commandLine[2], "FAIL\n" + ex); }
            finally { testWindow.CloseForSmoke(); Exit(); }
            return;
        }
        if (commandLine.Length >= 3 && commandLine[1] == "--workspace-smoke")
        {
            // A hidden WinUI window exercises document state on the real UI thread.
            // No activation, desktop interaction or external OCR service is involved.
            var testWindow = new MainWindow();
            try { await testWindow.RunWorkspaceSmokeAsync(commandLine[2]); }
            catch (Exception ex) { File.WriteAllText(commandLine[2], "FAIL\n" + ex); }
            finally { testWindow.CloseForSmoke(); Exit(); }
            return;
        }
        OpenWindow();
    }

    public static MainWindow OpenWindow()
    {
        var window = new MainWindow();
        Windows.Add(window);
        MainWindow = window;
        window.Closed += (_, _) =>
        {
            Windows.Remove(window);
            MainWindow = Windows.LastOrDefault();
        };
        window.Activate();
        return window;
    }
}
