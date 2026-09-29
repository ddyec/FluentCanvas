using System;
using Microsoft.UI.Xaml.Data;

namespace FluentCanvas;

public sealed class ZoomPercentageConverter : IValueConverter
{
	public object Convert(object value, Type targetType, object parameter, string language)
	{
		if (!(value is double ratio))
		{
			return "100%";
		}
		return ZoomPercentageFormatter.Format(ratio);
	}

	public object ConvertBack(object value, Type targetType, object parameter, string language)
	{
		throw new NotSupportedException();
	}
}
