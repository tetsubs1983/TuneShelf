using System.Windows;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>アーティストごとにジャンルをそろえる (国・地域のジャンルへの付け替えも)。</summary>
public partial class MainWindow
{
    private ArtistCountries? _artistCountries;
    private ArtistCountries Countries => _artistCountries ??= new ArtistCountries(AppSettings.ArtistCountriesPath);

    private static List<ArtistGenreSong> GenreSongs(List<TrackRow> rows) =>
        rows.Select(r => new ArtistGenreSong(LibraryTree.ArtistOf(r), r.Album, r.Genre)).ToList();

    /// <summary>ネットに問い合わせずに分かる範囲 (記録済みの国・名前の文字) で、そろえる候補を探す。</summary>
    private List<ArtistGenreGroup> QuickGenreGroups(List<TrackRow> rows)
    {
        Func<string, string?>? countryOf = Settings.GenreRegional ? a => RegionalGenre.CountryFor(a, Countries.Get(a)) : null;
        return ArtistGenres.Find(GenreSongs(rows), GenreTaxonomy.BuildSpellings(_rows.Select(r => r.Genre)), Settings.VariousArtistsName, countryOf);
    }

    private void UnifyGenres_Click(object sender, RoutedEventArgs e) => _ = UnifyArtistGenresAsync(fromTree: false);
    private void TreeUnifyGenres_Click(object sender, RoutedEventArgs e) => _ = UnifyArtistGenresAsync(fromTree: true);

    /// <param name="fromTree">true = ツリーで選んだ項目の曲、false = ライブラリ全体 (読み込んだ全曲)。</param>
    /// <param name="sortAfter">null = 画面の「そろえた後」に従う。false = 保存も仕訳もしない (呼び出し側で続けて仕訳するとき)。</param>
    /// <param name="drive">検証用: 画面を操作する。</param>
    /// <returns>ジャンルを変えた曲。</returns>
    internal async Task<List<TrackRow>> UnifyArtistGenresAsync(bool fromTree, bool? sortAfter = null, Func<GenreUnifyWindow, Task>? drive = null)
    {
        CommitEdit();
        List<TrackRow> rows;
        string what;
        if (fromTree)
        {
            var nodes = SelectedNodes();
            if (nodes.Count == 0) return [];
            rows = _rows.Where(r => nodes.Any(n => n.Filter(r))).ToList();
            what = nodes.Count == 1 ? $"「{nodes[0].Name}」" : $"選んだ {nodes.Count} 項目";
        }
        else { rows = _rows.ToList(); what = "ライブラリ全体"; }
        rows = rows.Where(r => r.ReadError == null).ToList();
        if (rows.Count == 0) { MessageBox.Show(this, "対象の曲がありません。", "ジャンルをそろえる"); return []; }

        var spellings = GenreTaxonomy.BuildSpellings(_rows.Select(r => r.Genre));
        var w = new GenreUnifyWindow(GenreSongs(rows), spellings, Settings, Countries, what) { Owner = this };
        if (sortAfter == false) { w.AfterBox.SelectedIndex = 0; w.AfterBox.Visibility = w.AfterLabel.Visibility = Visibility.Collapsed; }
        var gen = _rowsGen;
        var shown = OpenToolAsync(w);
        if (drive != null) { await drive(w); if (w.IsVisible) w.Close(); }
        if (!await shown || !w.Accepted || w.Changes.Count == 0 || RowsReloadedSince(gen)) return [];

        var changed = new HashSet<TrackRow>();
        using (_undo.Batch($"ジャンルをそろえる ({w.Changes.Count} 曲)"))
            foreach (var (i, g) in w.Changes) { rows[i].Set(TagField.Genre, g); changed.Add(rows[i]); }
        foreach (var g in w.Changes.Select(c => c.Genre).Distinct())
            if (!GenreSuggestions.Contains(g)) GenreSuggestions.Add(g);

        RebuildTree(changed.ToList());
        AfterBulkChange();
        var artists = w.Items.Count(i => i.Include);
        var after = sortAfter == false ? BulkEditWindow.AfterAction.None : w.After;
        SetStatus($"ジャンルをそろえました: {artists} 組 / {changed.Count} 曲 (青いセル)" +
                  (after == BulkEditWindow.AfterAction.None && sortAfter != false ? " — 確認して「保存」してください (Ctrl+Z で取り消せます)" : ""));
        if (after == BulkEditWindow.AfterAction.Save) await SaveAsync();
        // 仕訳はそろえたアーティストの全曲 (ジャンルが変わらなかった曲も同じフォルダへ集める)
        else if (after == BulkEditWindow.AfterAction.SaveAndSort)
            await SaveAndSortAsync(w.Items.Where(i => i.Include).SelectMany(i => i.Group.Songs).Select(i => rows[i]).Distinct().ToList());
        return changed.ToList();
    }
}
