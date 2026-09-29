using System;
using System.Collections.Generic;
using System.Linq;

namespace FluentCanvas;

public sealed record LocalOcrResult(IReadOnlyList<LocalOcrLine> Lines)
{
	public string Text => string.Join(Environment.NewLine, Lines.Select((LocalOcrLine line) => line.Text));
}
