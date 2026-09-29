using System.Collections.Generic;

namespace FluentCanvas;

public sealed record LocalOcrLine(string Text, float Score, IReadOnlyList<LocalOcrPoint> BoxPoints);
