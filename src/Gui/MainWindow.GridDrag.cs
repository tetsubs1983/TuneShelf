using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace TuneShelf.Gui;

/// <summary>
/// 表で選んだ曲をエクスプローラーやほかのアプリ (プレーヤー・DAW など) へドラッグ＆ドロップ。
/// 選択中のセルを押してドラッグすると、そのセルを含む行 (選んだ曲) のファイルを渡す。選んでいないセルからのドラッグは今までどおり範囲選択。
/// 移動 (同じドライブへのドロップ、Shift+ドロップ) かコピー (別のドライブ、Ctrl+ドロップ) かはドロップ先が決める。移動された曲は一覧から外す。
/// </summary>
public partial class MainWindow
{
    /// <summary>検証用: 最後にドラッグで渡したデータ。</summary>
    internal DataObject? LastDragData { get; private set; }
    internal bool SkipDoDragDropForTest { get; set; }
    private Point? _gridDragStart;
    private DataGridCell? _gridDragCell;

    private void InitGridDrag()
    {
        TrackGrid.PreviewMouseLeftButtonDown += Grid_DragMouseDown;
        TrackGrid.PreviewMouseMove += Grid_DragMouseMove;
        TrackGrid.PreviewMouseLeftButtonUp += Grid_DragMouseUp;
        TrackGrid.LostMouseCapture += (_, _) => { if (Mouse.LeftButton != MouseButtonState.Pressed) { _gridDragStart = null; _gridDragCell = null; } };
    }

    private static T? ParentOf<T>(DependencyObject? d, DependencyObject? stop = null) where T : DependencyObject
    {
        while (d != null && d != stop)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private void Grid_DragMouseDown(object sender, MouseButtonEventArgs e)
    {
        _gridDragStart = null; _gridDragCell = null;
        if (e.ClickCount > 1 || Keyboard.Modifiers != ModifierKeys.None || IsEditing()) return;
        var src = e.OriginalSource as DependencyObject;
        var cell = ParentOf<DataGridCell>(src);
        if (cell is not { IsSelected: true, IsEditing: false } || cell.DataContext is not TrackRow) return;
        // チェックボックス・入力欄・ボタンはそのまま操作できるように
        if (ParentOf<ButtonBase>(src, cell) != null || ParentOf<TextBoxBase>(src, cell) != null) return;
        // 選択を保ったままドラッグを始められるように、ここではまだ選び直さない (離したときに選び直す)
        _gridDragStart = e.GetPosition(TrackGrid);
        _gridDragCell = cell;
        TrackGrid.Focus();
        e.Handled = true;
    }

    private void Grid_DragMouseMove(object sender, MouseEventArgs e)
    {
        if (_gridDragStart is not { } start || e.LeftButton != MouseButtonState.Pressed || _treeDragging) return;
        var d = e.GetPosition(TrackGrid) - start;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _gridDragStart = null; _gridDragCell = null;
        DragRowsOut(SelectedRows());
    }

    private void Grid_DragMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_gridDragStart == null || _gridDragCell is not { } cell) return;
        _gridDragStart = null; _gridDragCell = null;
        // ドラッグしなかった: ふつうのクリックと同じに (そのセルだけを選ぶ。選んでいた 1 つのセルなら編集を始める)
        var info = new DataGridCellInfo(cell);
        var only = TrackGrid.SelectedCells.Count == 1 && TrackGrid.CurrentCell.Item == info.Item && TrackGrid.CurrentCell.Column == info.Column;
        if (only && !cell.IsReadOnly) { TrackGrid.BeginEdit(); e.Handled = true; return; }
        TrackGrid.UnselectAllCells();
        TrackGrid.CurrentCell = info;
        TrackGrid.SelectedCells.Add(info);
        e.Handled = true;
    }

    /// <summary>選んだ曲のファイルをドラッグ＆ドロップで渡す。</summary>
    internal void DragRowsOut(List<TrackRow> rows)
    {
        rows = rows.Where(r => System.IO.File.Exists(r.File.Path)).ToList();
        if (rows.Count == 0) return;
        var paths = rows.Select(r => r.File.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var data = new DataObject(DataFormats.FileDrop, paths);
        LastDragData = data;
        var dirty = rows.Count(r => r.IsDirty);
        if (dirty > 0) SetStatus($"注意: 選んだ曲のうち {dirty} 曲は未保存の変更があります (ファイルには保存前の内容が入っています)");

        var files = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        DragDropEffects effect;
        // 再生中の曲が含まれていれば、移動できるようにいったんファイルを手放す
        using (HoldPlayer(_playing != null && files.Contains(_playing.File.Path)))
        {
            _treeDragging = true; // 自分自身 (メイン画面) へのドロップは無視する
            try { effect = SkipDoDragDropForTest ? DragDropEffects.None : DragDrop.DoDragDrop(TrackGrid, data, DragDropEffects.Copy | DragDropEffects.Move); }
            catch (Exception ex) { SetStatus("ドラッグできませんでした: " + ex.Message); return; }
            finally { _treeDragging = false; }
        }
        AfterTreeDrop($"選んだ曲 ", rows, [.. paths], effect, 0);
    }
}
