using System.Text.RegularExpressions;

namespace TuneShelf.Core.Online;

/// <summary>
/// アートワーク検索。どれも登録・API キーなしで使える公開の情報源をまとめて探し、
/// 探したアルバム名・アーティストとの一致度の高い順に並べる。
///   iTunes (Apple Music。日本のストアならアメリカのストアも) / Deezer / Cover Art Archive (MusicBrainz。リリースグループと各リリース) /
///   Wikipedia (英語版のアルバムの記事の画像) / VGMdb (アニメ・ゲーム・サウンドトラック。vgmdb.info 経由) /
///   本・オーディオブック (iTunes のオーディオブック・電子書籍 / Google Books / Open Library。語学教材・朗読など)
/// </summary>
/// <summary>アートワークを探す情報源の範囲。</summary>
public enum CoverArtScope { All, Quick, Rest }

public static class CoverArt
{
    /// <summary>情報源の名前 (表示・絞り込み用)。</summary>
    public const string ITunesName = "iTunes", DeezerName = "Deezer", CaaName = "Cover Art Archive", WikipediaName = "Wikipedia", VgmdbName = "VGMdb",
        ITunesBooksName = "iTunes ブック", GoogleBooksName = "Google Books", OpenLibraryName = "Open Library";
    public static readonly string[] AllSources = [ITunesName, DeezerName, CaaName, WikipediaName, VgmdbName, ITunesBooksName, GoogleBooksName, OpenLibraryName];
    /// <summary>本・オーディオブックの情報源 (語学教材・朗読・講座など音楽以外の音源向け)。</summary>
    public static bool IsBookSource(string source) => source is ITunesBooksName or GoogleBooksName or OpenLibraryName;

    /// <param name="scope">Quick = 速い情報源 (設定した国の iTunes・Deezer) だけ、Rest = それ以外だけ。まとめて探すときは Quick で探し、
    /// よく一致する候補がなければ Rest を足す。</param>
    public static async Task<List<ArtworkCandidate>> SearchAsync(string artist, string album, string country, CancellationToken ct, CoverArtScope scope = CoverArtScope.All)
    {
        album = CleanAlbum(album);
        if (album == "" && artist == "") return [];
        var tasks = new List<Task<List<ArtworkCandidate>>>();
        if (scope != CoverArtScope.Rest)
        {
            tasks.Add(Safe(t => ITunes.SearchArtworkAsync(artist, album, country, t), ct));
            tasks.Add(Safe(t => DeezerAsync(artist, album, t), ct));
        }
        if (scope != CoverArtScope.Quick)
        {
            // 日本のストアに無い海外のアルバムはアメリカのストアにあることが多い (iTunes は 2 秒に 1 回までなので、まとめて探すときは後回し)
            if (!country.Equals("US", StringComparison.OrdinalIgnoreCase))
                tasks.Add(Safe(async t => (await ITunes.SearchArtworkAsync(artist, album, "US", t)).Select(c => { c.Caption += " [US]"; return c; }).ToList(), ct));
            tasks.Add(Safe(t => CoverArtArchiveAsync(artist, album, t), ct));
            tasks.Add(Safe(t => WikipediaAsync(artist, album, t), ct, TimeSpan.FromSeconds(10), WikipediaName));
            tasks.Add(Safe(t => VgmdbAsync(artist, album, t), ct, TimeSpan.FromSeconds(10), VgmdbName));
            // 本・オーディオブック (語学教材・朗読・ラジオ講座のテキストなど)。アーティスト名は著者と違うことが多いので、アルバム名だけでも探す
            var term = BookTerm(artist, album);
            tasks.Add(Safe(t => ITunes.SearchBookArtworkAsync(term, country, ITunesBooksName, t), ct, TimeSpan.FromSeconds(20)));
            tasks.Add(Safe(t => GoogleBooksAsync(term, t), ct, TimeSpan.FromSeconds(6), GoogleBooksName));
            tasks.Add(Safe(t => OpenLibraryAsync(term, t), ct, TimeSpan.FromSeconds(12), OpenLibraryName));
        }
        var all = (await Task.WhenAll(tasks)).SelectMany(x => x).ToList();
        foreach (var c in all) c.Score = ScoreFor(artist, album, c);
        // 同じ画像 (同じ URL) は 1 つに。一致度の高い順、同じなら画像の大きい順
        // 一致度がほぼ同じ (0.1 刻み) なら、画像が確実にある情報源 (iTunes・Deezer) を先に
        return Rank(all);
    }

    /// <summary>候補を一致度の順に並べ直す (別々に探した結果をまとめたとき用)。</summary>
    public static List<ArtworkCandidate> Rank(IEnumerable<ArtworkCandidate> all) =>
        all.GroupBy(c => c.Url).Select(g => g.First())
            .OrderByDescending(c => Math.Round(c.Score, 1)).ThenBy(c => Priority(c)).ThenByDescending(c => c.Score).ThenByDescending(c => c.Size).ToList();

    private static int Priority(ArtworkCandidate c) => c.Source switch
    {
        ITunesName => 0, DeezerName => 1, CaaName when c.Url.Contains("/release-group/") => 2, CaaName => 3, VgmdbName => 4, ITunesBooksName => 6, GoogleBooksName => 6, OpenLibraryName => 7, _ => 5,
    };

    /// <summary>「(Disc 1)」「[Remastered]」などを除いたアルバム名 (検索用)。</summary>
    public static string CleanAlbum(string album)
    {
        var a = Regex.Replace(album ?? "", @"\s*[\(\[（【]?\s*(disc|cd|disk)\s*\d+(\s*(/|of)\s*\d+)?\s*[\)\]）】]?\s*$", "", RegexOptions.IgnoreCase).Trim();
        // オーディオブックの「Live Wire 7/8」(8 枚組の 7 枚目) など。「24/7」のような題名は残す (前の数が後の数以下のときだけ)
        var m = Regex.Match(a, @"^(.*\S)\s+[\(\[（]?(\d{1,2})\s*[/／]\s*(\d{1,2})[\)\]）]?$");
        if (m.Success && int.Parse(m.Groups[2].Value) <= int.Parse(m.Groups[3].Value) && int.Parse(m.Groups[3].Value) > 1) a = m.Groups[1].Value;
        return a;
    }

    /// <summary>一致度: アルバム名 6 割・アーティスト 4 割 (アーティストが分からなければアルバム名だけ)。</summary>
    public static double Score(string artist, string album, ArtworkCandidate c)
    {
        var t = c.Title == "" ? 0.5 : Math.Max(TextUtil.Similarity(album, c.Title), Contains(c.Title, album) ? 0.9 : 0);
        if (artist == "" || c.Artist == "") return t * (c.Artist == "" && artist != "" ? 0.9 : 1);
        var a = Math.Max(TextUtil.Similarity(artist, c.Artist), Contains(c.Artist, artist) ? 0.9 : 0);
        return t * 0.6 + a * 0.4;
    }

    /// <summary>情報源に合わせた一致度。本の情報源は著者がアーティスト名と違うことが多いので、題名だけの一致 (1 割引き) も認める。</summary>
    public static double ScoreFor(string artist, string album, ArtworkCandidate c) =>
        IsBookSource(c.Source) ? Math.Max(Score(artist, album, c), Score("", album, c) * 0.9) : Score(artist, album, c);

    /// <summary>本を探す語: アルバム名 (+ 「Various Artists」「不明」などでないアーティスト名)。</summary>
    public static string BookTerm(string artist, string album)
    {
        var weak = artist == "" || artist.StartsWith('(') || Regex.IsMatch(artist, @"^(various( artists)?|v\.?a\.?|unknown( artist)?|ヴァリアス.*|オムニバス|不明.*)$", RegexOptions.IgnoreCase);
        return album == "" ? (weak ? "" : artist) : weak ? album : $"{album} {artist}";
    }

    // ---------- Google Books (キー無しで使える分だけ。混んでいると 429 で断られる → しばらく使わない) ----------

    private static async Task<List<ArtworkCandidate>> GoogleBooksAsync(string term, CancellationToken ct)
    {
        if (term == "") return [];
        await Http.ThrottleAsync("googlebooks", TimeSpan.FromMilliseconds(1000), ct);
        using var doc = await Http.GetJsonAsync($"https://www.googleapis.com/books/v1/volumes?q={Uri.EscapeDataString(term)}&maxResults=10&printType=books", ct);
        return doc.RootElement.Arr("items").Items().Select(i => i.Obj("volumeInfo"))
                .Where(v => v.Obj("imageLinks").Str("thumbnail") != "")
                .Select(v =>
                {
                    var thumb = v.Obj("imageLinks").Str("thumbnail").Replace("http://", "https://").Replace("&edge=curl", "");
                    var by = string.Join(", ", v.Arr("authors").Items().Select(a => a.GetString() ?? ""));
                    var title = v.Str("title") + (v.Str("subtitle") is { Length: > 0 } s ? " " + s : "");
                    return new ArtworkCandidate
                    {
                        Source = GoogleBooksName, Title = title, Artist = by, Url = thumb + "&fife=w1000", ThumbUrl = thumb,
                        Caption = $"{title}\n{by}" + (v.Str("publishedDate") is { Length: >= 4 } d ? $" ({d[..4]})" : ""),
                    };
                }).ToList();
    }

    // ---------- Open Library (本の表紙。海外の教材・書籍) ----------

    private static async Task<List<ArtworkCandidate>> OpenLibraryAsync(string term, CancellationToken ct)
    {
        if (term == "") return [];
        await Http.ThrottleAsync("openlibrary", TimeSpan.FromMilliseconds(1000), ct);
        using var doc = await Http.GetJsonAsync($"https://openlibrary.org/search.json?q={Uri.EscapeDataString(term)}&limit=10&fields=title,author_name,cover_i,first_publish_year", ct);
        return doc.RootElement.Arr("docs").Items().Where(d => d.Int("cover_i") > 0).Select(d =>
        {
            var id = d.Int("cover_i");
            var by = string.Join(", ", d.Arr("author_name").Items().Take(3).Select(a => a.GetString() ?? ""));
            return new ArtworkCandidate
            {
                Source = OpenLibraryName, Title = d.Str("title"), Artist = by,
                Url = $"https://covers.openlibrary.org/b/id/{id}-L.jpg?default=false", ThumbUrl = $"https://covers.openlibrary.org/b/id/{id}-M.jpg?default=false",
                Caption = $"{d.Str("title")}\n{by}" + (d.Int("first_publish_year") > 0 ? $" ({d.Int("first_publish_year")})" : ""),
            };
        }).ToList();
    }

    /// <summary>片方がもう片方を含む (「Abbey Road (Remastered)」と「Abbey Road」など)。</summary>
    private static bool Contains(string a, string b)
    {
        var ka = TextUtil.Key(a); var kb = TextUtil.Key(b);
        return ka.Length >= 3 && kb.Length >= 3 && (ka.Contains(kb) || kb.Contains(ka));
    }

    // ---------- Cover Art Archive (MusicBrainz) ----------

    private static async Task<List<ArtworkCandidate>> CoverArtArchiveAsync(string artist, string album, CancellationToken ct)
    {
        var rels = await MusicBrainz.SearchAsync(artist, album, 0, ct);
        var list = new List<ArtworkCandidate>();
        // リリースグループの表紙 (そのグループのどれかのリリースに表紙があれば出る) を先に、次に個々のリリース
        foreach (var g in rels.Where(r => r.GroupId != "").GroupBy(r => r.GroupId).Take(5))
        {
            var r = g.First();
            list.Add(new ArtworkCandidate
            {
                Source = CaaName, Title = r.Title, Artist = r.Artist, Size = 1200,
                Url = $"https://coverartarchive.org/release-group/{r.GroupId}/front-1200",
                ThumbUrl = $"https://coverartarchive.org/release-group/{r.GroupId}/front-250",
                Caption = $"{r.Title}\n{r.Artist} ({r.Year})",
            });
        }
        foreach (var r in rels.Take(6))
            list.Add(new ArtworkCandidate
            {
                Source = CaaName, Title = r.Title, Artist = r.Artist, Size = 1200,
                Url = $"https://coverartarchive.org/release/{r.Id}/front-1200",
                ThumbUrl = $"https://coverartarchive.org/release/{r.Id}/front-250",
                Caption = $"{r.Title}\n{r.Artist} ({r.Year} {r.Country} {r.FormatInfo})".Replace(" )", ")"),
            });
        return list;
    }

    // ---------- Deezer (API キー不要) ----------

    private static async Task<List<ArtworkCandidate>> DeezerAsync(string artist, string album, CancellationToken ct)
    {
        await Http.ThrottleAsync("deezer", TimeSpan.FromMilliseconds(250), ct); // 5 秒 50 回まで
        var q = (artist != "" ? $"artist:\"{artist}\" " : "") + (album != "" ? $"album:\"{album}\"" : "");
        using var doc = await Http.GetJsonAsync($"https://api.deezer.com/search/album?q={Uri.EscapeDataString(q.Trim())}&limit=15", ct);
        var list = Parse(doc.RootElement);
        if (list.Count == 0 && artist != "" && album != "")
        {
            // 項目を指定した検索で見つからなければ、ふつうの検索で
            await Http.ThrottleAsync("deezer", TimeSpan.FromMilliseconds(250), ct);
            using var doc2 = await Http.GetJsonAsync($"https://api.deezer.com/search/album?q={Uri.EscapeDataString($"{artist} {album}")}&limit=15", ct);
            list = Parse(doc2.RootElement);
        }
        return list;

        static List<ArtworkCandidate> Parse(System.Text.Json.JsonElement root) =>
            root.Arr("data").Items().Where(a => a.Str("cover_xl") != "" && !a.Str("cover_xl").Contains("/images/cover//"))
                .Select(a => new ArtworkCandidate
                {
                    Source = DeezerName, Title = a.Str("title"), Artist = a.Obj("artist").Str("name"), Size = 1000,
                    Url = a.Str("cover_xl"), ThumbUrl = a.Str("cover_medium") is { Length: > 0 } m ? m : a.Str("cover_big"),
                    Caption = $"{a.Str("title")}\n{a.Obj("artist").Str("name")}" + (a.Int("nb_tracks") > 0 ? $" ({a.Int("nb_tracks")} 曲)" : ""),
                }).ToList();
    }

    // ---------- Wikipedia (英語版。アルバムの記事の画像) ----------

    private static async Task<List<ArtworkCandidate>> WikipediaAsync(string artist, string album, CancellationToken ct)
    {
        if (album == "") return [];
        await Http.ThrottleAsync("wikipedia", TimeSpan.FromMilliseconds(500), ct);
        // pilicense=any: アルバムの表紙は「フェアユース」の画像なので、既定 (自由な画像だけ) では出ない
        var search = $"\"{album}\" {artist} album".Trim();
        var url = "https://en.wikipedia.org/w/api.php?action=query&format=json&generator=search&gsrnamespace=0&gsrlimit=5" +
                  $"&gsrsearch={Uri.EscapeDataString(search)}&prop=pageimages&piprop=original|thumbnail&pithumbsize=300&pilicense=any";
        using var doc = await Http.GetJsonAsync(url, ct);
        var list = new List<ArtworkCandidate>();
        var pages = doc.RootElement.Obj("query").Obj("pages");
        if (pages.ValueKind != System.Text.Json.JsonValueKind.Object) return list;
        foreach (var p in pages.EnumerateObject().Select(x => x.Value).OrderBy(x => x.Int("index")))
        {
            var orig = p.Obj("original").Str("source");
            if (orig == "" || orig.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) continue; // ロゴ・図は除く
            var title = Regex.Replace(p.Str("title"), @"\s*\((.*\s)?album\)$", "", RegexOptions.IgnoreCase); // 「Abbey Road (album)」→ Abbey Road
            list.Add(new ArtworkCandidate
            {
                Source = WikipediaName, Title = title, Artist = "", Size = p.Obj("original").Int("width"),
                Url = orig, ThumbUrl = p.Obj("thumbnail").Str("source") is { Length: > 0 } t ? t : orig,
                Caption = $"{p.Str("title")}\n(英語版 Wikipedia)",
            });
        }
        return list;
    }

    // ---------- VGMdb (アニメ・ゲーム・サウンドトラック。vgmdb.info の JSON) ----------

    private static async Task<List<ArtworkCandidate>> VgmdbAsync(string artist, string album, CancellationToken ct)
    {
        if (album == "") return [];
        await Http.ThrottleAsync("vgmdb", TimeSpan.FromMilliseconds(1000), ct);
        using var doc = await Http.GetJsonAsync($"https://vgmdb.info/search/albums/{Uri.EscapeDataString(album)}?format=json", ct);
        var hits = doc.RootElement.Obj("results").Arr("albums").Items()
            .Select(a => (Link: a.Str("link"), Titles: a.Obj("titles")))
            .Select(a => (a.Link, Title: Best(a.Titles, album)))
            .Where(a => a.Link != "").OrderByDescending(a => TextUtil.Similarity(album, a.Title)).Take(4).ToList();
        var list = new List<ArtworkCandidate>();
        foreach (var (link, title) in hits)
        {
            await Http.ThrottleAsync("vgmdb", TimeSpan.FromMilliseconds(1000), ct);
            using var d = await Http.GetJsonAsync($"https://vgmdb.info/{link}?format=json", ct);
            var r = d.RootElement;
            var full = r.Str("picture_full");
            if (full == "" || full.Contains("nocover", StringComparison.OrdinalIgnoreCase)) continue;
            var who = r.Arr("performers").Items().Concat(r.Arr("composers").Items()).Concat(r.Arr("arrangers").Items())
                .Select(p => Best(p.Obj("names"), artist)).FirstOrDefault(n => n != "") ?? "";
            var cat = r.Str("catalog");
            list.Add(new ArtworkCandidate
            {
                Source = VgmdbName, Title = title, Artist = who, Url = full, ThumbUrl = r.Str("picture_small") is { Length: > 0 } s ? s : full,
                Caption = $"{title}\n{who}" + (cat != "" && cat != "N/A" ? $" ({cat})" : ""),
            });
        }
        return list;

        // 複数の言語の名前のうち、探している名前にいちばん近いもの
        static string Best(System.Text.Json.JsonElement names, string target) =>
            names.ValueKind == System.Text.Json.JsonValueKind.Object
                ? names.EnumerateObject().Select(p => p.Value.ValueKind == System.Text.Json.JsonValueKind.String ? p.Value.GetString() ?? "" : "")
                    .Where(s => s != "").OrderByDescending(s => target == "" ? 0 : TextUtil.Similarity(target, s)).FirstOrDefault() ?? ""
                : "";
    }

    /// <summary>検証用: 情報源ごとの件数・時間。</summary>
    public static Action<string>? Trace { get; set; }

    /// <summary>1 つの情報源で探す。失敗・時間切れ (既定 15 秒) の情報源は空にして、ほかの情報源の結果は返す。</summary>
    /// <param name="breaker">指定すると、失敗・時間切れのあと 10 分はその情報源を使わない (応答しないサイトで毎回待たないように)。</param>
    private static async Task<List<ArtworkCandidate>> Safe(Func<CancellationToken, Task<List<ArtworkCandidate>>> f, CancellationToken ct, TimeSpan? timeout = null, string? breaker = null)
    {
        if (breaker != null && IsPaused(breaker)) { Trace?.Invoke($"{breaker}: 休止中"); return []; }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try { var r = await f(cts.Token); Trace?.Invoke($"{breaker ?? r.FirstOrDefault()?.Source ?? "?"} {r.Count} 件 {sw.ElapsedMilliseconds} ms"); return r; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Trace?.Invoke($"{breaker ?? "?"} 失敗 {sw.ElapsedMilliseconds} ms: {ex.GetType().Name} {ex.Message}");
            if (breaker != null) lock (_paused) _paused[breaker] = DateTime.UtcNow + PauseAfterFailure;
            return [];
        }
    }

    /// <summary>失敗した情報源を休ませる時間。</summary>
    public static TimeSpan PauseAfterFailure { get; set; } = TimeSpan.FromMinutes(10);
    private static readonly Dictionary<string, DateTime> _paused = new();
    private static bool IsPaused(string name) { lock (_paused) return _paused.TryGetValue(name, out var until) && DateTime.UtcNow < until; }
}
