using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FluentCanvas;

internal sealed record ElementSnapshot(double Left, double Top, double Width, double Height, double TranslateX, double TranslateY, double ScaleX = 1.0, double ScaleY = 1.0)
{
	public static ElementSnapshot Capture(UIElement element)
	{
		FrameworkElement frameworkElement = element as FrameworkElement;
		double left = Canvas.GetLeft(element);
		double top = Canvas.GetTop(element);
		TranslateTransform translateTransform = element.RenderTransform as TranslateTransform;
		ScaleTransform scaleTransform = element.RenderTransform as ScaleTransform;
		return new ElementSnapshot(double.IsNaN(left) ? 0.0 : left, double.IsNaN(top) ? 0.0 : top, ((object)frameworkElement == null || double.IsNaN(frameworkElement.Width)) ? 0.0 : frameworkElement.Width, ((object)frameworkElement == null || double.IsNaN(frameworkElement.Height)) ? 0.0 : frameworkElement.Height, translateTransform?.X ?? 0.0, translateTransform?.Y ?? 0.0, scaleTransform?.ScaleX ?? 1.0, scaleTransform?.ScaleY ?? 1.0);
	}

	public void Apply(UIElement element)
	{
		Canvas.SetLeft(element, Left);
		Canvas.SetTop(element, Top);
		if (element is FrameworkElement frameworkElement && Width > 0.0 && Height > 0.0)
		{
			frameworkElement.Width = Width;
			frameworkElement.Height = Height;
		}
		if (Math.Abs(ScaleX - 1.0) > 0.001 || Math.Abs(ScaleY - 1.0) > 0.001)
		{
			element.RenderTransform = new ScaleTransform
			{
				ScaleX = ScaleX,
				ScaleY = ScaleY
			};
		}
		else if (Math.Abs(TranslateX) > 0.001 || Math.Abs(TranslateY) > 0.001)
		{
			element.RenderTransform = new TranslateTransform
			{
				X = TranslateX,
				Y = TranslateY
			};
		}
		else
		{
			element.RenderTransform = null;
		}
	}
}
