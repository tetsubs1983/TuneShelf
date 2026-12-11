namespace TuneShelf.Core;

/// <summary>一括編集の内容。</summary>
public sealed class BulkEditSpec
{
    /// <summary>全曲をこの値にする項目 (空文字は「空にする」)。</summary>
    public Dictionary<TagField, string> Set { get; } = new();
    /// <summary>アーティスト・アルバムアーティストは「ft. 〇〇」「× 〇〇」以降を残して、メインの名前だけ書き換える。</summary>
    public bool KeepFeat { get; set; }
    /// <summary>アーティスト名の変更 (まとめる): メインの名前が ArtistNames のどれかの曲だけ、アーティスト・アルバムアーティストを RenameArtistTo に。</summary>
    public string? RenameArtistTo { get; set; }
    public IReadOnlyCollection<string>? ArtistNames { get; set; }
    /// <summary>曲名・アーティスト・アルバムを変えた曲は、対応する読み (ソート用) を空にする (古い読みが残ると iPhone の並び順がずれる)。</summary>
    public bool ClearSort { get; set; } = true;
}

/// <summary>複数の曲のタグをまとめて書き換える (表の一括編集、ツリーのジャンル・アーティスト・アルバム名の変更・まとめ)。</summary>
public static class BulkEdit
{
    public static bool IsArtistField(TagField f) => f is TagField.Artist or TagField.AlbumArtist;

    /// <summary>読み (ソート用) の項目。</summary>
    public static TagField? SortFieldOf(TagField f) => f switch
    {
        TagField.Title => TagField.TitleSort,
        TagField.Artist => TagField.ArtistSort,
        TagField.AlbumArtist => TagField.AlbumArtistSort,
        TagField.Album => TagField.AlbumSort,
        _ => null,
    };

    /// <summary>「A ft. B」の「 ft. B」の部分 (無ければ "")。</summary>
    public static string FeatSuffix(string artist)
    {
        var t = artist.Trim();
        var main = TagTools.MainArtist(t);
        return main.Length < t.Length && t.StartsWith(main, StringComparison.Ordinal) ? t[main.Length..] : "";
    }

    /// <summary>アーティスト名を value に (keepFeat なら「ft. 〇〇」以降を残す)。</summary>
    public static string WithMainArtist(string current, string value, bool keepFeat) =>
        keepFeat && value != "" ? value + FeatSuffix(current) : value;

    /// <summary>変更点 (曲の番号, 項目, 今の値, 新しい値) の一覧。値が変わらないものは含めない。</summary>
    public static List<(int Index, TagField Field, string Old, string New)> Compute(IReadOnlyList<TrackTags> tracks, BulkEditSpec spec)
    {
        var res = new List<(int, TagField, string, string)>();
        var names = spec.ArtistNames is { Count: > 0 } ns ? new HashSet<string>(ns.Select(n => n.Trim()), StringComparer.CurrentCultureIgnoreCase) : null;
        var rename = spec.RenameArtistTo?.Trim();
        for (var i = 0; i < tracks.Count; i++)
        {
            var t = tracks[i];
            var nv = new Dictionary<TagField, string>();
            if (!string.IsNullOrEmpty(rename) && names != null)
                foreach (var f in new[] { TagField.Artist, TagField.AlbumArtist })
                {
                    var cur = t[f];
                    if (cur != "" && names.Contains(TagTools.MainArtist(cur))) nv[f] = WithMainArtist(cur, rename, spec.KeepFeat);
                }
            foreach (var (f, v) in spec.Set)
                nv[f] = IsArtistField(f) && t[f] != "" ? WithMainArtist(t[f], v.Trim(), spec.KeepFeat) : v;

            var changed = new List<(TagField, string, string)>();
            foreach (var (f, v) in nv)
            {
                var n = TrackTags.Normalize(f, v);
                if (n != t[f]) changed.Add((f, t[f], n));
            }
            if (spec.ClearSort)
                foreach (var (f, _, _) in changed.ToList())
                    if (SortFieldOf(f) is { } sf && !nv.ContainsKey(sf) && t[sf] != "") changed.Add((sf, t[sf], ""));
            foreach (var (f, o, n) in changed) res.Add((i, f, o, n));
        }
        return res;
    }
}
