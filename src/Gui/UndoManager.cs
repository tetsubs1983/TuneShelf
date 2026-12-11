using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>セル編集・一括操作を「1 操作 = 1 ステップ」で元に戻す/やり直す。</summary>
public sealed class UndoManager
{
    private abstract record Change(TrackRow Row);
    private sealed record FieldChange(TrackRow Row, TagField Field, string Old, string New) : Change(Row);
    private sealed record ArtChange(TrackRow Row, ArtworkChange? Old, ArtworkChange? New) : Change(Row);

    private readonly Stack<List<Change>> _undo = new();
    private readonly Stack<List<Change>> _redo = new();
    private List<Change>? _batch;
    private int _depth;
    private string _batchName = "";
    private readonly Stack<string> _undoNames = new();
    private readonly Stack<string> _redoNames = new();

    public event Action? Changed;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoName => _undoNames.Count > 0 ? _undoNames.Peek() : null;
    public string? RedoName => _redoNames.Count > 0 ? _redoNames.Peek() : null;

    /// <summary>using で囲んだ範囲の変更を 1 ステップにまとめる。</summary>
    public IDisposable Batch(string name)
    {
        if (_depth++ == 0) { _batch = []; _batchName = name; }
        return new End(this);
    }

    private sealed class End(UndoManager m) : IDisposable
    {
        private bool _done;
        public void Dispose()
        {
            if (_done) return; _done = true;
            if (--m._depth == 0 && m._batch is { Count: > 0 } b) m.Push(b, m._batchName);
            if (m._depth == 0) m._batch = null;
        }
    }

    public void Record(TrackRow row, TagField f, string old, string nv) => Add(new FieldChange(row, f, old, nv), $"{TrackTags.DisplayName(f)} の編集");
    public void RecordArtwork(TrackRow row, ArtworkChange? old, ArtworkChange? nv) => Add(new ArtChange(row, old, nv), "アートワークの変更");

    private void Add(Change c, string name)
    {
        if (_batch != null) _batch.Add(c);
        else Push([c], name);
    }

    private void Push(List<Change> b, string name)
    {
        _undo.Push(b); _undoNames.Push(name);
        _redo.Clear(); _redoNames.Clear();
        if (_undo.Count > 500) Trim();
        Changed?.Invoke();
    }

    private void Trim()
    {
        var keep = _undo.Take(300).Reverse().ToList(); var names = _undoNames.Take(300).Reverse().ToList();
        _undo.Clear(); _undoNames.Clear();
        foreach (var k in keep) _undo.Push(k);
        foreach (var n in names) _undoNames.Push(n);
    }

    public IEnumerable<TrackRow> Undo()
    {
        if (_undo.Count == 0) return [];
        var b = _undo.Pop(); var n = _undoNames.Pop();
        foreach (var c in Enumerable.Reverse(b)) Apply(c, true);
        _redo.Push(b); _redoNames.Push(n);
        Changed?.Invoke();
        return b.Select(c => c.Row).Distinct();
    }

    public IEnumerable<TrackRow> Redo()
    {
        if (_redo.Count == 0) return [];
        var b = _redo.Pop(); var n = _redoNames.Pop();
        foreach (var c in b) Apply(c, false);
        _undo.Push(b); _undoNames.Push(n);
        Changed?.Invoke();
        return b.Select(c => c.Row).Distinct();
    }

    private static void Apply(Change c, bool undo)
    {
        switch (c)
        {
            case FieldChange f: f.Row.SetSilently(f.Field, undo ? f.Old : f.New); break;
            case ArtChange a: a.Row.SetArtwork(undo ? a.Old : a.New, record: false); break;
        }
    }

    public void Clear()
    {
        _undo.Clear(); _redo.Clear(); _undoNames.Clear(); _redoNames.Clear();
        Changed?.Invoke();
    }
}
