using SkiaSharp;

namespace FluentCanvas;

public enum StitchLayout
{
    Vertical,
    Horizontal,
    Grid
}

public sealed record StitchInput(string Name, byte[] PngBytes);

public static class StitchComposer
{
    private const int MaxInputs = 32;
    private const int MaxGap = 200;
    private const int MaxDimension = 20_000;
    private const long MaxPixels = 80_000_000;
    private const long MaxTotalInputPixels = 120_000_000;

    public static byte[] Compose(
        IReadOnlyList<StitchInput> inputs,
        StitchLayout layout,
        int gap,
        int columns,
        bool matchSize,
        uint backgroundArgb = 0xFFFFFFFF)
    {
        if (inputs is null)
            throw new ArgumentNullException(nameof(inputs), "输入列表不能为空。");
        if (inputs.Count == 0)
            throw new ArgumentException("至少需要提供一张输入图片。", nameof(inputs));
        if (inputs.Count > MaxInputs)
            throw new ArgumentOutOfRangeException(nameof(inputs), $"最多允许输入 {MaxInputs} 张图片。");
        if (gap is < 0 or > MaxGap)
            throw new ArgumentOutOfRangeException(nameof(gap), $"间距必须在 0 到 {MaxGap} 像素之间。");
        if (!Enum.IsDefined(layout))
            throw new ArgumentOutOfRangeException(nameof(layout), "不支持此拼接布局。");
        if (layout == StitchLayout.Grid && (columns < 1 || columns > inputs.Count))
            throw new ArgumentOutOfRangeException(nameof(columns), "网格列数必须在 1 到输入图片数量之间。");

        var bitmaps = new List<SKBitmap>(inputs.Count);
        var encodedDataItems = new List<SKData>(inputs.Count);
        var codecs = new List<SKCodec>(inputs.Count);
        try
        {
            long totalInputPixels = 0;
            foreach (var input in inputs)
            {
                if (input is null)
                    throw new ArgumentException("输入列表不能包含空项。", nameof(inputs));
                if (input.PngBytes is null || input.PngBytes.Length == 0)
                    throw new ArgumentException($"输入图片“{input.Name}”没有 PNG 数据。", nameof(inputs));

                var encodedData = SKData.CreateCopy(input.PngBytes);
                encodedDataItems.Add(encodedData);
                var codec = SKCodec.Create(encodedData);
                if (codec is null)
                    throw new ArgumentException($"输入图片“{input.Name}”不是有效的可解码图片。", nameof(inputs));
                codecs.Add(codec);

                var imageInfo = codec.Info;
                if (imageInfo.Width <= 0 || imageInfo.Height <= 0)
                    throw new ArgumentException($"输入图片“{input.Name}”的尺寸无效。", nameof(inputs));
                var imagePixels = checked((long)imageInfo.Width * imageInfo.Height);
                if (imagePixels > MaxPixels)
                    throw new ArgumentOutOfRangeException(nameof(inputs), $"输入图片“{input.Name}”不能超过 {MaxPixels:N0} 像素。");
                totalInputPixels = checked(totalInputPixels + imagePixels);
                if (totalInputPixels > MaxTotalInputPixels)
                    throw new ArgumentOutOfRangeException(nameof(inputs), $"所有输入图片的总像素数不能超过 {MaxTotalInputPixels:N0}。");

            }

            foreach (var codec in codecs)
            {
                var bitmap = SKBitmap.Decode(codec);
                if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
                {
                    bitmap?.Dispose();
                    throw new ArgumentException("输入图片解码失败。", nameof(inputs));
                }
                bitmaps.Add(bitmap);
            }

            List<Placement> drawPlacements;
            (int Width, int Height) outputSize;
            switch (layout)
            {
                case StitchLayout.Vertical:
                    drawPlacements = BuildLinearPlacements(bitmaps, vertical: true, gap, matchSize, out outputSize);
                    break;
                case StitchLayout.Horizontal:
                    drawPlacements = BuildLinearPlacements(bitmaps, vertical: false, gap, matchSize, out outputSize);
                    break;
                case StitchLayout.Grid:
                    drawPlacements = BuildGridPlacements(bitmaps, columns, gap, out outputSize);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(layout));
            }

            ValidateOutputSize(outputSize.Width, outputSize.Height);
            using var output = new SKBitmap(new SKImageInfo(outputSize.Width, outputSize.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(output))
            {
                canvas.Clear(new SKColor(
                    (byte)(backgroundArgb >> 16),
                    (byte)(backgroundArgb >> 8),
                    (byte)backgroundArgb,
                    (byte)(backgroundArgb >> 24)));

                foreach (var placement in drawPlacements)
                {
                    var destination = new SKRect(placement.X, placement.Y, placement.X + placement.Width, placement.Y + placement.Height);
                    using var sourceImage = SKImage.FromBitmap(bitmaps[placement.Index]);
                    canvas.DrawImage(sourceImage, destination, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), null);
                }
                canvas.Flush();
            }

            using var image = SKImage.FromBitmap(output);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100)
                ?? throw new InvalidOperationException("无法将拼接结果编码为 PNG 图片。");
            return encoded.ToArray();
        }
        finally
        {
            foreach (var bitmap in bitmaps)
                bitmap.Dispose();
            foreach (var codec in codecs)
                codec.Dispose();
            foreach (var encodedData in encodedDataItems)
                encodedData.Dispose();
        }
    }

    private static List<Placement> BuildLinearPlacements(
        IReadOnlyList<SKBitmap> bitmaps,
        bool vertical,
        int gap,
        bool matchSize,
        out (int Width, int Height) outputSize)
    {
        var referenceSize = vertical
            ? (matchSize ? bitmaps.Max(bitmap => bitmap.Width) : 0)
            : (matchSize ? bitmaps.Max(bitmap => bitmap.Height) : 0);
        var placements = new List<Placement>(bitmaps.Count);
        long cursor = 0;
        var crossSize = 0;

        for (var i = 0; i < bitmaps.Count; i++)
        {
            var bitmap = bitmaps[i];
            var width = bitmap.Width;
            var height = bitmap.Height;
            if (matchSize)
            {
                if (vertical)
                {
                    width = referenceSize;
                    height = ScaleDimension(bitmap.Height, referenceSize, bitmap.Width);
                }
                else
                {
                    height = referenceSize;
                    width = ScaleDimension(bitmap.Width, referenceSize, bitmap.Height);
                }
            }

            placements.Add(vertical
                ? new Placement(i, 0, CheckedCoordinate(cursor, "纵向图片位置"), width, height)
                : new Placement(i, CheckedCoordinate(cursor, "横向图片位置"), 0, width, height));
            cursor = checked(cursor + (vertical ? height : width));
            if (i + 1 < bitmaps.Count)
                cursor = checked(cursor + gap);
            crossSize = Math.Max(crossSize, vertical ? width : height);
        }

        outputSize = vertical
            ? (crossSize, CheckedInt(cursor, "输出高度"))
            : (CheckedInt(cursor, "输出宽度"), crossSize);
        return placements;
    }

    private static List<Placement> BuildGridPlacements(
        IReadOnlyList<SKBitmap> bitmaps,
        int columns,
        int gap,
        out (int Width, int Height) outputSize)
    {
        var cellWidth = bitmaps.Max(bitmap => bitmap.Width);
        var cellHeight = bitmaps.Max(bitmap => bitmap.Height);
        var rows = checked((bitmaps.Count + columns - 1) / columns);
        var width = checked((long)columns * cellWidth + (long)(columns - 1) * gap);
        var height = checked((long)rows * cellHeight + (long)(rows - 1) * gap);
        var placements = new List<Placement>(bitmaps.Count);

        for (var i = 0; i < bitmaps.Count; i++)
        {
            var bitmap = bitmaps[i];
            var scale = Math.Min((double)cellWidth / bitmap.Width, (double)cellHeight / bitmap.Height);
            var drawWidth = Math.Max(1, (int)Math.Round(bitmap.Width * scale, MidpointRounding.AwayFromZero));
            var drawHeight = Math.Max(1, (int)Math.Round(bitmap.Height * scale, MidpointRounding.AwayFromZero));
            var cellX = checked((long)(i % columns) * (cellWidth + (long)gap));
            var cellY = checked((long)(i / columns) * (cellHeight + (long)gap));
            placements.Add(new Placement(
                i,
                CheckedCoordinate(cellX + (cellWidth - drawWidth) / 2, "网格图片 X 坐标"),
                CheckedCoordinate(cellY + (cellHeight - drawHeight) / 2, "网格图片 Y 坐标"),
                drawWidth,
                drawHeight));
        }

        outputSize = (CheckedInt(width, "输出宽度"), CheckedInt(height, "输出高度"));
        return placements;
    }

    private static int ScaleDimension(int dimension, int numerator, int denominator)
    {
        var scaled = checked((long)dimension * numerator);
        var rounded = checked((scaled + denominator / 2L) / denominator);
        return Math.Max(1, CheckedInt(rounded, "缩放后图片尺寸"));
    }

    private static int CheckedInt(long value, string description)
    {
        if (value < 1 || value > int.MaxValue)
            throw new ArgumentOutOfRangeException(description, $"{description}超出支持范围。");
        return (int)value;
    }

    private static int CheckedCoordinate(long value, string description)
    {
        if (value < 0 || value > int.MaxValue)
            throw new ArgumentOutOfRangeException(description, $"{description}超出支持范围。");
        return (int)value;
    }

    private static void ValidateOutputSize(int width, int height)
    {
        if (width > MaxDimension || height > MaxDimension)
            throw new ArgumentOutOfRangeException(nameof(width), $"输出图片的长边不能超过 {MaxDimension} 像素。");
        var pixels = checked((long)width * height);
        if (pixels > MaxPixels)
            throw new ArgumentOutOfRangeException(nameof(width), $"输出图片总像素数不能超过 {MaxPixels:N0}。");
    }

    private sealed record Placement(int Index, int X, int Y, int Width, int Height);
}
