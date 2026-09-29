using System;

namespace FluentCanvas;

public static class DocumentPixelRegionMapper
{
	public static DocumentPixelRegion FromDocumentRect(double x, double y, double width, double height, int documentWidth, int documentHeight)
	{
		if (documentWidth < 1 || documentHeight < 1 || width <= 0.0 || height <= 0.0)
		{
			return new DocumentPixelRegion(0, 0, 0, 0);
		}
		int num = Math.Clamp((int)Math.Floor(x), 0, documentWidth);
		int num2 = Math.Clamp((int)Math.Floor(y), 0, documentHeight);
		int num3 = Math.Clamp((int)Math.Ceiling(x + width), 0, documentWidth);
		int num4 = Math.Clamp((int)Math.Ceiling(y + height), 0, documentHeight);
		if (num3 > num && num4 > num2)
		{
			return new DocumentPixelRegion(num, num2, num3 - num, num4 - num2);
		}
		return new DocumentPixelRegion(num, num2, 0, 0);
	}
}
