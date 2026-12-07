namespace DigitoyEditor;

// Veri bagi ("<hedef>@bind: <yol>[|<bicim>]") undo op'u. Doc tarafi docId adresli (LocKeyOp gibi),
// canli taraf Bindings.Bind/Unbind ile patch'lenir. null spec = bag yok.
public sealed class BindSpecOp : UndoOp
{
    public int GoId, CompIndex;
    public string Target;
    public string OldSpec, NewSpec;

    public BindSpecOp() => Sealed = true;

    public override void Apply(EditorScene es, bool undo)
        => es.ApplyBindSpecOp(GoId, CompIndex, Target, undo ? OldSpec : NewSpec);
}
