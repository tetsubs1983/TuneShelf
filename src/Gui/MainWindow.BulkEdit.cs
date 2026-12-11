using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>
/// 左のツリーの複数選択 (Ctrl / Shift + クリック) と、まとめて編集 (ジャンル・アーティスト・アルバム名の変更・まとめ、選択した曲の一括変更)。
/// </summary>
public partial class MainWindow
{
    /// <summary>複数選択しているツリーの項目のキー (2 つ以上のときだけ。1 つなら通常の選択)。</summary>
    private List<string> _multiKeys = [];
    private string? _treeAnchor;

    private IEnumerable<LibNode> TreeRoots => LibTree.ItemsSource as IEnumerable<LibNode> ?? [];
    private static IEnumerable<LibNode> Flatten(IEnumerable<LibNode> ns) => ns.SelectMany(n => new[] { n }.Concat(Flatten(n.Children)));
    private static IEnumerable<LibNode> VisibleNodes(IEnumerable<LibNode> ns) => ns.SelectMany(n => new[] { n }.Concat(n.IsExpanded ? VisibleNodes(n.Children) : []));

    /// <summary>選択中のツリーの項目 (複数選択なら全部)。</summary>
    internal List<LibNode> SelectedNodes()
    {
        var all = Flatten(TreeRoots).ToList();
        if (_multiKeys.Count > 1) return all.Where(n => n.IsMultiSelected).ToList();
        var sel = all.FirstOrDefault(n => n.IsSelected) ?? all.FirstOrDefault(n => n.Key == _nodeKey);
        return sel != null ? [sel] : [];
    }

    private void InitTreeSelect()
    {
        LibTree.PreviewMouseLeftButtonDown += (_, e) =>
        {
            var src = e.OriginalSource as DependencyObject;
            var node = NodeAt(src);
            if (node == null || IsInExpander(src)) return;
            var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (!ctrl && !shift)
            {
                // 普通のクリック: 複数選択を解除して、その項目だけ (ドラッグできるよう、複数選択の上でのクリックは離したときに解除)
                if (_multiKeys.Count > 1 && !node.IsMultiSelected) SelectSingleNode(node);
                else if (_multiKeys.Count > 1) e.Handled = true; // 複数選択のままドラッグできるように (ここで選択が変わらないように)
                _treeAnchor = node.Key;
                return;
            }
            var keys = _multiKeys.Count > 1 ? [.. _multiKeys] : new List<string> { _nodeKey };
            if (shift)
            {
                var vis = VisibleNodes(TreeRoots).ToList();
                var b = vis.IndexOf(node);
                var a = vis.FindIndex(n => n.Key == (_treeAnchor ?? _nodeKey));
                if (a < 0) a = b;
                var range = vis.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1).Select(n => n.Key).ToList();
                keys = ctrl ? [.. keys.Union(range)] : range;
            }
            else
            {
                if (keys.Contains(node.Key)) { if (keys.Count > 1) keys.Remove(node.Key); }
                else keys.Add(node.Key);
                _treeAnchor = node.Key;
            }
            if (keys.Count > 1) keys.Remove("*"); // 「すべての曲」は複数選択に含めない
            SelectTreeKeys(keys);
            LibTree.Focus();
            e.Handled = true;
        };
        LibTree.PreviewMouseLeftButtonUp += (_, e) =>
        {
            // 複数選択の上で普通にクリックして (ドラッグせずに) 離したら、その項目だけを選ぶ
            if (_multiKeys.Count > 1 && Keyboard.Modifiers == ModifierKeys.None && !_treeDragging &&
                NodeAt(e.OriginalSource as DependencyObject) is { IsMultiSelected: true } n && !IsInExpander(e.OriginalSource as DependencyObject))
                SelectSingleNode(n);
        };
        LibTree.PreviewMouseRightButtonDown += (_, e) =>
        {
            // 右クリックした項目を選ぶ (複数選択の中なら、そのまま)
            if (NodeAt(e.OriginalSource as DependencyObject) is { } node && !node.IsMultiSelected) SelectSingleNode(node);
        };
        LibTree.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F2) { _ = BulkEditAsync(fromTree: true); e.Handled = true; }
            else if (e.Key == Key.Escape && _multiKeys.Count > 1) { TreeClearMulti_Click(this, new()); e.Handled = true; }
        };
    }

    private static bool IsInExpander(DependencyObject? d)
    {
        while (d != null && d is not TreeViewItem)
        {
            if (d is ToggleButton) return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private void ClearMulti()
    {
        foreach (var n in Flatten(TreeRoots)) n.IsMultiSelected = false;
        _multiKeys = [];
    }

    private void SelectSingleNode(LibNode node)
    {
        ClearMulti();
        if (node.IsSelected) ApplyNode(node);
        else node.IsSelected = true; // → LibTree_SelectedItemChanged
    }

    private void ApplyNode(LibNode n)
    {
        _nodeKey = n.Key;
        _nodeFilter = n.Filter;
        RefreshView();
    }

    /// <summary>ツリーの項目を (複数) 選び、表にはそのどれかに含まれる曲を表示する。</summary>
    private void SelectTreeKeys(List<string> keys, bool quiet = false)
    {
        var all = Flatten(TreeRoots).ToList();
        var nodes = keys.Select(k => LibraryTree.Find(TreeRoots, k)).OfType<LibNode>().Distinct().ToList(); // 親を開いて見えるように
        if (nodes.Count == 0) return;
        if (nodes.Count == 1) { SelectSingleNode(nodes[0]); return; }
        _multiKeys = nodes.Select(n => n.Key).ToList();
        foreach (var n in all) n.IsMultiSelected = _multiKeys.Contains(n.Key);
        foreach (var n in all.Where(n => n.IsSelected)) n.IsSelected = false; // 通常の選択表示は消して、複数選択の色だけにする
        _nodeKey = nodes[0].Key;
        var filters = nodes.Select(n => n.Filter).ToArray();
        _nodeFilter = r => filters.Any(f => f(r));
        RefreshView();
        if (!quiet)
            SetStatus($"{nodes.Count} 項目を選択中 ({string.Join("、", nodes.Take(4).Select(n => n.Name))}{(nodes.Count > 4 ? " …" : "")}) — 右クリック (F2) で名前の変更・まとめて編集");
    }

    /// <summary>ツリーの階層の深さ (ジャンル › サブジャンル › アーティスト › アルバム)。</summary>
    private static int Depth(string key) => System.Text.RegularExpressions.Regex.Matches(key, @"(?:^|/)(pg|g|a|al|f|i):").Count;

    /// <summary>曲をすべて含む、いちばん深い項目 (名前を変えた後に、変えた先を表示する)。maxDepth より深くは下りない。</summary>
    private static LibNode Deepest(List<LibNode> roots, IReadOnlyCollection<TrackRow> rows, int maxDepth)
    {
        var best = roots[0];
        IEnumerable<LibNode> level = roots.Skip(1);
        for (var depth = 1; depth <= maxDepth && level.FirstOrDefault(n => rows.All(n.Filter)) is { } next; depth++)
        {
            if (best.Key != "*") best.IsExpanded = true;
            best = next;
            level = next.Children;
        }
        return best;
    }

    private void TreeMenu_Opened(object sender, RoutedEventArgs e)
    {
        var nodes = SelectedNodes();
        var kinds = nodes.Select(n => n.Field).Distinct().ToList();
        var what = kinds.Count == 1 ? kinds[0] switch
        {
            TagField.Genre => "ジャンル名",
            TagField.Artist => "アーティスト名",
            TagField.Album => "アルバム名",
            _ => null,
        } : null;
        var count = _rows.Count(r => nodes.Any(n => n.Filter(r)));
        TreeEditMenu.Header = (what != null ? $"{what}を変更・まとめる" : "まとめて編集") + (nodes.Count > 1 ? $" ({nodes.Count} 項目 / {count} 曲)..." : $" ({count} 曲)...");
        TreeEditMenu.IsEnabled = count > 0;
        TreeUnifyMenu.IsEnabled = count > 0;
        TreeDupMenu.IsEnabled = count > 1;
        TreeArtMenu.IsEnabled = count > 0;
        TreeClearMenu.Visibility = _multiKeys.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TreeEdit_Click(object sender, RoutedEventArgs e) => _ = BulkEditAsync(fromTree: true);

    private void TreeClearMulti_Click(object sender, RoutedEventArgs e)
    {
        var first = SelectedNodes().FirstOrDefault();
        ClearMulti();
        if (first != null) SelectSingleNode(first);
    }

    private void BulkEdit_Click(object sender, RoutedEventArgs e) => _ = BulkEditAsync(fromTree: false);

    /// <param name="fromTree">true = ツリーで選んだ項目の曲、false = 表で選んだ曲 (選んでいなければ表示中の全曲)。</param>
    /// <param name="drive">検証用: 画面を操作する (Show() で開き、閉じるまで待たない)。</param>
    internal async Task BulkEditAsync(bool fromTree, Func<BulkEditWindow, Task>? drive = null)
    {
        CommitEdit();
        List<TrackRow> rows;
        string what;
        TagField? focus = null;
        List<string>? artistNames = null;
        if (fromTree)
        {
            var nodes = SelectedNodes();
            if (nodes.Count == 0) return;
            rows = _rows.Where(r => nodes.Any(n => n.Filter(r))).ToList();
            var kinds = nodes.Select(n => n.Field).Distinct().ToList();
            focus = kinds.Count == 1 ? kinds[0] : null;
            if (focus == TagField.Artist && nodes.Where(n => !n.IsPlaceholder).Select(n => n.Name).Distinct().ToList() is { Count: > 0 } names) artistNames = names;
            what = nodes.Count == 1 ? $"「{nodes[0].Name}」" : $"{string.Join("・", nodes.Take(3).Select(n => $"「{n.Name}」"))}{(nodes.Count > 3 ? $" ほか (全 {nodes.Count} 項目)" : "")}";
        }
        else
        {
            rows = SelectedRows();
            what = "選択した曲";
            if (rows.Count == 0) { rows = _view.Cast<TrackRow>().ToList(); what = "表示中の曲"; }
        }
        rows = rows.Where(r => r.ReadError == null).ToList();
        if (rows.Count == 0) { MessageBox.Show(this, "対象の曲がありません。", "まとめて編集"); return; }

        var w = new BulkEditWindow(rows, Settings, what, focus, artistNames) { Owner = this };
        var gen = _rowsGen;
        var shown = OpenToolAsync(w);
        if (drive != null) { await drive(w); if (w.IsVisible) w.Close(); } // 検証用: 画面を操作せずに入力して反映
        if (!await shown || !w.Accepted || w.Changes.Count == 0 || RowsReloadedSince(gen)) return;

        var changed = new HashSet<TrackRow>();
        using (_undo.Batch($"まとめて編集 ({w.Changes.Select(c => c.Row).Distinct().Count()} 曲)"))
            foreach (var (row, f, v) in w.Changes) { row.Set(f, v); changed.Add(row); }
        foreach (var g in w.Changes.Where(c => c.Field == TagField.Genre && c.Value != "").Select(c => c.Value).Distinct())
            if (!GenreSuggestions.Contains(g)) GenreSuggestions.Add(g);

        RebuildTree(changed.ToList());
        AfterBulkChange();
        SetStatus($"まとめて編集: {changed.Count} 曲 / {w.Changes.Count} 箇所を変更しました (青いセル)" +
                  (w.After == BulkEditWindow.AfterAction.None ? " — 確認して「保存」してください (Ctrl+Z で取り消せます)" : ""));
        if (w.After == BulkEditWindow.AfterAction.Save) await SaveAsync();
        else if (w.After == BulkEditWindow.AfterAction.SaveAndSort) await SaveAndSortAsync(changed.ToList());
    }
}
