namespace FluentCanvas;

public readonly record struct BrushPoint(double X, double Y);
public sealed record MosaicPatch(byte[] Bytes, int Left, int Top, int Width, int Height);

public static class MosaicBrushPainter
{
    // Source is a frozen, premultiplied BGRA document snapshot. Painting never
    // samples the newly painted output, so overlapping stamps cannot smear it.
    public static MosaicPatch Paint(byte[] source, int width, int height, IReadOnlyList<BrushPoint> points, double diameter, int blockSize, bool square)
    {
        if (width < 1 || height < 1 || (long)width * height > 40_000_000 || source.Length != checked(width * height * 4))
            throw new ArgumentException("马赛克画笔支持最多 4000 万像素的有效图片；大图请先缩小或裁剪。");
        if (points.Count == 0 || points.Count > 10_000 || diameter is < 2 or > 256 || blockSize is < 2 or > 64 || !double.IsFinite(diameter)
            || points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || p.X < 0 || p.X > width || p.Y < 0 || p.Y > height))
            throw new ArgumentException("马赛克笔刷参数无效。");
        double radius = diameter / 2;
        int left = Math.Clamp((int)Math.Floor(points.Min(p => p.X) - radius), 0, width - 1);
        int top = Math.Clamp((int)Math.Floor(points.Min(p => p.Y) - radius), 0, height - 1);
        int right = Math.Clamp((int)Math.Ceiling(points.Max(p => p.X) + radius), left + 1, width);
        int bottom = Math.Clamp((int)Math.Ceiling(points.Max(p => p.Y) + radius), top + 1, height);
        int patchWidth = right - left, patchHeight = bottom - top;
        var output = new byte[checked(patchWidth * patchHeight * 4)];
        var colors = new Dictionary<long, uint>();
        void Stamp(double cx, double cy)
        {
            int x0 = Math.Max(left, (int)Math.Floor(cx - radius));
            int x1 = Math.Min(right, (int)Math.Ceiling(cx + radius));
            int y0 = Math.Max(top, (int)Math.Floor(cy - radius));
            int y1 = Math.Min(bottom, (int)Math.Ceiling(cy + radius));
            for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++)
            {
                double dx = x + .5 - cx, dy = y + .5 - cy;
                if (!square && dx * dx + dy * dy > radius * radius) continue;
                int cellX = x / blockSize, cellY = y / blockSize;
                long key = ((long)cellY << 32) | (uint)cellX;
                if (!colors.TryGetValue(key, out uint color))
                {
                    long b = 0, g = 0, r = 0, a = 0, count = 0;
                    for (int yy = cellY * blockSize; yy < Math.Min(height, (cellY + 1) * blockSize); yy++)
                        for (int xx = cellX * blockSize; xx < Math.Min(width, (cellX + 1) * blockSize); xx++)
                        {
                            int index = (yy * width + xx) * 4;
                            b += source[index]; g += source[index + 1]; r += source[index + 2]; a += source[index + 3]; count++;
                        }
                    color = (uint)(b / count) | (uint)(g / count) << 8 | (uint)(r / count) << 16 | (uint)(a / count) << 24;
                    colors.Add(key, color);
                }
                int destination = ((y - top) * patchWidth + x - left) * 4;
                output[destination] = (byte)color; output[destination + 1] = (byte)(color >> 8);
                output[destination + 2] = (byte)(color >> 16); output[destination + 3] = (byte)(color >> 24);
            }
        }
        Stamp(points[0].X, points[0].Y);
        for (int i = 1; i < points.Count; i++)
        {
            var from = points[i - 1]; var to = points[i];
            double distance = Math.Sqrt(Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2));
            int steps = Math.Max(1, (int)Math.Ceiling(distance / Math.Max(1, radius / 4)));
            for (int step = 1; step <= steps; step++)
                Stamp(from.X + (to.X - from.X) * step / steps, from.Y + (to.Y - from.Y) * step / steps);
        }
        return new MosaicPatch(output, left, top, patchWidth, patchHeight);
    }
}
