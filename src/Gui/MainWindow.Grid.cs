using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>表計算のような操作 (コピー・貼り付け・一括入力・フィルダウン・連番)。</summary>
public partial class MainWindow
{
    // ---------- 列 ↔ タグ項目 ----------

    private static string ColumnKey(DataGridColumn c) =>
        c is DataGridBoundColumn { Binding: Binding b } ? b.Path.Path : c.SortMemberPath ?? c.Header?.ToString() ?? "";

    /// <summary>編集可能なタグ列ならその項目。</summary>
    private static TagField? FieldOf(DataGridColumn c) =>
        !c.IsReadOnly && Enum.TryParse<TagField>(ColumnKey(c), out var f) ? f : null;

    private static string CellText(TrackRow r, DataGridColumn c)
    {
        if (FieldOf(c) is { } f) return r.Get(f);
        var key = ColumnKey(c);
        if (key is nameof(TrackRow.Thumbnail) or nameof(TrackRow.HasIssues)) return "";
        return typeof(TrackRow).GetProperty(key)?.GetValue(r)?.ToString() ?? "";
    }

    private int RowIndex(TrackRow r) => TrackGrid.Items.IndexOf(r);

    /// <summary>選択されている行 (表示順)。セルを 1 つでも選んでいればその行を含む。</summary>
    internal List<TrackRow> SelectedRows() =>
        TrackGrid.SelectedCells.Select(c => c.Item).OfType<TrackRow>().Distinct().OrderBy(RowIndex).ToList();

    private List<(TrackRow Row, DataGridColumn Col)> SelectedCellList() =>
        TrackGrid.SelectedCells.Where(c => c.Item is TrackRow && c.Column != null)
            .Select(c => ((TrackRow)c.Item, c.Column)).ToList();

    // ---------- キー操作 ----------

    private void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (IsEditing()) return; // セル編集中は TextBox に任せる
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.C when ctrl: Copy(); e.Handled = true; break;
            case Key.X when ctrl: Copy(); ClearCells(); e.Handled = true; break;
            case Key.V when ctrl: Paste(); e.Handled = true; break;
            case Key.D when ctrl: FillDown(); e.Handled = true; break;
            case Key.N when ctrl && shift: Numbering(); e.Handled = true; break;
            case Key.Z when ctrl: Undo_Click(this, new()); e.Handled = true; break;
            case Key.Y when ctrl: Redo_Click(this, new()); e.Handled = true; break;
            case Key.Delete or Key.Back: ClearCells(); e.Handled = true; break;
            // 編集しない列で Space: 再生していないときだけ選んだ曲を再生 (再生中は誤って止めたり曲が変わったりしないよう何もしない。一時停止は Ctrl+Space)
            case Key.Space when !ctrl && !shift && TrackGrid.CurrentColumn is { } col && FieldOf(col) == null:
                if (!_audio.IsPlaying) Play_Click(this, new());
                e.Handled = true; break;
        }
    }

    // ---------- 並べ替え: 列見出しのクリックで並べ替えたとき、同じ値の中はアルバムごと・ディスク番号・曲順に ----------

    /// <summary>並べ替えた列が同じ値の曲の並び (アルバムごとにまとめ、ディスク番号 → トラック番号の順)。</summary>
    private static readonly string[] TieBreakers =
        [nameof(TrackRow.AlbumArtist), nameof(TrackRow.Album), nameof(TrackRow.Folder), nameof(TrackRow.DiscNo), nameof(TrackRow.TrackNo), nameof(TrackRow.FileName)];

    /// <summary>列ごとの、同じ値のときに使う並び。アルバム単位の列 (アーティスト・アルバム・年・ジャンルなど) はアルバムごとに曲順で。</summary>
    private static IEnumerable<string> TieBreakersFor(string key) => key switch
    {
        nameof(TrackRow.Album) => [nameof(TrackRow.AlbumArtist), nameof(TrackRow.Folder), nameof(TrackRow.DiscNo), nameof(TrackRow.TrackNo), nameof(TrackRow.FileName)],
        nameof(TrackRow.TrackNo) or nameof(TrackRow.DiscNo) or nameof(TrackRow.Title) or nameof(TrackRow.FileName)
            => [nameof(TrackRow.DiscNo), nameof(TrackRow.TrackNo), nameof(TrackRow.FileName)],
        _ => TieBreakers,
    };

    private void Grid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        CommitEdit();
        var col = e.Column;
        var key = col.SortMemberPath;
        if (string.IsNullOrEmpty(key)) return;
        var dir = col.SortDirection == System.ComponentModel.ListSortDirection.Ascending
            ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
        foreach (var c in TrackGrid.Columns) if (c != col) c.SortDirection = null;
        col.SortDirection = dir;
        using (_view.DeferRefresh())
        {
            _view.SortDescriptions.Clear();
            _view.SortDescriptions.Add(new System.ComponentModel.SortDescription(key, dir));
            // 同じ値の中は、いつもディスク番号 → 曲順 (昇順)
            foreach (var t in TieBreakersFor(key).Where(t => t != key))
                _view.SortDescriptions.Add(new System.ComponentModel.SortDescription(t, System.ComponentModel.ListSortDirection.Ascending));
        }
    }

    // ---------- 一括入力: 複数セル選択中に 1 セルを編集したら、選択中の同じ種類の全セルへ ----------

    private IDisposable? _editBatch;
    private List<(TrackRow Row, DataGridColumn Col)>? _editTargets;

    private void Grid_BeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        var cells = SelectedCellList().Where(c => FieldOf(c.Col) != null).ToList();
        if (cells.Count > 1)
        {
            _editTargets = cells;
            _editBatch = _undo.Batch($"{cells.Count} セルへ一括入力");
        }
    }

    private void Grid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        var targets = _editTargets; var batch = _editBatch;
        _editTargets = null; _editBatch = null;
        if (batch == null) { Dispatcher.BeginInvoke(UpdateCounts, DispatcherPriority.Background); return; }
        if (e.EditAction != DataGridEditAction.Commit) { batch.Dispose(); return; }

        string? value = e.EditingElement switch
        {
            TextBox tb => tb.Text,
            ComboBox cb => cb.Text,
            CheckBox ch => ch.IsChecked == true ? "1" : "",
            ContentPresenter cp when FindChild<ComboBox>(cp) is { } cb2 => cb2.Text,
            _ => null,
        };
        // バインディングの書き戻しが終わってから他のセルにも反映し、1 ステップにまとめる
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (value != null && targets != null)
                    foreach (var (row, col) in targets)
                        if (FieldOf(col) is { } f && !(row == e.Row.Item && col == e.Column)) row.Set(f, value);
            }
            finally { batch.Dispose(); }
            AfterBulkChange();
        }, DispatcherPriority.Background);
    }

    private static T? FindChild<T>(DependencyObject d) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } r) return r;
        }
        return null;
    }

    private void GenreCombo_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is ComboBox cb) { cb.Focus(); if (cb.Template.FindName("PART_EditableTextBox", cb) is TextBox tb) tb.SelectAll(); }
    }

    // ---------- コピー / 貼り付け ----------

    private void Copy()
    {
        var cells = SelectedCellList();
        if (cells.Count == 0) return;
        var rows = cells.Select(c => c.Row).Distinct().OrderBy(RowIndex).ToList();
        var cols = cells.Select(c => c.Col).Distinct().OrderBy(c => c.DisplayIndex).ToList();
        var set = cells.ToHashSet();
        var lines = rows.Select(r => string.Join("\t", cols.Select(c => set.Contains((r, c)) ? Escape(CellText(r, c)) : "")));
        try { Clipboard.SetText(string.Join("\r\n", lines)); } catch { }
        SetStatus($"{cells.Count} セルをコピーしました");

        static string Escape(string s) => s.Contains('\t') || s.Contains('\n') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    /// <summary>Excel 互換の TSV を解析 ("..." で囲まれたセル内の改行・タブにも対応)。</summary>
    private static List<List<string>> ParseTsv(string text)
    {
        var rows = new List<List<string>>(); var row = new List<string>(); var cell = new System.Text.StringBuilder();
        var q = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (q)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (ch == '"') q = false;
                else cell.Append(ch);
            }
            else if (ch == '"' && cell.Length == 0) q = true;
            else if (ch == '\t') { row.Add(cell.ToString()); cell.Clear(); }
            else if (ch == '\r') { }
            else if (ch == '\n') { row.Add(cell.ToString()); cell.Clear(); rows.Add(row); row = []; }
            else cell.Append(ch);
        }
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row); }
        return rows;
    }

    private void Paste()
    {
        string text;
        try { text = Clipboard.GetText(); } catch { return; }
        if (string.IsNullOrEmpty(text)) return;
        var data = ParseTsv(text);
        if (data.Count == 0) return;
        var cells = SelectedCellList();
        if (cells.Count == 0) return;

        var changed = 0;
        using (_undo.Batch("貼り付け"))
        {
            if (data.Count == 1 && data[0].Count == 1)
            {
                // 1 つの値 → 選択中のすべてのセルへ
                foreach (var (row, col) in cells) if (FieldOf(col) is { } f) { row.Set(f, data[0][0]); changed++; }
            }
            else
            {
                var visibleCols = TrackGrid.Columns.Where(c => c.Visibility == Visibility.Visible).OrderBy(c => c.DisplayIndex).ToList();
                var startCol = cells.Select(c => c.Col).OrderBy(c => c.DisplayIndex).First();
                var colStart = visibleCols.IndexOf(startCol);
                var selRows = cells.Select(c => c.Row).Distinct().OrderBy(RowIndex).ToList();
                // 1 行ぶんのデータを複数行選択に貼る → 各行に同じ内容。それ以外は左上から順に
                var targetRows = data.Count == 1 && selRows.Count > 1
                    ? selRows.Select(r => (Row: r, Data: data[0])).ToList()
                    : data.Select((d, i) => (Row: RowIndex(selRows[0]) + i < TrackGrid.Items.Count ? TrackGrid.Items[RowIndex(selRows[0]) + i] as TrackRow : null, Data: d))
                          .Where(x => x.Row != null).Select(x => (x.Row!, x.Data)).ToList();
                foreach (var (row, d) in targetRows)
                    for (var j = 0; j < d.Count && colStart + j < visibleCols.Count; j++)
                        if (FieldOf(visibleCols[colStart + j]) is { } f) { row.Set(f, d[j]); changed++; }
            }
        }
        SetStatus($"{changed} セルに貼り付けました");
        AfterBulkChange();
    }

    private void ClearCells()
    {
        var cells = SelectedCellList().Where(c => FieldOf(c.Col) != null).ToList();
        if (cells.Count == 0) return;
        using (_undo.Batch("クリア"))
            foreach (var (row, col) in cells) row.Set(FieldOf(col)!.Value, "");
        SetStatus($"{cells.Count} セルをクリアしました");
        AfterBulkChange();
    }

    /// <summary>各列で、選択範囲の一番上の値を下へコピー。</summary>
    private void FillDown()
    {
        var cells = SelectedCellList().Where(c => FieldOf(c.Col) != null).ToList();
        var n = 0;
        using (_undo.Batch("フィルダウン"))
            foreach (var g in cells.GroupBy(c => c.Col))
            {
                var ordered = g.OrderBy(c => RowIndex(c.Row)).ToList();
                var f = FieldOf(g.Key)!.Value;
                var v = ordered[0].Row.Get(f);
                foreach (var (row, _) in ordered.Skip(1)) { row.Set(f, v); n++; }
            }
        SetStatus(n > 0 ? $"{n} セルを上の値で埋めました" : "同じ列で 2 つ以上のセルを選択してください");
        AfterBulkChange();
    }

    /// <summary>選択した行のトラック番号を表示順に 1 から振り直す (Disc ごと)。トラック数も合わせる。</summary>
    private void Numbering()
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        using (_undo.Batch("連番"))
            foreach (var g in rows.GroupBy(r => r.DiscNo))
            {
                var i = 1; var list = g.ToList();
                foreach (var r in list) { r.Set(TagField.Track, (i++).ToString()); r.Set(TagField.TrackCount, list.Count.ToString()); }
            }
        SetStatus($"{rows.Count} 曲に連番を振りました");
        AfterBulkChange();
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => Copy();
    private void Paste_Click(object sender, RoutedEventArgs e) => Paste();
    private void Clear_Click(object sender, RoutedEventArgs e) => ClearCells();
    private void FillDown_Click(object sender, RoutedEventArgs e) => FillDown();
    private void Numbering_Click(object sender, RoutedEventArgs e) => Numbering();

    private void GridMenu_Opened(object sender, RoutedEventArgs e) =>
        PlayMenu.Header = _playing != null && SelectedRows().FirstOrDefault() == _playing && _audio.IsPlaying ? "一時停止" : "再生";

    // ---------- 列の表示/非表示 ----------

    private void ColumnHeader_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not DataGridColumnHeader h || h.ContextMenu is not { } menu) return;
        menu.Items.Clear();
        menu.Items.Add(new MenuItem { Header = "表示する列", IsEnabled = false });
        foreach (var col in TrackGrid.Columns.Where(c => c.Header is string s && s != ""))
        {
            var mi = new MenuItem { Header = col.Header, IsCheckable = true, IsChecked = col.Visibility == Visibility.Visible, StaysOpenOnClick = true };
            var c = col;
            mi.Click += (_, _) => c.Visibility = mi.IsChecked ? Visibility.Visible : Visibility.Collapsed;
            menu.Items.Add(mi);
        }
    }
}
