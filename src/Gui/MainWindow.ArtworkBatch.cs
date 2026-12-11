using System.Windows;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>アートワークをアルバムごとにまとめて探す (アートワークのないアルバムを一覧にして、ネットの候補を設定)。</summary>
public partial class MainWindow
{
    private void FindMissingArtwork_Click(object sender, RoutedEventArgs e) => _ = FindMissingArtworkAsync(fromTree: false);
    private void TreeFindMissingArtwork_Click(object sender, RoutedEventArgs e) => _ = FindMissingArtworkAsync(fromTree: true);

    /// <param name="fromTree">true = ツリーで選んだ項目の曲、false = ライブラリ全体 (読み込んだ全曲)。</param>
    /// <param name="drive">検証用: 画面を操作する。</param>
    /// <param name="onlyShown">true = 表の表示中の曲 (検索・ツリーで絞り込んだ曲)。</param>
    internal async Task FindMissingArtworkAsync(bool fromTree, Func<ArtworkBatchWindow, Task>? drive = null, bool onlyShown = false)
    {
        CommitEdit();
        List<TrackRow> rows;
        string what;
        if (onlyShown)
        {
            var keys = _view.Cast<TrackRow>().Select(AlbumKey).ToHashSet();
            rows = _rows.Where(r => keys.Contains(AlbumKey(r))).ToList(); // アルバムは全曲で判断する
            what = rows.Count == _rows.Count ? "ライブラリ全体" : "表示中のアルバム";
        }
        else if (fromTree)
        {
            var nodes = SelectedNodes();
            if (nodes.Count == 0) return;
            rows = _rows.Where(r => nodes.Any(n => n.Filter(r))).ToList();
            what = nodes.Count == 1 ? $"「{nodes[0].Name}」" : $"選んだ {nodes.Count} 項目";
        }
        else { rows = _rows.ToList(); what = "ライブラリ全体"; }
        rows = rows.Where(r => r.ReadError == null).ToList();
        if (rows.Count == 0) { MessageBox.Show(this, "対象の曲がありません。", "アートワークをまとめて探す"); return; }

        var albums = rows.GroupBy(AlbumKey).Select(g =>
        {
            var list = g.OrderBy(RowIndex).ToList();
            var r0 = list[0];
            return new ArtworkBatchWindow.Entry
            {
                Album = r0.Album,
                Artist = r0.AlbumArtist != "" ? r0.AlbumArtist : TagTools.MainArtist(LibraryTree.ArtistOf(r0)),
                Rows = list,
            };
        }).ToList();
        var w = new ArtworkBatchWindow(albums, Settings, what) { Owner = this };
        var gen = _rowsGen;
        var shown = OpenToolAsync(w);
        if (drive != null) { await drive(w); if (w.IsVisible) w.Close(); }
        var ok = await shown;
        Settings.Save();
        if (!ok || w.Result.Count == 0 || RowsReloadedSince(gen)) return;

        var songs = 0;
        using (_undo.Batch("アートワークをまとめて設定"))
            foreach (var (albumRows, img) in w.Result) { ApplyArtwork(albumRows, img, "アートワーク (ネット)", quiet: true); songs += albumRows.Count; }
        SetStatus($"{w.Result.Count} 枚のアルバム ({songs} 曲) にアートワークを設定しました" + (w.SaveAfter ? "" : " — 保存で書き込まれます"));
        RebuildTree();
        AfterBulkChange();
        if (w.SaveAfter) await SaveAsync();
    }
}
