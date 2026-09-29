namespace FluentCanvas;

public readonly record struct OcrSelectionBox(int Index, double Left, double Top, double Width, double Height)
{
	public double Right => Left + Width;

	public double Bottom => Top + Height;
}
