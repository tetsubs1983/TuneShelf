using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>
/// 左のツリー (ジャンル・アーティスト・アルバム・フォルダ) をエクスプローラーやほかのアプリへドラッグ＆ドロップ。
/// アルバムのフォルダの曲がすべて含まれていればフォルダごと (cover.jpg なども一緒に)、そうでなければ曲のファイルを渡す。
/// 移動 (同じドライブへのドロップ、Shift+ドロップ) かコピー (別のドライブ、Ctrl+ドロップ) かはドロップ先が決める。
/// </summary>
public partial class MainWindow
{
    private Point? _treeDragStart;
    private LibNode? _treeDragNode;
    private bool _treeDragging;

    private void InitTreeDrag()
    {
        LibTree.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _treeDragNode = NodeAt(e.OriginalSource as DependencyObject);
            _treeDragStart = _treeDragNode != null ? e.GetPosition(LibTree) : null;
        };
        LibTree.PreviewMouseLeftButtonUp += (_, _) => { _treeDragStart = null; _treeDragNode = null; };
        LibTree.PreviewMouseMove += (_, e) =>
        {
            if (_treeDragStart is not { } start || _treeDragNode is not { } node || e.LeftButton != MouseButtonState.Pressed || _treeDragging) return;
            var d = e.GetPosition(LibTree) - start;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _treeDragStart = null;
            DragNodeOut(node);
        };
    }

    private static LibNode? NodeAt(DependencyObject? d)
    {
        while (d != null && d is not TreeViewItem)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return (d as TreeViewItem)?.DataContext as LibNode;
    }

    private void DragNodeOut(LibNode node)
    {
        if (node.Key == "*") { SetStatus("「すべての曲」はドラッグできません。ジャンル・アーティスト・アルバムをドラッグしてください"); return; }
        // 複数選択の中の項目をドラッグしたら、選んだ項目をまとめて
        var nodes = node.IsMultiSelected ? SelectedNodes() : [node];
        var rows = _rows.Where(r => nodes.Any(n => n.Filter(r))).ToList();
        var label = nodes.Count > 1 ? $"{nodes.Count} 項目" : $"「{node.Name}」";
        if (rows.Count == 0) return;
        var paths = Organizer.PathsForDrag(rows.Select(r => r.File.Path), Settings.LibraryFolders);
        if (paths.Count == 0) return;
        var data = new DataObject(DataFormats.FileDrop, paths.ToArray());
        var folders = paths.Count(Directory.Exists);

        // 再生中の曲が含まれていれば、移動できるようにいったんファイルを手放す
        var files = new HashSet<string>(rows.Select(r => r.File.Path), StringComparer.OrdinalIgnoreCase);
        DragDropEffects effect;
        using (HoldPlayer(_playing != null && files.Contains(_playing.File.Path)))
        {
            _treeDragging = true;
            try { effect = DragDrop.DoDragDrop(LibTree, data, DragDropEffects.Copy | DragDropEffects.Move); }
            catch (Exception ex) { SetStatus("ドラッグできませんでした: " + ex.Message); return; }
            finally { _treeDragging = false; }
        }
        AfterTreeDrop(label, rows, paths, effect, folders);
    }

    /// <summary>ドロップの後: 移動された曲 (元の場所から無くなったもの) は一覧から外す。</summary>
    private void AfterTreeDrop(string label, List<TrackRow> rows, List<string> paths, DragDropEffects effect, int folders)
    {
        if (effect == DragDropEffects.None && rows.All(r => File.Exists(r.File.Path))) return; // 取りやめ
        var gone = rows.Where(r => !File.Exists(r.File.Path)).ToList();
        var what = $"{label}({rows.Count} 曲" + (folders > 0 ? $"、フォルダ {folders} 件" : "") + ")";
        if (gone.Count > 0)
        {
            var lostEdits = gone.Count(r => r.IsDirty);
            foreach (var r in gone) { if (r == _playing) { _audio.Close(); _playing = null; UpdatePlayerUi(); } _rows.Remove(r); LibraryCache.Remove(r.File.Path); }
            _undo.Clear();
            RebuildTree(); UpdateCounts();
            _ = Task.Run(() => LibraryCache.Save(AppSettings.CachePath));
            SetStatus($"{what} を移動しました — {gone.Count} 曲を一覧から外しました" +
                      (Settings.LibraryFolders.Count > 0 ? " (移動先が登録フォルダの中なら「ライブラリ」→「読み直す」で表示されます)" : "") +
                      (lostEdits > 0 ? $" — 注意: {lostEdits} 曲の未保存の変更は保存されていません" : ""));
        }
        else SetStatus($"{what} をドロップしました (コピー)");
    }
}
