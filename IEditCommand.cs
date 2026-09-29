namespace FluentCanvas;

internal interface IEditCommand
{
	void Undo();

	void Redo();
}
