namespace TuneShelf.Core.Online;

public enum AutoSource { Auto, ITunes, MusicBrainz }

/// <summary>1 アルバムぶんの検索条件。</summary>
public sealed record AlbumQuery(IReadOnlyList<LocalTrack> Local, string Artist, string Album);

/// <summary>一括取得: 1 アルバムについて DB を検索し、いちばん一致する候補を自動で選ぶ。</summary>
public static class AutoMatch
{
    /// <summary>速さ優先: MusicBrainz では候補を 1 件だけ詳しく調べる (アクセス数が減るが、2 番目以降の候補が正解の場合を逃す)。</summary>
    public static bool Quick { get; set; }

    /// <summary>
    /// 候補を探す。iTunes → (見つからなければ) MusicBrainz → (タグが空なら) 曲の長さから CD を特定、の順。
    /// 一致度が threshold 以上の候補が見つかった時点で打ち切る。戻り値は最良の候補 (曲目取得済み) か null。
    /// </summary>
    public static async Task<ReleaseCandidate?> FindBestAsync(AlbumQuery q, AutoSource source, string country, int threshold, bool tocFallback,
        IProgress<string>? log, CancellationToken ct)
    {
        ReleaseCandidate? best = null;
        void Consider(ReleaseCandidate c) { if (best == null || c.Score > best.Score) best = c; }
        bool Good() => best != null && best.Score >= threshold;

        async Task TryList(List<ReleaseCandidate> list, Func<ReleaseCandidate, Task> details, int maxDetails, bool together = false)
        {
            foreach (var c in list) c.Score = Matcher.Score(q.Local, c, q.Artist, q.Album);
            // 曲目を取るのは上位だけ (アクセス数を抑える)。この段階では曲目が無いので、
            // アルバム名・アーティスト名の近さを優先し、手元の曲数以上入っている盤 (一部だけ持っている場合も含む) を先に
            double Rank(ReleaseCandidate c) =>
                (q.Album != "" ? 2 * Math.Max(TextUtil.Similarity(q.Album, c.Title), TextUtil.Similarity(Matcher.CleanTitle(q.Album), Matcher.CleanTitle(c.Title))) : 0)
                + (q.Artist != "" ? TextUtil.Similarity(q.Artist, c.Artist) : 0)
                + (c.TrackCount >= q.Local.Count ? 0.5 : 0) + (c.TrackCount == q.Local.Count ? 0.2 : 0)
                + c.Score / 1000.0;
            var top = list.OrderByDescending(Rank).Take(maxDetails).ToList();
            if (together)
            {
                // iTunes: 上位の曲目をまとめて 1 回のアクセスで取る (ITunes 側でまとめて送られる)
                await Task.WhenAll(top.Select(async c =>
                {
                    try { await details(c); }
                    catch (OperationCanceledException) { throw; }
                    catch { return; }
                    c.Score = Matcher.Score(q.Local, c, q.Artist, q.Album);
                }));
                ct.ThrowIfCancellationRequested();
                foreach (var c in top.Where(c => c.Detailed)) Consider(c);
                return;
            }
            foreach (var c in top)
            {
                ct.ThrowIfCancellationRequested();
                try { await details(c); }
                catch (OperationCanceledException) { throw; }
                catch { continue; }
                c.Score = Matcher.Score(q.Local, c, q.Artist, q.Album);
                Consider(c);
                if (Good()) return;
            }
        }

        var hasText = q.Artist != "" || q.Album != "";
        if (hasText && source is AutoSource.Auto or AutoSource.ITunes)
        {
            log?.Report("iTunes を検索中");
            try { await TryList(await ITunes.SearchAsync(q.Artist, q.Album, country, ct), c => ITunes.FillDetailsAsync(c, country, ct, q.Artist), 3, together: ITunes.BatchLookups); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { log?.Report("iTunes: " + ex.Message); }
            if (Good()) return await Finish();
        }
        if (hasText && source is AutoSource.Auto or AutoSource.MusicBrainz)
        {
            log?.Report("MusicBrainz を検索中");
            try { await TryList(await MusicBrainz.SearchAsync(q.Artist, q.Album, q.Local.Count, ct), c => MusicBrainz.FillDetailsAsync(c, ct, groupGenre: false), Quick ? 1 : 3); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { log?.Report("MusicBrainz: " + ex.Message); }
            if (Good()) return await Finish();
        }
        if (tocFallback && q.Local.Count >= 3 && q.Local.All(l => l.Duration > TimeSpan.Zero))
        {
            log?.Report("曲の長さから CD を特定中");
            try
            {
                var ordered = q.Local.OrderBy(l => l.Tags.Number(TagField.Track) == 0 ? uint.MaxValue : l.Tags.Number(TagField.Track))
                    .ThenBy(l => l.FileName, NaturalComparer.Instance).ToList();
                var toc = DiscToc.FromDurations(ordered.Select(l => l.Duration));
                await TryList(await MusicBrainz.LookupTocAsync(toc, ct), c => MusicBrainz.FillDetailsAsync(c, ct, groupGenre: false), Quick ? 1 : 2);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { log?.Report("TOC: " + ex.Message); }
        }
        return await Finish();

        // MusicBrainz の盤にジャンルが無ければ、選んだ盤についてだけリリースグループのジャンルを引く
        async Task<ReleaseCandidate?> Finish()
        {
            if (best is { Source: "MusicBrainz", Genre: "" }) await MusicBrainz.FillGroupGenreAsync(best, ct);
            return best;
        }
    }
}
