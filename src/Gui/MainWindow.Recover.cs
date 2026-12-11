using System.IO;
using System.Windows;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>タグの復旧 (整理に失敗して同名ファイルが大量にできた・タグが壊れたとき)。</summary>
public partial class MainWindow
{
    private void Recover_Click(object sender, RoutedEventArgs e) => _ = RecoverTagsAsync(confirm: true);

    /// <param name="confirm">false は検証用 (画面を出さずに、調べた結果をそのまま反映する)。</param>
    internal async Task RecoverTagsAsync(bool confirm, string? acoustIdKey = null, Action<List<RecoveryItem>>? inspect = null)
    {
        CommitEdit();
        var rows = SelectedRows();
        if (rows.Count <= 1) rows = _view.Cast<TrackRow>().ToList(); // 1 曲だけの選択はカーソル位置のことが多いので、表示中の全曲を対象に
        rows = rows.Where(r => r.ReadError == null).ToList();
        if (rows.Count == 0) { MessageBox.Show(this, "対象の曲がありません。", "タグの復旧"); return; }

        // ファイルに保存されている状態で調べる
        var items = rows.Select(r => new RecoveryItem { Path = r.File.Path, Current = r.OriginalTags.Clone(), Duration = r.File.Duration }).ToList();
        var byPath = rows.ToDictionary(r => r.File.Path, StringComparer.OrdinalIgnoreCase);

        List<(RecoveryItem Item, byte[]? Art)> apply;
        List<RecoveryItem> moveDup;
        bool sortAfter, renameAfter = false;
        if (confirm)
        {
            var gen = _rowsGen;
            var w = new RecoverWindow(items, Settings) { Owner = this };
            if (!await OpenToolAsync(w) || w.ApplyResult == null || RowsReloadedSince(gen)) return;
            apply = w.ApplyResult; moveDup = w.MoveDuplicates; sortAfter = w.SortAfter; renameAfter = w.RenameAfter;
        }
        else
        {
            await RunBusyAsync("タグの復旧", async (ct, progress) =>
                await TagRecovery.RunAsync(items, new RecoveryOptions { AcoustIdKey = acoustIdKey ?? Settings.AcoustIdKey, Country = Settings.ITunesCountry }, progress, ct));
            inspect?.Invoke(items);
            apply = items.Where(i => i.DuplicateOf == null && i.Proposed != null && i.Confidence >= 60).Select(i => (i, (byte[]?)null)).ToList();
            moveDup = items.Where(i => i.DuplicateOf != null).ToList();
            sortAfter = false;
            renameAfter = Environment.GetCommandLineArgs().Contains("--rename-after"); // 検証用
        }

        // タグを反映 (未保存の変更として青く表示。Ctrl+Z で戻せる)
        var changed = new List<TrackRow>();
        using (_undo.Batch("タグの復旧"))
        {
            foreach (var (it, art) in apply)
            {
                if (!byPath.TryGetValue(it.Path, out var row)) continue;
                var any = false;
                foreach (var f in TrackTags.AllFields)
                    if (row.Get(f) != it.Proposed![f]) { row.Set(f, it.Proposed[f]); any = true; }
                if (any) changed.Add(row);
            }
            foreach (var g in apply.Where(x => x.Art != null).GroupBy(x => x.Item.Release?.ArtworkUrl))
            {
                var artRows = g.Select(x => byPath.GetValueOrDefault(x.Item.Path)).OfType<TrackRow>().ToList();
                if (artRows.Count > 0) ApplyArtwork(artRows, g.First().Art!, "復旧したアートワーク", quiet: true);
            }
        }

        // 重複を「_未整理\重複」へ (整頓の記録に残るので元に戻せる)
        var movedDup = await MoveToDuplicateFolderAsync(moveDup.Select(d => d.Path).ToList(), byPath, "タグの復旧");

        RebuildTree();
        AfterBulkChange();
        SetStatus($"タグの復旧: {changed.Count} 曲のタグを直しました (青いセル)" + (movedDup > 0 ? $"、重複 {movedDup} 曲を「{Organizer.UnsortedFolder}\\重複」へ移しました" : "") +
                  (sortAfter ? "" : " — 確認して「保存」してください (Ctrl+Z で取り消せます)"));
        if (sortAfter && changed.Count > 0) await SaveAndSortAsync(changed);
        else if (renameAfter && changed.Count > 0 && await SaveAsync())
            await RenameRowsAsync(changed, Settings.RenameTemplate ?? Organizer.RenamePresets[0].Template);
    }

    // ================= ファイル名の復旧 (タグから付け直す) =================

    private void Rename_Click(object sender, RoutedEventArgs e) => _ = RenameFromTagsAsync();

    /// <summary>選択した曲 (複数選択していなければ表示中の全曲) のファイル名をタグから付け直す (確認画面つき)。</summary>
    internal async Task RenameFromTagsAsync()
    {
        CommitEdit();
        var rows = SelectedRows();
        if (rows.Count <= 1) rows = _view.Cast<TrackRow>().ToList();
        rows = rows.Where(r => r.ReadError == null).ToList();
        if (rows.Count == 0) { MessageBox.Show(this, "対象の曲がありません。", "ファイル名の復旧"); return; }
        if (rows.Any(r => r.IsDirty))
        {
            var r = MessageBox.Show(this, "ファイル名は保存済みのタグから付けます。未保存の変更を先に保存しますか？", "ファイル名の復旧", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            if (r == MessageBoxResult.Yes && !await SaveAsync()) return;
        }
        var gen = _rowsGen;
        var w = new RenameWindow(rows.Select(x => (x.File.Path, x.OriginalTags.Clone())).ToList(), Settings) { Owner = this };
        if (!await OpenToolAsync(w) || w.Result is not { Count: > 0 } plan || RowsReloadedSince(gen)) return;
        await ExecuteRenameAsync(plan);
    }

    /// <summary>確認画面なしで付け直す (タグの復旧の後など)。</summary>
    internal async Task RenameRowsAsync(List<TrackRow> rows, string template)
    {
        var plan = Organizer.PlanRename(rows.Where(r => r.ReadError == null).Select(r => (r.File.Path, r.OriginalTags.Clone())), template)
            .Where(p => p.Status is PlanStatus.Move or PlanStatus.Renamed).ToList();
        if (plan.Count > 0) await ExecuteRenameAsync(plan);
    }

    private async Task ExecuteRenameAsync(List<PlanItem> plan)
    {
        using var hold = HoldPlayer(); // 再生中の曲の名前も変えられるように、いったん手放す
        var o = new OrganizeOptions { Mode = OrganizeMode.Move, RemoveEmptyFolders = false, MoveCompanionFiles = false, DestinationRoot = Path.GetDirectoryName(plan[0].Source)! };
        var res = await Task.Run(() => Organizer.Execute(plan, o, AppSettings.JournalDir, null, CancellationToken.None));
        var map = plan.Where(p => p.Done).ToDictionary(p => p.Source, p => p.Target, StringComparer.OrdinalIgnoreCase);
        foreach (var row in _rows) if (map.TryGetValue(row.File.Path, out var np)) row.Moved(np);
        if (res.JournalPath != null) { Settings.LastJournal = res.JournalPath; Settings.Save(); }
        _ = Task.Run(() => LibraryCache.Save(AppSettings.CachePath));
        RebuildTree();
        SetStatus($"ファイル名を付け直しました: {res.Done} 曲" + (res.Failed > 0 ? $"、失敗 {res.Failed}" : "") + " — 「整頓」→「前回の整頓を元に戻す」で元の名前に戻せます");
        if (res.Failed > 0) MessageBox.Show(this, string.Join("\n", res.Errors.Take(20)), "ファイル名の復旧 — 変更できなかったファイル", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
