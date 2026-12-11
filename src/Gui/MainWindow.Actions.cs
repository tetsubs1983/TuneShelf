using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using TuneShelf.Core;
using TuneShelf.Core.Online;

namespace TuneShelf.Gui;

public partial class MainWindow
{
    // ================= 対象の決め方 =================

    /// <summary>アルバムのまとまりを表すキー (アルバム名 + アルバムアーティスト。無ければフォルダ)。
    /// アルバムアーティストが無いときは「ft. 〇〇」を除いたアーティストで判断する (feat. 付きの曲だけ別アルバム扱いにならないように)。</summary>
    internal static string AlbumKey(TrackRow r) =>
        TextUtil.Key(r.Album) + "|" + (r.AlbumArtist != "" ? TextUtil.Key(TagTools.MainArtist(r.AlbumArtist))
            : r.Album != "" ? TextUtil.Key(TagTools.MainArtist(LibraryTree.ArtistOf(r))) : r.Folder.ToLowerInvariant());

    /// <summary>
    /// 選択がアルバムの一部だけなら「アルバム全体にしますか？」と聞いて広げる。
    /// 何も選んでいなければ null。
    /// </summary>
    private List<TrackRow>? TargetRowsForAlbum(string action)
    {
        var sel = SelectedRows();
        if (sel.Count == 0) { MessageBox.Show(this, "対象の曲 (セル) を選択してください。", "TuneShelf"); return null; }
        var keys = sel.Select(AlbumKey).Distinct().ToList();
        var album = _rows.Where(r => keys.Contains(AlbumKey(r))).ToList();
        if (album.Count > sel.Count)
        {
            var res = MessageBox.Show(this, $"選択中の {sel.Count} 曲は、アルバム全体 ({album.Count} 曲) の一部です。\n\nアルバムの全曲に{action}しますか？\n「いいえ」= 選択した曲だけ",
                "TuneShelf", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (res == MessageBoxResult.Cancel) return null;
            if (res == MessageBoxResult.Yes) return album.OrderBy(RowIndex).ToList();
        }
        return sel;
    }

    // ================= アートワーク =================

    /// <summary>画像を (設定に応じて最適化して) 選択曲に設定。</summary>
    internal void ApplyArtwork(List<TrackRow> rows, byte[] image, string label, bool quiet = false)
    {
        byte[] data = image;
        var info = Artwork.Inspect(image);
        if (!info.Decodable) { if (!quiet) MessageBox.Show(this, "画像として読み込めませんでした。", "TuneShelf", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        if (Settings.AutoOptimizeArtwork || (!info.IsJpeg && !info.IsPng))
        {
            try { data = Artwork.OptimizeForIPhone(image, Settings.ArtworkPolicy); }
            catch (Exception ex) { if (!quiet) MessageBox.Show(this, "画像の変換に失敗しました: " + ex.Message, "TuneShelf"); return; }
        }
        using (_undo.Batch(label))
            foreach (var r in rows) r.SetArtwork(new ArtworkChange(data));
        SetStatus($"{rows.Count} 曲にアートワークを設定しました ({Artwork.Inspect(data).Summary}) — 保存で書き込まれます");
        AfterBulkChange();
    }

    private void ArtFromFile_Click(object sender, RoutedEventArgs e)
    {
        var rows = TargetRowsForAlbum("アートワークを設定");
        if (rows == null) return;
        var dlg = new OpenFileDialog { Title = "アートワークにする画像", Filter = "画像|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.tif;*.tiff|すべて|*.*", InitialDirectory = rows[0].Folder };
        if (dlg.ShowDialog(this) == true) ApplyArtwork(rows, File.ReadAllBytes(dlg.FileName), "アートワーク設定");
    }

    private void ArtPaste_Click(object sender, RoutedEventArgs e)
    {
        var rows = TargetRowsForAlbum("アートワークを設定");
        if (rows == null) return;
        byte[]? data = null;
        if (Clipboard.ContainsFileDropList())
        {
            var f = Clipboard.GetFileDropList().Cast<string>().FirstOrDefault(IsImageFile);
            if (f != null) data = File.ReadAllBytes(f);
        }
        if (data == null && Clipboard.ContainsImage() && Clipboard.GetImage() is { } img)
        {
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(img));
            using var ms = new MemoryStream(); enc.Save(ms); data = ms.ToArray();
        }
        if (data == null) { MessageBox.Show(this, "クリップボードに画像がありません。", "TuneShelf"); return; }
        ApplyArtwork(rows, data, "アートワーク貼り付け");
    }

    private static bool IsImageFile(string f) =>
        new[] { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff" }.Contains(Path.GetExtension(f).ToLowerInvariant());

    private void ArtCard_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] f && f.Any(IsImageFile) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void ArtCard_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.FirstOrDefault(IsImageFile) is not { } f) return;
        e.Handled = true;
        var rows = TargetRowsForAlbum("アートワークを設定");
        if (rows != null) ApplyArtwork(rows, File.ReadAllBytes(f), "アートワーク設定");
    }

    private void ArtOptimize_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) rows = _view.Cast<TrackRow>().ToList();
        var targets = rows.Where(r => r.CurrentArtwork is { Decodable: true } a && Artwork.IPhoneIssues(a, r.CurrentPictureCount, Settings.ArtworkPolicy).Count > 0).ToList();
        if (targets.Count == 0) { SetStatus("最適化が必要なアートワークはありません"); return; }
        var cache = new Dictionary<string, byte[]>();
        var failed = 0;
        using (_undo.Batch("アートワーク最適化"))
            foreach (var r in targets)
            {
                var a = r.CurrentArtwork!;
                try
                {
                    if (!cache.TryGetValue(a.Hash, out var data)) cache[a.Hash] = data = Artwork.OptimizeForIPhone(a.Data, Settings.ArtworkPolicy);
                    r.SetArtwork(new ArtworkChange(data));
                }
                catch { failed++; }
            }
        SetStatus($"{targets.Count - failed} 曲のアートワークを iPhone 向けに最適化しました" + (failed > 0 ? $" (失敗 {failed})" : "") + " — 保存で書き込まれます");
        AfterBulkChange();
    }

    private void ArtRemove_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows().Where(r => r.CurrentArtwork != null).ToList();
        if (rows.Count == 0) return;
        using (_undo.Batch("アートワーク削除"))
            foreach (var r in rows) r.SetArtwork(ArtworkChange.Remove);
        SetStatus($"{rows.Count} 曲のアートワークを削除しました — 保存で書き込まれます");
        AfterBulkChange();
    }

    private void ArtExport_Click(object sender, RoutedEventArgs e)
    {
        var r = SelectedRows().FirstOrDefault(x => x.CurrentArtwork != null);
        if (r == null) return;
        var a = r.CurrentArtwork!;
        var dlg = new SaveFileDialog
        {
            Title = "アートワークを保存", InitialDirectory = r.Folder, FileName = "folder" + (a.IsPng ? ".png" : ".jpg"),
            Filter = a.IsPng ? "PNG|*.png" : "JPEG|*.jpg",
        };
        if (dlg.ShowDialog(this) == true) { File.WriteAllBytes(dlg.FileName, a.Data); SetStatus("保存しました: " + dlg.FileName); }
    }

    private async void ArtworkSearch_Click(object sender, RoutedEventArgs e)
    {
        // 何も選んでいなければ、表示中の曲のアルバムをまとめて探す
        if (SelectedRows().Count == 0)
        {
            if (_view.IsEmpty) return;
            await FindMissingArtworkAsync(fromTree: false, onlyShown: true);
            return;
        }
        var rows = TargetRowsForAlbum("アートワークを設定");
        if (rows == null) return;
        var r0 = rows[0];
        var gen = _rowsGen;
        var w = new ArtworkSearchWindow(LibraryTree.ArtistOf(r0), r0.Album, Settings) { Owner = this };
        if (await OpenToolAsync(w) && w.Result != null && !RowsReloadedSince(gen)) ApplyArtwork(rows, w.Result, "アートワーク (ネット)");
    }

    // ================= DB から取得 =================

    private void Lookup_Click(object sender, RoutedEventArgs e)
    {
        CommitEdit();
        var sel = SelectedRows();
        if (_rows.Count == 0) return;
        if (sel.Count == 0)
        {
            // 何も選んでいなければ、表示中の全曲をアルバムごとに一括取得
            BatchLookup(_view.Cast<TrackRow>().ToList());
            return;
        }
        if (sel.Select(AlbumKey).Distinct().Count() > 1)
        {
            var r = MessageBox.Show(this, $"選択中の {sel.Count} 曲は {sel.Select(AlbumKey).Distinct().Count()} 枚のアルバムにまたがっています。\n\n" +
                "「はい」= アルバムごとに一括取得 (おすすめ)\n「いいえ」= 1 枚のアルバムとして検索", "DB から取得", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            if (r == MessageBoxResult.Yes) { BatchLookup(sel); return; }
            ApplyLookup(new LookupWindow(sel, Settings) { Owner = this, OfferOrganize = true }, sel);
            return;
        }
        var rows = TargetRowsForAlbum("DB の情報を反映");
        if (rows == null) return;
        ApplyLookup(new LookupWindow(rows, Settings) { Owner = this, OfferOrganize = true }, rows);
    }

    /// <summary>アルバムごとに分けて一括取得。選択がアルバムの一部だけでもアルバム全体を対象にする。</summary>
    private async void BatchLookup(List<TrackRow> rows) => await BatchLookupAsync(rows);

    /// <param name="automate">動作確認用: 画面が開いたら呼ばれる (検索開始・反映ボタンを押すなど)。</param>
    internal async Task BatchLookupAsync(List<TrackRow> rows, Action<BatchLookupWindow>? automate = null)
    {
        var keys = rows.Where(r => r.ReadError == null).Select(AlbumKey).ToHashSet();
        var groups = _rows.Where(r => r.ReadError == null && keys.Contains(AlbumKey(r))).GroupBy(AlbumKey).ToList();
        if (groups.Count == 0) return;
        var gen = _rowsGen;
        var w = new BatchLookupWindow(groups, Settings) { Owner = this };
        if (automate != null) w.Loaded += (_, _) => automate(w);
        if (!await OpenToolAsync(w) || w.Result == null || RowsReloadedSince(gen)) { Settings.Save(); return; }
        Settings.Save();
        var changed = 0;
        using (_undo.Batch("DB から一括取得"))
        {
            foreach (var (row, tags) in w.Result)
                foreach (var f in TrackTags.AllFields)
                    if (row.Get(f) != tags[f]) { row.Set(f, tags[f]); changed++; }
            foreach (var (albumRows, img) in w.ArtworkResult) ApplyArtwork(albumRows, img, "DB のアートワーク", quiet: true);
        }
        foreach (var g in w.Result.Select(x => x.Tags[TagField.Genre]).Where(g => g != "" && !GenreSuggestions.Contains(g)).Distinct()) GenreSuggestions.Add(g);
        RebuildTree();
        SetStatus($"一括取得: {w.Result.Select(x => AlbumKey(x.Row)).Distinct().Count()} 枚 {w.Result.Count} 曲 / {changed} 箇所を変更、アートワーク {w.ArtworkResult.Count} 枚 (青いセルが変更箇所) — 確認して「保存」してください");
        AfterBulkChange();
        if (Settings.OrganizeAfterLookup)
        {
            // DB で見つからなかったアルバム・単独の曲も (タグがあれば) 一緒に仕訳する
            var sortRows = Settings.SortUnmatchedAfterLookup ? groups.SelectMany(g => g).ToList() : w.Result.Select(x => x.Row).Distinct().ToList();
            await SaveAndSortAsync(sortRows);
        }
    }

    /// <summary>
    /// DB から取得した後の仕上げ: 保存して、読み込んだフォルダの中で「ジャンル\アーティスト\アルバム\01 曲名」に仕訳する。
    /// アーティストのフォルダは「ft. 〇〇」以降を除いたメインのアーティスト。整頓の記録に残るので元に戻せる。
    /// </summary>
    /// <summary>
    /// 仕訳の前に、ジャンルの親子関係のデータ (Wikidata) が古ければネットから取り直す (数秒)。
    /// ネットに繋がらなければ、手元のデータ (無ければアプリ同梱のデータ) で判定する。
    /// </summary>
    internal async Task EnsureGenreDataAsync(bool force = false)
    {
        if (!force && (!Settings.GenreFromWeb || !GenreWeb.IsStale)) return;
        string? error = null;
        await RunBusyAsync("ジャンルの親子関係をネット (Wikidata) から取得中", async (ct, progress) =>
        {
            try { await GenreWeb.UpdateAsync(new Progress<string>(s => progress.Report((0, 0, s))), ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { error = ex.Message; }
        });
        if (error != null) SetStatus("ジャンルの情報をネットから取得できませんでした (手元のデータで判定します): " + error);
        RebuildTree();
    }

    /// <param name="tidyRoot">
    /// ライブラリ全体の仕訳: 親ジャンルのフォルダに収まらないもの (タグの無い曲・読めない曲・画像だけ残ったフォルダ) を「_未整理」へまとめ、空フォルダを消す。
    /// </param>
    /// <summary>タグが無い (アーティスト・アルバムアーティスト・アルバムがすべて空) か、読めない曲のファイル (ファイルに保存されている状態で判断)。</summary>
    internal HashSet<string> UntaggedAudioPaths() =>
        _rows.Where(r => r.ReadError != null ||
                         (r.OriginalTags[TagField.Artist] == "" && r.OriginalTags[TagField.AlbumArtist] == "" && r.OriginalTags[TagField.Album] == ""))
             .Select(r => r.File.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal async Task SaveAndSortAsync(List<TrackRow> rows, bool tidyRoot = false)
    {
        rows = rows.Where(r => r.ReadError == null).ToList();
        if (rows.Count == 0) return;
        if (_rows.Any(r => r.IsDirty)) await SaveAsync();
        await EnsureGenreDataAsync();

        // 保存できた曲 (未保存の変更が残っていない曲) を、それぞれが入っている登録フォルダ (ライブラリ) の中で仕訳する
        string? RootOf(TrackRow r) => Settings.LibraryRootOf(r.File.Path) ?? (_root != null && AppSettings.IsUnder(r.File.Path, _root) ? _root : null);
        var groups = rows.Where(r => !r.IsDirty && RootOf(r) != null).GroupBy(r => RootOf(r)!, StringComparer.OrdinalIgnoreCase).ToList();
        var outside = rows.Count - groups.Sum(g => g.Count());
        if (groups.Count == 0)
        {
            MessageBox.Show(this, "仕訳先 (登録したフォルダ) が分からないため、フォルダの仕訳は行いませんでした。「整頓」から実行してください。", "仕訳");
            return;
        }

        using var hold = HoldPlayer(); // 再生中の曲を移すことがあるので、いったん手放す (終わったら新しい場所から続きを再生)
        var plans = new List<PlanItem>();
        var unsorted = new List<PlanItem>();
        var failed = 0; var errors = new List<string>(); string? journal = null; var removedDirs = 0;
        var spellings = GenreTaxonomy.BuildSpellings(_rows.Select(r => r.Genre));
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var untagged = tidyRoot ? UntaggedAudioPaths() : [];
        await RunBusyAsync("フォルダを仕訳中", async (ct, progress) =>
        {
            foreach (var g in groups)
            {
                var o = new OrganizeOptions
                {
                    DestinationRoot = g.Key,
                    Template = OrganizeTemplates.GenreTree, // 親ジャンル\サブジャンル\アーティスト\アルバム
                    Mode = OrganizeMode.Move,
                    MoveCompanionFiles = Settings.OrganizeCompanions,
                    RemoveEmptyFolders = Settings.OrganizeRemoveEmpty,
                    VariousArtistsName = Settings.VariousArtistsName,
                    SourceRoot = g.Key,
                    FolderMainArtist = true,
                    GenreSpellings = spellings, // ライブラリ全体で表記ゆれをそろえる (Hip Hop と Hip-Hop を同じフォルダに)
                };
                var input = g.Select(r => (r.File.Path, r.Tags.Clone())).ToList();
                var prog = new Progress<(int Done, int Total, string Current)>(x => progress.Report((x.Done, x.Total, $"仕訳中 {x.Done} / {x.Total}  {Path.GetFileName(x.Current)}")));
                try
                {
                    progress.Report((0, 0, $"移動先を計算中 ({input.Count} 曲)"));
                    var (plan, res) = await Task.Run(() =>
                    {
                        var p = Organizer.Plan(input, o);
                        return (p, Organizer.Execute(p, o, AppSettings.JournalDir, prog, ct));
                    });
                    plans.AddRange(plan); failed += res.Failed; errors.AddRange(res.Errors);
                    foreach (var p in plan.Where(p => p.Done && !p.IsCompanion)) moved[p.Source] = p.Target;
                    var j = res.JournalPath;
                    if (tidyRoot && !ct.IsCancellationRequested)
                    {
                        // 親ジャンルに分けられないもの (タグの無い曲・音源以外だけが残ったフォルダ) を「_未整理\Mp3」「_未整理\Zip」… へ種類別に、空フォルダは削除
                        progress.Report((0, 0, "親ジャンルに分けられないファイルを「" + Organizer.UnsortedFolder + "」へ種類別にまとめています"));
                        var (up, ures, removed) = await Task.Run(() =>
                        {
                            var p = Organizer.PlanGatherByType(g.Key, untagged).Items;
                            var r = Organizer.Execute(p, o, AppSettings.JournalDir, prog, ct);
                            return (p, r, Organizer.RemoveEmptyFolders(g.Key));
                        });
                        unsorted.AddRange(up); failed += ures.Failed; errors.AddRange(ures.Errors); removedDirs += removed;
                        foreach (var p in up.Where(p => p.Done && TagIO.IsAudio(p.Source))) moved[p.Source] = p.Target;
                        j = Organizer.CombineJournals(j, ures.JournalPath);
                    }
                    journal = j ?? journal;
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { failed += g.Count(); errors.Add($"{g.Key}: {ex.Message}"); }
            }
        });
        foreach (var row in _rows) if (moved.TryGetValue(row.File.Path, out var np)) row.Moved(np);
        if (journal != null) Settings.LastJournal = journal;
        Settings.Save();
        _ = Task.Run(() => LibraryCache.Save(AppSettings.CachePath));
        RebuildTree();
        var movedCount = plans.Count(p => p.Done && !p.IsCompanion);
        var same = plans.Count(p => p.Status == PlanStatus.Unchanged);
        var skipped = plans.Count(p => p.Status is PlanStatus.Conflict && !p.IsCompanion) + outside;
        var unsortedDone = unsorted.Count(p => p.Done);
        var leftovers = tidyRoot ? new List<string>() : Organizer.LeftoverFolders(plans.Where(p => p.Done).Select(p => Path.GetDirectoryName(p.Source)!));
        SetStatus($"保存して仕訳しました: {movedCount} 曲を移動 (親ジャンル\\サブジャンル\\アーティスト\\アルバム)" + (same > 0 ? $"、{same} 曲はそのまま" : "") +
                  (skipped > 0 && !tidyRoot ? $"、{skipped} 曲はタグが無いため対象外" : "") + (failed > 0 ? $"、失敗 {failed}" : "") +
                  (unsortedDone > 0 ? $"、タグの無い曲・音源以外のファイル {unsortedDone} 件を「{Organizer.UnsortedFolder}」へ種類別 (Mp3・Zip・Jpg …) に" : "") +
                  (removedDirs > 0 ? $"、空のフォルダ {removedDirs} 件を削除" : "") +
                  (leftovers.Count > 0 ? $"、音源の無くなったフォルダ {leftovers.Count} 件は画像などが残っているため残しました (「ライブラリ」→「ライブラリ全体を仕訳」でまとめられます)" : "") +
                  " — 「整頓」→「前回の整頓を元に戻す」で取り消せます");
        if (failed > 0) MessageBox.Show(this, string.Join("\n", errors.Take(20)), "仕訳 — 移動できなかったファイル", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void ApplyLookup(LookupWindow w, List<TrackRow> rows)
    {
        var gen = _rowsGen;
        if (!await OpenToolAsync(w) || w.Result == null || RowsReloadedSince(gen)) return;
        using (_undo.Batch("DB から取得"))
        {
            foreach (var (row, tags) in w.Result)
                foreach (var f in TrackTags.AllFields)
                    if (row.Get(f) != tags[f]) row.Set(f, tags[f]);
            if (w.ArtworkResult != null) ApplyArtwork(rows, w.ArtworkResult, "DB のアートワーク");
        }
        foreach (var g in w.Result.Select(x => x.Tags[TagField.Genre]).Where(g => g != "" && !GenreSuggestions.Contains(g)).Distinct()) GenreSuggestions.Add(g);
        RebuildTree();
        SetStatus($"{w.Result.Count} 曲に DB の情報を反映しました (青いセルが変更箇所) — 確認して「保存」してください");
        AfterBulkChange();
        Settings.Save();
        if (w.OrganizeChecked) await SaveAndSortAsync(w.Result.Select(x => x.Row).ToList());
    }

    // ================= 自動補完 =================

    private void AutoFix_Click(object sender, RoutedEventArgs e)
    {
        CommitEdit();
        var rows = SelectedRows();
        if (rows.Count == 0)
        {
            if (MessageBox.Show(this, $"表示中の全 {_view.Count} 曲を自動補完しますか？", "自動補完", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            rows = _view.Cast<TrackRow>().ToList();
        }
        else
        {
            var keys = rows.Select(AlbumKey).ToHashSet();
            rows = _rows.Where(r => keys.Contains(AlbumKey(r))).ToList(); // アルバム全体で判断する
        }
        rows = rows.Where(r => r.ReadError == null).ToList();

        int tagChanges = 0, artSet = 0, artOpt = 0, albums = 0;
        using (_undo.Batch("自動補完"))
        {
            foreach (var g in rows.GroupBy(AlbumKey))
            {
                albums++;
                var list = g.OrderBy(r => r.DiscNo).ThenBy(r => r.TrackNo).ThenBy(r => r.FileName, Core.Online.NaturalComparer.Instance).ToList();
                if (list[0].Album != "")
                {
                    var fixedTags = TagTools.FixAlbum(list.Select(r => (r.Tags, Path.GetFileNameWithoutExtension(r.FileName))).ToList(), Settings.VariousArtistsName);
                    for (var i = 0; i < list.Count; i++)
                        foreach (var f in TrackTags.AllFields)
                            if (list[i].Get(f) != fixedTags[i][f]) { list[i].Set(f, fixedTags[i][f]); tagChanges++; }
                }

                // アートワーク: アルバム内で多数派の画像を、画像のない曲にも
                var withArt = list.Where(r => r.CurrentArtwork is { Decodable: true }).ToList();
                byte[]? albumArt = withArt.GroupBy(r => r.CurrentArtwork!.Hash).OrderByDescending(x => x.Count()).FirstOrDefault()?.First().CurrentArtwork!.Data;
                if (albumArt == null && Settings.UseFolderImage) albumArt = FindFolderImage(list.Select(r => r.Folder).Distinct());
                if (albumArt == null) continue;
                var info = Artwork.Inspect(albumArt);
                byte[] best = albumArt;
                if (Artwork.IPhoneIssues(info, 1, Settings.ArtworkPolicy).Count > 0 || !info.IsJpeg)
                {
                    try { best = Artwork.OptimizeForIPhone(albumArt, Settings.ArtworkPolicy); } catch { }
                }
                var bestHash = Artwork.Inspect(best).Hash;
                foreach (var r in list)
                {
                    var cur = r.CurrentArtwork;
                    if (cur?.Hash == bestHash && r.CurrentPictureCount <= 1) continue;
                    if (cur == null) artSet++;
                    else if (cur.Hash == info.Hash || Artwork.IPhoneIssues(cur, r.CurrentPictureCount, Settings.ArtworkPolicy).Count > 0) artOpt++;
                    else continue; // 曲ごとに別の画像を意図的に入れている場合は触らない
                    r.SetArtwork(new ArtworkChange(best));
                }
            }
        }
        RebuildTree();
        SetStatus($"自動補完: アルバム {albums} 枚 / タグ {tagChanges} 箇所 / アートワーク追加 {artSet} 曲・最適化 {artOpt} 曲 — 確認して「保存」してください");
        AfterBulkChange();
    }

    /// <summary>フォルダ内の cover.jpg / folder.jpg / front.jpg など、アルバム画像らしいファイル。</summary>
    private static byte[]? FindFolderImage(IEnumerable<string> folders)
    {
        string[] names = ["cover", "folder", "front", "albumart", "album", "jacket", "artwork"];
        foreach (var dir in folders)
        {
            string[] imgs;
            try { imgs = Directory.GetFiles(dir).Where(IsImageFile).ToArray(); } catch { continue; }
            var pick = imgs.FirstOrDefault(f => names.Contains(Path.GetFileNameWithoutExtension(f).ToLowerInvariant()))
                ?? imgs.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).StartsWith("AlbumArt_", StringComparison.OrdinalIgnoreCase) && f.Contains("Large"))
                ?? (imgs.Length == 1 ? imgs[0] : null);
            if (pick != null) try { return File.ReadAllBytes(pick); } catch { }
        }
        return null;
    }

    // ================= ファイル名から / 表記の整形 =================

    private async void FromFileName_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        var gen = _rowsGen;
        var w = new FileNameWindow(rows) { Owner = this };
        if (!await OpenToolAsync(w) || w.Result == null || RowsReloadedSince(gen)) return;
        using (_undo.Batch("ファイル名からタグ"))
            foreach (var (row, values) in w.Result)
                foreach (var (f, v) in values) row.Set(f, v);
        SetStatus($"{w.Result.Count} 曲にファイル名からタグを設定しました");
        AfterBulkChange();
    }

    private void Tidy_Click(object sender, RoutedEventArgs e)
    {
        var cells = SelectedCellList().Where(c => FieldOf(c.Col) is { } f && !TrackTags.IsNumeric(f) && f != TagField.Compilation).ToList();
        if (cells.Count == 0) cells = SelectedRows().SelectMany(r => TrackGrid.Columns.Where(c => FieldOf(c) is { } f && !TrackTags.IsNumeric(f) && f != TagField.Compilation).Select(c => (r, c))).ToList();
        var n = 0;
        Dictionary<string, string>? spellings = null;
        using (_undo.Batch("表記の整形"))
            foreach (var (row, col) in cells)
            {
                var f = FieldOf(col)!.Value;
                var v = TextUtil.Tidy(row.Get(f));
                // ジャンルは英語表記にし、表記ゆれ (Hip Hop / Hip-Hop など) もそろえる。複数入っていれば最初の 1 つ
                if (f == TagField.Genre && v != "") v = GenreTaxonomy.Canonical(GenreNames.ToEnglish(v), spellings ??= GenreTaxonomy.BuildSpellings(_rows.Select(r => r.Genre)));
                if (v != row.Get(f)) { row.Set(f, v); n++; }
            }
        SetStatus($"{n} セルの表記を整えました");
        AfterBulkChange();
    }

    // ================= 整頓 =================

    private async void Organize_Click(object sender, RoutedEventArgs e) => await OrganizeAsync();

    /// <param name="drive">検証用: 開いたウィンドウを操作する。</param>
    internal async Task OrganizeAsync(Func<OrganizeWindow, Task>? drive = null)
    {
        CommitEdit();
        if (_rows.Count == 0 && Settings.LastJournal == null) { MessageBox.Show(this, "先に音源フォルダを開いてください。", "TuneShelf"); return; }
        if (_rows.Any(r => r.IsDirty))
        {
            var r = MessageBox.Show(this, "整頓は保存済みのタグを元に行います。未保存の変更を先に保存しますか？", "整頓", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            if (r == MessageBoxResult.Yes && !await SaveAsync()) return;
        }
        var sel = SelectedRows();
        await EnsureGenreDataAsync(); // 親ジャンルの判定に使うネットの情報が古ければ取り直す
        var w = new OrganizeWindow(_rows.Where(r => r.ReadError == null).ToList(), sel.Where(r => r.ReadError == null).ToList(), _root, Settings)
        {
            Owner = this,
            // 再生中の曲を移すときだけ、移しているあいだファイルを手放す (終わったら新しい場所から続きを再生)
            HoldPlayer = paths => HoldPlayer(_playing != null && paths.Contains(_playing.File.Path)),
        };
        // 移動・元に戻すたびに、すぐ一覧の場所を更新する (ウィンドウを開いたままメイン画面を使えるので)
        w.FilesMoved += map =>
        {
            foreach (var row in _rows) if (map.TryGetValue(row.File.Path, out var np)) row.Moved(np);
            if (w.NewRoot != null)
            {
                _root = w.NewRoot; Title = $"{AppTitle} — {_root}";
                // 登録フォルダの外へ整頓した場合は、次回も表示されるように整頓先を登録
                if (Settings.LibraryRootOf(Path.Combine(w.NewRoot, "x")) == null && Settings.AddLibraryFolder(w.NewRoot)) { Settings.Save(); UpdateLibraryText(); }
            }
            _ = Task.Run(() => LibraryCache.Save(AppSettings.CachePath));
            RebuildTree();
            SetStatus($"{map.Count} 曲の場所を更新しました");
        };
        var shown = OpenToolAsync(w);
        if (drive != null) { await drive(w); if (w.IsVisible) w.Close(); }
        await shown;
        Settings.Save();
    }

    // ================= その他 =================

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        var r = SelectedRows().FirstOrDefault();
        if (r != null) Process.Start("explorer.exe", $"/select,\"{r.File.Path}\"");
    }

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows().Where(r => r.IsDirty).ToList();
        using (_undo.Batch("変更の取り消し"))
            foreach (var r in rows) r.Revert();
        SetStatus($"{rows.Count} 曲の未保存の変更を取り消しました");
        AfterBulkChange();
    }

    private void RemoveRows_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        if (rows.Any(r => r.IsDirty) && MessageBox.Show(this, "未保存の変更がある曲が含まれています。一覧から外しますか？ (変更は失われます)", "TuneShelf", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        foreach (var r in rows) _rows.Remove(r);
        _undo.Clear();
        RebuildTree();
        SetStatus($"{rows.Count} 曲を一覧から外しました (ファイルは削除していません)");
    }
}
