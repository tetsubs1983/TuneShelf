using System.IO;
using System.Windows;
using TuneShelf.Core;

namespace TuneShelf.Gui;

/// <summary>重複を探す (音声データが同じファイル・曲名とアーティストと長さが同じ曲)。</summary>
public partial class MainWindow
{
    private void FindDuplicates_Click(object sender, RoutedEventArgs e) => _ = FindDuplicatesAsync(fromTree: false);
    private void TreeFindDuplicates_Click(object sender, RoutedEventArgs e) => _ = FindDuplicatesAsync(fromTree: true);

    private static bool IsLossless(TrackFile f) =>
        System.Text.RegularExpressions.Regex.IsMatch(f.Format + " " + f.Codec, @"flac|alac|apple lossless|wav|pcm|aiff|ape|monkey|wavpack|\bwv\b|lossless|tta|dsd|dsf",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static DupSong ToDupSong(TrackRow r) => new(r.File.Path, r.Title, r.Artist != "" ? r.Artist : r.AlbumArtist, r.Album, r.File.Duration,
        r.File.Bitrate, r.File.Format, IsLossless(r.File), TrackTags.AllFields.Count(f => r.Get(f) != ""));

    /// <param name="fromTree">true = ツリーで選んだ項目の曲、false = ライブラリ全体 (読み込んだ全曲)。</param>
    /// <param name="drive">検証用: 画面を操作する。</param>
    internal async Task FindDuplicatesAsync(bool fromTree, Func<DuplicateWindow, Task>? drive = null)
    {
        CommitEdit();
        List<TrackRow> rows;
        string what;
        if (fromTree)
        {
            var nodes = SelectedNodes();
            if (nodes.Count == 0) return;
            rows = _rows.Where(r => nodes.Any(n => n.Filter(r))).ToList();
            what = nodes.Count == 1 ? $"「{nodes[0].Name}」" : $"選んだ {nodes.Count} 項目";
        }
        else { rows = _rows.ToList(); what = "ライブラリ全体"; }
        rows = rows.Where(r => r.ReadError == null).ToList();
        if (rows.Count < 2) { MessageBox.Show(this, "対象の曲が 2 曲以上ありません。", "重複を探す"); return; }

        var w = new DuplicateWindow(rows.Select(ToDupSong).ToList(), Settings, what) { Owner = this };
        var gen = _rowsGen;
        var shown = OpenToolAsync(w);
        if (drive != null) { await drive(w); if (w.IsVisible) w.Close(); }
        if (!await shown || !w.Accepted || w.Selected.Count == 0 || RowsReloadedSince(gen)) return;

        var byPath = rows.ToDictionary(r => r.File.Path, StringComparer.OrdinalIgnoreCase);
        if (w.ToRecycleBin)
        {
            var errors = new List<string>();
            var gone = new List<TrackRow>();
            foreach (var p in w.Selected)
            {
                if (!byPath.TryGetValue(p, out var row)) continue;
                if (row == _playing) { _audio.Close(); _playing = null; UpdatePlayerUi(); }
                if (RecycleBin.Send(p, out var err)) gone.Add(row);
                else errors.Add($"{Path.GetFileName(p)}: {err}");
            }
            foreach (var r in gone) { _rows.Remove(r); LibraryCache.Remove(r.File.Path); }
            if (gone.Count > 0) _undo.Clear();
            RebuildTree(); UpdateCounts();
            _ = Task.Run(() => LibraryCache.Save(AppSettings.CachePath));
            SetStatus($"重複 {gone.Count} ファイルをごみ箱へ移しました (ごみ箱から元に戻せます)" + (errors.Count > 0 ? $"、{errors.Count} ファイルは移せませんでした" : ""));
            if (errors.Count > 0) MessageBox.Show(this, string.Join("\n", errors.Take(20)), "重複を探す — ごみ箱へ移せなかったファイル", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else
        {
            var moved = await MoveToDuplicateFolderAsync(w.Selected, byPath, "重複を探す");
            RebuildTree();
            _ = Task.Run(() => LibraryCache.Save(AppSettings.CachePath));
            SetStatus($"重複 {moved} ファイルを「{Organizer.UnsortedFolder}\\重複」へ移しました — 「整頓」→「前回の整頓を元に戻す」で戻せます");
        }
    }

    /// <summary>ファイルを登録フォルダの「_未整理\重複」へ移す (整頓の記録に残るので元に戻せる)。すでにそこにあるものはそのまま。</summary>
    /// <returns>移したファイルの数。</returns>
    internal async Task<int> MoveToDuplicateFolderAsync(List<string> paths, IReadOnlyDictionary<string, TrackRow> byPath, string title)
    {
        paths = paths.Where(p => !TagRecovery.IsInDuplicateFolder(p)).ToList();
        if (paths.Count == 0) return 0;
        using var hold = HoldPlayer();
        var plan = new List<PlanItem>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var root = Settings.LibraryRootOf(path) ?? Path.GetDirectoryName(Path.GetDirectoryName(path)) ?? Path.GetDirectoryName(path)!;
            var dir = Path.Combine(root, Organizer.UnsortedFolder, TagRecovery.DuplicateFolder);
            var parent = Path.GetFileName(Path.GetDirectoryName(path)) ?? "";
            var name = (parent != "" ? parent + " - " : "") + Path.GetFileName(path);
            var t = Path.Combine(dir, name);
            for (var n = 2; File.Exists(t) || !taken.Add(t); n++) t = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
            plan.Add(new PlanItem { Source = path, Target = t, Status = PlanStatus.Move, Note = "重複" });
        }
        var o = new OrganizeOptions { Mode = OrganizeMode.Move, RemoveEmptyFolders = true, DestinationRoot = Path.GetDirectoryName(plan[0].Target)!, SourceRoot = null };
        var res = await Task.Run(() => Organizer.Execute(plan, o, AppSettings.JournalDir, null, CancellationToken.None));
        foreach (var p in plan.Where(p => p.Done)) if (byPath.TryGetValue(p.Source, out var row)) row.Moved(p.Target);
        if (res.JournalPath != null) { Settings.LastJournal = res.JournalPath; Settings.Save(); }
        if (res.Failed > 0) MessageBox.Show(this, string.Join("\n", res.Errors.Take(20)), $"{title} — 移動できなかった重複", MessageBoxButton.OK, MessageBoxImage.Warning);
        return res.Done;
    }
}

/// <summary>検証用: 1 行ごとにファイルへ書き足す記録。</summary>
internal sealed class LogList(string path)
{
    public void Add(string s) => File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {s}\n");
}
