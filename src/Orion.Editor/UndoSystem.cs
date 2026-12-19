namespace Orion.Editor;

public enum UndoKind { Scene, Material, Animation, ShaderGraph, Controller }

/// <summary>One reversible operation. Scene ops store full scene JSON snapshots (reliable for a small scene);
/// Material / Animation ops store the asset JSON text before and after.</summary>
public sealed class UndoOp
{
    public UndoKind Kind;
    public string Guid = "";
    public string Before = "";
    public string After = "";
    public string SelPath = "";
    public string AnimTargetPath = "";
    public string AnimClipGuid = "";
}

public sealed class UndoEntry
{
    public string Label = "";
    public readonly List<UndoOp> Ops = new();
    public double Time;
}

/// <summary>Undo/Redo stack with time-window coalescing (so continuous drags / typing merge into one step).</summary>
public sealed class UndoSystem
{
    readonly List<UndoEntry> _undo = new();
    readonly List<UndoEntry> _redo = new();
    public double CoalesceWindow = 0.8;
    public int MaxEntries = 64;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string UndoLabel => _undo.Count > 0 ? _undo[^1].Label : "";
    public string RedoLabel => _redo.Count > 0 ? _redo[^1].Label : "";
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    public void Push(UndoEntry entry, double now)
    {
        if (entry == null || entry.Ops.Count == 0) return;
        _redo.Clear();
        if (_undo.Count > 0)
        {
            var last = _undo[^1];
            var lo = last.Ops[^1];
            var no = entry.Ops[0];
            bool sameTarget = lo.Kind == no.Kind && lo.Guid == no.Guid && last.Label == entry.Label && entry.Ops.Count == 1 && last.Ops.Count == 1;
            if (sameTarget && now - last.Time <= CoalesceWindow)
            {
                last.Ops[^1].After = no.After;
                last.Ops[^1].SelPath = no.SelPath;
                last.Time = now;
                return;
            }
        }
        entry.Time = now;
        _undo.Add(entry);
        if (_undo.Count > MaxEntries) _undo.RemoveAt(0);
    }

    public UndoEntry Undo() { if (!CanUndo) return null; var e = _undo[^1]; _undo.RemoveAt(_undo.Count - 1); _redo.Add(e); return e; }
    public UndoEntry Redo() { if (!CanRedo) return null; var e = _redo[^1]; _redo.RemoveAt(_redo.Count - 1); _undo.Add(e); return e; }
    public void Clear() { _undo.Clear(); _redo.Clear(); }
}
