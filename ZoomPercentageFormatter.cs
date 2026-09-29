using System;

namespace FluentCanvas;

public static class ZoomPercentageFormatter
{
	public static string Format(double ratio)
	{
		return $"{Math.Round(ratio * 100.0):0}%";
	}
}
