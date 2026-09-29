using System;
using System.IO;

namespace FluentCanvas;

public static class PixelBufferNormalizer
{
	public static NormalizedPixelBuffer NormalizeBgra32(ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
	{
		if (sourceWidth < 1 || sourceHeight < 1 || targetWidth < 1 || targetHeight < 1)
		{
			throw new ArgumentOutOfRangeException("sourceWidth", "像素尺寸必须为正数。");
		}
		byte[] array;
		double num2;
		double num3;
		checked
		{
			int num = sourceWidth * sourceHeight * 4;
			if (source.Length != num)
			{
				throw new InvalidDataException($"源像素数据长度无效：期望 {num}，实际 {source.Length}。");
			}
			if (sourceWidth == targetWidth && sourceHeight == targetHeight)
			{
				return new NormalizedPixelBuffer(source.ToArray(), targetWidth, targetHeight);
			}
			array = new byte[targetWidth * targetHeight * 4];
			num2 = (double)sourceWidth / (double)targetWidth;
			num3 = (double)sourceHeight / (double)targetHeight;
		}
		for (int i = 0; i < targetHeight; i++)
		{
			double num4 = ((double)i + 0.5) * num3 - 0.5;
			int num5 = Math.Clamp((int)Math.Floor(num4), 0, sourceHeight - 1);
			int num6 = Math.Min(num5 + 1, sourceHeight - 1);
			double num7 = Math.Clamp(num4 - Math.Floor(num4), 0.0, 1.0);
			for (int j = 0; j < targetWidth; j++)
			{
				double num8 = ((double)j + 0.5) * num2 - 0.5;
				int num9 = Math.Clamp((int)Math.Floor(num8), 0, sourceWidth - 1);
				int num10 = Math.Min(num9 + 1, sourceWidth - 1);
				double num11 = Math.Clamp(num8 - Math.Floor(num8), 0.0, 1.0);
				int num12 = (i * targetWidth + j) * 4;
				for (int k = 0; k < 4; k++)
				{
					byte b = source[(num5 * sourceWidth + num9) * 4 + k];
					byte b2 = source[(num5 * sourceWidth + num10) * 4 + k];
					byte b3 = source[(num6 * sourceWidth + num9) * 4 + k];
					byte b4 = source[(num6 * sourceWidth + num10) * 4 + k];
					double num13 = (double)(int)b + (double)(b2 - b) * num11;
					double num14 = (double)(int)b3 + (double)(b4 - b3) * num11;
					array[num12 + k] = (byte)Math.Clamp((int)Math.Round(num13 + (num14 - num13) * num7), 0, 255);
				}
			}
		}
		return new NormalizedPixelBuffer(array, targetWidth, targetHeight);
	}
}
