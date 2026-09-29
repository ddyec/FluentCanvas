using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FluentCanvas;

public static class OcrSelectionLogic
{
	public static string SelectText(IReadOnlyList<string> lines, int anchor, int focus)
	{
		(int, int, char)[] array = lines.SelectMany((string line, int lineIndex) => line.Select((char text, int characterIndex) => (lineIndex: lineIndex, characterIndex: characterIndex, text: text))).ToArray();
		if (array.Length == 0)
		{
			return string.Empty;
		}
		int num = Math.Clamp(Math.Min(anchor, focus), 0, array.Length - 1);
		int num2 = Math.Clamp(Math.Max(anchor, focus), 0, array.Length - 1);
		StringBuilder stringBuilder = new StringBuilder();
		int num3 = -1;
		for (int num4 = num; num4 <= num2; num4++)
		{
			(int, int, char) tuple = array[num4];
			if (num3 >= 0 && num3 != tuple.Item1)
			{
				stringBuilder.AppendLine();
			}
			stringBuilder.Append(tuple.Item3);
			num3 = tuple.Item1;
		}
		return stringBuilder.ToString();
	}

	public static int FindCharacterIndex(IReadOnlyList<OcrSelectionBox> boxes, double x, double y, double tolerance)
	{
		OcrSelectionBox ocrSelectionBox = boxes.FirstOrDefault((OcrSelectionBox box) => x >= box.Left && x <= box.Right && y >= box.Top && y <= box.Bottom);
		if (ocrSelectionBox.Width > 0.0 && ocrSelectionBox.Height > 0.0)
		{
			return ocrSelectionBox.Index;
		}
		(OcrSelectionBox, double) tuple = (from box in boxes
			select (box: box, distance: DistanceToBox(box, x, y)) into item
			orderby item.distance
			select item).FirstOrDefault();
		if (!(tuple.Item1.Width > 0.0) || !(tuple.Item2 <= Math.Max(tolerance, tuple.Item1.Height * 1.5)))
		{
			return -1;
		}
		return tuple.Item1.Index;
	}

	private static double DistanceToBox(OcrSelectionBox box, double x, double y)
	{
		double num = Math.Max(Math.Max(box.Left - x, 0.0), x - box.Right);
		double num2 = Math.Max(Math.Max(box.Top - y, 0.0), y - box.Bottom);
		return Math.Sqrt(num * num + num2 * num2);
	}
}
