namespace TuneShelf.Core.Online;

public sealed record LocalTrack(TrackTags Tags, TimeSpan Duration, string FileName);

[Flags]
public enum ApplyParts
{
    None = 0,
    Titles = 1, Artists = 2, Album = 4, AlbumArtist = 8, Year = 16, Genre = 32, Numbers = 64, Compilation = 128,
    All = Titles | Artists | Album | AlbumArtist | Year | Genre | Numbers | Compilation,
}

public static class Matcher
{
    /// <summary>手元の曲 → リリースの曲 の対応 (インデックス、対応なしは -1)。</summary>
    /// <summary>曲名の類似度 (「(Remastered)」などの付記を除いた比較も行う)。</summary>
    public static double TitleSimilarity(string a, string b) =>
        Math.Max(TextUtil.Similarity(a, b), TextUtil.Similarity(CleanTitle(a), CleanTitle(b)));

    private const double TitleMatch = 0.6;

    private static bool HasTitles(IReadOnlyList<LocalTrack> local) =>
        local.Count(l => l.Tags[TagField.Title] != "") >= Math.Max(1, local.Count * 0.6);

    public static int[] Map(IReadOnlyList<LocalTrack> local, ReleaseCandidate rel)
    {
        var map = Enumerable.Repeat(-1, local.Count).ToArray();
        if (rel.Tracks.Count == 0) return map;

        var keys = local.Select(l => (Disc: (int)Math.Max(1, l.Tags.Number(TagField.Disc)), No: (int)l.Tags.Number(TagField.Track))).ToList();
        var relIndex = new Dictionary<(int, int), int>();
        for (var j = 0; j < rel.Tracks.Count; j++) relIndex.TryAdd((rel.Tracks[j].Disc, rel.Tracks[j].Number), j);

        // 1) 曲名があれば曲名で対応付け (アルバムの一部の曲だけ持っている場合や、曲順が違う場合にも強い)
        if (HasTitles(local))
        {
            var pairs = new List<(double Sim, int I, int J)>();
            for (var i = 0; i < local.Count; i++)
            {
                var lt = local[i].Tags[TagField.Title];
                if (lt == "") continue;
                for (var j = 0; j < rel.Tracks.Count; j++)
                {
                    var sim = TitleSimilarity(lt, rel.Tracks[j].Title);
                    if (sim >= TitleMatch) pairs.Add((sim + (keys[i].No == rel.Tracks[j].Number ? 0.01 : 0), i, j)); // 同点なら番号が同じ方
                }
            }
            var usedJ = new HashSet<int>();
            foreach (var (_, i, j) in pairs.OrderByDescending(p => p.Sim))
                if (map[i] < 0 && usedJ.Add(j)) map[i] = j;
            if (map.Count(m => m >= 0) >= local.Count * 0.6)
            {
                // 曲名で決まらなかった曲は、番号が空いていればそれで
                for (var i = 0; i < local.Count; i++)
                    if (map[i] < 0 && keys[i].No > 0 && relIndex.TryGetValue(keys[i], out var j) && usedJ.Add(j)) map[i] = j;
                return map;
            }
            Array.Fill(map, -1);
        }

        // 2) トラック番号 (とディスク番号) がそろっていればそれで対応付け
        if (keys.All(k => k.No > 0) && keys.Distinct().Count() == keys.Count && keys.All(relIndex.ContainsKey))
        {
            for (var i = 0; i < local.Count; i++) map[i] = relIndex[keys[i]];
            return map;
        }

        // 3) 番号がなければ、ファイル名順 (= 普通は取り込み順) に並べて先頭から対応付け
        var order = Enumerable.Range(0, local.Count)
            .OrderBy(i => keys[i].Disc).ThenBy(i => keys[i].No == 0 ? int.MaxValue : keys[i].No)
            .ThenBy(i => local[i].FileName, NaturalComparer.Instance).ToList();
        for (var k = 0; k < order.Count && k < rel.Tracks.Count; k++) map[order[k]] = k;
        return map;
    }

    /// <summary>一致度 0..100 (曲数・曲の長さ・曲名から)。</summary>
    public static int Score(IReadOnlyList<LocalTrack> local, ReleaseCandidate rel, string artistHint, string albumHint)
    {
        double s = 0, w = 0;
        var map = rel.Tracks.Count > 0 ? Map(local, rel) : null;
        // 手元の曲がすべて曲名で見つかる盤 = アルバムの一部の曲だけ持っている場合も含めて有力
        var allTitlesFound = map != null && HasTitles(local) && Enumerable.Range(0, local.Count)
            .All(i => map[i] >= 0 && TitleSimilarity(local[i].Tags[TagField.Title], rel.Tracks[map[i]].Title) >= TitleMatch);
        if (rel.TrackCount > 0)
        {
            var diff = rel.TrackCount - local.Count;
            double c;
            if (allTitlesFound) c = Math.Max(0.6, 1 - Math.Max(0, diff) / 40.0);
            // 曲が足りない盤 (EP・シングル) は大きく減点、多い盤 (ボーナス入り) は軽く減点
            else c = diff == 0 ? 1 : diff < 0 ? Math.Max(0, 1 + diff / 2.0) : Math.Max(0, 1 - diff / 8.0);
            s += 20 * c; w += 20;
        }
        if (albumHint != "")
        {
            var sim = Math.Max(TextUtil.Similarity(albumHint, rel.Title), TextUtil.Similarity(CleanTitle(albumHint), CleanTitle(rel.Title)));
            s += 35 * sim; w += 35;
        }
        if (artistHint != "") { s += 15 * TextUtil.Similarity(artistHint, rel.Artist); w += 15; }
        if (map != null)
        {
            double dur = 0, title = 0; int nd = 0, nt = 0;
            for (var i = 0; i < local.Count; i++)
            {
                if (map[i] < 0) { if (local[i].Tags[TagField.Title] != "") nt++; continue; } // 見つからない曲は曲名 0 点
                var rt = rel.Tracks[map[i]];
                if (rt.Length > TimeSpan.Zero && local[i].Duration > TimeSpan.Zero)
                {
                    var diff = Math.Abs((rt.Length - local[i].Duration).TotalSeconds);
                    dur += diff <= 2 ? 1 : diff <= 5 ? 0.8 : diff <= 10 ? 0.5 : 0; nd++;
                }
                var lt = local[i].Tags[TagField.Title];
                if (lt != "") { title += TitleSimilarity(lt, rt.Title); nt++; }
            }
            if (nd > 0) { s += 25 * dur / nd; w += 25; }
            if (nt > 0) { s += 20 * title / nt; w += 20; }
        }
        return w == 0 ? 0 : (int)Math.Round(100 * s / w);
    }

    /// <summary>「(Remastered 2014)」「- EP」「[Deluxe Edition]」などの付記を除いたアルバム名。</summary>
    public static string CleanTitle(string t)
    {
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s*[\(\[（【][^\)\]）】]*[\)\]）】]\s*", " ");
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+-\s+(EP|Single|シングル)\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return t.Trim();
    }

    /// <summary>リリース情報を反映した新しいタグを作る (元のタグは変更しない)。</summary>
    public static TrackTags Apply(TrackTags cur, ReleaseCandidate rel, ReleaseTrack? t, ApplyParts parts)
    {
        var n = cur.Clone();
        if (parts.HasFlag(ApplyParts.Album) && rel.Title != "") n[TagField.Album] = rel.Title;
        if (parts.HasFlag(ApplyParts.AlbumArtist) && rel.Artist != "") n[TagField.AlbumArtist] = rel.Artist;
        if (parts.HasFlag(ApplyParts.Year) && rel.Year != "") n[TagField.Year] = rel.Year;
        if (parts.HasFlag(ApplyParts.Genre) && rel.Genre != "") n[TagField.Genre] = GenreTaxonomy.Canonical(GenreNames.ToEnglish(rel.Genre)) is { Length: > 0 } cg ? cg : GenreNames.ToEnglish(rel.Genre);
        if (parts.HasFlag(ApplyParts.Compilation)) n[TagField.Compilation] = rel.IsCompilation ? "1" : "";
        if (t != null)
        {
            if (parts.HasFlag(ApplyParts.Titles) && t.Title != "") n[TagField.Title] = t.Title;
            if (parts.HasFlag(ApplyParts.Artists))
            {
                var a = t.Artist != "" ? t.Artist : rel.Artist;
                if (a != "") n[TagField.Artist] = a;
            }
            if (parts.HasFlag(ApplyParts.Numbers))
            {
                n[TagField.Track] = t.Number.ToString();
                n[TagField.TrackCount] = rel.Tracks.Count(x => x.Disc == t.Disc).ToString();
                n[TagField.Disc] = rel.DiscCount > 1 ? t.Disc.ToString() : "1";
                n[TagField.DiscCount] = rel.DiscCount.ToString();
            }
        }
        return n;
    }
}

/// <summary>"2" &lt; "10" になる自然順の比較。</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();
    public int Compare(string? x, string? y)
    {
        x ??= ""; y ??= "";
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                int si = i, sj = j;
                while (i < x.Length && char.IsAsciiDigit(x[i])) i++;
                while (j < y.Length && char.IsAsciiDigit(y[j])) j++;
                var a = x[si..i].TrimStart('0'); var b = y[sj..j].TrimStart('0');
                if (a.Length != b.Length) return a.Length.CompareTo(b.Length);
                var c = string.CompareOrdinal(a, b);
                if (c != 0) return c;
            }
            else
            {
                var c = string.Compare(x[i].ToString(), y[j].ToString(), StringComparison.CurrentCultureIgnoreCase);
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (x.Length - i).CompareTo(y.Length - j);
    }
}
