using System.Text.RegularExpressions;

namespace TuneShelf.Core;

/// <summary>ファイル名からのタグ取得、アルバム単位の自動補完など。</summary>
public static class TagTools
{
    public static readonly string[] FileNamePatterns =
    [
        "{Track} {Title}",
        "{Track} - {Title}",
        "{Track}. {Title}",
        "{Artist} - {Title}",
        "{Track} - {Artist} - {Title}",
        "{Disc}-{Track} {Title}",
        "{Title}",
    ];

    /// <summary>「{Track} - {Title}」のようなパターンでファイル名 (拡張子なし) を解析。合わなければ null。</summary>
    public static Dictionary<TagField, string>? ParseFileName(string pattern, string fileNameNoExt)
    {
        var fields = new List<TagField>();
        var rx = "^" + Regex.Replace(Regex.Escape(pattern).Replace(@"\{", "{"), @"\{(\w+)\}", m =>
        {
            if (!Enum.TryParse<TagField>(m.Groups[1].Value, true, out var f)) return Regex.Escape(m.Value);
            fields.Add(f);
            return TrackTags.IsNumeric(f) ? @"\s*(\d{1,3})\s*" : "(.+?)";
        }) + "$";
        var match = Regex.Match(fileNameNoExt.Trim(), rx);
        if (!match.Success) return null;
        var d = new Dictionary<TagField, string>();
        for (var i = 0; i < fields.Count; i++) d[fields[i]] = match.Groups[i + 1].Value.Trim();
        return d;
    }

    /// <summary>
    /// アルバム (同じアルバム名) 単位の自動補完:
    /// アルバムアーティスト、コンピレーション、トラック数、ディスク数、欠けたトラック番号。
    /// 戻り値は変更後のタグ (変更がなければ同じ内容)。
    /// </summary>
    public static List<TrackTags> FixAlbum(IReadOnlyList<(TrackTags Tags, string FileName)> album, string variousArtists = "Various Artists")
    {
        var res = album.Select(a => a.Tags.Clone()).ToList();
        if (res.Count == 0) return res;

        // アルバムアーティスト: 全曲同じアーティストならそれ、バラバラならコンピレーション扱い
        if (res.Any(t => t[TagField.AlbumArtist] == ""))
        {
            var existing = res.Select(t => t[TagField.AlbumArtist]).Where(s => s != "").GroupBy(s => s).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            var artists = res.Select(t => t[TagField.Artist]).Where(s => s != "").Distinct().ToList();
            string aa;
            if (existing != null) aa = existing;
            else if (artists.Count == 1) aa = artists[0];
            else if (artists.Count > 1)
            {
                // 「A feat. B」などを除いた主アーティストが共通ならそれ
                var main = artists.Select(MainArtist).Distinct().ToList();
                aa = main.Count == 1 ? main[0] : variousArtists;
            }
            else aa = "";
            foreach (var t in res) if (t[TagField.AlbumArtist] == "") t[TagField.AlbumArtist] = aa;
        }
        if (res.All(t => t[TagField.AlbumArtist] == variousArtists))
            foreach (var t in res) t[TagField.Compilation] = "1";

        // トラック番号が欠けていればファイル名から、それも無ければファイル名順で振る
        if (res.Any(t => t.Number(TagField.Track) == 0))
        {
            var used = res.Select(t => t.Number(TagField.Track)).Where(n => n > 0).ToHashSet();
            foreach (var (t, i) in res.Select((t, i) => (t, i)))
            {
                if (t.Number(TagField.Track) != 0) continue;
                var m = Regex.Match(album[i].FileName, @"^\s*(?:(\d)[-_.])?(\d{1,3})(?=\D|$)");
                if (m.Success && uint.TryParse(m.Groups[2].Value, out var n) && n > 0 && !used.Contains(n))
                {
                    t[TagField.Track] = n.ToString(); used.Add(n);
                    if (m.Groups[1].Success && t[TagField.Disc] == "") t[TagField.Disc] = m.Groups[1].Value;
                }
            }
            if (res.Any(t => t.Number(TagField.Track) == 0) && res.All(t => t.Number(TagField.Track) == 0))
            {
                var order = Enumerable.Range(0, res.Count).OrderBy(i => album[i].FileName, Online.NaturalComparer.Instance).ToList();
                for (var k = 0; k < order.Count; k++) res[order[k]][TagField.Track] = (k + 1).ToString();
            }
        }

        // ディスク番号・ディスク数・トラック数
        var discs = res.Select(t => Math.Max(1u, t.Number(TagField.Disc))).Distinct().ToList();
        var discCount = Math.Max(discs.Max(), res.Max(t => t.Number(TagField.DiscCount)));
        foreach (var t in res)
        {
            if (t[TagField.Disc] == "") t[TagField.Disc] = "1";
            if (t.Number(TagField.DiscCount) < discCount) t[TagField.DiscCount] = discCount.ToString();
        }
        foreach (var g in res.GroupBy(t => t.Number(TagField.Disc)))
        {
            var max = (uint)Math.Max(g.Count(), (int)g.Max(t => t.Number(TagField.Track)));
            foreach (var t in g) if (t.Number(TagField.TrackCount) < max) t[TagField.TrackCount] = max.ToString();
        }

        // 年・ジャンルが一部の曲にしか無ければ多数派で埋める
        foreach (var f in new[] { TagField.Year, TagField.Genre })
        {
            var major = res.Select(t => t[f]).Where(s => s != "").GroupBy(s => s).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            if (major != null) foreach (var t in res) if (t[f] == "") t[f] = major;
        }
        return res;
    }

    private static readonly Regex FeatRx = new(
        @"(?:\s*[\(\[（【]\s*|\s+)(?:feat\.?|ft\.?|featuring)(?=[\s.]|$)|\s*[×✕;]\s*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// 「A ft. B」「A feat. B」「A (feat. B)」「A featuring B」「A × B」「A; B」(複数アーティスト) の A (メインのアーティスト)。
    /// 全角の「ｆｔ．」にも対応。「Daft Punk」のような単語の一部は区切りとみなさない。
    /// </summary>
    public static string MainArtist(string a)
    {
        if (string.IsNullOrWhiteSpace(a)) return "";
        var norm = TextUtil.ToHalfWidthAscii(a); // 1 文字 → 1 文字の変換なので位置はそのまま使える
        var m = FeatRx.Match(norm);
        if (m.Success && m.Index > 0)
        {
            var main = a[..m.Index].Trim().TrimEnd(',', '、', '&', '＆').Trim();
            if (main != "") return main;
        }
        return a.Trim();
    }
}
