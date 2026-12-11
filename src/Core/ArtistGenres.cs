namespace TuneShelf.Core;

/// <summary>ジャンル統一の判定に使う 1 曲ぶんの情報。</summary>
/// <param name="Artist">フォルダ分けに使うアーティスト (アルバムアーティスト、無ければアーティスト)。</param>
public sealed record ArtistGenreSong(string Artist, string Album, string Genre);

/// <summary>ジャンルをそろえる候補の 1 人のアーティスト。</summary>
public sealed class ArtistGenreGroup
{
    public required string Artist { get; init; }
    /// <summary>今のジャンル (表記ゆれはまとめた名前) ごとのアルバム数・曲数。多い順。空のジャンルは含まない。</summary>
    public required List<(string Genre, int Albums, int Songs)> Genres { get; init; }
    /// <summary>Genres の各ジャンルにまとめて数えた、別の表記の今のジャンル (J-Pop ← Pops など)。</summary>
    public IReadOnlyDictionary<string, List<string>> Merged { get; init; } = new Dictionary<string, List<string>>();
    /// <summary>ジャンルが空の曲の数。</summary>
    public int EmptySongs { get; init; }
    /// <summary>そろえる先のおすすめ (アルバム数がいちばん多いジャンル。国が分かれば J-Pop などに付け替えたもの)。</summary>
    public required string Suggested { get; init; }
    /// <summary>おすすめのジャンルのアルバムの割合 (0..1)。</summary>
    public double Share { get; init; }
    /// <summary>アーティストの国 (分からなければ "")。</summary>
    public string Country { get; init; } = "";
    /// <summary>国・地域によってジャンルを付け替えた (Pop → J-Pop など)。</summary>
    public bool Regional { get; init; }
    /// <summary>ジャンルが分かれている (付け替えだけではない)。</summary>
    public bool Split { get; init; }
    /// <summary>このアーティストの曲 (入力の並びの番号)。</summary>
    public required List<int> Songs { get; init; }
}

/// <summary>
/// 同じアーティストなのに、DB の登録内容の違いでアルバムごとにジャンルが分かれている (= 仕訳でフォルダが散らばる) ものを探す。
/// 国が分かるアーティストは、Pop → J-Pop / K-Pop / C-Pop のように国・地域のジャンルへの付け替えも提案する。
/// </summary>
public static class ArtistGenres
{
    private static Dictionary<string, (string Name, List<int> Idx)> Group(IReadOnlyList<ArtistGenreSong> songs, string variousArtistsName)
    {
        var groups = new Dictionary<string, (string Name, List<int> Idx)>(StringComparer.CurrentCultureIgnoreCase);
        for (var i = 0; i < songs.Count; i++)
        {
            var a = TagTools.MainArtist(songs[i].Artist);
            if (a == "" || a.Equals(variousArtistsName, StringComparison.OrdinalIgnoreCase) || a.Equals("Various Artists", StringComparison.OrdinalIgnoreCase)) continue;
            if (!groups.TryGetValue(a, out var g)) groups[a] = g = (a, []);
            g.Idx.Add(i);
        }
        return groups;
    }

    /// <param name="countryOf">アーティスト名 → 国 (ISO 2 文字。分からなければ null か "")。null なら付け替えはしない。</param>
    public static List<ArtistGenreGroup> Find(IReadOnlyList<ArtistGenreSong> songs, IReadOnlyDictionary<string, string>? spellings, string variousArtistsName,
        Func<string, string?>? countryOf = null)
    {
        var result = new List<ArtistGenreGroup>();
        foreach (var (_, (name, idx)) in Group(songs, variousArtistsName))
        {
            var country = countryOf?.Invoke(name) ?? "";
            // 数えるときは、国による付け替え (Pops → J-Pop) と Pop / Pops の違いをまとめる (どちらも同じジャンルとして扱う)
            var withGenre = idx.Select(i =>
            {
                var c = GenreTaxonomy.Canonical(songs[i].Genre, spellings);
                return (i, Raw: c, Key: CountKey(c, country));
            }).ToList();
            var genres = withGenre.Where(x => x.Key != "")
                .GroupBy(x => x.Key, StringComparer.CurrentCultureIgnoreCase)
                // Pop / Pops はこのアーティストで多いほうの表記にする
                .Select(g => (Genre: g.Key == "Pop" ? g.GroupBy(x => x.Raw).OrderByDescending(r => r.Count()).ThenBy(r => r.Key == "Pop" ? 0 : 1).First().Key : g.Key, Albums: g.Select(x => songs[x.i].Album).Distinct(StringComparer.CurrentCultureIgnoreCase).Count(), Songs: g.Count(),
                              Raw: g.Select(x => x.Raw).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList(),
                              // 表示用: 別名のタグ (Mandopop など) も含める
                              Shown: g.Select(x => IsAlias(songs[x.i].Genre, x.Raw) ? GenreTaxonomy.PrimaryGenre(songs[x.i].Genre) : x.Raw).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList()))
                .OrderByDescending(g => g.Albums).ThenByDescending(g => g.Songs).ThenBy(g => g.Genre, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (genres.Count == 0) continue;
            var empty = withGenre.Count(x => x.Key == "");
            var suggested = genres[0].Genre;
            var regional = withGenre.Any(x => x.Raw != "" && !GenreTaxonomy.Canonical(RegionalGenre.Apply(x.Raw, country)).Equals(x.Raw, StringComparison.CurrentCultureIgnoreCase));
            // ジャンルが 1 つだけで、どの曲もそのジャンル (表記ゆれは仕訳で同じフォルダになるので問題なし) なら対象外。空の曲があれば埋める
            // ただし Mandopop / Cantopop → C-Pop のような別名は、タグも書き換えたいので対象にする
            if (genres.Count == 1 && empty == 0 && withGenre.All(x => x.Raw.Equals(suggested, StringComparison.CurrentCultureIgnoreCase))
                && !idx.Any(i => IsAlias(songs[i].Genre, suggested))) continue;
            var split = genres.Count > 1 || empty > 0 || genres[0].Raw.Count > 1;
            var totalAlbums = genres.Sum(g => g.Albums);
            result.Add(new ArtistGenreGroup
            {
                Artist = name, EmptySongs = empty, Suggested = suggested, Country = country, Regional = regional, Split = split,
                Genres = genres.Select(g => (g.Genre, g.Albums, g.Songs)).ToList(),
                Merged = genres.ToDictionary(g => g.Genre, g => g.Shown.Where(r => !r.Equals(g.Genre, StringComparison.CurrentCultureIgnoreCase)).ToList(), StringComparer.CurrentCultureIgnoreCase),
                Share = totalAlbums == 0 ? 1 : (double)genres[0].Albums / totalAlbums, Songs = idx,
            });
        }
        return result.OrderBy(g => g.Artist, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>タグのジャンルが、国・地域のジャンルの別名 (Mandopop → C-Pop、Thai Pops → T-Pop など) で、単なる大文字小文字・記号の違いではない。</summary>
    private static bool IsAlias(string tag, string canonical)
    {
        if (!RegionalGenre.IsRegional(canonical)) return false;
        static string Letters(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        return Letters(GenreTaxonomy.PrimaryGenre(tag)) != Letters(canonical);
    }

    /// <summary>数えるときのジャンル (国・地域のジャンルに付け替え、Pops は Pop と同じに)。</summary>
    private static string CountKey(string canonical, string? country)
    {
        if (canonical == "") return "";
        var g = GenreTaxonomy.Canonical(RegionalGenre.Apply(canonical, country));
        return g.Equals("Pops", StringComparison.OrdinalIgnoreCase) ? "Pop" : g;
    }

    /// <summary>
    /// 国を調べる必要があるアーティスト (付け替えの対象になりうる Pop / Rock などの曲があり、まだ地域のジャンルが付いていないもの) と、
    /// 同名の別人を見分けるためのアルバム名 (いちばん曲の多いアルバム)。
    /// </summary>
    public static List<(string Artist, string Album)> NeedCountry(IReadOnlyList<ArtistGenreSong> songs, string variousArtistsName)
    {
        var list = new List<(string, string)>();
        foreach (var (_, (name, idx)) in Group(songs, variousArtistsName))
        {
            var cands = idx.Where(i => RegionalGenre.IsCandidate(songs[i].Genre)).ToList();
            if (cands.Count == 0) continue;
            var canon = idx.Select(i => GenreTaxonomy.Canonical(songs[i].Genre)).Where(g => g != "").Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
            // すべて同じ地域のジャンル (J-Pop だけ など) なら調べなくてよい
            if (canon.Count == 1 && RegionalGenre.IsRegional(canon[0])) continue;
            var album = idx.GroupBy(i => songs[i].Album, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Key != "")
                .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "";
            list.Add((name, album));
        }
        return list.OrderBy(x => x.Item1, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
