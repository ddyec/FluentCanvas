using System;
using System.IO;

namespace FluentCanvas;

public static class BgraRegionExtractor
{
	public static byte[] Crop(ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, DocumentPixelRegion region)
	{
		byte[] array;
		checked
		{
			int num = sourceWidth * sourceHeight * 4;
			if (sourceWidth < 1 || sourceHeight < 1 || source.Length != num)
			{
				throw new InvalidDataException("源像素数据与文档尺寸不一致。");
			}
			if (region.Left < 0 || region.Top < 0 || region.Right > sourceWidth || region.Bottom > sourceHeight || region.Width < 1 || region.Height < 1)
			{
				throw new ArgumentOutOfRangeException("region", "区域超出文档像素边界。");
			}
			array = new byte[region.Width * region.Height * 4];
		}
		int num2 = sourceWidth * 4;
		int num3 = region.Width * 4;
		for (int i = 0; i < region.Height; i++)
		{
			source.Slice((region.Top + i) * num2 + region.Left * 4, num3).CopyTo(array.AsSpan(i * num3, num3));
		}
		return array;
	}
}
