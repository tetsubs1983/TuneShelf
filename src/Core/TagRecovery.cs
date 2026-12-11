using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using TuneShelf.Core.Online;

namespace TuneShelf.Core;

/// <summary>タグの復旧の対象 1 曲。</summary>
public sealed class RecoveryItem
{
    public required string Path { get; init; }
    /// <summary>今のタグ (ファイルに保存されている状態)。</summary>
    public required TrackTags Current { get; init; }
    public TimeSpan Duration { get; set; }

    /// <summary>同じ音声のファイル (重複) の残す方。null なら重複ではない。</summary>
    public RecoveryItem? DuplicateOf { get; set; }
    public string? AudioHash { get; set; }

    public List<AcoustMatch> Matches { get; set; } = [];
    public AcoustMatch? Chosen { get; set; }
    /// <summary>復旧後のタグ (見つからなければ null)。</summary>
    public TrackTags? Proposed { get; set; }
    /// <summary>復旧に使った盤 (アートワークを取るため)。</summary>
    public ReleaseCandidate? Release { get; set; }
    /// <summary>確からしさ 0..100。</summary>
    public int Confidence { get; set; }
    /// <summary>どうやって特定したか / 見つからなかった理由。</summary>
    public string Method { get; set; } = "";
    public string? Error { get; set; }
}

public sealed class RecoveryOptions
{
    public bool FindDuplicates { get; set; } = true;
    /// <summary>AcoustID の API キー (空なら音声指紋は使わない)。</summary>
    public string? AcoustIdKey { get; set; }
    /// <summary>音声指紋で見つからない曲は、フォルダごとに曲の長さから CD を特定する。</summary>
    public bool DurationFallback { get; set; } = true;
    /// <summary>曲の長さで特定したときに採用する一致度。</summary>
    public int Threshold { get; set; } = 70;
    public string Country { get; set; } = "JP";
}

/// <summary>
/// 整理の失敗などでタグが壊れた・同名ファイルが大量にできたときの復旧。
///   1) 重複: タグを除いた音声データが同じファイルを見つける (同じ曲が「(2)」「(3)」… と増えたもの)
///   2) 音声指紋 (Chromaprint) で AcoustID / MusicBrainz を検索して、どの盤の何曲目かを特定する。同じフォルダの曲はなるべく同じ盤にそろえる
///   3) 盤の詳しい情報 (曲目・アルバムアーティスト・ジャンル・アートワーク) を MusicBrainz から取る
///   4) 音声指紋で見つからない曲は、フォルダごとに曲の長さ (と今のタグ) で CD を特定する
/// ファイルは変更しない。結果 (Proposed) を表で確認してから反映・保存する。
/// </summary>
public static class TagRecovery
{
    // ---------- 1) 重複 ----------

    /// <summary>タグ (ID3 など) を除いた音声データのハッシュと長さ (バイト)。読めなければ null。</summary>
    public static (string Hash, long Length)? AudioHash(string path)
    {
        try
        {
            long start, end;
            using (var f = TagLib.File.Create(path, TagLib.ReadStyle.None))
            {
                start = f.InvariantStartPosition; end = f.InvariantEndPosition;
            }
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            if (end <= start || end > fs.Length) { start = 0; end = fs.Length; }
            fs.Position = start;
            using var sha = SHA256.Create();
            var buf = new byte[1 << 16];
            var left = end - start;
            while (left > 0)
            {
                var n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                if (n <= 0) break;
                sha.TransformBlock(buf, 0, n, null, 0);
                left -= n;
            }
            sha.TransformFinalBlock([], 0, 0);
            return (Convert.ToHexString(sha.Hash!), end - start);
        }
        catch { return null; }
    }

    /// <summary>
    /// 速い比較用: タグを除いた音声データの大きさと、先頭・中間・末尾 (各 128 KB) のハッシュ。ファイル全体は読まない。
    /// 圧縮した音声は 1 か所でも違えば全体が違うので、大きさが同じでこの 3 か所が同じなら同じ音声とみなせる。読めなければ null。
    /// </summary>
    public static string? SampledAudioHash(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            long start, end;
            using (var f = TagLib.File.Create(path, TagLib.ReadStyle.None)) { start = f.InvariantStartPosition; end = f.InvariantEndPosition; }
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            if (end <= start || end > fs.Length) { start = 0; end = fs.Length; }
            var len = end - start;
            const int chunk = 128 * 1024;
            using var sha = SHA256.Create();
            var buf = new byte[chunk];
            void Read(long at)
            {
                fs.Position = at;
                var left = (int)Math.Min(chunk, end - at);
                while (left > 0)
                {
                    var n = fs.Read(buf, 0, left);
                    if (n <= 0) break;
                    sha.TransformBlock(buf, 0, n, null, 0);
                    left -= n;
                }
            }
            if (len <= chunk * 3) { for (var at = start; at < end; at += chunk) Read(at); } // 小さいファイルは全体
            else { Read(start); Read(start + len / 2 - chunk / 2); Read(end - chunk); }
            sha.TransformFinalBlock([], 0, 0);
            return $"{len}:{Convert.ToHexString(sha.Hash!)}";
        }
        catch { return null; }
    }

    /// <summary>
    /// 同じ音声のファイルをまとめ、残す 1 つ以外に DuplicateOf を設定する。
    /// 残すのは「(2)」などの番号が付いていない名前、タグの多い方、短いパスの順。
    /// </summary>
    public static List<List<RecoveryItem>> FindDuplicates(IReadOnlyList<RecoveryItem> items, IProgress<(int Done, int Total, string Text)>? progress, CancellationToken ct)
    {
        // まず音声部分の大きさでふるい分けし、同じ大きさのものだけ中身を比べる
        var sized = new List<(RecoveryItem It, long Len)>();
        foreach (var it in items)
        {
            try
            {
                using var f = TagLib.File.Create(it.Path, TagLib.ReadStyle.None);
                sized.Add((it, f.InvariantEndPosition - f.InvariantStartPosition));
            }
            catch { }
        }
        var candidates = sized.GroupBy(x => x.Len).Where(g => g.Count() > 1 && g.Key > 0).SelectMany(g => g).ToList();
        var done = 0;
        foreach (var (it, _) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((++done, candidates.Count, $"重複を調べています {done} / {candidates.Count}  {System.IO.Path.GetFileName(it.Path)}"));
            it.AudioHash = AudioHash(it.Path)?.Hash;
        }
        var groups = candidates.Where(x => x.It.AudioHash != null).GroupBy(x => x.It.AudioHash!).Where(g => g.Count() > 1)
            .Select(g => g.Select(x => x.It).ToList()).ToList();
        foreach (var g in groups)
        {
            var keep = g.OrderBy(i => IsInDuplicateFolder(i.Path) ? 1 : 0) // 以前「_未整理\重複」へ移したものは残す方にしない
                .ThenBy(i => NumberedCopy.IsMatch(System.IO.Path.GetFileNameWithoutExtension(i.Path)) ? 1 : 0)
                .ThenByDescending(i => TrackTags.AllFields.Count(f => i.Current[f] != ""))
                .ThenBy(i => i.Path.Length).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase).First();
            foreach (var i in g) i.DuplicateOf = i == keep ? null : keep;
            g.Remove(keep); g.Insert(0, keep);
        }
        return groups;
    }

    /// <summary>重複をまとめておくフォルダ (「_未整理\重複」)。</summary>
    public const string DuplicateFolder = "重複";

    /// <summary>すでに「_未整理\重複」に入っているファイル。</summary>
    public static bool IsInDuplicateFolder(string path) =>
        path.Contains("\\" + Organizer.UnsortedFolder + "\\" + DuplicateFolder + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>「曲名 (2)」「曲名 - コピー」「曲名 copy」のような複製の名前。</summary>
    private static readonly System.Text.RegularExpressions.Regex NumberedCopy =
        new(@"(\s\(\d+\)|\s-\s(コピー|Copy)(\s\(\d+\))?|\scopy(\s\d+)?)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>ファイル名が「曲名 (2)」「曲名 - コピー」のような複製の名前か。</summary>
    public static bool IsCopyName(string path) => NumberedCopy.IsMatch(System.IO.Path.GetFileNameWithoutExtension(path));

    // ---------- 2) 音声指紋で特定 → 盤をそろえる ----------

    /// <summary>
    /// それぞれの曲について、候補の中から盤を選ぶ。同じフォルダの曲が多く入っている盤を優先し (アルバムがばらばらの盤にならないように)、
    /// 次に指紋の一致度、手元のフォルダの曲数に近い曲数の盤、今のアルバム名に近い盤の順。
    /// </summary>
    public static void ChooseReleases(IReadOnlyList<RecoveryItem> items)
    {
        foreach (var g in items.Where(i => i.Matches.Count > 0).GroupBy(i => System.IO.Path.GetDirectoryName(i.Path) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var groupSize = g.Count();
            // 盤ごとに、このフォルダの何曲が入っているか
            var coverage = g.SelectMany(i => i.Matches.Where(m => m.ReleaseId != "" && m.Score >= 0.5).Select(m => m.ReleaseId).Distinct())
                .GroupBy(r => r).ToDictionary(x => x.Key, x => x.Count());
            foreach (var it in g)
            {
                var curAlbum = it.Current[TagField.Album];
                it.Chosen = it.Matches
                    .Where(m => m.Score >= 0.5)
                    .OrderByDescending(m => m.ReleaseId != "" && coverage.TryGetValue(m.ReleaseId, out var c) ? c : 0)
                    .ThenByDescending(m => Math.Round(m.Score, 1))
                    .ThenBy(m => m.TrackCount > 0 ? Math.Abs(m.TrackCount - groupSize) : 99)
                    .ThenByDescending(m => curAlbum != "" ? TextUtil.Similarity(curAlbum, m.Album) : 0)
                    .ThenBy(m => m.Year == "" ? "9999" : m.Year, StringComparer.Ordinal) // オリジナル (古い盤) を優先
                    .FirstOrDefault();
            }
        }
    }

    /// <summary>指紋の結果だけでタグを作る (盤の詳しい情報が取れなかったとき)。</summary>
    public static TrackTags TagsFromMatch(TrackTags cur, AcoustMatch m)
    {
        var n = cur.Clone();
        if (m.Title != "") n[TagField.Title] = m.Title;
        if (m.Artist != "") n[TagField.Artist] = m.Artist;
        if (m.Album != "") n[TagField.Album] = m.Album;
        if (m.AlbumArtist != "") n[TagField.AlbumArtist] = m.AlbumArtist;
        if (m.Year != "") n[TagField.Year] = m.Year;
        if (m.Track > 0) n[TagField.Track] = m.Track.ToString();
        if (m.TrackCount > 0) n[TagField.TrackCount] = m.TrackCount.ToString();
        if (m.Disc > 0) n[TagField.Disc] = m.Disc.ToString();
        if (m.DiscCount > 0) n[TagField.DiscCount] = m.DiscCount.ToString();
        return n;
    }

    // ---------- 全体 ----------

    public static async Task RunAsync(IReadOnlyList<RecoveryItem> items, RecoveryOptions o, IProgress<(int Done, int Total, string Text)>? progress, CancellationToken ct)
    {
        // 1) 重複
        if (o.FindDuplicates) await Task.Run(() => FindDuplicates(items, progress, ct), ct);
        var work = items.Where(i => i.DuplicateOf == null).ToList();

        // 2) 音声指紋
        var ffmpeg = Ffmpeg.Find();
        if (!string.IsNullOrWhiteSpace(o.AcoustIdKey) && ffmpeg != null)
        {
            var done = 0;
            var fps = new System.Collections.Concurrent.ConcurrentDictionary<RecoveryItem, string>();
            await Parallel.ForEachAsync(work, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, (it, token) =>
            {
                try { fps[it] = Ffmpeg.Fingerprint(ffmpeg, it.Path, token); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { it.Error = ex.Message; }
                if (it.Duration <= TimeSpan.Zero) it.Duration = Ffmpeg.Probe(ffmpeg, it.Path);
                var n = Interlocked.Increment(ref done);
                progress?.Report((n, work.Count, $"音声指紋を計算しています {n} / {work.Count}  {System.IO.Path.GetFileName(it.Path)}"));
                return ValueTask.CompletedTask;
            });
            done = 0;
            foreach (var it in work)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((++done, work.Count, $"AcoustID で曲を探しています {done} / {work.Count}  {System.IO.Path.GetFileName(it.Path)}"));
                if (!fps.TryGetValue(it, out var fp)) continue;
                try { it.Matches = await AcoustId.LookupAsync(o.AcoustIdKey!, fp, it.Duration, ct); }
                catch (OperationCanceledException) { throw; }
                catch (HttpRequestException ex) when (ex.Message.Contains("API キー")) { throw; } // キーが違うなら続けても無駄
                catch (Exception ex) { it.Error = ex.Message; }
            }
            ChooseReleases(work);

            // 3) 盤の詳しい情報 (盤ごとに 1 回)
            var byRelease = work.Where(i => i.Chosen is { ReleaseId.Length: > 0 }).GroupBy(i => i.Chosen!.ReleaseId).ToList();
            done = 0;
            foreach (var g in byRelease)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((++done, byRelease.Count, $"MusicBrainz から盤の情報を取得しています {done} / {byRelease.Count}  {g.First().Chosen!.Album}"));
                ReleaseCandidate? rel = new() { Source = "MusicBrainz", Id = g.Key };
                try { await MusicBrainz.FillDetailsAsync(rel, ct); }
                catch (OperationCanceledException) { throw; }
                catch { rel = null; }
                foreach (var it in g)
                {
                    var m = it.Chosen!;
                    var t = rel?.Tracks.FirstOrDefault(x => x.Disc == m.Disc && x.Number == m.Track)
                         ?? rel?.Tracks.FirstOrDefault(x => Matcher.TitleSimilarity(x.Title, m.Title) >= 0.8);
                    if (rel != null && t != null)
                    {
                        it.Proposed = Matcher.Apply(it.Current, rel, t, ApplyParts.All);
                        it.Release = rel;
                    }
                    else it.Proposed = TagsFromMatch(it.Current, m);
                    it.Confidence = (int)Math.Round(m.Score * 100);
                    it.Method = "音声指紋";
                }
            }
            foreach (var it in work.Where(i => i.Proposed == null && i.Chosen != null))
            {
                it.Proposed = TagsFromMatch(it.Current, it.Chosen!);
                it.Confidence = (int)Math.Round(it.Chosen!.Score * 100);
                it.Method = "音声指紋 (曲のみ)";
            }
        }

        // 4) 曲の長さ (+ 今のタグ) でフォルダごとに CD を特定
        if (o.DurationFallback)
        {
            var groups = work.Where(i => i.Proposed == null).GroupBy(i => System.IO.Path.GetDirectoryName(i.Path) ?? "", StringComparer.OrdinalIgnoreCase).ToList();
            var done = 0;
            foreach (var g in groups)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((++done, groups.Count, $"曲の長さで CD を探しています {done} / {groups.Count}  {g.Key}"));
                var list = g.ToList();
                var local = list.Select(i => new LocalTrack(i.Current, i.Duration, System.IO.Path.GetFileName(i.Path))).ToList();
                var artist = list.Select(i => i.Current[TagField.AlbumArtist] != "" ? i.Current[TagField.AlbumArtist] : i.Current[TagField.Artist])
                    .Where(s => s != "").GroupBy(s => s).OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault() ?? "";
                var album = list.Select(i => i.Current[TagField.Album]).Where(s => s != "").GroupBy(s => s).OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault() ?? "";
                ReleaseCandidate? best = null;
                try { best = await AutoMatch.FindBestAsync(new AlbumQuery(local, artist, album), AutoSource.Auto, o.Country, o.Threshold, true, null, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { foreach (var i in list) i.Error ??= ex.Message; }
                if (best == null || best.Score < o.Threshold) { foreach (var i in list) i.Method = best == null ? "見つかりません" : $"見つかりません (最も近い盤 {best.Score}%)"; continue; }
                var map = Matcher.Map(local, best);
                for (var k = 0; k < list.Count; k++)
                {
                    if (map[k] < 0) { list[k].Method = "盤は見つかったが、この曲は対応なし"; continue; }
                    list[k].Proposed = Matcher.Apply(list[k].Current, best, best.Tracks[map[k]], ApplyParts.All);
                    list[k].Release = best;
                    list[k].Confidence = best.Score;
                    list[k].Method = "曲の長さ (" + best.Source + ")";
                }
            }
        }
        foreach (var it in work.Where(i => i.Proposed == null && i.Method == "")) it.Method = it.Error != null ? "見つかりません (" + it.Error + ")" : "見つかりません";
    }
}
