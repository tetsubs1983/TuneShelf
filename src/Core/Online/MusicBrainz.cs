using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TuneShelf.Core.Online;

/// <summary>MusicBrainz Web Service v2 (無料・API キー不要、1 秒 1 リクエストまで)。</summary>
public static class MusicBrainz
{
    private const string Base = "https://musicbrainz.org/ws/2/";
    private static Task Throttle(CancellationToken ct) => Http.ThrottleAsync("musicbrainz", TimeSpan.FromMilliseconds(1100), ct);

    public static async Task<List<ReleaseCandidate>> SearchAsync(string artist, string album, int trackCount, CancellationToken ct)
    {
        var q = new List<string>();
        if (!string.IsNullOrWhiteSpace(album)) q.Add($"release:({Escape(album)})");
        if (!string.IsNullOrWhiteSpace(artist)) q.Add($"artist:({Escape(artist)})");
        if (q.Count == 0) return [];
        var query = string.Join(" AND ", q);
        // 曲数は絞り込みではなく優先度付けに使う (ボーナストラック違いも候補に残す)
        if (trackCount > 0) query += $" tracks:{trackCount}^2";
        await Throttle(ct);
        using var doc = await Http.GetJsonAsync($"{Base}release/?query={Uri.EscapeDataString(query)}&limit=30&fmt=json", ct);
        return doc.RootElement.Arr("releases").Items().Select(ParseRelease).ToList();
    }

    /// <summary>CD の TOC (またはファイルの長さから推定した TOC) で検索。あいまい一致も返る。</summary>
    public static async Task<List<ReleaseCandidate>> LookupTocAsync(DiscToc toc, CancellationToken ct)
    {
        await Throttle(ct);
        var url = $"{Base}discid/-?toc={toc.MusicBrainzToc}&cdstubs=no&inc=artist-credits+labels+release-groups&fmt=json";
        using var doc = await Http.GetJsonAsync(url, ct);
        var root = doc.RootElement;
        var rels = root.Arr("releases");
        return rels.Items().Select(ParseRelease).ToList();
    }

    /// <summary>曲目・ジャンルまで含めた詳細を取得。</summary>
    /// <param name="groupGenre">
    /// リリースにジャンルが無いとき、リリースグループのジャンルを追加で引く (アクセスが 1 回増える)。
    /// 一括取得では候補ごとには引かず、選んだ盤だけ <see cref="FillGroupGenreAsync"/> で引く。
    /// </param>
    public static async Task FillDetailsAsync(ReleaseCandidate c, CancellationToken ct, bool groupGenre = true)
    {
        await Throttle(ct);
        using var doc = await Http.GetJsonAsync($"{Base}release/{c.Id}?inc=recordings+artist-credits+genres+release-groups+labels&fmt=json", ct);
        var r = doc.RootElement;
        var full = ParseRelease(r);
        c.Title = full.Title; c.Artist = full.Artist; c.ArtistSort = full.ArtistSort; c.Year = full.Year;
        c.Country = full.Country; c.Label = full.Label; c.FormatInfo = full.FormatInfo; c.IsCompilation = full.IsCompilation;

        var tracks = new List<ReleaseTrack>();
        var discNo = 0;
        foreach (var m in r.Arr("media").Items())
        {
            discNo++;
            var pos = m.Int("position");
            foreach (var t in m.Arr("tracks").Items())
            {
                var num = t.Int("position");
                if (num == 0) int.TryParse(t.Str("number"), out num);
                var rec = t.Obj("recording");
                tracks.Add(new ReleaseTrack
                {
                    Disc = pos > 0 ? pos : discNo,
                    Number = num,
                    Title = t.Str("title") is { Length: > 0 } tt ? tt : rec.Str("title"),
                    Artist = Credit(t.Arr("artist-credit")) is { Length: > 0 } a ? a : Credit(rec.Arr("artist-credit")),
                    Length = TimeSpan.FromMilliseconds(t.Int("length") > 0 ? t.Int("length") : rec.Int("length")),
                });
            }
        }
        c.Tracks = tracks;
        c.TrackCount = tracks.Count;
        c.DiscCount = Math.Max(1, discNo);

        var genre = TopGenre(r.Arr("genres"));
        var rgId = r.Obj("release-group").Str("id");
        if (genre == "") genre = TopGenre(r.Obj("release-group").Arr("genres"));
        c.GroupId = rgId;
        c.Genre = genre;
        if (groupGenre) await FillGroupGenreAsync(c, ct);

        // Cover Art Archive (リリース単位、無ければリリースグループの表紙)
        if (r.Obj("cover-art-archive") is var caa && caa.ValueKind == JsonValueKind.Object && caa.TryGetProperty("front", out var fr) && fr.ValueKind == JsonValueKind.True)
        {
            c.ArtworkUrl = $"https://coverartarchive.org/release/{c.Id}/front-1200";
            c.ArtworkThumbUrl = $"https://coverartarchive.org/release/{c.Id}/front-250";
        }
        else if (rgId != "")
        {
            c.ArtworkUrl = $"https://coverartarchive.org/release-group/{rgId}/front-1200";
            c.ArtworkThumbUrl = $"https://coverartarchive.org/release-group/{rgId}/front-250";
        }
        c.Detailed = true;
    }

    /// <summary>リリースにジャンルが無ければ、リリースグループ (同じアルバムの盤違いをまとめたもの) のジャンルを使う。</summary>
    public static async Task FillGroupGenreAsync(ReleaseCandidate c, CancellationToken ct)
    {
        if (c.Genre != "" || c.GroupId == "") return;
        try
        {
            await Throttle(ct);
            using var rg = await Http.GetJsonAsync($"{Base}release-group/{c.GroupId}?inc=genres&fmt=json", ct);
            c.Genre = TopGenre(rg.RootElement.Arr("genres"));
        }
        catch (OperationCanceledException) { throw; }
        catch { }
    }

    private static ReleaseCandidate ParseRelease(JsonElement r)
    {
        var ac = r.Arr("artist-credit");
        var rg = r.Obj("release-group");
        var media = r.Arr("media").Items().ToList();
        var formats = media.Select(m => m.Str("format")).Where(s => s != "").GroupBy(s => s)
            .Select(g => g.Count() > 1 ? $"{g.Count()}×{g.Key}" : g.Key);
        var trackCount = r.Int("track-count");
        if (trackCount == 0) trackCount = media.Sum(m => m.Int("track-count"));
        var secondary = rg.Arr("secondary-types").Items().Select(e => e.GetString() ?? "");
        var artist = Credit(ac);
        var c = new ReleaseCandidate
        {
            Source = "MusicBrainz",
            Id = r.Str("id"),
            Title = r.Str("title"),
            Artist = artist,
            ArtistSort = ac.Items().FirstOrDefault().Obj("artist").Str("sort-name"),
            Year = r.Str("date") is { Length: >= 4 } d ? d[..4] : "",
            Country = r.Str("country"),
            Label = r.Arr("label-info").Items().Select(l => l.Obj("label").Str("name")).FirstOrDefault(s => s != "") ?? "",
            FormatInfo = string.Join(" + ", formats),
            TrackCount = trackCount,
            DiscCount = Math.Max(1, media.Count),
            IsCompilation = secondary.Contains("Compilation") || artist.Equals("Various Artists", StringComparison.OrdinalIgnoreCase),
        };
        var dis = r.Str("disambiguation");
        if (dis != "") c.FormatInfo = (c.FormatInfo + " " + $"({dis})").Trim();
        if (c.GroupId == null || c.GroupId == "") c.GroupId = rg.Str("id");
        return c;
    }

    private static string Credit(JsonElement ac)
    {
        // 同じ人が作曲者と演奏者で 2 回並ぶ (「A; A」) ことがあるので、2 回目以降は省く
        var sb = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pendingJoin = "";
        foreach (var a in ac.Items())
        {
            var n = a.Str("name");
            if (n == "") n = a.Obj("artist").Str("name");
            if (!seen.Add(n)) continue;
            sb.Append(pendingJoin).Append(n);
            pendingJoin = a.Str("joinphrase");
        }
        return sb.ToString().Trim();
    }

    private static string TopGenre(JsonElement genres)
    {
        var g = genres.Items().OrderByDescending(x => x.Int("count")).Select(x => x.Str("name")).FirstOrDefault(s => s != "");
        return g == null ? "" : PrettyGenre(g);
    }

    /// <summary>MusicBrainz の小文字ジャンル名を見やすく (j-pop → J-Pop、hip hop → Hip Hop)。</summary>
    public static string PrettyGenre(string g)
    {
        var ti = CultureInfo.InvariantCulture.TextInfo;
        var s = ti.ToTitleCase(g.ToLowerInvariant());
        return s.Replace("R&B", "R&B").Replace("Edm", "EDM").Replace("Idm", "IDM").Replace("Ebm", "EBM");
    }

    /// <summary>
    /// アーティストの国 (ISO 3166 の 2 文字。分からなければ "")。名前 (または別名) が一致するアーティストを探し、
    /// 同名で国の違う人が複数いるときは、アルバム名でリリースを検索して本人を決める。
    /// </summary>
    public static async Task<string> ArtistCountryAsync(string artist, string? album, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(artist)) return "";
        await Throttle(ct);
        using var doc = await Http.GetJsonAsync($"{Base}artist/?query={Uri.EscapeDataString($"artist:\"{Escape(artist)}\" OR alias:\"{Escape(artist)}\"")}&limit=15&fmt=json", ct);
        var key = NameKey(artist);
        var hits = doc.RootElement.Arr("artists").Items()
            .Where(a => a.Int("score") >= 80 &&
                        (NameKey(a.Str("name")) == key || NameKey(a.Str("sort-name")) == key || a.Arr("aliases").Items().Any(x => NameKey(x.Str("name")) == key)))
            .Select(a => (Id: a.Str("id"), Country: CountryOf(a)))
            .ToList();
        if (hits.Count == 0) return "";
        var countries = hits.Select(h => h.Country).Where(c => c != "").Distinct().ToList();
        if (countries.Count <= 1 && (hits.Count == 1 || countries.Count == 1)) return countries.FirstOrDefault() ?? "";
        // 同名の別人: アルバムから本人を探す
        if (string.IsNullOrWhiteSpace(album)) return "";
        await Throttle(ct);
        using var rel = await Http.GetJsonAsync($"{Base}release/?query={Uri.EscapeDataString($"release:({Escape(album)}) AND artist:({Escape(artist)})")}&limit=10&fmt=json", ct);
        foreach (var r in rel.RootElement.Arr("releases").Items().Where(r => r.Int("score") >= 80))
            foreach (var ac in r.Arr("artist-credit").Items())
            {
                var id = ac.Obj("artist").Str("id");
                if (hits.FirstOrDefault(h => h.Id == id) is { Id: not null } h && h.Country != "") return h.Country;
            }
        return "";
    }

    /// <summary>
    /// 名前 (または別名。カタカナ表記の別名も含む) が一致するアーティストの、正式な名前と国。
    /// 一致する人がいない・同名で国の違う人がいる (どちらか決められない) ときは null。
    /// </summary>
    public static async Task<(string Name, string Country)?> ArtistIdentityAsync(string artist, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(artist)) return null;
        await Throttle(ct);
        using var doc = await Http.GetJsonAsync($"{Base}artist/?query={Uri.EscapeDataString($"artist:\"{Escape(artist)}\" OR alias:\"{Escape(artist)}\"")}&limit=15&fmt=json", ct);
        var key = NameKey(artist);
        var hits = doc.RootElement.Arr("artists").Items()
            .Where(a => a.Int("score") >= 80 &&
                        (NameKey(a.Str("name")) == key || NameKey(a.Str("sort-name")) == key || a.Arr("aliases").Items().Any(x => NameKey(x.Str("name")) == key)))
            .Select(a => (Name: a.Str("name"), Country: CountryOf(a)))
            .ToList();
        if (hits.Count == 0) return null;
        var countries = hits.Select(h => h.Country).Where(c => c != "").Distinct().ToList();
        if (countries.Count != 1) return null;
        // 国の分かる人を優先 (同じ国の同名が複数なら最初の人 = 検索の一致度が最も高い人)
        return hits.First(h => h.Country == countries[0]);
    }

    private static string CountryOf(JsonElement a)
    {
        var c = a.Str("country");
        if (c.Length == 2) return c.ToUpperInvariant();
        foreach (var area in new[] { a.Obj("area"), a.Obj("begin-area") })
        {
            var codes = area.Arr("iso-3166-1-codes").Items().Select(x => x.GetString() ?? "").FirstOrDefault(x => x.Length == 2);
            if (codes != null) return codes.ToUpperInvariant();
            // 州・地方 (England = GB-ENG、Québec = CA-QC など) は国の部分
            var sub = area.Arr("iso-3166-2-codes").Items().Select(x => x.GetString() ?? "").FirstOrDefault(x => x.Length > 3 && x[2] == '-');
            if (sub != null) return sub[..2].ToUpperInvariant();
            var n = area.Str("name");
            var byName = n switch
            {
                "Japan" => "JP", "South Korea" => "KR", "China" => "CN", "Taiwan" => "TW", "Hong Kong" => "HK", "Macao" or "Macau" => "MO",
                "United States" => "US", "United Kingdom" => "GB", "England" or "Scotland" or "Wales" or "Northern Ireland" => "GB",
                "France" => "FR", "Germany" => "DE", "Sweden" => "SE", "Thailand" => "TH", "India" => "IN", "Italy" => "IT", "Spain" => "ES",
                _ => "",
            };
            if (byName != "" && area.Str("type") is "Country" or "") return byName;
        }
        return "";
    }

    /// <summary>名前の比較用 (大文字小文字・全角半角・空白と記号の違いを無視)。</summary>
    private static string NameKey(string s)
    {
        var t = TextUtil.ToHalfWidthAscii(s).ToLowerInvariant();
        var sb = new StringBuilder();
        foreach (var ch in t) if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.Length > 0 ? sb.ToString() : t.Trim();
    }

    private static string Escape(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s)
        {
            if ("+-&|!(){}[]^\"~*?:\\/".Contains(ch)) sb.Append('\\');
            sb.Append(ch);
        }
        return sb.ToString();
    }
}
