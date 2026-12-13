using System.Text.Json;

namespace TuneShelf.Core.Online;

/// <summary>
/// iTunes Search API。iPhone のミュージックと同じ Apple のカタログなので、
/// 表記・ジャンル名・アートワークを Apple Music の表示に揃えたいときに最適。
/// </summary>
public static partial class ITunes
{
    private static Task Throttle(CancellationToken ct) => Http.ThrottleAsync("itunes", TimeSpan.FromMilliseconds(2000), ct); // 目安は 1 分 20 回程度まで

    public static async Task<List<ReleaseCandidate>> SearchAsync(string artist, string album, string country, CancellationToken ct)
    {
        var term = $"{artist} {album}".Trim();
        if (term == "") return [];
        await Throttle(ct);
        var url = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(term)}&media=music&entity=album&limit=30&country={country}&lang={Lang(country)}";
        using var doc = await Http.GetJsonAsync(url, ct);
        return doc.RootElement.Arr("results").Items()
            .Where(r => r.Str("wrapperType") == "collection")
            .Select(Parse).ToList();
    }

    // ---------- 曲目の取得 (lookup) をまとめて 1 回で ----------
    // iTunes の lookup は「id=1,2,3」で複数アルバムの曲目を 1 回のアクセスで返す。一括取得では複数のアルバムを同時に検索するので、
    // 順番待ちの間にたまった曲目の取得をまとめて送る。アクセスの間隔 (2 秒) は変えずに、アルバムあたりのアクセス数を減らす。

    /// <summary>曲目の取得をまとめる (検証用に切り替え可能)。</summary>
    public static bool BatchLookups { get; set; } = true;
    private const int MaxIdsWithSongs = 8;   // 1 回 200 件までなので、曲目付きは 8 枚 (平均 15 曲) 程度まで
    private const int MaxIdsPlain = 50;

    private sealed record PendingLookup(string Id, TaskCompletionSource<List<JsonElement>> Tcs);
    private static readonly object _batchLock = new();
    private static readonly Dictionary<string, List<PendingLookup>> _queues = new();
    private static readonly HashSet<string> _flushing = new();

    /// <summary>1 枚ぶんの lookup 結果 (アルバムの情報と、songs なら曲)。</summary>
    private static async Task<List<JsonElement>> LookupAsync(string id, string country, string lang, bool songs, CancellationToken ct)
    {
        if (!BatchLookups)
        {
            await Throttle(ct);
            using var doc = await Http.GetJsonAsync(LookupUrl([id], country, lang, songs), ct);
            return doc.RootElement.Arr("results").Items().Select(e => e.Clone()).ToList();
        }
        var key = $"{country}|{lang}|{songs}";
        var p = new PendingLookup(id, new TaskCompletionSource<List<JsonElement>>(TaskCreationOptions.RunContinuationsAsynchronously));
        bool start;
        lock (_batchLock)
        {
            if (!_queues.TryGetValue(key, out var q)) _queues[key] = q = [];
            q.Add(p);
            start = _flushing.Add(key);
        }
        if (start) _ = Task.Run(() => FlushLoopAsync(key, country, lang, songs));
        return await p.Tcs.Task.WaitAsync(ct);
    }

    private static string LookupUrl(IEnumerable<string> ids, string country, string lang, bool songs) =>
        $"https://itunes.apple.com/lookup?id={string.Join(",", ids)}" + (songs ? "&entity=song&limit=200" : "") + $"&country={country}&lang={lang}";

    private static async Task FlushLoopAsync(string key, string country, string lang, bool songs)
    {
        while (true)
        {
            // 順番 (2 秒間隔) が来るまで待つ間に、ほかのアルバムの取得依頼もたまる
            await Throttle(CancellationToken.None);
            List<PendingLookup> batch;
            lock (_batchLock)
            {
                var q = _queues[key];
                if (q.Count == 0) { _flushing.Remove(key); return; }
                var ids = q.Select(x => x.Id).Distinct().Take(songs ? MaxIdsWithSongs : MaxIdsPlain).ToHashSet();
                batch = q.Where(x => ids.Contains(x.Id)).ToList();
                q.RemoveAll(x => ids.Contains(x.Id));
            }
            try
            {
                using var doc = await Http.GetJsonAsync(LookupUrl(batch.Select(b => b.Id).Distinct(), country, lang, songs), CancellationToken.None);
                var results = doc.RootElement.Arr("results").Items().Select(e => e.Clone()).ToList();
                var byId = results.GroupBy(r => r.TryGetProperty("collectionId", out var v) ? v.ToString() : "").ToDictionary(g => g.Key, g => g.ToList());
                var truncated = results.Count >= 200;
                var retry = new List<PendingLookup>();
                foreach (var b in batch)
                {
                    var list = byId.TryGetValue(b.Id, out var l) ? l : [];
                    // 200 件で打ち切られて曲が欠けたアルバムは、次の回に取り直す (1 枚だけのときはそのまま)
                    var coll = list.FirstOrDefault(x => x.Str("wrapperType") == "collection");
                    if (songs && truncated && batch.Select(x => x.Id).Distinct().Count() > 1 &&
                        list.Count(x => x.Str("wrapperType") == "track") < coll.Int("trackCount")) retry.Add(b);
                    else b.Tcs.TrySetResult(list);
                }
                if (retry.Count > 0) lock (_batchLock) _queues[key].InsertRange(0, retry);
            }
            catch (Exception ex)
            {
                foreach (var b in batch) b.Tcs.TrySetException(ex);
            }
        }
    }

    /// <param name="queryArtist">検索に使ったアーティスト名 (手元のタグ)。海外のアーティストを本国の表記に直すときの手がかり。</param>
    public static async Task FillDetailsAsync(ReleaseCandidate c, string country, CancellationToken ct, string? queryArtist = null)
    {
        var results = await LookupAsync(c.Id, country, Lang(country), songs: true, ct);
        var tracks = new List<ReleaseTrack>();
        foreach (var r in results)
        {
            if (r.Str("wrapperType") == "collection")
            {
                var p = Parse(r);
                c.Title = p.Title; c.Artist = p.Artist; c.Genre = p.Genre; c.Year = p.Year; c.IsCompilation = p.IsCompilation;
                c.ArtworkUrl ??= p.ArtworkUrl;
            }
            else if (r.Str("wrapperType") == "track" && r.Str("kind") is "song" or "music-video" or "")
            {
                tracks.Add(new ReleaseTrack
                {
                    Disc = Math.Max(1, r.Int("discNumber")),
                    Number = r.Int("trackNumber"),
                    Title = r.Str("trackName"),
                    Artist = r.Str("artistName"),
                    Length = TimeSpan.FromMilliseconds(r.Int("trackTimeMillis")),
                });
            }
        }
        // ジャンルは常に英語表記。対応表に無い日本語ジャンルは英語版のカタログでジャンル名だけ引き直す
        if (c.Genre != "" && !GenreNames.IsAlphabetic(c.Genre))
        {
            try
            {
                var en = await LookupAsync(c.Id, country, "en_us", songs: false, ct);
                var g = en.Select(r => r.Str("primaryGenreName")).FirstOrDefault(x => x != "");
                if (g != null && GenreNames.IsAlphabetic(g)) c.Genre = g;
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        c.Tracks = tracks.OrderBy(t => t.Disc).ThenBy(t => t.Number).ToList();
        if (c.Tracks.Count > 0)
        {
            c.TrackCount = c.Tracks.Count;
            c.DiscCount = c.Tracks.Max(t => t.Disc);
        }
        try { await ApplyOriginalNamesAsync(c, country, queryArtist, ct); }
        catch (OperationCanceledException) { throw; }
        catch { /* 直せなければ日本のストアの表記のまま */ }
        c.Detailed = true;
    }

    /// <summary>アートワークだけ探す (アルバム単位)。</summary>
    public static async Task<List<ArtworkCandidate>> SearchArtworkAsync(string artist, string album, string country, CancellationToken ct)
    {
        var list = await SearchAsync(artist, album, country, ct);
        return list.Where(c => c.ArtworkUrl != null).Select(c => new ArtworkCandidate
        {
            Source = "iTunes", Url = c.ArtworkUrl!, ThumbUrl = c.ArtworkThumbUrl ?? c.ArtworkUrl!, Title = c.Title, Artist = c.Artist, Size = 1200,
            Caption = $"{c.Title}\n{c.Artist} ({c.Year})",
        }).ToList();
    }

    /// <summary>
    /// オーディオブック・電子書籍の表紙を探す (語学教材・朗読・ラジオ講座のテキストなど、音楽のカタログに無いもの)。
    /// </summary>
    public static async Task<List<ArtworkCandidate>> SearchBookArtworkAsync(string term, string country, string sourceName, CancellationToken ct)
    {
        term = term.Trim();
        if (term == "") return [];
        var list = new List<ArtworkCandidate>();
        foreach (var media in new[] { "audiobook", "ebook" })
        {
            await Throttle(ct);
            using var doc = await Http.GetJsonAsync(
                $"https://itunes.apple.com/search?term={Uri.EscapeDataString(term)}&media={media}&limit=10&country={country}&lang={Lang(country)}", ct);
            foreach (var r in doc.RootElement.Arr("results").Items())
            {
                var art = r.Str("artworkUrl100");
                if (art == "") continue;
                var title = r.Str("collectionName") is { Length: > 0 } c ? c : r.Str("trackName");
                var by = r.Str("artistName");
                list.Add(new ArtworkCandidate
                {
                    Source = sourceName, Title = title, Artist = by, Size = 1200,
                    Url = art.Replace("100x100bb", "1200x1200bb"), ThumbUrl = art.Replace("100x100bb", "250x250bb"),
                    Caption = $"{title}\n{by} ({(media == "audiobook" ? "オーディオブック" : "電子書籍")})",
                });
            }
        }
        return list;
    }

    private static ReleaseCandidate Parse(JsonElement r)
    {
        var art = r.Str("artworkUrl100");
        var artist = r.Str("artistName");
        var c = new ReleaseCandidate
        {
            Source = "iTunes",
            Id = r.TryGetProperty("collectionId", out var id) ? id.ToString() : "",
            Title = r.Str("collectionName"),
            Artist = artist,
            Genre = GenreNames.ToEnglish(r.Str("primaryGenreName")),
            Year = r.Str("releaseDate") is { Length: >= 4 } d ? d[..4] : "",
            Country = r.Str("country"),
            Label = r.Str("copyright"),
            TrackCount = r.Int("trackCount"),
            FormatInfo = r.Str("collectionExplicitness") == "explicit" ? "Explicit" : "",
            IsCompilation = artist.Equals("Various Artists", StringComparison.OrdinalIgnoreCase) || artist == "ヴァリアス・アーティスト",
        };
        if (art != "")
        {
            c.ArtworkThumbUrl = art.Replace("100x100bb", "250x250bb");
            c.ArtworkUrl = art.Replace("100x100bb", "1200x1200bb");
        }
        return c;
    }

    private static string Lang(string country) => country.Equals("JP", StringComparison.OrdinalIgnoreCase) ? "ja_jp" : "en_us";
}
