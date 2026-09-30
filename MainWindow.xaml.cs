using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using WinRT;
using WinRT.FluentCanvasVtableClasses;
using WinRT.Interop;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;

namespace FluentCanvas;

public sealed partial class MainWindow : Window
{
	private enum ResizeAnchor
	{
		TopLeft,
		TopRight,
		BottomLeft,
		BottomRight
	}

	private sealed record ShapeStyleSnapshot(Brush? Fill, Brush? Stroke, double StrokeThickness);

	private sealed class ShapeStyleCommand(IReadOnlyList<(Shape Shape, ShapeStyleSnapshot Before, ShapeStyleSnapshot After)> changes, MainWindow owner) : IEditCommand
	{
		private static void Apply(IEnumerable<(Shape Shape, ShapeStyleSnapshot Before, ShapeStyleSnapshot After)> values, bool before)
		{
			foreach (var value in values)
			{
				ShapeStyleSnapshot shapeStyleSnapshot = (before ? value.Before : value.After);
				value.Shape.Fill = shapeStyleSnapshot.Fill;
				value.Shape.Stroke = shapeStyleSnapshot.Stroke;
				value.Shape.StrokeThickness = shapeStyleSnapshot.StrokeThickness;
			}
		}

		public void Undo()
		{
			Apply(changes, before: true);
			owner.UpdateSelectionVisual();
		}

		public void Redo()
		{
			Apply(changes, before: false);
			owner.UpdateSelectionVisual();
		}
	}

	private sealed class AddElementsCommand(MainWindow owner, IReadOnlyList<UIElement> elements) : IEditCommand
	{
		public void Undo()
		{
			foreach (UIElement item in elements)
			{
				owner.AnnotationCanvas.Children.Remove(item);
			}
			owner.ClearSelection();
		}

		public void Redo()
		{
			foreach (UIElement item in elements)
			{
				if (!owner.AnnotationCanvas.Children.Contains(item))
				{
					owner.AnnotationCanvas.Children.Add(item);
				}
			}
			owner.SelectElements(elements);
		}
	}

	private sealed class DeleteElementsCommand : IEditCommand
	{
		private readonly MainWindow _owner;

		private readonly IReadOnlyList<(UIElement Element, int Index)> _items;

		public DeleteElementsCommand(MainWindow owner, IReadOnlyList<UIElement> elements)
		{
			_owner = owner;
			_items = elements.Select((UIElement element) => (Element: element, Index: owner.AnnotationCanvas.Children.IndexOf(element))).ToArray();
		}

		public void Undo()
		{
			foreach (var item in _items.OrderBy<(UIElement, int), int>(((UIElement Element, int Index) item) => item.Index))
			{
				if (!_owner.AnnotationCanvas.Children.Contains(item.Item1))
				{
					_owner.AnnotationCanvas.Children.Insert(Math.Clamp(item.Item2, 0, _owner.AnnotationCanvas.Children.Count), item.Item1);
				}
			}
			_owner.SelectElements(_items.Select<(UIElement, int), UIElement>(((UIElement Element, int Index) item) => item.Element));
		}

		public void Redo()
		{
			foreach (var item in _items)
			{
				_owner.AnnotationCanvas.Children.Remove(item.Element);
			}
			_owner.ClearSelection();
		}
	}

	private sealed class GeometryCommand(IReadOnlyList<(UIElement Element, ElementSnapshot Before, ElementSnapshot After)> changes, MainWindow owner) : IEditCommand
	{
		public void Undo()
		{
			foreach (var item in changes)
			{
				item.Before.Apply(item.Element);
			}
			owner.UpdateSelectionVisual();
		}

		public void Redo()
		{
			foreach (var item in changes)
			{
				item.After.Apply(item.Element);
			}
			owner.UpdateSelectionVisual();
		}
	}

	private sealed record CropState(ImageSource? Source, double Width, double Height, IReadOnlyList<(UIElement Element, ElementSnapshot Snapshot)> Elements);

	private sealed class CropCommand(MainWindow owner, CropState before, CropState after) : IEditCommand
	{
		public void Undo()
		{
			owner.ApplyCropState(before);
		}

		public void Redo()
		{
			owner.ApplyCropState(after);
		}
	}

	private sealed record OcrCharacterHit(int Index, int LineIndex, int CharacterIndex, string Text, Rect Bounds);

	private bool _appearanceReady;

	private MicaController? _micaController;

	private SystemBackdropConfiguration? _backdropConfiguration;

	private readonly List<UIElement> _selectedElements = new List<UIElement>();

	private UIElement? _previewElement;

	private UIElement? _dragElement;

	private Point _startPoint;

	private Point _lastPoint;

	private Point _panStart;

	private bool _isDrawing;

	private bool _isMoving;

	private bool _isResizing;

	private bool _isPanning;

	private bool _isRegionSelecting;

	private Rect? _region;

	private Rectangle? _regionFrame;

	private Rect _dragStartBounds;

	private ElementSnapshot? _dragBeforeSnapshot;

	private double _dragStartScaleX = 1.0;

	private double _dragStartScaleY = 1.0;

	private ResizeAnchor _resizeAnchor;

	private Rect _regionStartRect;

	private readonly List<LineGeometry> _arrowLines = new List<LineGeometry>();

	private Rectangle? _selectionFrame;

	private readonly List<Rectangle> _selectionHandles = new List<Rectangle>();

	private bool _fillEnabled;

	private Color _fillColor = Color.FromArgb(85, 0, 120, 212);

	private readonly List<ToggleButton> _toolButtons = new();
	private bool _railExpanded = true;

	private readonly Stack<IEditCommand> _undo = new Stack<IEditCommand>();

	private readonly Stack<IEditCommand> _redo = new Stack<IEditCommand>();

	private EditorTool _tool;

	private double _imageWidth;

	private double _imageHeight;

	private double _zoom = 1.0;

	private string _documentName = "未命名";

	private LocalOcrService? _ocrService;

	private CancellationTokenSource? _ocrCancellation;

	private int _ocrGeneration;

	private readonly List<OcrCharacterHit> _ocrCharacters = new List<OcrCharacterHit>();

	private readonly List<Rectangle> _ocrSelectionHighlights = new List<Rectangle>();

	private IReadOnlyList<LocalOcrLine> _ocrLines = Array.Empty<LocalOcrLine>();

	private int _ocrSelectionAnchor = -1;

	private int _ocrSelectionFocus = -1;

	private bool _ocrPointerSelecting;
	private static string ThemePath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FluentCanvas", "theme.txt");

	private bool HasOcrSelection
	{
		get
		{
			if (_ocrSelectionAnchor >= 0 && _ocrSelectionFocus >= 0)
			{
				return _ocrCharacters.Count > 0;
			}
			return false;
		}
	}

	private bool HasImage => (object)SourceImage.Source != null;

	private SolidColorBrush CurrentBrush => new SolidColorBrush(StrokeColorPicker.Color);

	private double CurrentSize => SizeSlider.Value;

	private void RestoreTheme()
	{
		InitializeThemeBackdrop();
		int num = 0;
		try
		{
			if (File.Exists(ThemePath) && int.TryParse(File.ReadAllText(ThemePath), out var result))
			{
				num = Math.Clamp(result, 0, 2);
			}
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
		ThemePicker.SelectedIndex = num;
		Grid rootLayout = RootLayout;
		rootLayout.RequestedTheme = num switch
		{
			1 => ElementTheme.Light, 
			2 => ElementTheme.Dark, 
			_ => ElementTheme.Default, 
		};
		_appearanceReady = true;
	}

	private void ThemePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!_appearanceReady)
		{
			return;
		}
		Grid rootLayout = RootLayout;
		rootLayout.RequestedTheme = ThemePicker.SelectedIndex switch
		{
			1 => ElementTheme.Light, 
			2 => ElementTheme.Dark, 
			_ => ElementTheme.Default, 
		};
		UpdateCaptionTheme();
		try
		{
			Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ThemePath)!);
			File.WriteAllText(ThemePath, ThemePicker.SelectedIndex.ToString());
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
	}

	private void UpdateCaptionTheme()
	{
		bool flag = RootLayout.ActualTheme == ElementTheme.Dark;
		if ((object)_backdropConfiguration != null)
		{
			_backdropConfiguration.Theme = ((!flag) ? SystemBackdropTheme.Light : SystemBackdropTheme.Dark);
		}
		else
		{
			RootLayout.Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorBaseBrush"];
		}
		AppWindowTitleBar titleBar = base.AppWindow.TitleBar;
		titleBar.ButtonBackgroundColor = Colors.Transparent;
		titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
		titleBar.ButtonForegroundColor = (flag ? Colors.White : Colors.Black);
		titleBar.ButtonInactiveForegroundColor = (flag ? Color.FromArgb(byte.MaxValue, 150, 150, 150) : Color.FromArgb(byte.MaxValue, 110, 110, 110));
		titleBar.ButtonHoverBackgroundColor = (flag ? Color.FromArgb(byte.MaxValue, 55, 55, 55) : Color.FromArgb(byte.MaxValue, 225, 225, 225));
		titleBar.ButtonHoverForegroundColor = titleBar.ButtonForegroundColor;
		titleBar.ButtonPressedBackgroundColor = (flag ? Color.FromArgb(byte.MaxValue, 65, 65, 65) : Color.FromArgb(byte.MaxValue, 215, 215, 215));
		titleBar.ButtonPressedForegroundColor = titleBar.ButtonForegroundColor;
	}

	private void InitializeThemeBackdrop()
	{
		base.SystemBackdrop = null;
		if (!MicaController.IsSupported())
		{
			return;
		}
		base.DispatcherQueue.EnsureSystemDispatcherQueue();
		_backdropConfiguration = new SystemBackdropConfiguration
		{
			IsInputActive = true
		};
		_micaController = new MicaController
		{
			Kind = MicaKind.Base
		};
		_micaController.AddSystemBackdropTarget(CastExtensions.As<ICompositionSupportsSystemBackdrop>(this));
		_micaController.SetSystemBackdropConfiguration(_backdropConfiguration);
		base.Activated += delegate(object _, WindowActivatedEventArgs args)
		{
			if ((object)_backdropConfiguration != null)
			{
				_backdropConfiguration.IsInputActive = args.WindowActivationState != WindowActivationState.Deactivated;
			}
		};
		base.Closed += delegate
		{
			_micaController?.Dispose();
			_micaController = null;
			_backdropConfiguration = null;
		};
	}

	private void StrokeColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
	{
		if ((object)ColorSwatch != null)
		{
			ColorSwatch.Background = new SolidColorBrush(args.NewColor);
		}
		ApplySelectedStyleIfNeeded();
	}

	private void UpdateToolProperties()
	{
		ToolTitle.Text = ToolDisplayName(_tool);
		RightProperties.Visibility = ((_tool == EditorTool.Pan) ? Visibility.Collapsed : Visibility.Visible);
		PropertiesColumn.Width = new GridLength((_tool != EditorTool.Pan) ? 280 : 0);
		StackPanel colorSection = ColorSection;
		EditorTool tool = _tool;
		bool flag = (((uint)(tool - 4) <= 3u || tool == EditorTool.Text) ? true : false);
		colorSection.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
		colorSection = FillSection;
		tool = _tool;
		flag = (uint)(tool - 4) <= 1u;
		colorSection.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
		colorSection = SizeSection;
		tool = _tool;
		flag = (((uint)tool <= 3u || (uint)(tool - 11) <= 1u) ? true : false);
		colorSection.Visibility = (flag ? Visibility.Collapsed : Visibility.Visible);
		EmojiSection.Visibility = ((_tool != EditorTool.Emoji) ? Visibility.Collapsed : Visibility.Visible);
		colorSection = RegionActionsSection;
		tool = _tool;
		flag = (uint)(tool - 2) <= 1u;
		colorSection.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
		OcrSection.Visibility = ((_tool != EditorTool.Ocr) ? Visibility.Collapsed : Visibility.Visible);
		Rect? region = _region;
		bool flag2 = region.HasValue;
		CopyRegionButton.IsEnabled = flag2;
		SaveRegionButton.IsEnabled = flag2;
		CropRegionButton.IsEnabled = flag2;
		OcrRegionButton.IsEnabled = flag2 && _tool == EditorTool.Ocr;
		OcrInfoBar.IsOpen = false;
		TextBlock sizeLabel = SizeLabel;
		sizeLabel.Text = _tool switch
		{
			EditorTool.Mosaic => "像素块大小", 
			EditorTool.Text => "文字大小", 
			EditorTool.Emoji => "贴纸大小", 
			_ => "线宽", 
		};
		sizeLabel = ToolHint;
		string text;
		switch (_tool)
		{
		case EditorTool.Pan:
			text = "使用抓手按住并拖动图片自由漫游；缩放位于画布右下角。";
			break;
		case EditorTool.ObjectSelect:
			text = ((_selectedElements.Count > 0) ? "已选择对象，可拖动、缩放或按 Delete 删除。" : "单击对象选择，拖动移动，右下角手柄缩放。");
			break;
		case EditorTool.RegionSelect:
			region = _region;
			text = ((!region.HasValue) ? "拖出图片像素区域；区域选择不同于对象选择。" : "已选区域，可复制、导出或裁剪。");
			break;
		case EditorTool.Crop:
			region = _region;
			text = ((!region.HasValue) ? "先拖出裁剪区域，再点击裁剪到区域。" : "点击裁剪到区域，将当前标注合并进新底图。");
			break;
		case EditorTool.Rectangle:
			text = "按住并拖动，在图片上绘制矩形框。";
			break;
		case EditorTool.Ellipse:
			text = "按住并拖动，圈出图片中的重点。";
			break;
		case EditorTool.Arrow:
			text = "从起点拖向终点，添加方向标记。";
			break;
		case EditorTool.Pen:
			text = "按住鼠标自由绘制，松开完成一笔。";
			break;
		case EditorTool.Mosaic:
			text = "拖出矩形区域，以像素块遮盖内容。";
			break;
		case EditorTool.Text:
			text = "点击图片放置文字，直接输入或修改。";
			break;
		case EditorTool.Emoji:
			text = "选择贴纸，再点击图片放置。";
			break;
		case EditorTool.Ocr:
			text = "点击识别整图或当前框选区域；模型在首次点击时载入并在 CPU 后台运行。";
			break;
		default:
			text = "翻译入口尚未启用；当前版本不会上传或处理图片。";
			break;
		}
		sizeLabel.Text = text;
	}

	private CropState CaptureCropState()
	{
		return new CropState(SourceImage.Source, _imageWidth, _imageHeight, AnnotationCanvas.Children.Select((UIElement element) => (element: element, ElementSnapshot.Capture(element))).ToArray());
	}

	private void ApplyCropState(CropState state)
	{
		SourceImage.Source = state.Source;
		_imageWidth = state.Width;
		_imageHeight = state.Height;
		EditorSurface.Width = _imageWidth;
		EditorSurface.Height = _imageHeight;
		AnnotationCanvas.Width = _imageWidth;
		AnnotationCanvas.Height = _imageHeight;
		SelectionOverlayCanvas.Width = _imageWidth;
		SelectionOverlayCanvas.Height = _imageHeight;
		AnnotationCanvas.Children.Clear();
		foreach (var element in state.Elements)
		{
			element.Snapshot.Apply(element.Element);
			AnnotationCanvas.Children.Add(element.Element);
		}
		ClearSelection();
		ClearRegionSelection();
		ImageInfoText.Text = $"{_imageWidth:0} × {_imageHeight:0}";
		UpdateZoom();
	}

	private void Commit(IEditCommand command)
	{
		_undo.Push(command);
		_redo.Clear();
        MarkDocumentDirty();
	}

	private void Undo_Click(object sender, RoutedEventArgs e)
	{
		Undo();
	}

	private void Redo_Click(object sender, RoutedEventArgs e)
	{
		Redo();
	}

	private void Undo()
	{
		if (_workspaceBusy || _modalOpen) return;
		if (_undo.Count != 0)
		{
			IEditCommand editCommand = _undo.Pop();
			editCommand.Undo();
			_redo.Push(editCommand);
            MarkDocumentDirty();
		}
	}

	private void Redo()
	{
		if (_workspaceBusy || _modalOpen) return;
		if (_redo.Count != 0)
		{
			IEditCommand editCommand = _redo.Pop();
			editCommand.Redo();
			_undo.Push(editCommand);
            MarkDocumentDirty();
		}
	}

	private void ClearAnnotations_Click(object sender, RoutedEventArgs e)
	{
		UIElement[] array = AnnotationCanvas.Children.ToArray();
		if (array.Length != 0)
		{
			Commit(new DeleteElementsCommand(this, array));
			UIElement[] array2 = array;
			foreach (UIElement item in array2)
			{
				AnnotationCanvas.Children.Remove(item);
			}
			ClearSelection();
		}
	}

	private void EditorSurface_PointerPressed(object sender, PointerRoutedEventArgs e)
	{
		if (!HasImage || e.GetCurrentPoint(EditorSurface).Properties.IsRightButtonPressed)
		{
			return;
		}
		Point point = (_lastPoint = (_startPoint = ClampPoint(e.GetCurrentPoint(EditorSurface).Position)));
		EditorSurface.Focus(FocusState.Pointer);
		if (_tool == EditorTool.Pan)
		{
			_isPanning = true;
			_panStart = e.GetCurrentPoint(CanvasScroller).Position;
			EditorSurface.CapturePointer(e.Pointer);
			e.Handled = true;
			return;
		}
		if (_tool == EditorTool.ObjectSelect)
		{
			if (_selectedElements.Count == 1 && TryGetResizeAnchor(point, GetElementBounds(_selectedElements[0]), out var anchor))
			{
				_dragElement = _selectedElements[0];
				_dragBeforeSnapshot = ElementSnapshot.Capture(_dragElement);
				_dragStartScaleX = _dragBeforeSnapshot.ScaleX;
				_dragStartScaleY = _dragBeforeSnapshot.ScaleY;
				_dragStartBounds = GetElementBounds(_dragElement);
				_resizeAnchor = anchor;
				_isMoving = true;
				_isResizing = true;
				EditorSurface.CapturePointer(e.Pointer);
				e.Handled = true;
				return;
			}
			UIElement uIElement = HitTestElement(point);
			if ((object)uIElement == null)
			{
				ClearSelection();
				e.Handled = true;
				return;
			}
			SelectElements(new[] { uIElement });
			_dragElement = uIElement;
			_dragBeforeSnapshot = ElementSnapshot.Capture(uIElement);
			_dragStartScaleX = _dragBeforeSnapshot.ScaleX;
			_dragStartScaleY = _dragBeforeSnapshot.ScaleY;
			_dragStartBounds = GetElementBounds(uIElement);
			_isMoving = true;
			_isResizing = false;
			EditorSurface.CapturePointer(e.Pointer);
			e.Handled = true;
			return;
		}
		EditorTool tool = _tool;
		if ((uint)(tool - 2) <= 1u)
		{
			_isRegionSelecting = true;
			_regionStartRect = new Rect(point.X, point.Y, 0.0, 0.0);
			EditorSurface.CapturePointer(e.Pointer);
			EnsureRegionVisual();
			e.Handled = true;
			return;
		}
		if (_tool == EditorTool.Text)
		{
			AddTextEditor(point);
			e.Handled = true;
			return;
		}
		if (_tool == EditorTool.Emoji)
		{
			AddEmoji(point);
			e.Handled = true;
			return;
		}
		tool = _tool;
		if ((uint)(tool - 11) > 1u)
		{
			_isDrawing = true;
			EditorSurface.CapturePointer(e.Pointer);
			_previewElement = _tool switch
			{
				EditorTool.Rectangle => CreateRectangle(), 
				EditorTool.Ellipse => CreateEllipse(), 
				EditorTool.Arrow => CreateArrowPath(), 
				EditorTool.Pen => CreatePen(point), 
				EditorTool.Mosaic => CreateMosaicPreview(), 
				_ => null, 
			};
			if ((object)_previewElement != null)
			{
				AnnotationCanvas.Children.Add(_previewElement);
			}
			e.Handled = true;
		}
	}

	private void EditorSurface_PointerMoved(object sender, PointerRoutedEventArgs e)
	{
		Point point = ClampPoint(e.GetCurrentPoint(EditorSurface).Position);
		if (_isPanning)
		{
			Point position = e.GetCurrentPoint(CanvasScroller).Position;
			CanvasScroller.ChangeView(Math.Max(0.0, CanvasScroller.HorizontalOffset - (position.X - _panStart.X)), Math.Max(0.0, CanvasScroller.VerticalOffset - (position.Y - _panStart.Y)), null);
			_panStart = position;
			e.Handled = true;
		}
		else if (_isMoving && (object)_dragElement != null)
		{
			double dx = point.X - _lastPoint.X;
			double dy = point.Y - _lastPoint.Y;
			if (_isResizing)
			{
				ResizeElement(_dragElement, _dragStartBounds, point, _resizeAnchor);
			}
			else
			{
				MoveElement(_dragElement, dx, dy);
			}
			_lastPoint = point;
			UpdateSelectionVisual();
			e.Handled = true;
		}
		else if (_isRegionSelecting)
		{
			_region = NormalizeRect(_startPoint, point);
			UpdateRegionVisual();
			e.Handled = true;
		}
		else
		{
			if (!_isDrawing || (object)_previewElement == null)
			{
				return;
			}
			switch (_tool)
			{
			case EditorTool.Rectangle:
			case EditorTool.Ellipse:
			case EditorTool.Mosaic:
				UpdateBounds(_previewElement, _startPoint, point);
				break;
			case EditorTool.Arrow:
				UpdateArrow(_previewElement, point);
				break;
			case EditorTool.Pen:
				if (_previewElement is Polyline polyline)
				{
					polyline.Points.Add(point);
				}
				break;
			}
			e.Handled = true;
		}
	}

	private async void EditorSurface_PointerReleased(object sender, PointerRoutedEventArgs e)
	{
		Point point = ClampPoint(e.GetCurrentPoint(EditorSurface).Position);
		if (_isPanning)
		{
			_isPanning = false;
			EditorSurface.ReleasePointerCapture(e.Pointer);
			e.Handled = true;
		}
		else if (_isMoving && (object)_dragElement != null)
		{
			_isMoving = false;
			EditorSurface.ReleasePointerCapture(e.Pointer);
			ElementSnapshot elementSnapshot = ElementSnapshot.Capture(_dragElement);
			ElementSnapshot elementSnapshot2 = _dragBeforeSnapshot ?? elementSnapshot;
			if (!elementSnapshot2.Equals(elementSnapshot))
			{
				Commit(new GeometryCommand(new[] { (_dragElement, elementSnapshot2, elementSnapshot) }, this));
			}
			_dragElement = null;
			_dragBeforeSnapshot = null;
			e.Handled = true;
		}
		else if (_isRegionSelecting)
		{
			_isRegionSelecting = false;
			_region = NormalizeRect(_startPoint, point);
			UpdateRegionVisual();
			EditorSurface.ReleasePointerCapture(e.Pointer);
			if (_region.Value.Width < 2.0 || _region.Value.Height < 2.0)
			{
				ClearRegionSelection();
			}
			else
			{
				UpdateToolProperties();
			}
			e.Handled = true;
		}
		else
		{
			if (!_isDrawing)
			{
				return;
			}
			_isDrawing = false;
			EditorSurface.ReleasePointerCapture(e.Pointer);
			if ((object)_previewElement != null)
			{
				double num = Math.Abs(point.X - _startPoint.X) + Math.Abs(point.Y - _startPoint.Y);
				if (_tool == EditorTool.Mosaic)
				{
					AnnotationCanvas.Children.Remove(_previewElement);
				}
				else if (num < 3.0 && _tool != EditorTool.Pen)
				{
					AnnotationCanvas.Children.Remove(_previewElement);
				}
				else
				{
					Commit(new AddElementsCommand(this, new[] { _previewElement }));
					SelectElements(new[] { _previewElement });
				}
			}
			_previewElement = null;
			e.Handled = true;
			if (_tool == EditorTool.Mosaic)
			{
				Rect? region = _region;
				if (!region.HasValue)
				{
					SetWorkspaceBusy(true);
					try { await ReplaceMosaicPreviewAsync(_startPoint, point); }
					finally { SetWorkspaceBusy(false); }
				}
			}
		}
	}

	private void EditorSurface_PointerCanceled(object sender, PointerRoutedEventArgs e)
	{
		CancelPointerOperation(e.Pointer);
	}

	private void CancelPointerOperation(Pointer pointer)
	{
		if ((object)_dragElement != null && (object)_dragBeforeSnapshot != null)
		{
			_dragBeforeSnapshot.Apply(_dragElement);
		}
		if ((object)_previewElement != null)
		{
			AnnotationCanvas.Children.Remove(_previewElement);
		}
		_previewElement = null;
		_dragElement = null;
		_dragBeforeSnapshot = null;
		_isDrawing = (_isMoving = (_isPanning = (_isRegionSelecting = false)));
		EditorSurface.ReleasePointerCapture(pointer);
		UpdateSelectionVisual();
	}

	private Rectangle CreateRectangle()
	{
		return new Rectangle
		{
			Stroke = CurrentBrush,
			StrokeThickness = CurrentSize,
			Fill = (_fillEnabled ? new SolidColorBrush(_fillColor) : new SolidColorBrush(Colors.Transparent)),
			IsHitTestVisible = false
		};
	}

	private Ellipse CreateEllipse()
	{
		return new Ellipse
		{
			Stroke = CurrentBrush,
			StrokeThickness = CurrentSize,
			Fill = (_fillEnabled ? new SolidColorBrush(_fillColor) : new SolidColorBrush(Colors.Transparent)),
			IsHitTestVisible = false
		};
	}

	private Polyline CreatePen(Point point)
	{
		return new Polyline
		{
			Stroke = CurrentBrush,
			StrokeThickness = CurrentSize,
			StrokeLineJoin = PenLineJoin.Round,
			StrokeStartLineCap = PenLineCap.Round,
			StrokeEndLineCap = PenLineCap.Round,
			IsHitTestVisible = false,
			Points = { point }
		};
	}

	private Rectangle CreateMosaicPreview()
	{
		return new Rectangle
		{
			Stroke = new SolidColorBrush(Colors.White),
			StrokeThickness = Math.Max(2.0, CurrentSize / 2.0),
			Fill = new SolidColorBrush(Color.FromArgb(32, 0, 120, 212)),
			IsHitTestVisible = false,
			StrokeDashArray = { 4.0, 3.0 }
		};
	}

	private Microsoft.UI.Xaml.Shapes.Path CreateArrowPath()
	{
		_arrowLines.Clear();
		GeometryGroup geometryGroup = new GeometryGroup();
		for (int i = 0; i < 3; i++)
		{
			LineGeometry item = new LineGeometry();
			_arrowLines.Add(item);
			geometryGroup.Children.Add(item);
		}
		return new Microsoft.UI.Xaml.Shapes.Path
		{
			Data = geometryGroup,
			Stroke = CurrentBrush,
			StrokeThickness = CurrentSize,
			StrokeLineJoin = PenLineJoin.Round,
			StrokeStartLineCap = PenLineCap.Round,
			StrokeEndLineCap = PenLineCap.Round,
			IsHitTestVisible = false
		};
	}

	private void UpdateArrow(UIElement element, Point end)
	{
		if (_arrowLines.Count == 3)
		{
			double num = Math.Min(_startPoint.X, end.X);
			double num2 = Math.Min(_startPoint.Y, end.Y);
			Canvas.SetLeft(element, num);
			Canvas.SetTop(element, num2);
			double num3 = _startPoint.X - num;
			double num4 = _startPoint.Y - num2;
			double num5 = end.X - num;
			double num6 = end.Y - num2;
			_arrowLines[0].StartPoint = new Point(num3, num4);
			_arrowLines[0].EndPoint = new Point(num5, num6);
			double num7 = Math.Atan2(num6 - num4, num5 - num3);
			double num8 = Math.Max(14.0, CurrentSize * 3.2);
			_arrowLines[1].StartPoint = new Point(num5, num6);
			_arrowLines[1].EndPoint = new Point(num5 - num8 * Math.Cos(num7 - Math.PI / 6.0), num6 - num8 * Math.Sin(num7 - Math.PI / 6.0));
			_arrowLines[2].StartPoint = new Point(num5, num6);
			_arrowLines[2].EndPoint = new Point(num5 - num8 * Math.Cos(num7 + Math.PI / 6.0), num6 - num8 * Math.Sin(num7 + Math.PI / 6.0));
		}
	}

	private static void UpdateBounds(UIElement element, Point start, Point end)
	{
		Canvas.SetLeft(element, Math.Min(start.X, end.X));
		Canvas.SetTop(element, Math.Min(start.Y, end.Y));
		if (element is FrameworkElement frameworkElement)
		{
			frameworkElement.Width = Math.Max(1.0, Math.Abs(end.X - start.X));
			frameworkElement.Height = Math.Max(1.0, Math.Abs(end.Y - start.Y));
		}
	}

	private void AddTextEditor(Point point)
	{
		TextBox editor = new TextBox
		{
			Text = "输入文字",
			FontSize = Math.Max(14.0, CurrentSize * 2.4),
			Foreground = CurrentBrush,
			Background = new SolidColorBrush(Color.FromArgb(150, byte.MaxValue, byte.MaxValue, byte.MaxValue)),
			BorderBrush = CurrentBrush,
			BorderThickness = new Thickness(1.0),
			Padding = new Thickness(4.0, 2.0, 4.0, 2.0),
			MinWidth = 96.0,
			MaxWidth = Math.Max(120.0, _imageWidth - point.X),
			TextWrapping = TextWrapping.Wrap,
			AcceptsReturn = true
		};
		editor.LostFocus += delegate
		{
			editor.Background = new SolidColorBrush(Colors.Transparent);
			editor.BorderThickness = new Thickness(0.0);
		};
		editor.PointerPressed += delegate(object _, PointerRoutedEventArgs args)
		{
			if (_tool == EditorTool.ObjectSelect)
			{
				SelectElements(new[] { editor });
				_dragElement = editor;
				_dragBeforeSnapshot = ElementSnapshot.Capture(editor);
				_dragStartScaleX = _dragBeforeSnapshot.ScaleX;
				_dragStartScaleY = _dragBeforeSnapshot.ScaleY;
				_dragStartBounds = GetElementBounds(editor);
				_isMoving = true;
				_isResizing = TryGetResizeAnchor(ClampPoint(args.GetCurrentPoint(EditorSurface).Position), _dragStartBounds, out _resizeAnchor);
				EditorSurface.CapturePointer(args.Pointer);
				args.Handled = true;
			}
		};
		editor.DoubleTapped += delegate
		{
			editor.BorderThickness = new Thickness(1.0);
			editor.Background = new SolidColorBrush(Color.FromArgb(150, byte.MaxValue, byte.MaxValue, byte.MaxValue));
			editor.Focus(FocusState.Programmatic);
		};
		Canvas.SetLeft(editor, point.X);
		Canvas.SetTop(editor, point.Y);
		AnnotationCanvas.Children.Add(editor);
        editor.TextChanged += (_, _) => MarkDocumentDirty();
		Commit(new AddElementsCommand(this, new[] { editor }));
		SelectElements(new[] { editor });
		editor.SelectAll();
		editor.Focus(FocusState.Programmatic);
	}

	private void AddEmoji(Point point)
	{
		string text = (EmojiPicker.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "\ud83d\ude0a";
		TextBlock textBlock = new TextBlock
		{
			Text = text,
			FontSize = Math.Max(24.0, CurrentSize * 4.0),
			IsHitTestVisible = false
		};
		Canvas.SetLeft(textBlock, point.X);
		Canvas.SetTop(textBlock, point.Y);
		AnnotationCanvas.Children.Add(textBlock);
		Commit(new AddElementsCommand(this, new[] { textBlock }));
		SelectElements(new[] { textBlock });
	}

	private async Task ReplaceMosaicPreviewAsync(Point start, Point end)
	{
		Rect rect = NormalizeRect(start, end);
		if (rect.Width < 4.0 || rect.Height < 4.0)
		{
			return;
		}
		try
		{
			byte[] array = await RenderPixelsAsync();
			int left = (int)rect.X;
			int top = (int)rect.Y;
			int width = (int)rect.Width;
			int height = (int)rect.Height;
			int num = (int)_imageWidth;
			byte[] array2 = new byte[width * height * 4];
			int num2 = Math.Max(6, (int)Math.Round(CurrentSize * 2.0));
			for (int i = 0; i < height; i += num2)
			{
				for (int j = 0; j < width; j += num2)
				{
					int num3 = Math.Min(num2, width - j);
					int num4 = Math.Min(num2, height - i);
					long num5 = 0L;
					long num6 = 0L;
					long num7 = 0L;
					long num8 = 0L;
					long num9 = 0L;
					for (int k = 0; k < num4; k++)
					{
						for (int l = 0; l < num3; l++)
						{
							int num10 = ((top + i + k) * num + left + j + l) * 4;
							num5 += array[num10];
							num6 += array[num10 + 1];
							num7 += array[num10 + 2];
							num8 += array[num10 + 3];
							num9++;
						}
					}
					for (int m = 0; m < num4; m++)
					{
						for (int n = 0; n < num3; n++)
						{
							int num11 = ((i + m) * width + j + n) * 4;
							array2[num11] = (byte)(num5 / num9);
							array2[num11 + 1] = (byte)(num6 / num9);
							array2[num11 + 2] = (byte)(num7 / num9);
							array2[num11 + 3] = (byte)(num8 / num9);
						}
					}
				}
			}
			WriteableBitmap bitmap = new WriteableBitmap(width, height);
			using (Stream stream = bitmap.PixelBuffer.AsStream())
			{
				await stream.WriteAsync(array2);
			}
			bitmap.Invalidate();
			Image image = new Image
			{
				Source = bitmap,
				Width = width,
				Height = height,
				Stretch = Stretch.Fill,
				IsHitTestVisible = false
			};
			Canvas.SetLeft(image, left);
			Canvas.SetTop(image, top);
			AnnotationCanvas.Children.Add(image);
			Commit(new AddElementsCommand(this, new[] { image }));
			SelectElements(new[] { image });
		}
		catch (Exception ex)
		{
			ShowMessage("无法生成马赛克", ex.Message, InfoBarSeverity.Error);
		}
	}

	private UIElement? HitTestElement(Point point)
	{
		foreach (UIElement item in AnnotationCanvas.Children.Reverse())
		{
			if (!(item == _previewElement) && GetElementBounds(item).Contains(point))
			{
				return item;
			}
		}
		return null;
	}

	private Rect GetElementBounds(UIElement element)
	{
		double left = Canvas.GetLeft(element);
		double top = Canvas.GetTop(element);
		left = (double.IsNaN(left) ? 0.0 : left);
		top = (double.IsNaN(top) ? 0.0 : top);
		ScaleTransform obj = element.RenderTransform as ScaleTransform;
		double num = obj?.ScaleX ?? 1.0;
		double num2 = obj?.ScaleY ?? 1.0;
		if (element is FrameworkElement { Width: >0.0, Height: >0.0 } frameworkElement)
		{
			return new Rect(left, top, frameworkElement.Width * num, frameworkElement.Height * num2);
		}
		if (element is Microsoft.UI.Xaml.Shapes.Path { Data: { Bounds: var bounds } })
		{
			return new Rect(left + bounds.X * num, top + bounds.Y * num2, Math.Max(1.0, bounds.Width * num), Math.Max(1.0, bounds.Height * num2));
		}
		Size size = ((element is FrameworkElement frameworkElement2) ? new Size(frameworkElement2.ActualWidth * num, frameworkElement2.ActualHeight * num2) : new Size(20f, 20f));
		return new Rect(left, top, Math.Max(1.0, size.Width), Math.Max(1.0, size.Height));
	}

	private static ElementSnapshot ElementSnapshotFromRect(UIElement element, Rect rect)
	{
		return ElementSnapshot.Capture(element)with
		{
			Left = rect.X,
			Top = rect.Y,
			Width = rect.Width,
			Height = rect.Height
		};
	}

	private static void MoveElement(UIElement element, double dx, double dy)
	{
		double left = Canvas.GetLeft(element);
		double top = Canvas.GetTop(element);
		Canvas.SetLeft(element, (double.IsNaN(left) ? 0.0 : left) + dx);
		Canvas.SetTop(element, (double.IsNaN(top) ? 0.0 : top) + dy);
	}

	private void ResizeElement(UIElement element, Rect start, Point point, ResizeAnchor anchor)
	{
		bool flag = ((anchor == ResizeAnchor.TopLeft || anchor == ResizeAnchor.BottomLeft) ? true : false);
		double num = (flag ? start.Right : start.Left);
		flag = (uint)anchor <= 1u;
		double num2 = (flag ? start.Bottom : start.Top);
		flag = ((anchor == ResizeAnchor.TopLeft || anchor == ResizeAnchor.BottomLeft) ? true : false);
		double num3 = (flag ? Math.Min(point.X, num - 12.0) : num);
		flag = (uint)anchor <= 1u;
		double num4 = (flag ? Math.Min(point.Y, num2 - 12.0) : num2);
		flag = ((anchor == ResizeAnchor.TopLeft || anchor == ResizeAnchor.BottomLeft) ? true : false);
		double num5 = (flag ? (num - num3) : Math.Max(12.0, point.X - num));
		flag = (uint)anchor <= 1u;
		double num6 = (flag ? (num2 - num4) : Math.Max(12.0, point.Y - num2));
		ElementSnapshot dragBeforeSnapshot = _dragBeforeSnapshot;
		double num7 = (((object)dragBeforeSnapshot == null) ? 0.0 : (start.X - dragBeforeSnapshot.Left));
		double num8 = (((object)dragBeforeSnapshot == null) ? 0.0 : (start.Y - dragBeforeSnapshot.Top));
		Canvas.SetLeft(element, num3 - num7);
		Canvas.SetTop(element, num4 - num8);
		double scaleX = _dragStartScaleX * Math.Max(0.05, num5 / Math.Max(1.0, start.Width));
		double scaleY = _dragStartScaleY * Math.Max(0.05, num6 / Math.Max(1.0, start.Height));
		element.RenderTransform = new ScaleTransform
		{
			ScaleX = scaleX,
			ScaleY = scaleY
		};
	}

	private static bool TryGetResizeAnchor(Point point, Rect bounds, out ResizeAnchor anchor)
	{
		if (Math.Abs(point.X - bounds.Left) < 14.0 && Math.Abs(point.Y - bounds.Top) < 14.0)
		{
			anchor = ResizeAnchor.TopLeft;
			return true;
		}
		if (Math.Abs(point.X - bounds.Right) < 14.0 && Math.Abs(point.Y - bounds.Top) < 14.0)
		{
			anchor = ResizeAnchor.TopRight;
			return true;
		}
		if (Math.Abs(point.X - bounds.Left) < 14.0 && Math.Abs(point.Y - bounds.Bottom) < 14.0)
		{
			anchor = ResizeAnchor.BottomLeft;
			return true;
		}
		if (Math.Abs(point.X - bounds.Right) < 14.0 && Math.Abs(point.Y - bounds.Bottom) < 14.0)
		{
			anchor = ResizeAnchor.BottomRight;
			return true;
		}
		anchor = ResizeAnchor.BottomRight;
		return false;
	}

	private void SelectElements(IEnumerable<UIElement> elements)
	{
		_selectedElements.Clear();
		_selectedElements.AddRange(elements.Where(AnnotationCanvas.Children.Contains));
		UpdateSelectionVisual();
		UpdateToolProperties();
	}

	private void ClearSelection()
	{
		_selectedElements.Clear();
		UpdateSelectionVisual();
		UpdateToolProperties();
	}

	private void UpdateSelectionVisual()
	{
		if ((object)_selectionFrame != null)
		{
			SelectionOverlayCanvas.Children.Remove(_selectionFrame);
		}
		foreach (Rectangle selectionHandle in _selectionHandles)
		{
			SelectionOverlayCanvas.Children.Remove(selectionHandle);
		}
		_selectionFrame = null;
		_selectionHandles.Clear();
		if (_selectedElements.Count != 0)
		{
			Rect rect = _selectedElements.Select(GetElementBounds).Aggregate(Rect.Empty, Union);
			_selectionFrame = new Rectangle
			{
				Width = rect.Width,
				Height = rect.Height,
				Stroke = new SolidColorBrush(Color.FromArgb(byte.MaxValue, 0, 120, 212)),
				StrokeThickness = 1.5,
				Fill = new SolidColorBrush(Colors.Transparent)
			};
			_selectionFrame.StrokeDashArray.Add(3.0);
			_selectionFrame.StrokeDashArray.Add(2.0);
			Canvas.SetLeft(_selectionFrame, rect.X);
			Canvas.SetTop(_selectionFrame, rect.Y);
			SelectionOverlayCanvas.Children.Add(_selectionFrame);
			(double, double)[] array = new(double, double)[4]
			{
				(rect.X, rect.Y),
				(rect.Right, rect.Y),
				(rect.X, rect.Bottom),
				(rect.Right, rect.Bottom)
			};
			for (int i = 0; i < array.Length; i++)
			{
				(double, double) tuple = array[i];
				Rectangle rectangle = new Rectangle
				{
					Width = 8.0,
					Height = 8.0,
					Fill = new SolidColorBrush(Colors.White),
					Stroke = new SolidColorBrush(Color.FromArgb(byte.MaxValue, 0, 120, 212)),
					StrokeThickness = 1.0
				};
				Canvas.SetLeft(rectangle, tuple.Item1 - 4.0);
				Canvas.SetTop(rectangle, tuple.Item2 - 4.0);
				SelectionOverlayCanvas.Children.Add(rectangle);
				_selectionHandles.Add(rectangle);
			}
		}
	}

	private static Rect Union(Rect a, Rect b)
	{
		if (!(a == Rect.Empty))
		{
			return new Rect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.Right, b.Right) - Math.Min(a.X, b.X), Math.Max(a.Bottom, b.Bottom) - Math.Min(a.Y, b.Y));
		}
		return b;
	}

	private void EnsureRegionVisual()
	{
		if ((object)_regionFrame == null)
		{
			_regionFrame = new Rectangle
			{
				Stroke = new SolidColorBrush(Color.FromArgb(byte.MaxValue, 0, 120, 212)),
				StrokeThickness = 2.0,
				Fill = new SolidColorBrush(Color.FromArgb(24, 0, 120, 212))
			};
			_regionFrame.StrokeDashArray.Add(4.0);
			_regionFrame.StrokeDashArray.Add(3.0);
			SelectionOverlayCanvas.Children.Add(_regionFrame);
		}
	}

	private void UpdateRegionVisual()
	{
		Rect? region = _region;
		if (region.HasValue)
		{
			Rect valueOrDefault = region.GetValueOrDefault();
			EnsureRegionVisual();
			Rectangle regionFrame = _regionFrame!;
			regionFrame.Width = valueOrDefault.Width;
			regionFrame.Height = valueOrDefault.Height;
			Canvas.SetLeft(regionFrame, valueOrDefault.X);
			Canvas.SetTop(regionFrame, valueOrDefault.Y);
		}
	}

	private void ClearRegionSelection()
	{
		_region = null;
		if ((object)_regionFrame != null)
		{
			SelectionOverlayCanvas.Children.Remove(_regionFrame);
			_regionFrame = null;
		}
		UpdateToolProperties();
	}

	private static Rect NormalizeRect(Point a, Point b)
	{
		return new Rect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
	}

	private void ResetInteractionState()
	{
		ClearSelection();
		ClearRegionSelection();
	}

	private void EditorSurface_KeyDown(object sender, KeyRoutedEventArgs e)
	{
		HandleKey(e);
	}

	private void RootLayout_KeyDown(object sender, KeyRoutedEventArgs e)
	{
		HandleKey(e);
	}

	private void HandleKey(KeyRoutedEventArgs e)
	{
		if (_workspaceBusy || _modalOpen) return;
		if (e.OriginalSource is TextBox || TryCopyOcrSelectionFromKey(e))
		{
			return;
		}
		VirtualKey key = e.Key;
		if ((key == VirtualKey.Back || key == VirtualKey.Delete) ? true : false)
		{
			DeleteSelection();
			e.Handled = true;
			return;
		}
		if (e.Key == VirtualKey.Escape)
		{
			ClearSelection();
			ClearRegionSelection();
			e.Handled = true;
			return;
		}
		bool flag = _selectedElements.Count > 0;
		if (flag)
		{
			key = e.Key;
			bool flag2 = (uint)(key - 37) <= 3u;
			flag = flag2;
		}
		if (!flag)
		{
			return;
		}
		int num = ((!e.KeyStatus.IsMenuKeyDown) ? 1 : 10);
		int num2 = ((e.Key == VirtualKey.Left) ? (-num) : ((e.Key == VirtualKey.Right) ? num : 0));
		int num3 = ((e.Key == VirtualKey.Up) ? (-num) : ((e.Key == VirtualKey.Down) ? num : 0));
		List<(UIElement, ElementSnapshot, ElementSnapshot)> list = new List<(UIElement, ElementSnapshot, ElementSnapshot)>();
		foreach (UIElement selectedElement in _selectedElements)
		{
			ElementSnapshot item = ElementSnapshot.Capture(selectedElement);
			MoveElement(selectedElement, num2, num3);
			list.Add((selectedElement, item, ElementSnapshot.Capture(selectedElement)));
		}
		Commit(new GeometryCommand(list, this));
		e.Handled = true;
	}

	private void DeleteSelection()
	{
		if (_selectedElements.Count != 0)
		{
			UIElement[] array = _selectedElements.ToArray();
			var deleteCommand = new DeleteElementsCommand(this, array);
			UIElement[] array2 = array;
			foreach (UIElement item in array2)
			{
				AnnotationCanvas.Children.Remove(item);
			}
			Commit(deleteCommand);
			ClearSelection();
		}
	}

	private void FillEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
	{
		_fillEnabled = FillEnabledCheckBox.IsChecked == true;
		ApplySelectedStyleIfNeeded();
	}

	private void FillColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
	{
		_fillColor = args.NewColor;
		FillColorSwatch.Background = new SolidColorBrush(_fillColor);
		ApplySelectedStyleIfNeeded();
	}

	private void ApplySelectedStyleIfNeeded()
	{
		List<(Shape, ShapeStyleSnapshot, ShapeStyleSnapshot)> list = new List<(Shape, ShapeStyleSnapshot, ShapeStyleSnapshot)>();
		foreach (UIElement selectedElement in _selectedElements)
		{
			if (selectedElement is Shape shape && !(shape is Microsoft.UI.Xaml.Shapes.Path))
			{
				ShapeStyleSnapshot item = new ShapeStyleSnapshot(shape.Fill, shape.Stroke, shape.StrokeThickness);
				shape.Fill = (_fillEnabled ? new SolidColorBrush(_fillColor) : new SolidColorBrush(Colors.Transparent));
				shape.Stroke = CurrentBrush;
				shape.StrokeThickness = CurrentSize;
				ShapeStyleSnapshot item2 = new ShapeStyleSnapshot(shape.Fill, shape.Stroke, shape.StrokeThickness);
				list.Add((shape, item, item2));
			}
		}
		if (list.Any<(Shape, ShapeStyleSnapshot, ShapeStyleSnapshot)>(((Shape Shape, ShapeStyleSnapshot Before, ShapeStyleSnapshot After) change) => !object.Equals(change.Before, change.After)))
		{
			Commit(new ShapeStyleCommand(list, this));
		}
	}

	private async void CopyRegion_Click(object sender, RoutedEventArgs e)
	{
		await RunRegionOperationAsync(CopyRegionAsync);
	}

	private async void SaveRegion_Click(object sender, RoutedEventArgs e)
	{
		await RunRegionOperationAsync(SaveRegionAsync);
	}

	private async void CropRegion_Click(object sender, RoutedEventArgs e)
	{
		await RunRegionOperationAsync(CropRegionAsync);
	}

    private async Task RunRegionOperationAsync(Func<Task> operation)
    {
        if (_workspaceBusy) return;
        SetWorkspaceBusy(true);
        try { await operation(); }
        catch (Exception ex) { ShowMessage("区域操作失败", ex.Message, InfoBarSeverity.Error); }
        finally { SetWorkspaceBusy(false); }
    }

	private async Task<(byte[] Bytes, int Width, int Height)?> GetRegionPixelsAsync()
	{
		Rect? region = _region;
		if (region.HasValue)
		{
			Rect area = region.GetValueOrDefault();
			if (!(area.Width < 1.0) && !(area.Height < 1.0))
			{
				ClearTextEditorFocus();
				byte[] array = await RenderPixelsAsync();
				DocumentPixelRegion region2 = DocumentPixelRegionMapper.FromDocumentRect(area.X, area.Y, area.Width, area.Height, (int)_imageWidth, (int)_imageHeight);
				if (region2.Width < 1 || region2.Height < 1)
				{
					ShowMessage("没有有效区域", "区域必须与图片有实际交集。", InfoBarSeverity.Warning);
					return null;
				}
				byte[] item = BgraRegionExtractor.Crop(array, (int)_imageWidth, (int)_imageHeight, region2);
				return (item, region2.Width, region2.Height);
			}
		}
		ShowMessage("没有区域", "请先用区域框选拖出一块区域。", InfoBarSeverity.Warning);
		return null;
	}

	private async Task CopyRegionAsync()
	{
		(byte[], int, int)? tuple = await GetRegionPixelsAsync();
		if (!tuple.HasValue)
		{
			return;
		}
		using InMemoryRandomAccessStream stream = new InMemoryRandomAccessStream();
		await EncodePixelsAsync(stream, BitmapEncoder.PngEncoderId, tuple.Value.Item1, tuple.Value.Item2, tuple.Value.Item3);
		stream.Seek(0uL);
		DataPackage dataPackage = new DataPackage();
		dataPackage.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
		Clipboard.SetContent(dataPackage);
		Clipboard.Flush();
	}

	private async Task SaveRegionAsync()
	{
		(byte[] Bytes, int Width, int Height)? crop = await GetRegionPixelsAsync();
		if (!crop.HasValue)
		{
			return;
		}
		FileSavePicker fileSavePicker = new FileSavePicker
		{
			SuggestedStartLocation = PickerLocationId.PicturesLibrary,
			SuggestedFileName = "region.png"
		};
		fileSavePicker.FileTypeChoices.Add("PNG 图片", new List<string>(1) { ".png" });
		InitializePicker(fileSavePicker);
		StorageFile storageFile = await fileSavePicker.PickSaveFileAsync();
		if ((object)storageFile == null)
		{
			return;
		}
		using IRandomAccessStream stream = await storageFile.OpenAsync(FileAccessMode.ReadWrite);
		await EncodePixelsAsync(stream, BitmapEncoder.PngEncoderId, crop.Value.Bytes, crop.Value.Width, crop.Value.Height);
	}

	private async Task CropRegionAsync()
	{
		(byte[] Bytes, int Width, int Height)? crop = await GetRegionPixelsAsync();
		if (!crop.HasValue)
		{
			return;
		}
		try
		{
			CropState before = CaptureCropState();
			using InMemoryRandomAccessStream stream = new InMemoryRandomAccessStream();
			await EncodePixelsAsync(stream, BitmapEncoder.PngEncoderId, crop.Value.Bytes, crop.Value.Width, crop.Value.Height);
			stream.Seek(0uL);
			BitmapImage bitmap = new BitmapImage();
			await bitmap.SetSourceAsync(stream);
			CropState cropState = new CropState(bitmap, crop.Value.Width, crop.Value.Height, Array.Empty<(UIElement, ElementSnapshot)>());
			ApplyCropState(cropState);
			Commit(new CropCommand(this, before, cropState));
			await FitToWindowAsync();
		}
		catch (Exception ex)
		{
			ShowMessage("裁剪失败", ex.Message, InfoBarSeverity.Error);
		}
	}

	private void ApplyOcrLines(IReadOnlyList<LocalOcrLine> lines)
	{
		ClearOcrOverlay();
		_ocrLines = lines;
		OcrResultTextBox.Text = string.Join(Environment.NewLine, lines.Select((LocalOcrLine line) => line.Text));
		if (lines.Count == 0)
		{
			return;
		}
		OcrTextOverlayCanvas.Width = _imageWidth;
		OcrTextOverlayCanvas.Height = _imageHeight;
		int num = 0;
		for (int num2 = 0; num2 < lines.Count; num2++)
		{
			LocalOcrLine localOcrLine = lines[num2];
			if (localOcrLine.BoxPoints.Count < 4 || string.IsNullOrEmpty(localOcrLine.Text))
			{
				num += localOcrLine.Text?.Length ?? 0;
				continue;
			}
			Point[] array = localOcrLine.BoxPoints.Select((LocalOcrPoint localOcrPoint) => new Point(localOcrPoint.X, localOcrPoint.Y)).ToArray();
			double num3 = array.Min((Point point5) => point5.X);
			double num4 = array.Min((Point point5) => point5.Y);
			double num5 = array.Max((Point point5) => point5.X);
			double num6 = array.Max((Point point5) => point5.Y);
			Rectangle rectangle = new Rectangle
			{
				Width = Math.Max(1.0, num5 - num3),
				Height = Math.Max(1.0, num6 - num4),
				Stroke = new SolidColorBrush(Color.FromArgb(96, 0, 120, 212)),
				StrokeThickness = 1.0,
				Fill = new SolidColorBrush(Color.FromArgb(10, 0, 120, 212)),
				IsHitTestVisible = false
			};
			Canvas.SetLeft(rectangle, num3);
			Canvas.SetTop(rectangle, num4);
			OcrTextOverlayCanvas.Children.Add(rectangle);
			double lineHeight = Math.Max(8.0, Distance(array[0], array[3]));
			double[] array2 = localOcrLine.Text.Select((char character) => MeasureOcrCharacter(character.ToString(), lineHeight)).ToArray();
			double num7 = array2.Sum();
			if (num7 <= 0.0)
			{
				num7 = localOcrLine.Text.Length;
			}
			double num8 = 0.0;
			for (int num9 = 0; num9 < localOcrLine.Text.Length; num9++)
			{
				double amount = num8 / num7;
				num8 += array2[num9];
				double amount2 = num8 / num7;
				Point point = Lerp(array[0], array[1], amount);
				Point point2 = Lerp(array[0], array[1], amount2);
				Point point3 = Lerp(array[3], array[2], amount);
				Point point4 = Lerp(array[3], array[2], amount2);
				double num10 = Math.Min(Math.Min(point.X, point3.X), Math.Min(point2.X, point4.X));
				double num11 = Math.Min(Math.Min(point.Y, point3.Y), Math.Min(point2.Y, point4.Y));
				double num12 = Math.Max(Math.Max(point.X, point3.X), Math.Max(point2.X, point4.X));
				double num13 = Math.Max(Math.Max(point.Y, point3.Y), Math.Max(point2.Y, point4.Y));
				_ocrCharacters.Add(new OcrCharacterHit(num + num9, num2, num9, localOcrLine.Text[num9].ToString(), new Rect(num10, num11, Math.Max(1.0, num12 - num10), Math.Max(1.0, num13 - num11))));
			}
			num += localOcrLine.Text.Length;
		}
		OcrTextOverlayCanvas.Visibility = ((_ocrCharacters.Count == 0) ? Visibility.Collapsed : Visibility.Visible);
		OcrTextOverlayCanvas.IsHitTestVisible = _ocrCharacters.Count > 0;
		UpdateOcrCopyButtons();
	}

	private void ClearOcrOverlay()
	{
		if ((object)OcrTextOverlayCanvas != null)
		{
			OcrTextOverlayCanvas.Children.Clear();
			OcrTextOverlayCanvas.Visibility = Visibility.Collapsed;
			OcrTextOverlayCanvas.IsHitTestVisible = false;
		}
		_ocrCharacters.Clear();
		_ocrLines = Array.Empty<LocalOcrLine>();
		_ocrSelectionAnchor = -1;
		_ocrSelectionFocus = -1;
		_ocrPointerSelecting = false;
		_ocrSelectionHighlights.Clear();
		if ((object)OcrResultTextBox != null)
		{
			OcrResultTextBox.Text = string.Empty;
		}
		if ((object)OcrCopySelectionButton != null)
		{
			OcrCopySelectionButton.IsEnabled = false;
		}
		if ((object)OcrCopyAllButton != null)
		{
			OcrCopyAllButton.IsEnabled = false;
		}
	}

	private void OcrTextOverlayCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
	{
		if (_tool == EditorTool.Ocr && _ocrCharacters.Count != 0)
		{
			int num = FindOcrCharacter(e.GetCurrentPoint(OcrTextOverlayCanvas).Position);
			if (num < 0)
			{
				ClearOcrSelection();
				return;
			}
			OcrTextOverlayCanvas.Focus(FocusState.Pointer);
			_ocrSelectionAnchor = num;
			_ocrSelectionFocus = num;
			_ocrPointerSelecting = true;
			OcrTextOverlayCanvas.CapturePointer(e.Pointer);
			RenderOcrSelection();
			e.Handled = true;
		}
	}

	private void OcrTextOverlayCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
	{
		if (_ocrPointerSelecting)
		{
			int num = FindOcrCharacter(e.GetCurrentPoint(OcrTextOverlayCanvas).Position);
			if (num >= 0 && num != _ocrSelectionFocus)
			{
				_ocrSelectionFocus = num;
				RenderOcrSelection();
			}
			e.Handled = true;
		}
	}

	private void OcrTextOverlayCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
	{
		if (_ocrPointerSelecting)
		{
			_ocrPointerSelecting = false;
			OcrTextOverlayCanvas.ReleasePointerCapture(e.Pointer);
			UpdateOcrCopyButtons();
			e.Handled = true;
		}
	}

	private void OcrTextOverlayCanvas_PointerCanceled(object sender, PointerRoutedEventArgs e)
	{
		if (_ocrPointerSelecting)
		{
			_ocrPointerSelecting = false;
			OcrTextOverlayCanvas.ReleasePointerCapture(e.Pointer);
			UpdateOcrCopyButtons();
			e.Handled = true;
		}
	}

	private void OcrTextOverlayCanvas_KeyDown(object sender, KeyRoutedEventArgs e)
	{
		if (e.Key == VirtualKey.Escape)
		{
			ClearOcrSelection();
			e.Handled = true;
		}
	}

	private void OcrCopySelectionAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
	{
		if (HasOcrSelection)
		{
			CopyOcrText(all: false);
			args.Handled = true;
		}
	}

	private bool TryCopyOcrSelectionFromKey(KeyRoutedEventArgs e)
	{
		if (e.OriginalSource is TextBox || e.Key != VirtualKey.C || !e.KeyStatus.IsMenuKeyDown || !HasOcrSelection)
		{
			return false;
		}
		CopyOcrText(all: false);
		e.Handled = true;
		return true;
	}

	private string GetSelectedOcrText()
	{
		if (!HasOcrSelection)
		{
			return string.Empty;
		}
		return OcrSelectionLogic.SelectText(_ocrLines.Select((LocalOcrLine line) => line.Text).ToArray(), _ocrSelectionAnchor, _ocrSelectionFocus);
	}

	private void ClearOcrSelection()
	{
		_ocrSelectionAnchor = -1;
		_ocrSelectionFocus = -1;
		RenderOcrSelection();
		UpdateOcrCopyButtons();
	}

	private void RenderOcrSelection()
	{
		foreach (Rectangle ocrSelectionHighlight in _ocrSelectionHighlights)
		{
			OcrTextOverlayCanvas.Children.Remove(ocrSelectionHighlight);
		}
		_ocrSelectionHighlights.Clear();
		if (!HasOcrSelection)
		{
			return;
		}
		int start = Math.Min(_ocrSelectionAnchor, _ocrSelectionFocus);
		int end = Math.Max(_ocrSelectionAnchor, _ocrSelectionFocus);
		foreach (OcrCharacterHit item in _ocrCharacters.Where((OcrCharacterHit hit) => hit.Index >= start && hit.Index <= end))
		{
			Rectangle rectangle = new Rectangle
			{
				Width = item.Bounds.Width,
				Height = item.Bounds.Height,
				Fill = new SolidColorBrush(Color.FromArgb(92, 0, 120, 212)),
				IsHitTestVisible = false
			};
			Canvas.SetLeft(rectangle, item.Bounds.Left);
			Canvas.SetTop(rectangle, item.Bounds.Top);
			OcrTextOverlayCanvas.Children.Add(rectangle);
			_ocrSelectionHighlights.Add(rectangle);
		}
	}

	private void UpdateOcrCopyButtons()
	{
		if ((object)OcrCopySelectionButton != null)
		{
			OcrCopySelectionButton.IsEnabled = HasOcrSelection || (OcrResultTextBox?.SelectionLength ?? 0) > 0;
		}
		if ((object)OcrCopyAllButton != null)
		{
			OcrCopyAllButton.IsEnabled = _ocrLines.Count > 0;
		}
	}

	private void OcrResultTextBox_SelectionChanged(object sender, RoutedEventArgs e)
	{
		UpdateOcrCopyButtons();
	}

	private int FindOcrCharacter(Point point)
	{
		return OcrSelectionLogic.FindCharacterIndex(_ocrCharacters.Select((OcrCharacterHit hit) => new OcrSelectionBox(hit.Index, hit.Bounds.Left, hit.Bounds.Top, hit.Bounds.Width, hit.Bounds.Height)).ToArray(), point.X, point.Y, 12.0);
	}

	private static double MeasureOcrCharacter(string text, double lineHeight)
	{
		TextBlock textBlock = new TextBlock
		{
			Text = text,
			FontSize = Math.Clamp(lineHeight * 0.72, 10.0, 72.0),
			FontFamily = new FontFamily("Segoe UI Variable Text")
		};
		textBlock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
		if (!(textBlock.DesiredSize.Width > 0.0))
		{
			if (!IsWideCharacter(text[0]))
			{
				return lineHeight * 0.55;
			}
			return lineHeight;
		}
		return textBlock.DesiredSize.Width;
	}

	private static bool IsWideCharacter(char character)
	{
		return character >= '⺀';
	}

	private static double Distance(Point a, Point b)
	{
		return Math.Sqrt(Math.Pow(a.X - b.X, 2.0) + Math.Pow(a.Y - b.Y, 2.0));
	}

	private static Point Lerp(Point a, Point b, double amount)
	{
		return new Point(a.X + (b.X - a.X) * amount, a.Y + (b.Y - a.Y) * amount);
	}

	private void LogLocalError(string context, Exception exception)
	{
		try
		{
			File.AppendAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "ocr-errors.log"), $"[{DateTimeOffset.Now:O}] {context}{Environment.NewLine}{exception}{Environment.NewLine}");
		}
		catch
		{
		}
	}

	public MainWindow()
	{
		InitializeComponent();
        InitializeWorkspace();
		ToolTipService.SetToolTip(ZoomSlider, ZoomPercentageFormatter.Format(ZoomSlider.Value));
		CanvasScroller.PointerWheelChanged += CanvasScroller_PointerWheelChanged;
		base.ExtendsContentIntoTitleBar = true;
		SetTitleBar(AppTitleBar);
		_toolButtons.AddRange(new ToggleButton[] { PanTool, ObjectSelectTool, RegionSelectTool, CropTool, RectangleTool, EllipseTool, ArrowTool, PenTool, MosaicTool, TextTool, EmojiTool, OcrTool, TranslationTool });
		AppWindow fromWindowId = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(WindowNative.GetWindowHandle(this)));
		fromWindowId.Resize(new SizeInt32(1280, 820));
		fromWindowId.Title = "Fluent Canvas";
		string text = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "FluentCanvasTitlebarLogo.ico");
		if (!File.Exists(text))
		{
			text = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "FluentCanvasLogo.ico");
		}
		if (File.Exists(text))
		{
			fromWindowId.SetIcon(text);
		}
		RootLayout.ActualThemeChanged += delegate
		{
			UpdateCaptionTheme();
		};
		base.Closed += delegate
		{
			_ocrGeneration++;
			_ocrCancellation?.Cancel();
			if (_ocrService is { } service) _ = Task.Run(service.Dispose);
		};
		RestoreTheme();
		UpdateCaptionTheme();
		RootLayout.Loaded += delegate
		{
			if ((object)RootLayout.XamlRoot != null)
			{
				double rasterizationScale = RootLayout.XamlRoot.RasterizationScale;
				RectInt32 workArea = DisplayArea.GetFromWindowId(base.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
				base.AppWindow.Resize(new SizeInt32(Math.Min(workArea.Width, (int)(1200.0 * rasterizationScale)), Math.Min(workArea.Height, (int)(780.0 * rasterizationScale))));
			}
		};
		UpdateToolProperties();
	}

	private async void OpenImage_Click(object sender, RoutedEventArgs e)
	{
        if (_workspaceBusy) return;
		_ = 1;
		try
		{
			FileOpenPicker fileOpenPicker = new FileOpenPicker
			{
				ViewMode = PickerViewMode.Thumbnail,
				SuggestedStartLocation = PickerLocationId.PicturesLibrary
			};
			string[] array = new string[6] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };
			foreach (string item in array)
			{
				fileOpenPicker.FileTypeFilter.Add(item);
			}
			InitializePicker(fileOpenPicker);
            var files = await fileOpenPicker.PickMultipleFilesAsync();
            await ImportFilesAsync(files);
		}
		catch (Exception ex)
		{
			ShowMessage("无法打开图片", ex.Message, InfoBarSeverity.Error);
		}
	}

	private async void PasteImage_Click(object sender, RoutedEventArgs e)
	{
		await PasteImageAsync();
	}

	private async Task PasteImageAsync()
	{
        if (_workspaceBusy) return;
		_ = 4;
		try
		{
			DataPackageView content = Clipboard.GetContent();
			if (content.Contains(StandardDataFormats.Bitmap))
			{
				using (IRandomAccessStreamWithContentType stream = await (await content.GetBitmapAsync()).OpenReadAsync())
				{
                    SetWorkspaceBusy(true);
                    try { await LoadStreamAsync(stream, "剪贴板图片"); }
                    finally { SetWorkspaceBusy(false); }
					return;
				}
			}
			if (content.Contains(StandardDataFormats.StorageItems))
			{
                var files = (await content.GetStorageItemsAsync()).OfType<StorageFile>().Where(IsSupportedImage).ToArray();
                if (files.Length > 0)
				{
                    await ImportFilesAsync(files);
					return;
				}
			}
			ShowMessage("剪贴板中没有图片", "请先复制一张图片或图片文件。", InfoBarSeverity.Warning);
		}
		catch (Exception ex)
		{
			ShowMessage("无法读取剪贴板", ex.Message, InfoBarSeverity.Error);
		}
	}

	private static bool IsSupportedImage(StorageFile file)
	{
		switch (System.IO.Path.GetExtension(file.Name).ToLowerInvariant())
		{
		case ".png":
		case ".jpg":
		case ".jpeg":
		case ".bmp":
		case ".gif":
		case ".webp":
			return true;
		default:
			return false;
		}
	}

	private async Task LoadStorageFileAsync(StorageFile file)
	{
		using IRandomAccessStreamWithContentType stream = await file.OpenReadAsync();
		await LoadStreamAsync(stream, file.Name);
	}

	private async Task LoadStreamAsync(IRandomAccessStream stream, string name)
	{
        if (_documents.Count >= 32) throw new InvalidOperationException("每个窗口最多打开 32 张图片；请先关闭部分标签或使用新窗口。");
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if (decoder.PixelWidth < 1 || decoder.PixelHeight < 1 || (long)decoder.PixelWidth * decoder.PixelHeight > 80000000)
            throw new InvalidDataException("图片尺寸无效或超过 8000 万像素。");
        if (_documents.Sum(document => document.Width * document.Height) + (double)decoder.PixelWidth * decoder.PixelHeight > 120000000)
            throw new InvalidDataException("窗口内图片总像素超过 1.2 亿；请关闭部分图片后再导入。");
        stream.Seek(0);
        var loadedBitmap = new BitmapImage();
        await loadedBitmap.SetSourceAsync(stream);
        SaveActiveDocument();
		_ocrGeneration++;
		_ocrCancellation?.Cancel();
        _imageWidth = decoder.PixelWidth;
        _imageHeight = decoder.PixelHeight;
		if (_imageWidth < 1.0 || _imageHeight < 1.0)
		{
			throw new InvalidDataException("图片尺寸无效。");
		}
        SourceImage.Source = loadedBitmap;
		EditorSurface.Width = _imageWidth;
		EditorSurface.Height = _imageHeight;
		AnnotationCanvas.Width = _imageWidth;
		AnnotationCanvas.Height = _imageHeight;
		SelectionOverlayCanvas.Width = _imageWidth;
		SelectionOverlayCanvas.Height = _imageHeight;
		_documentName = name;
        _activeDocument = new ImageDocument { Name = name, Source = loadedBitmap, Width = _imageWidth, Height = _imageHeight };
        _documents.Add(_activeDocument);
		AnnotationCanvas.Children.Clear();
		_undo.Clear();
		_redo.Clear();
		ClearOcrOverlay();
		OcrStatusText.Text = "未运行";
        OcrProgressBar.Visibility = Visibility.Collapsed;
        OcrWholeButton.IsEnabled = true;
        OcrRegionButton.IsEnabled = false;
        OcrCancelButton.IsEnabled = false;
		ResetInteractionState();
		SurfaceHost.Visibility = Visibility.Visible;
		EmptyState.Visibility = Visibility.Collapsed;
		ImageInfoText.Text = $"{_imageWidth:0} × {_imageHeight:0}";
		CloseSettingsView();
		await FitToWindowAsync();
        SaveActiveDocument();
        AddDocumentTab(_activeDocument);
	}

	private void ToolButton_Click(object sender, RoutedEventArgs e)
	{
		if (sender is ToggleButton { Tag: string tag } && Enum.TryParse(tag, true, out EditorTool tool))
		{
			ActivateTool(tool);
		}
	}

	private void SettingsButton_Click(object sender, RoutedEventArgs e) => ShowSettingsView();

	private void ToolRailToggle_Click(object sender, RoutedEventArgs e)
	{
		_railExpanded = !_railExpanded;
		ToolColumn.Width = new GridLength(_railExpanded ? 176 : 56);
		ToolRailTitle.Visibility = _railExpanded ? Visibility.Visible : Visibility.Collapsed;
		SettingsLabel.Visibility = _railExpanded ? Visibility.Visible : Visibility.Collapsed;
		foreach (ToggleButton button in _toolButtons.Append(SettingsButton))
		{
			button.HorizontalContentAlignment = _railExpanded ? HorizontalAlignment.Left : HorizontalAlignment.Center;
			button.Padding = _railExpanded ? new Thickness(12, 0, 12, 0) : new Thickness(0);
			if (button.Content is StackPanel panel && panel.Children.Count > 1 && panel.Children[1] is TextBlock label)
			{
				label.Visibility = _railExpanded ? Visibility.Visible : Visibility.Collapsed;
			}
		}
	}

	private void ActivateTool(EditorTool parsed)
	{
		MoveFocusToStableSurface();
        OcrTextOverlayCanvas.Visibility = parsed == EditorTool.Ocr && _ocrLines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OcrTextOverlayCanvas.IsHitTestVisible = parsed == EditorTool.Ocr && _ocrLines.Count > 0;
		CloseSettingsView();
		_tool = parsed;
		foreach (ToggleButton button in _toolButtons)
		{
			button.IsChecked = string.Equals(button.Tag?.ToString(), parsed.ToString(), StringComparison.OrdinalIgnoreCase);
		}
		if (_tool == EditorTool.Translation)
		{
			ShowMessage("翻译尚未启用", "当前版本保留入口但不处理或上传图片。", InfoBarSeverity.Informational);
		}
		if (_tool == EditorTool.ObjectSelect)
		{
			ClearRegionSelection();
		}
		else
		{
			EditorTool tool = _tool;
			if ((uint)(tool - 2) <= 1u)
			{
				ClearSelection();
			}
			else if (_tool == EditorTool.Ocr)
			{
				ClearSelection();
			}
			else
			{
				ClearSelection();
				ClearRegionSelection();
			}
		}
		UpdateToolProperties();
	}

	private void ShowSettingsView()
	{
		MoveFocusToStableSurface();
		WorkspaceCommands.Visibility = Visibility.Collapsed;
		EditorContent.Visibility = Visibility.Visible;
		WorkspaceCanvas.Visibility = Visibility.Collapsed;
		RightProperties.Visibility = Visibility.Collapsed;
		SettingsView.Visibility = Visibility.Visible;
	}

	private void CloseSettingsView()
	{
		if (SettingsView.Visibility == Visibility.Visible)
		{
			SettingsView.Visibility = Visibility.Collapsed;
			WorkspaceCommands.Visibility = Visibility.Visible;
			EditorContent.Visibility = Visibility.Visible;
			WorkspaceCanvas.Visibility = Visibility.Visible;
			UpdateToolProperties();
		}
	}

	private void ZoomOut_Click(object sender, RoutedEventArgs e)
	{
		SetZoom(ZoomSlider.Value - 0.1);
	}

	private void ZoomIn_Click(object sender, RoutedEventArgs e)
	{
		SetZoom(ZoomSlider.Value + 0.1);
	}

	private void SetZoom(double ratio)
	{
		ZoomSlider.Value = Math.Clamp(Math.Round(ratio, 2), ZoomSlider.Minimum, ZoomSlider.Maximum);
	}

	private void CanvasScroller_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
	{
		if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control))
		{
			PointerPoint currentPoint = e.GetCurrentPoint(CanvasScroller);
			SetZoom(ZoomSlider.Value + ((currentPoint.Properties.MouseWheelDelta > 0) ? 0.1 : (-0.1)));
			e.Handled = true;
		}
	}

	private void SizeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
	{
		if ((object)SizeValueText != null)
		{
			SizeValueText.Text = e.NewValue.ToString("0");
		}
		ApplySelectedStyleIfNeeded();
	}

	private void ZoomSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
	{
		if ((object)SurfaceHost != null && (object)ZoomText != null)
		{
			_zoom = e.NewValue;
			ToolTipService.SetToolTip(ZoomSlider, ZoomPercentageFormatter.Format(_zoom));
			UpdateZoom();
		}
	}

	private void UpdateZoom()
	{
		if (!(_imageWidth <= 0.0) && !(_imageHeight <= 0.0))
		{
			SurfaceHost.Width = _imageWidth * _zoom;
			SurfaceHost.Height = _imageHeight * _zoom;
			ZoomText.Text = $"{_zoom * 100.0:0}%";
		}
	}

	private async void FitToWindow_Click(object sender, RoutedEventArgs e)
	{
		await FitToWindowAsync();
	}

	private async Task FitToWindowAsync()
	{
		if (HasImage)
		{
			await Task.Yield();
			double num = Math.Max(160.0, CanvasScroller.ActualWidth - 72.0);
			double num2 = Math.Max(120.0, CanvasScroller.ActualHeight - 72.0);
			ZoomSlider.Value = Math.Clamp(Math.Min(num / _imageWidth, num2 / _imageHeight), ZoomSlider.Minimum, ZoomSlider.Maximum);
			UpdateZoom();
		}
	}

	private async void SaveImage_Click(object sender, RoutedEventArgs e)
	{
		await SaveImageAsync();
	}

	private async Task SaveImageAsync()
	{
        if (_workspaceBusy) return;
		if (!HasImage)
		{
			ShowMessage("没有可导出的图片", "请先打开或粘贴一张图片。", InfoBarSeverity.Warning);
			return;
		}
        SetWorkspaceBusy(true);
        try
		{
			ClearTextEditorFocus();
			FileSavePicker fileSavePicker = new FileSavePicker
			{
				SuggestedStartLocation = PickerLocationId.PicturesLibrary,
				SuggestedFileName = System.IO.Path.GetFileNameWithoutExtension(_documentName) + "-edited"
			};
			fileSavePicker.FileTypeChoices.Add("PNG 图片", new List<string>(1) { ".png" });
			fileSavePicker.FileTypeChoices.Add("JPEG 图片", new List<string>(1) { ".jpg" });
			fileSavePicker.FileTypeChoices.Add("BMP 图片", new List<string>(1) { ".bmp" });
			InitializePicker(fileSavePicker);
			StorageFile file = await fileSavePicker.PickSaveFileAsync();
			if ((object)file != null)
			{
				Guid guid;
				switch (file.FileType.ToLowerInvariant())
				{
				case ".jpg":
				case ".jpeg":
					guid = BitmapEncoder.JpegEncoderId;
					break;
				case ".bmp":
					guid = BitmapEncoder.BmpEncoderId;
					break;
				default:
					guid = BitmapEncoder.PngEncoderId;
					break;
				}
				Guid id = guid;
				using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.ReadWrite);
				await RenderToStreamAsync(stream, id);
                if (_activeDocument is not null) { _activeDocument.Dirty = false; RefreshTabHeaders(); }
				ShowMessage("导出完成", file.Path, InfoBarSeverity.Success);
			}
		}
		catch (Exception ex)
		{
			ShowMessage("导出失败", ex.Message, InfoBarSeverity.Error);
		}
        finally { SetWorkspaceBusy(false); }
	}

	private async void CopyResult_Click(object sender, RoutedEventArgs e)
	{
        if (_workspaceBusy) return;
		if (!HasImage)
		{
			ShowMessage("没有可复制的图片", "请先打开或粘贴一张图片。", InfoBarSeverity.Warning);
			return;
		}
        SetWorkspaceBusy(true);
        try
		{
			ClearTextEditorFocus();
			using InMemoryRandomAccessStream stream = new InMemoryRandomAccessStream();
			await RenderToStreamAsync(stream, BitmapEncoder.PngEncoderId);
			stream.Seek(0uL);
			DataPackage dataPackage = new DataPackage();
			dataPackage.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
			Clipboard.SetContent(dataPackage);
			Clipboard.Flush();
		}
		catch (Exception ex)
		{
			ShowMessage("复制失败", ex.Message, InfoBarSeverity.Error);
		}
        finally { SetWorkspaceBusy(false); }
	}

	private async Task RenderToStreamAsync(IRandomAccessStream stream, Guid encoderId)
	{
		await EncodePixelsAsync(stream, encoderId, await RenderPixelsAsync(), (int)_imageWidth, (int)_imageHeight);
	}

	private async Task<byte[]> RenderPixelsAsync()
	{
		Visibility old = SelectionOverlayCanvas.Visibility;
		Visibility oldOcr = OcrTextOverlayCanvas.Visibility;
		SelectionOverlayCanvas.Visibility = Visibility.Collapsed;
		OcrTextOverlayCanvas.Visibility = Visibility.Collapsed;
		try
		{
			int requestedWidth = (int)_imageWidth;
			int requestedHeight = (int)_imageHeight;
			RenderTargetBitmap render = new RenderTargetBitmap();
			await render.RenderAsync(EditorSurface, requestedWidth, requestedHeight);
			IBuffer buffer = await render.GetPixelsAsync();
			int num = checked(render.PixelWidth * render.PixelHeight * 4);
			if (buffer.Length != num)
			{
				throw new InvalidDataException($"渲染像素数据长度无效：期望 {num}，实际 {buffer.Length}。");
			}
			byte[] physicalBytes = new byte[buffer.Length];
			using Stream input = buffer.AsStream();
			await input.ReadExactlyAsync(physicalBytes);
			return PixelBufferNormalizer.NormalizeBgra32(physicalBytes, render.PixelWidth, render.PixelHeight, requestedWidth, requestedHeight).Bytes;
		}
		finally
		{
			SelectionOverlayCanvas.Visibility = old;
			OcrTextOverlayCanvas.Visibility = oldOcr;
		}
	}

	private static async Task EncodePixelsAsync(IRandomAccessStream stream, Guid encoderId, byte[] bytes, int width, int height)
	{
		stream.Size = 0uL;
		BitmapEncoder obj = await BitmapEncoder.CreateAsync(encoderId, stream);
		obj.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)width, (uint)height, 96.0, 96.0, bytes);
		await obj.FlushAsync();
		stream.Seek(0uL);
	}

	private void MoveFocusToStableSurface()
	{
		if (((object)EditorSurface.XamlRoot != null && EditorSurface.Focus(FocusState.Programmatic)) || (object)RootLayout.XamlRoot == null)
		{
			return;
		}
		try
		{
			FindNextElementOptions focusNavigationOptions = new FindNextElementOptions
			{
				SearchRoot = RootLayout
			};
			FocusManager.TryMoveFocus(FocusNavigationDirection.Next, focusNavigationOptions);
		}
		catch (Exception exception)
		{
			LogLocalError("焦点迁移失败", exception);
		}
	}

	private void ClearTextEditorFocus()
	{
		MoveFocusToStableSurface();
		foreach (TextBox item in AnnotationCanvas.Children.OfType<TextBox>())
		{
			item.Background = new SolidColorBrush(Colors.Transparent);
			item.BorderThickness = new Thickness(0.0);
		}
	}

	private async void OcrWholeButton_Click(object sender, RoutedEventArgs e)
	{
		await StartOcrAsync(regionOnly: false);
	}

	private async void OcrRegionButton_Click(object sender, RoutedEventArgs e)
	{
		await StartOcrAsync(regionOnly: true);
	}

	private void OcrCancelButton_Click(object sender, RoutedEventArgs e)
	{
		_ocrCancellation?.Cancel();
		MoveFocusToStableSurface();
		OcrCancelButton.IsEnabled = false;
		OcrStatusText.Text = "正在取消…";
	}

	private void OcrCopySelectionButton_Click(object sender, RoutedEventArgs e)
	{
		CopyOcrText(all: false);
	}

	private void OcrCopyAllButton_Click(object sender, RoutedEventArgs e)
	{
		CopyOcrText(all: true);
	}

	private void CopyOcrText(bool all)
	{
		string selectedOcrText = GetSelectedOcrText();
		string selectedText = OcrResultTextBox.SelectedText;
		string text = (all ? OcrResultTextBox.Text : ((!string.IsNullOrEmpty(selectedText)) ? selectedText : selectedOcrText));
		if (string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		try
		{
			MoveFocusToStableSurface();
			DataPackage dataPackage = new DataPackage();
			dataPackage.SetText(text);
			Clipboard.SetContent(dataPackage);
			Clipboard.Flush();
			OcrStatusText.Text = (all ? "全部文字已复制" : "选中文字已复制");
		}
		catch (Exception exception)
		{
			LogLocalError("复制 OCR 结果失败", exception);
			ShowMessage("复制 OCR 结果失败", "请重试或关闭占用剪贴板的应用。", InfoBarSeverity.Error);
		}
	}

	private async Task StartOcrAsync(bool regionOnly)
	{
        if (_workspaceBusy) return;
		if (!HasImage)
		{
			ShowMessage("没有可识别的图片", "请先打开或粘贴一张图片。", InfoBarSeverity.Warning);
			return;
		}
		if (regionOnly)
		{
			Rect? region = _region;
			if (!region.HasValue)
			{
				ShowMessage("没有识别区域", "请先使用区域框选拖出有效区域。", InfoBarSeverity.Warning);
				return;
			}
		}
		_ocrCancellation?.Cancel();
		using CancellationTokenSource cancellation = new CancellationTokenSource();
		_ocrCancellation = cancellation;
		int generation = _ocrGeneration;
		ClearOcrOverlay();
		ClearTextEditorFocus();
		OcrWholeButton.IsEnabled = false;
		OcrRegionButton.IsEnabled = false;
		OcrCancelButton.IsEnabled = true;
		OcrCopySelectionButton.IsEnabled = false;
		OcrCopyAllButton.IsEnabled = false;
		OcrProgressBar.Visibility = Visibility.Visible;
		OcrProgressBar.IsIndeterminate = true;
		OcrStatusText.Text = (regionOnly ? "正在准备选区…" : "正在准备整图…");
		try
		{
            SetWorkspaceBusy(true);
            (byte[] Bytes, int Width, int Height, int OffsetX, int OffsetY) capture;
            try { capture = await CaptureOcrPngAsync(regionOnly); }
            finally { SetWorkspaceBusy(false); }
			cancellation.Token.ThrowIfCancellationRequested();
			OcrStatusText.Text = "正在识别（CPU）…";
			if (_ocrService == null)
			{
				_ocrService = new LocalOcrService(AppContext.BaseDirectory);
			}
			LocalOcrResult localOcrResult = await _ocrService.RecognizeAsync(capture.Bytes, cancellation.Token);
			if (generation != _ocrGeneration || cancellation.IsCancellationRequested)
			{
				return;
			}
			LocalOcrLine[] array = localOcrResult.Lines.Select((LocalOcrLine line) => line with
			{
				BoxPoints = line.BoxPoints.Select((LocalOcrPoint point) => new LocalOcrPoint(point.X + capture.OffsetX, point.Y + capture.OffsetY)).ToArray()
			}).ToArray();
			ApplyOcrLines(array);
			OcrCopyAllButton.IsEnabled = array.Length != 0;
			OcrStatusText.Text = ((localOcrResult.Lines.Count == 0) ? "未检测到文字" : $"识别完成：{localOcrResult.Lines.Count} 行");
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
            if (generation == _ocrGeneration) OcrStatusText.Text = "已取消";
		}
		catch (Exception ex2)
		{
			if (generation == _ocrGeneration)
			{
				LogLocalError("本地 OCR 失败", ex2);
				bool modelMissing = ex2 is FileNotFoundException or DirectoryNotFoundException;
				OcrStatusText.Text = modelMissing ? "模型未安装" : "识别失败";
				string detail = modelMissing
					? $"缺少本机 OCR 模型文件：{ex2.Message}。请按 Assets/OcrModels/README.md 安装模型。"
					: (ex2 is InvalidOperationException ? ex2.Message : "处理图片时发生错误；详细堆栈已记录到 ocr-errors.log。");
				ShowMessage(modelMissing ? "本地 OCR 模型未安装" : "本地 OCR 失败", detail, InfoBarSeverity.Error);
			}
		}
		finally
		{
			if (generation == _ocrGeneration)
			{
				OcrWholeButton.IsEnabled = true;
				Button ocrRegionButton = OcrRegionButton;
				Rect? region = _region;
				ocrRegionButton.IsEnabled = region.HasValue;
				OcrCancelButton.IsEnabled = false;
				OcrProgressBar.IsIndeterminate = false;
				OcrProgressBar.Visibility = Visibility.Collapsed;
			}
			if (_ocrCancellation == cancellation)
			{
				_ocrCancellation = null;
			}
		}
	}

	private async Task<(byte[] Bytes, int Width, int Height, int OffsetX, int OffsetY)> CaptureOcrPngAsync(bool regionOnly)
	{
		int offsetX = 0;
		int offsetY = 0;
		(byte[] Bytes, int Width, int Height) pixels;
		if (regionOnly)
		{
			(byte[], int, int) tuple = (await GetRegionPixelsAsync()) ?? throw new InvalidDataException("未能取得 OCR 选区。");
			pixels = tuple;
			Rect? region = _region;
			if (region.HasValue)
			{
				Rect valueOrDefault = region.GetValueOrDefault();
				DocumentPixelRegion documentPixelRegion = DocumentPixelRegionMapper.FromDocumentRect(valueOrDefault.X, valueOrDefault.Y, valueOrDefault.Width, valueOrDefault.Height, (int)_imageWidth, (int)_imageHeight);
				offsetX = documentPixelRegion.Left;
				offsetY = documentPixelRegion.Top;
			}
		}
		else
		{
			pixels = (Bytes: await RenderPixelsAsync(), Width: (int)_imageWidth, Height: (int)_imageHeight);
		}
		using InMemoryRandomAccessStream stream = new InMemoryRandomAccessStream();
		await EncodePixelsAsync(stream, BitmapEncoder.PngEncoderId, pixels.Bytes, pixels.Width, pixels.Height);
		stream.Seek(0uL);
		using Stream input = stream.AsStreamForRead();
		using MemoryStream output = new MemoryStream();
		await input.CopyToAsync(output);
		return (Bytes: output.ToArray(), Width: pixels.Width, Height: pixels.Height, OffsetX: offsetX, OffsetY: offsetY);
	}

	private async void About_Click(object sender, RoutedEventArgs e)
	{
		if (_modalOpen || _workspaceBusy) return;
		_modalOpen = true;
		try { await new ContentDialog
		{
			XamlRoot = base.Content.XamlRoot,
			Title = "Fluent Canvas",
			Content = "WorkbenchMultiImage-DpiFix-20260930\n独立的 WinUI 3 本地图像编辑器。支持多图片标签、多窗口与拼接；Per-Monitor V2 DPI 感知与统一 Fluent 矢量图标。图片与 OCR 在本地处理，不上传。",
			CloseButtonText = "关闭"
		}.ShowAsync(); }
		finally { _modalOpen = false; }
	}

	private async void PasteAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
	{
		args.Handled = true;
		await PasteImageAsync();
	}

	private void UndoAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
	{
		args.Handled = true;
		Undo();
	}

	private void RedoAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
	{
		args.Handled = true;
		Redo();
	}

	private async void SaveAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
	{
		args.Handled = true;
		await SaveImageAsync();
	}

	private void InitializePicker(object picker)
	{
		nint windowHandle = WindowNative.GetWindowHandle(this);
		InitializeWithWindow.Initialize(picker, windowHandle);
	}

	private Point ClampPoint(Point point)
	{
		return new Point(Math.Clamp(point.X, 0.0, _imageWidth), Math.Clamp(point.Y, 0.0, _imageHeight));
	}

	private void ShowMessage(string title, string message, InfoBarSeverity severity)
	{
		MessageBar.Title = title;
		MessageBar.Message = message;
		MessageBar.Severity = severity;
		MessageBar.IsOpen = true;
	}

	private static string ToolDisplayName(EditorTool tool)
	{
		return tool switch
		{
			EditorTool.Pan => "抓手", 
			EditorTool.ObjectSelect => "对象选择", 
			EditorTool.RegionSelect => "区域框选", 
			EditorTool.Crop => "裁剪", 
			EditorTool.Rectangle => "矩形", 
			EditorTool.Ellipse => "椭圆", 
			EditorTool.Arrow => "箭头", 
			EditorTool.Pen => "画笔", 
			EditorTool.Mosaic => "马赛克", 
			EditorTool.Text => "文字", 
			EditorTool.Emoji => "贴纸", 
			EditorTool.Ocr => "OCR", 
			_ => "翻译", 
		};
	}
}
