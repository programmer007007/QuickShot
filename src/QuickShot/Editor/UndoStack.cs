using System.Drawing;

namespace QuickShot.Editor;

/// <summary>A reversible edit of an <see cref="EditorDocument"/>.</summary>
public interface IEditorCommand
{
    void Do();
    void Undo();
}

/// <summary>Classic undo/redo stack. <see cref="Execute"/> runs a command and clears the redo history.</summary>
public sealed class UndoStack
{
    private readonly Stack<IEditorCommand> _undo = new();
    private readonly Stack<IEditorCommand> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Raised after Execute / Undo / Redo.</summary>
    public event EventHandler? Changed;

    public void Execute(IEditorCommand command)
    {
        command.Do();
        _undo.Push(command);
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        var c = _undo.Pop();
        c.Undo();
        _redo.Push(c);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        var c = _redo.Pop();
        c.Do();
        _undo.Push(c);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Adds an annotation on top.</summary>
public sealed class AddAnnotationCommand : IEditorCommand
{
    private readonly EditorDocument _doc;
    private readonly Annotation _annotation;

    public AddAnnotationCommand(EditorDocument doc, Annotation annotation) { _doc = doc; _annotation = annotation; }

    public void Do() => _doc.Insert(_doc.Annotations.Count, _annotation);
    public void Undo() => _doc.Remove(_annotation);
}

/// <summary>Deletes an annotation (restored at its previous z-index on undo).</summary>
public sealed class RemoveAnnotationCommand : IEditorCommand
{
    private readonly EditorDocument _doc;
    private readonly Annotation _annotation;
    private int _index;

    public RemoveAnnotationCommand(EditorDocument doc, Annotation annotation) { _doc = doc; _annotation = annotation; }

    public void Do() => _index = _doc.Remove(_annotation);
    public void Undo() => _doc.Insert(_index < 0 ? _doc.Annotations.Count : _index, _annotation);
}

/// <summary>Moves an annotation by a delta. Constructed after an interactive drag already applied the move, so the first Do is skipped.</summary>
public sealed class MoveAnnotationCommand : IEditorCommand
{
    private readonly EditorDocument _doc;
    private readonly Annotation _annotation;
    private readonly float _dx, _dy;
    private bool _alreadyApplied;

    public MoveAnnotationCommand(EditorDocument doc, Annotation annotation, float dx, float dy, bool alreadyApplied)
    {
        _doc = doc; _annotation = annotation; _dx = dx; _dy = dy; _alreadyApplied = alreadyApplied;
    }

    public void Do()
    {
        if (_alreadyApplied) { _alreadyApplied = false; _doc.Touch(); return; }
        _annotation.Offset(_dx, _dy);
        _doc.Touch();
    }

    public void Undo()
    {
        _annotation.Offset(-_dx, -_dy);
        _doc.Touch();
    }
}

/// <summary>Changes the colour / width of an annotation.</summary>
public sealed class StyleCommand : IEditorCommand
{
    private readonly EditorDocument _doc;
    private readonly Annotation _annotation;
    private readonly Color _oldColor, _newColor;
    private readonly int _oldWidth, _newWidth;

    public StyleCommand(EditorDocument doc, Annotation annotation, Color color, int width)
    {
        _doc = doc; _annotation = annotation;
        _oldColor = annotation.Color; _oldWidth = annotation.StrokeWidth;
        _newColor = color; _newWidth = width;
    }

    public void Do() { _annotation.Color = _newColor; _annotation.StrokeWidth = _newWidth; _doc.Touch(); }
    public void Undo() { _annotation.Color = _oldColor; _annotation.StrokeWidth = _oldWidth; _doc.Touch(); }
}

/// <summary>Crops the base image and shifts every annotation so it stays on the same pixels.</summary>
public sealed class CropCommand : IEditorCommand
{
    private readonly EditorDocument _doc;
    private readonly Rectangle _rect;
    private Bitmap? _before, _after;

    public CropCommand(EditorDocument doc, Rectangle rect) { _doc = doc; _rect = rect; }

    public void Do()
    {
        _before ??= _doc.Base;
        if (_after is null)
        {
            _after = new Bitmap(_rect.Width, _rect.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(_after);
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            g.DrawImage(_before, new Rectangle(0, 0, _rect.Width, _rect.Height), _rect, GraphicsUnit.Pixel);
        }
        foreach (var a in _doc.Annotations) a.Offset(-_rect.X, -_rect.Y);
        _doc.CropOffset = new Point(_doc.CropOffset.X + _rect.X, _doc.CropOffset.Y + _rect.Y);
        _doc.SetBase(_after);
    }

    public void Undo()
    {
        foreach (var a in _doc.Annotations) a.Offset(_rect.X, _rect.Y);
        _doc.CropOffset = new Point(_doc.CropOffset.X - _rect.X, _doc.CropOffset.Y - _rect.Y);
        _doc.SetBase(_before!);
    }
}
