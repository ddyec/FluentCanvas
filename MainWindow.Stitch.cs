using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace FluentCanvas;

public sealed partial class MainWindow
{
    private async void StitchImages_Click(object sender, RoutedEventArgs e)
    {
        if (_workspaceBusy || _modalOpen) return;
        if (_documents.Count < 2)
        {
            ShowMessage("先添加两张图片", "点击打开可一次选择多张图片，也可以把图片文件拖入工作区。", InfoBarSeverity.Informational);
            return;
        }
        if (_documents.Count >= 32)
        {
            ShowMessage("工作区已满", "请先关闭一个标签，为拼接结果留出位置。", InfoBarSeverity.Warning);
            return;
        }

        SaveActiveDocument();
        var original = _activeDocument;
        var order = new ObservableCollection<ListViewItem>();
        var checks = new Dictionary<ImageDocument, CheckBox>();
        var list = new ListView
        {
            ItemsSource = order, SelectionMode = ListViewSelectionMode.None,
            CanReorderItems = true, AllowDrop = true,
            Height = 170, BorderThickness = new Thickness(1)
        };
        foreach (var document in _documents)
        {
            var check = new CheckBox { Content = document.Name, IsChecked = true, MaxWidth = 300 };
            checks.Add(document, check);
            var up = new Button { Content = "↑", Padding = new Thickness(8, 2, 8, 2) };
            var down = new Button { Content = "↓", Padding = new Thickness(8, 2, 8, 2) };
            ToolTipService.SetToolTip(up, "上移"); ToolTipService.SetToolTip(down, "下移");
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(check); row.Children.Add(up); row.Children.Add(down);
            Grid.SetColumn(up, 1); Grid.SetColumn(down, 2);
            var item = new ListViewItem { Content = row, Tag = document, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            up.Click += (_, _) => { var index = order.IndexOf(item); if (index > 0) order.Move(index, index - 1); };
            down.Click += (_, _) => { var index = order.IndexOf(item); if (index < order.Count - 1) order.Move(index, index + 1); };
            order.Add(item);
        }
        var layout = new ComboBox { Header = "排列方式", SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        layout.Items.Add("纵向长图"); layout.Items.Add("横向拼图"); layout.Items.Add("网格拼图");
        var gap = new NumberBox { Header = "图片间距（像素）", Minimum = 0, Maximum = 200, Value = 0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var columns = new NumberBox { Header = "网格列数", Minimum = 1, Maximum = 8, Value = 2, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, IsEnabled = false };
        var match = new CheckBox { Content = "统一宽度 / 高度（保持比例）", IsChecked = true };
        var background = new ComboBox { Header = "背景", SelectedIndex = 0 };
        background.Items.Add("白色"); background.Items.Add("透明"); background.Items.Add("黑色");
        var preview = new Image { Height = 160, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
        var status = new TextBlock { Text = "勾选图片；拖动列表可调整顺序。原图片与标注都会保留。", TextWrapping = TextWrapping.Wrap };
        var refresh = new Button { Content = "生成预览" };
        var options = new Grid { ColumnSpacing = 12 };
        options.ColumnDefinitions.Add(new ColumnDefinition()); options.ColumnDefinitions.Add(new ColumnDefinition());
        options.Children.Add(gap); options.Children.Add(columns); Grid.SetColumn(columns, 1);
        var body = new StackPanel { Width = 480, Spacing = 12 };
        foreach (var item in new UIElement[] { status, list, layout, options, match, background, refresh, preview }) body.Children.Add(item);
        var dialog = new ContentDialog
        {
            XamlRoot = RootLayout.XamlRoot, Title = "拼接图片",
            Content = new ScrollViewer { Content = body, MaxHeight = Math.Clamp(RootLayout.ActualHeight - 180, 220, 520), VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = "创建拼接文档", CloseButtonText = "取消", IsPrimaryButtonEnabled = false
        };
        byte[]? result = null;
        var version = 0;
        var generating = false;
        void Invalidate()
        {
            version++;
            result = null;
            dialog.IsPrimaryButtonEnabled = false;
            preview.Visibility = Visibility.Collapsed;
        }
        layout.SelectionChanged += (_, _) => { columns.IsEnabled = layout.SelectedIndex == 2; match.IsEnabled = layout.SelectedIndex != 2; Invalidate(); };
        gap.ValueChanged += (_, _) => Invalidate();
        columns.ValueChanged += (_, _) => Invalidate();
        background.SelectionChanged += (_, _) => Invalidate();
        match.Checked += (_, _) => Invalidate(); match.Unchecked += (_, _) => Invalidate();
        foreach (var check in checks.Values) { check.Checked += (_, _) => Invalidate(); check.Unchecked += (_, _) => Invalidate(); }
        order.CollectionChanged += (_, _) => Invalidate();
        refresh.Click += async (_, _) =>
        {
            if (generating) return;
            var selected = order.Select(item => (ImageDocument)item.Tag).Where(document => checks[document].IsChecked == true).ToArray();
            if (selected.Length < 2) { status.Text = "至少勾选两张图片。"; return; }
            if (double.IsNaN(gap.Value) || double.IsNaN(columns.Value)) { status.Text = "请输入有效的间距和列数。"; return; }
            var requestedVersion = version;
            generating = true;
            refresh.IsEnabled = false;
            dialog.IsPrimaryButtonEnabled = false;
            dialog.IsSecondaryButtonEnabled = false;
            SetWorkspaceBusy(true);
            status.Text = "正在合成预览…";
            try
            {
                var inputs = new List<StitchInput>();
                foreach (var document in selected)
                {
                    RestoreDocument(document);
                    await Task.Yield();
                    inputs.Add(new StitchInput(document.Name, await CaptureCurrentPngAsync()));
                }
                var selectedLayout = (StitchLayout)layout.SelectedIndex;
                var selectedGap = (int)Math.Round(gap.Value);
                var selectedColumns = Math.Min(selected.Length, (int)Math.Round(columns.Value));
                var matchSize = match.IsChecked == true;
                uint color = background.SelectedIndex switch { 1 => 0x00000000, 2 => 0xFF000000, _ => 0xFFFFFFFF };
                var bytes = await Task.Run(() => StitchComposer.Compose(inputs, selectedLayout, selectedGap, selectedColumns, matchSize, color));
                if (version != requestedVersion) { status.Text = "排列已改变，请重新生成预览。"; return; }
                result = bytes;
                using var stream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                {
                    writer.WriteBytes(bytes); await writer.StoreAsync(); writer.DetachStream();
                }
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(stream);
                preview.Source = bitmap;
                preview.Visibility = Visibility.Visible;
                status.Text = $"{selected.Length} 张图片 → {bitmap.PixelWidth} × {bitmap.PixelHeight}。确认后生成一个新标签。";
                dialog.IsPrimaryButtonEnabled = true;
            }
            catch (Exception ex) { result = null; status.Text = ex.Message; }
            finally
            {
                if (original is not null) RestoreDocument(original);
                SetWorkspaceBusy(false);
                refresh.IsEnabled = true;
                generating = false;
            }
        };
        // Closing while a capture is in progress would otherwise destroy its visual source.
        dialog.Closing += (_, args) => { if (generating) args.Cancel = true; };
        ContentDialogResult choice;
        _modalOpen = true;
        try { choice = await dialog.ShowAsync(); }
        finally { _modalOpen = false; }
        if (choice == ContentDialogResult.Primary && result is not null)
        {
            SetWorkspaceBusy(true);
            try { await OpenPngDocumentAsync(result, "拼接结果.png", true); }
            catch (Exception ex) { ShowMessage("无法创建拼接文档", ex.Message, InfoBarSeverity.Error); }
            finally { SetWorkspaceBusy(false); }
        }
    }
}
